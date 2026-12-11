using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Finance.Creditors;
using ProjectTracker.API.Services.Finance;

namespace ProjectTracker.API.Controllers.Finance;

/// <summary>
/// Bank-balance capture for the Cashflow tab: parse statements (nothing saved), then save confirmed captures
/// (statement or manual amount). Files are filed into the Vault under Bank statements/&lt;code&gt;/&lt;yyyy&gt;/&lt;MM&gt;.
/// </summary>
[Authorize]
[ApiController]
[Route("api/finance/creditors/cashflow")]
[RequireModule("finance", AlsoAllowRoles = "Finance,Manager,Admin")]
public class CreditorBankStatementsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly VaultFileService _vault;
    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _cache;
    private readonly ILogger<CreditorBankStatementsController> _log;
    private readonly ProjectTracker.API.Services.IClaudeAIService _claude;
    private readonly BankStatementLinesService _lines;
    public CreditorBankStatementsController(ApplicationDbContext db, VaultFileService vault, Microsoft.Extensions.Caching.Memory.IMemoryCache cache, ILogger<CreditorBankStatementsController> log,
        ProjectTracker.API.Services.IClaudeAIService claude, BankStatementLinesService lines)
    { _db = db; _vault = vault; _cache = cache; _log = log; _claude = claude; _lines = lines; }

    private int UserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
    private string UserName
    {
        get
        {
            var p = _db.Users.AsNoTracking().Where(u => u.UserId == UserId).Select(u => new { u.Name, u.Surname }).FirstOrDefault();
            var full = ($"{p?.Name} {p?.Surname}").Trim();
            return full.Length > 0 ? full : (User.FindFirst(ClaimTypes.Name)?.Value ?? "");
        }
    }
    private static readonly string[] AllowedExt = { ".pdf", ".csv", ".ofx", ".qfx", ".xls", ".xlsx", ".txt", ".png", ".jpg", ".jpeg" };
    private const long MaxBytes = 20L * 1024 * 1024;

    // ───────── parse ─────────
    public record ParsedFile(string Token, string FileName, long Size, string Sha256, bool Duplicate, string? DuplicateFolder,
        string? BankName, string? AccountNumber, string? AccountMasked, DateTime? StatementDate, decimal? ClosingBalance, string Format, bool Succeeded, List<string> Notes, string? Snippet,
        string? MatchedCompanyCode, string? MatchedCompanyName, int? MatchedBankAccountId, string Status);

    /// <summary>Upload one or more statements. Returns extracted values + the company matched by account number. Nothing is saved.</summary>
    [HttpPost("bank-statements/parse")]
    [RequestSizeLimit(200_000_000)]
    public async Task<IActionResult> Parse([FromForm] List<IFormFile> files, [FromForm] string? companyCode = null)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Capture) return StatusCode(403, new { message = "You do not have permission to capture bank balances." });
        if (files == null || files.Count == 0) return BadRequest(new { message = "No files received." });
        var scope = await CompanyAccess.ForUserAsync(_db, User, _cache);
        var accounts = await _db.CreditorBankAccounts.AsNoTracking().Where(a => a.IsActive).ToListAsync();
        var companies = await _db.CreditorCompanies.AsNoTracking().Where(c => c.IsActive).ToDictionaryAsync(c => c.Code, c => c.Name);
        var results = new List<ParsedFile>();
        foreach (var f in files)
        {
            var ext = Path.GetExtension(f.FileName).ToLowerInvariant();
            if (f.Length == 0 || f.Length > MaxBytes || !AllowedExt.Contains(ext))
            {
                results.Add(new ParsedFile("", f.FileName, f.Length, "", false, null, null, null, null, null, null, ext.TrimStart('.'), false,
                    new List<string> { f.Length > MaxBytes ? "File is over 20 MB." : "Unsupported file type. Use PDF, CSV, OFX or XLS/XLSX." }, null, null, null, null, "Failed"));
                continue;
            }
            byte[] data; using (var ms = new MemoryStream()) { await f.CopyToAsync(ms); data = ms.ToArray(); }
            var parsed = BankStatementParser.Parse(data, f.FileName, f.ContentType);
            var sha = VaultFileService.Sha256Hex(data);
            var dup = await _db.VaultFiles.AsNoTracking().Where(v => v.Sha256 == sha).Select(v => v.FolderPath).FirstOrDefaultAsync();
            var token = _vault.HoldPending(data, f.FileName, f.ContentType, UserId);

            // Match company by account number (or by the explicit company when the caller is already in a company context).
            CreditorBankAccount? acct = null;
            if (parsed.AccountNumber != null)
                acct = accounts.FirstOrDefault(a => a.AccountNumber == parsed.AccountNumber) ?? accounts.FirstOrDefault(a => parsed.AccountNumber.EndsWith(a.AccountNumber) || a.AccountNumber.EndsWith(parsed.AccountNumber));
            var code = acct?.CompanyCode ?? (companyCode != null && companies.ContainsKey(companyCode) ? companyCode : null);
            if (code != null && !scope.Allows(code)) { code = null; acct = null; parsed.Notes.Add("The matched company is outside your company scope."); }
            var status = acct != null ? "Matched" : parsed.ClosingBalance != null || parsed.AccountNumber != null ? "Needs company" : "Failed";
            if (acct == null && companyCode != null && code != null && accounts.Any(a => a.CompanyCode == code)) status = "Needs account";
            results.Add(new ParsedFile(token, f.FileName, f.Length, sha, dup != null, dup, parsed.BankName, parsed.AccountNumber,
                parsed.AccountNumber is { Length: > 4 } an ? "···" + an[^4..] : parsed.AccountNumber, parsed.StatementDate, parsed.ClosingBalance, parsed.Format, parsed.Succeeded, parsed.Notes, parsed.Snippet,
                code, code != null && companies.TryGetValue(code, out var nm) ? nm : null, acct?.Id, status));
        }
        return Ok(new { files = results });
    }

    // ───────── read one statement with Claude (company + account fixed) ─────────
    public record StatementRead(string Token, string FileName, long Size, bool Duplicate, string? DuplicateFolder,
        string Source, string? StatementType, DateTime? PeriodStart, DateTime? PeriodEnd, DateTime? BalanceDate, decimal? ClosingBalance,
        string? BankName, string? AccountMasked, bool? AccountMatches, int? OtherAccountId, string? Currency, List<string> Notes);

    private static object Opt(string type) => new { anyOf = new object[] { new { type }, new { type = "null" } } };
    private static readonly object StatementSchema = new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "is_bank_statement", "statement_type", "period_start", "period_end", "closing_balance", "closing_balance_date", "account_number", "bank_name", "currency", "notes" },
        properties = new Dictionary<string, object>
        {
            ["is_bank_statement"] = new { type = "boolean" },
            ["statement_type"] = new { type = "string", @enum = new[] { "monthly", "daily", "other", "unknown" } },
            ["period_start"] = Opt("string"),
            ["period_end"] = Opt("string"),
            ["closing_balance"] = Opt("number"),
            ["closing_balance_date"] = Opt("string"),
            ["account_number"] = Opt("string"),
            ["bank_name"] = Opt("string"),
            ["currency"] = Opt("string"),
            ["notes"] = new { type = "string" },
        }
    };

    private const string StatementSystem =
        "You read South African bank statements for a finance team's cashflow. Report exactly what the document shows; never estimate or calculate a balance that is not printed. " +
        "Dates are YYYY-MM-DD. The closing balance is the balance at the end of the statement period (for a daily statement or a balance print-out, the balance at the end of that day). " +
        "Banks mark overdrawn balances with 'Dr', a minus sign, or brackets: return those as negative numbers; 'Cr' or no marker is positive. Return the account number digits only. " +
        "In notes, say in one short sentence anything the reader should check (several accounts, unclear balance, not a statement); otherwise an empty string.";

    /// <summary>
    /// Upload one statement for a company and account that are already chosen. Claude reads the period and closing balance
    /// (the regex parser is the fallback when Claude is off or fails). Nothing is saved: the file is held for the save call.
    /// </summary>
    [HttpPost("bank-statements/read")]
    [RequestSizeLimit(25_000_000)]
    public async Task<IActionResult> Read([FromForm] IFormFile file, [FromForm] string companyCode, [FromForm] int bankAccountId, [FromForm] string kind,
        [FromForm] string? period, CancellationToken ct)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Capture) return StatusCode(403, new { message = "You do not have permission to capture bank balances." });
        if (file == null || file.Length == 0) return BadRequest(new { message = "No file received." });
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (file.Length > MaxBytes) return BadRequest(new { message = "File is over 20 MB." });
        if (!AllowedExt.Contains(ext)) return BadRequest(new { message = "Unsupported file type. Use PDF, an image, CSV, OFX or Excel." });
        if (!(await CompanyAccess.ForUserAsync(_db, User, _cache)).Allows(companyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        var accounts = await _db.CreditorBankAccounts.AsNoTracking().Where(a => a.CompanyCode == companyCode && a.IsActive).ToListAsync(ct);
        var acct = accounts.FirstOrDefault(a => a.Id == bankAccountId);
        if (acct == null) return BadRequest(new { message = "That bank account is not saved for this company." });
        var daily = string.Equals(kind, "daily", StringComparison.OrdinalIgnoreCase);

        byte[] data; using (var ms = new MemoryStream()) { await file.CopyToAsync(ms, ct); data = ms.ToArray(); }
        var sha = VaultFileService.Sha256Hex(data);
        var dup = await _db.VaultFiles.AsNoTracking().Where(v => v.Sha256 == sha).Select(v => v.FolderPath).FirstOrDefaultAsync(ct);
        var token = _vault.HoldPending(data, file.FileName, file.ContentType, UserId);

        var notes = new List<string>();
        string source = "none"; string? type = null, bank = null, account = null, currency = null;
        DateTime? start = null, end = null, balDate = null; decimal? closing = null;

        if (_claude.IsConfigured)
        {
            try
            {
                var att = ext == ".pdf" ? new ProjectTracker.API.Services.ClaudeAttachment(ProjectTracker.API.Services.ClaudeAttachmentKind.Pdf, file.FileName, "application/pdf", data, null)
                    : ext is ".png" or ".jpg" or ".jpeg" ? new ProjectTracker.API.Services.ClaudeAttachment(ProjectTracker.API.Services.ClaudeAttachmentKind.Image, file.FileName, ext == ".png" ? "image/png" : "image/jpeg", data, null)
                    : new ProjectTracker.API.Services.ClaudeAttachment(ProjectTracker.API.Services.ClaudeAttachmentKind.Text, file.FileName, "text/plain", null, BankStatementParser.ToText(data, file.FileName));
                var prompt = $"The user says this is a {(daily ? "daily" : "monthly")} statement" + (string.IsNullOrWhiteSpace(period) ? "" : $" for {period}") +
                    $", for {acct.BankName} account ending {acct.AccountNumber[^Math.Min(4, acct.AccountNumber.Length)..]}. Read the statement period and the closing balance from the file.";
                var json = await _claude.ExtractJsonAsync(StatementSystem, prompt, att, StatementSchema, ct);
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                string? S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : null;
                DateTime? D(string n) => DateTime.TryParseExact(S(n), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
                source = "claude";
                type = S("statement_type"); start = D("period_start"); end = D("period_end"); balDate = D("closing_balance_date") ?? end;
                closing = r.TryGetProperty("closing_balance", out var cb) && cb.ValueKind == JsonValueKind.Number ? cb.GetDecimal() : null;
                bank = S("bank_name"); account = S("account_number") is { } an ? new string(an.Where(char.IsDigit).ToArray()) : null; currency = S("currency");
                if (r.TryGetProperty("is_bank_statement", out var isb) && isb.ValueKind == JsonValueKind.False) notes.Add("This does not look like a bank statement.");
                if (S("notes") is { } n) notes.Add(n);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Claude could not read statement {File}", file.FileName);
                notes.Add("Claude could not read the file, so the values were read by pattern matching. Check them carefully.");
            }
        }
        else notes.Add("Claude is not set up (Admin settings → Integrations), so the values were read by pattern matching. Check them carefully.");

        if (source == "none")
        {
            var p = BankStatementParser.Parse(data, file.FileName, file.ContentType);
            if (p.ClosingBalance != null || p.StatementDate != null) source = "parser";
            closing = p.ClosingBalance; balDate = end = p.StatementDate; bank = p.BankName; account = p.AccountNumber;
            notes.AddRange(p.Notes);
        }
        if (closing == null) notes.Add("No closing balance was found. Type it in from the statement.");

        // The account is fixed; only flag when the statement shows a different one.
        bool? matches = null; int? otherId = null;
        if (account is { Length: >= 4 })
        {
            bool Same(CreditorBankAccount a) => a.AccountNumber == account || a.AccountNumber.EndsWith(account) || account.EndsWith(a.AccountNumber);
            matches = Same(acct);
            if (matches == false)
            {
                otherId = accounts.FirstOrDefault(Same)?.Id;
                notes.Add(otherId != null ? $"The statement is for account ···{account[^4..]}, another of this company's accounts."
                    : $"The account number on the statement ({account}) does not match the saved {acct.BankName} account {acct.Masked}. Check this is the right statement.");
            }
        }

        return Ok(new StatementRead(token, file.FileName, file.Length, dup != null, dup, source, type, start, end, balDate, closing,
            bank, account is { Length: > 4 } am ? "···" + am[^4..] : account, matches, otherId, currency, notes));
    }

    // ───────── statement lines (bank reconciliation, phase 1) ─────────
    public record LineDto(int Id, DateTime Date, string Description, string? Reference, decimal Amount, decimal? Balance, bool FromThisStatement, string MatchStatus);

    /// <summary>The transaction lines of one statement capture, plus how the read went.</summary>
    [HttpGet("bank-balances/{id:int}/lines")]
    public async Task<IActionResult> Lines(int id)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.View) return Forbid();
        var cap = await _db.CreditorCashflowBalances.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id && b.DeletedAt == null); if (cap == null) return NotFound();
        if (!(await CompanyAccess.ForUserAsync(_db, User, _cache)).Allows(cap.CompanyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        var q = _db.BankTransactions.AsNoTracking().Where(t => t.VaultFileId == cap.VaultFileId);
        // Lines this statement shares with an earlier, overlapping one were stored from that one: include the account's lines in the statement's date range.
        if (cap.BankAccountId != null && cap.LinesFrom != null && cap.LinesTo != null)
            q = _db.BankTransactions.AsNoTracking().Where(t => t.VaultFileId == cap.VaultFileId || (t.BankAccountId == cap.BankAccountId && t.TxnDate >= cap.LinesFrom && t.TxnDate <= cap.LinesTo));
        var rows = await q.OrderBy(t => t.TxnDate).ThenBy(t => t.Id).Take(5000).ToListAsync();
        var acct = cap.BankAccountId == null ? null : await _db.CreditorBankAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == cap.BankAccountId);
        return Ok(new
        {
            cap.Id, cap.CompanyCode, bankAccount = acct == null ? null : $"{acct.BankName} {acct.Masked}", cap.LinesStatus, cap.LinesNote, cap.LinesRead, cap.LinesAdded, cap.LinesAt, cap.LinesFrom, cap.LinesTo,
            moneyIn = rows.Where(r => r.Amount > 0).Sum(r => r.Amount), moneyOut = rows.Where(r => r.Amount < 0).Sum(r => r.Amount),
            lines = rows.Select(t => new LineDto(t.Id, t.TxnDate, t.Description, t.Reference, t.Amount, t.Balance, t.VaultFileId == cap.VaultFileId, t.MatchStatus))
        });
    }

    /// <summary>Read (or read again) a statement's lines: for statements saved before lines were read, or after a failed read.</summary>
    [HttpPost("bank-balances/{id:int}/lines")]
    public async Task<IActionResult> ReadLines(int id)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Capture) return StatusCode(403, new { message = "You do not have permission to capture bank balances." });
        var cap = await _db.CreditorCashflowBalances.FirstOrDefaultAsync(b => b.Id == id && b.DeletedAt == null); if (cap == null) return NotFound();
        if (!(await CompanyAccess.ForUserAsync(_db, User, _cache)).Allows(cap.CompanyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        if (cap.VaultFileId == null) return BadRequest(new { message = "This capture has no statement file." });
        if (cap.BankAccountId == null) return BadRequest(new { message = "This capture has no bank account, so its lines can't be stored." });
        if (cap.LinesStatus is BankStatementLinesService.Pending or BankStatementLinesService.Reading) return Ok(new { cap.Id, cap.LinesStatus });
        cap.LinesStatus = BankStatementLinesService.Pending; cap.LinesNote = null;
        await _db.SaveChangesAsync();
        _lines.Enqueue(cap.Id);
        return Ok(new { cap.Id, cap.LinesStatus });
    }

    // ───────── save ─────────
    public class CaptureDto
    {
        public string CompanyCode { get; set; } = "";
        public int? BankAccountId { get; set; }
        public decimal Balance { get; set; }
        public DateTime BalanceDate { get; set; }
        /// <summary>Statement | Manual</summary>
        public string Source { get; set; } = CashBalanceSources.Manual;
        /// <summary>Token from /bank-statements/parse (statement, or proof for a manual amount).</summary>
        public string? FileToken { get; set; }
        /// <summary>Account number as read/typed — must belong to the company for statements.</summary>
        public string? AccountNumber { get; set; }
        public string? Reason { get; set; }
        public string? Note { get; set; }
        public object? Extracted { get; set; }
        /// <summary>Set once the user has seen the warnings (older date / future date / duplicate file).</summary>
        public bool AcceptWarnings { get; set; }
    }
    public record SaveResult(int Index, bool Saved, int? CaptureId, List<string> Warnings, string? Error);

    [HttpPost("bank-balances")]
    public async Task<IActionResult> Save([FromBody] List<CaptureDto> items)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Capture) return StatusCode(403, new { message = "You do not have permission to capture bank balances." });
        if (items == null || items.Count == 0) return BadRequest(new { message = "Nothing to save." });
        var scope = await CompanyAccess.ForUserAsync(_db, User, _cache);
        var who = UserName;
        var results = new List<SaveResult>();
        var saved = 0;
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var warnings = new List<string>();
            try
            {
                if (string.IsNullOrWhiteSpace(it.CompanyCode)) throw new InvalidOperationException("Pick a company.");
                if (!scope.Allows(it.CompanyCode)) throw new InvalidOperationException("You are not assigned to that company.");
                if (!await _db.CreditorCompanies.AnyAsync(c => c.Code == it.CompanyCode)) throw new InvalidOperationException("Unknown company.");
                if (it.BalanceDate == default) throw new InvalidOperationException("Balance date is required.");
                var isStatement = string.Equals(it.Source, CashBalanceSources.Statement, StringComparison.OrdinalIgnoreCase);
                var pending = it.FileToken != null ? _vault.TakePending(it.FileToken, UserId) : null;
                if (it.FileToken != null && pending == null) throw new InvalidOperationException("The uploaded file has expired — upload it again.");
                if (isStatement && pending == null) throw new InvalidOperationException("A statement file is required.");
                if (pending == null && string.IsNullOrWhiteSpace(it.Reason)) throw new InvalidOperationException("A reason is required when no file is attached.");

                // Account must belong to the company.
                var accounts = await _db.CreditorBankAccounts.Where(a => a.CompanyCode == it.CompanyCode && a.IsActive).ToListAsync();
                CreditorBankAccount? acct = null;
                if (it.BankAccountId != null)
                {
                    acct = accounts.FirstOrDefault(a => a.Id == it.BankAccountId);
                    if (acct == null) throw new InvalidOperationException("That bank account does not belong to the company.");
                }
                else if (!string.IsNullOrWhiteSpace(it.AccountNumber))
                {
                    var digits = new string(it.AccountNumber.Where(char.IsDigit).ToArray());
                    acct = accounts.FirstOrDefault(a => a.AccountNumber == digits || a.AccountNumber.EndsWith(digits) || digits.EndsWith(a.AccountNumber));
                    if (acct == null)
                    {
                        var other = await _db.CreditorBankAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.AccountNumber == digits);
                        throw new InvalidOperationException(other != null
                            ? $"Account ···{digits[^Math.Min(4, digits.Length)..]} belongs to {other.CompanyCode}, not {it.CompanyCode}."
                            : accounts.Count == 0 ? $"No bank accounts are linked to {it.CompanyCode} yet — add one under Bank accounts first."
                            : $"Account ···{digits[^Math.Min(4, digits.Length)..]} is not linked to {it.CompanyCode}.");
                    }
                }
                else if (isStatement)
                {
                    if (accounts.Count == 1) acct = accounts[0];
                    else throw new InvalidOperationException(accounts.Count == 0 ? $"No bank accounts are linked to {it.CompanyCode} yet — add one under Bank accounts first." : "Pick the bank account this statement is for.");
                }
                else if (accounts.Count == 1) acct = accounts[0];

                // Warnings (block only if not yet accepted).
                var current = await _db.CreditorCashflowBalances.AsNoTracking().Where(b => b.CompanyCode == it.CompanyCode && b.DeletedAt == null).OrderByDescending(b => b.AsAt).FirstOrDefaultAsync();
                if (current != null && it.BalanceDate.Date < current.AsAt.Date) warnings.Add($"Older than the current balance date ({current.AsAt:dd MMM yyyy}).");
                if (it.BalanceDate.Date > DateTime.UtcNow.Date) warnings.Add("Balance date is in the future.");
                if (pending != null && await _db.VaultFiles.AnyAsync(v => v.Sha256 == pending.Sha256)) warnings.Add("This exact file has already been uploaded before.");
                if (warnings.Count > 0 && !it.AcceptWarnings)
                {
                    // The pending upload stays cached, so the retry with AcceptWarnings=true reuses the same token.
                    results.Add(new SaveResult(i, false, null, warnings, null)); continue;
                }

                VaultFile? vf = null;
                if (pending != null)
                {
                    vf = await _vault.FileAsync(pending.Data, pending.FileName, pending.ContentType, VaultFileService.BankStatementFolder(it.CompanyCode, it.BalanceDate), "BankStatement", it.CompanyCode, UserId, who);
                    await _db.SaveChangesAsync();
                    _vault.ReleasePending(it.FileToken!);
                }
                var cap = new CreditorCashflowBalance
                {
                    CompanyCode = it.CompanyCode, AsAt = it.BalanceDate.Date, Balance = it.Balance, Source = isStatement ? CashBalanceSources.Statement : CashBalanceSources.Manual,
                    BankAccountId = acct?.Id, VaultFileId = vf?.Id, Reason = it.Reason?.Trim(), Note = it.Note?.Trim() ?? (vf != null ? vf.OriginalName : null),
                    ExtractedJson = it.Extracted == null ? null : JsonSerializer.Serialize(it.Extracted),
                    UpdatedByUserId = UserId, UpdatedByName = who, UpdatedByRole = grants.Role, UpdatedAt = DateTime.UtcNow,
                    // A statement's transaction lines are read in the background (bank reconciliation).
                    LinesStatus = isStatement && vf != null && acct != null ? BankStatementLinesService.Pending : null
                };
                _db.CreditorCashflowBalances.Add(cap);
                await _db.SaveChangesAsync();
                if (cap.LinesStatus != null) _lines.Enqueue(cap.Id);
                saved++;
                results.Add(new SaveResult(i, true, cap.Id, warnings, null));
            }
            catch (InvalidOperationException ex) { results.Add(new SaveResult(i, false, null, warnings, ex.Message)); }
            catch (Exception ex) { _log.LogWarning(ex, "Bank balance save failed"); results.Add(new SaveResult(i, false, null, warnings, "Could not save: " + ex.Message)); }
        }
        return Ok(new { saved, results });
    }
}
