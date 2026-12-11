using System.Security.Claims;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Finance.Creditors;
using ProjectTracker.API.Services.Finance;

namespace ProjectTracker.API.Controllers.Finance;

/// <summary>
/// Group cashflow for the paying companies, built like the treasurer's "CASHFLOW TEMPLATE.xlsx":
/// per company <c>Balance − Payments − Debit orders − Monthly payments = Closing balance</c>.
/// Balance is captured by the treasurer; Payments come from the open payment packs; debit orders
/// and monthly payments are standing lines kept here. Export reproduces the workbook (SUMMARY +
/// one sheet per company). Everyone in Finance can read it; only Treasury and admins can change it
/// (Executive › Treasury › Cashflow, or Admin settings › Cashflow).
/// </summary>
[Authorize]
[ApiController]
[Route("api/finance/creditors/cashflow")]
[RequireModule("finance", AlsoAllowRoles = "Finance,Manager,Admin")]
public class CreditorCashflowController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _cache;
    public CreditorCashflowController(ApplicationDbContext db, Microsoft.Extensions.Caching.Memory.IMemoryCache cache) { _db = db; _cache = cache; }

    private CompanyScope? _scope;
    private async Task<CompanyScope> ScopeAsync() => _scope ??= await CompanyAccess.ForUserAsync(_db, User, _cache);

    /// <summary>Batches counted as cash gone out: only packs actually paid (and closed after paying). Open/approved packs are future money, not cashflow.</summary>
    private static readonly string[] OutflowStatuses = { CreditorWorkflow.Paid, CreditorWorkflow.Closed };
    private static readonly string[] ApprovedStatuses = { CreditorWorkflow.Paid, CreditorWorkflow.Closed };

    // ───────── identity ─────────
    private int UserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
    private bool IsSystemAdmin => (User.FindFirst(ClaimTypes.Role)?.Value ?? "") is "Admin" or "Super Admin";
    private string UserName
    {
        get
        {
            var p = _db.Users.AsNoTracking().Where(u => u.UserId == UserId).Select(u => new { u.Name, u.Surname }).FirstOrDefault();
            var full = ($"{p?.Name} {p?.Surname}").Trim();
            return full.Length > 0 ? full : (User.FindFirst(ClaimTypes.Name)?.Value ?? "");
        }
    }
    /// <summary>
    /// Only Treasury (cred.bank — the person who makes the payments, attaches the POPs and knows the
    /// debit orders) and admins may change balances or standing lines. Creditors clerks and accountants read only.
    /// </summary>
    private async Task<bool> CanEditAsync()
    {
        if (IsSystemAdmin) return true;
        var raw = await _db.Users.AsNoTracking().Where(u => u.UserId == UserId).Select(u => u.Permissions).FirstOrDefaultAsync() ?? "";
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (raw.TrimStart().StartsWith("[")) { try { foreach (var s in JsonSerializer.Deserialize<string[]>(raw) ?? Array.Empty<string>()) set.Add(s); } catch { } }
        else foreach (var s in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) set.Add(s);
        return set.Contains("*") || set.Contains(CreditorWorkflow.RoleAdmin) || set.Contains(CreditorWorkflow.RoleBank);
    }

    // ───────── model ─────────
    public record BatchRef(int Id, string BatchNumber, string Status, string PaymentType, DateTime BatchDate, decimal Amount, bool Approved);
    public record PaymentLine(int No, string Supplier, DateTime? InvoiceDate, string DocumentNumber, string? Description, DateTime PayableBy, decimal Amount, string BatchNumber, string Status);
    public record BankAccountDto(int Id, string CompanyCode, string BankName, string Masked, string? AccountType, bool IsActive);
    public record CompanyRow(string Code, string Name, decimal? Balance, DateTime? BalanceAsAt, string? BalanceNote,
        string? BalanceSource, int? BalanceFileId, string? BalanceFileName, bool BalanceNoProof, int? BalanceAgeDays, string? BalanceBank, string? BalanceCapturedBy, DateTime? BalanceCapturedAt, bool StatementToday,
        decimal Payments, decimal PaymentsApproved, int BatchCount, decimal DebitOrders, int DebitOrderCount, decimal Monthly, int MonthlyCount,
        decimal Outflows, decimal? Coverage, decimal Closing,
        List<BatchRef> Batches, List<PaymentLine> PaymentLines, List<CreditorCashflowLine> Lines, List<BankAccountDto> BankAccounts);
    public record Totals(decimal Balance, decimal Payments, decimal PaymentsApproved, decimal DebitOrders, decimal Monthly, decimal Outflows, decimal? Coverage, decimal Closing);
    public record Summary(decimal GroupClosing, int ShortCount, int CompanyCount, decimal Balances, int BalancesCaptured, DateTime? OldestBalanceDate, int? OldestBalanceAgeDays,
        decimal Packs, int PackCount, decimal DebitOrders, int DebitOrderCompanies, decimal Monthly, int MonthlyCompanies, int NotCapturedWithOutflows);
    public record Cashflow(DateTime AsAt, DateTime GeneratedAt, List<CompanyRow> Companies, Totals Totals, Summary Summary, bool CanEdit,
        CashflowAccess.Grants Grants, int StaleAmber, int StaleRed);

    private async Task<Cashflow> BuildAsync(DateTime asAt)
    {
        var scope = await ScopeAsync();
        var matrix = await CashflowAccess.LoadMatrixAsync(_db);
        var grants = await CashflowAccess.ForAsync(_db, User, matrix);
        var companies = (await _db.CreditorCompanies.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync())
            .Where(c => scope.Allows(c.Code)).ToList();
        var balances = await _db.CreditorCashflowBalances.AsNoTracking().Where(b => b.AsAt <= asAt && b.DeletedAt == null).OrderByDescending(b => b.AsAt).ThenByDescending(b => b.Id).ToListAsync();
        var fileIds = balances.Where(b => b.VaultFileId != null).Select(b => b.VaultFileId!.Value).Distinct().ToList();
        var files = await _db.VaultFiles.AsNoTracking().Where(f => fileIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.OriginalName);
        var accounts = await _db.CreditorBankAccounts.AsNoTracking().Where(a => a.IsActive).OrderBy(a => a.BankName).ToListAsync();
        var lines = await _db.CreditorCashflowLines.AsNoTracking().Where(l => l.IsActive).OrderBy(l => l.SortOrder).ThenBy(l => l.Payee).ToListAsync();
        var monthStart = new DateTime(asAt.Year, asAt.Month, 1); var monthEnd = monthStart.AddMonths(1);
        var batches = (await _db.PaymentBatches.AsNoTracking().Include(b => b.Items)
            .Where(b => OutflowStatuses.Contains(b.Status) && (b.PaidAt ?? b.ClosedAt ?? b.BatchDate) >= monthStart && (b.PaidAt ?? b.ClosedAt ?? b.BatchDate) < monthEnd)
            .ToListAsync()).OrderBy(b => b.PaidAt ?? b.ClosedAt ?? b.BatchDate).ThenBy(b => b.Id).ToList();
        var invDocs = await _db.PaymentBatchDocuments.AsNoTracking()
            .Where(d => d.ItemId != null && d.DocType == CreditorDocTypes.TaxInvoice && !d.IsNotApplicable && d.DocumentDate != null)
            .GroupBy(d => d.ItemId!.Value).Select(g => new { ItemId = g.Key, Date = g.Max(x => x.DocumentDate) }).ToDictionaryAsync(x => x.ItemId, x => x.Date);

        var today = DateTime.UtcNow.Date;
        var statementToday = (await _db.CreditorCashflowBalances.AsNoTracking()
            .Where(b => b.DeletedAt == null && b.VaultFileId != null && b.UpdatedAt >= today && b.UpdatedAt < today.AddDays(1))
            .Select(b => b.CompanyCode).Distinct().ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = new List<CompanyRow>();
        foreach (var c in companies)
        {
            var bal = balances.FirstOrDefault(b => b.CompanyCode == c.Code);
            var cb = batches.Where(b => b.CompanyCode == c.Code).ToList();
            var refs = cb.Select(b => new BatchRef(b.Id, b.BatchNumber, b.Status, b.PaymentType, b.PaidAt ?? b.ClosedAt ?? b.BatchDate,
                b.Items.Where(i => i.DecisionStatus != "Rejected" && i.DecisionStatus != "SentBack").Sum(i => i.Amount), true)).ToList();
            var plines = new List<PaymentLine>(); var n = 0;
            foreach (var b in cb)
                foreach (var i in b.Items.Where(i => i.DecisionStatus != "Rejected" && i.DecisionStatus != "SentBack").OrderBy(i => i.SortOrder).ThenBy(i => i.Id))
                    plines.Add(new PaymentLine(++n, i.SupplierName, invDocs.TryGetValue(i.Id, out var d) ? d : null, i.InvoiceNumbers?.Trim() ?? "", i.DisplayDescription, b.PaidAt ?? b.ClosedAt ?? b.BatchDate, i.Amount, b.BatchNumber, b.Status));
            var cl = lines.Where(l => l.CompanyCode == c.Code).ToList();
            var pay = refs.Sum(r => r.Amount); var payOk = refs.Where(r => r.Approved).Sum(r => r.Amount);
            var doLines = cl.Where(l => l.Section == CreditorCashflowSections.DebitOrder).ToList();
            var monLines = cl.Where(l => l.Section == CreditorCashflowSections.Monthly).ToList();
            var dos = doLines.Sum(l => l.Amount); var mon = monLines.Sum(l => l.Amount);
            var outflows = pay + dos + mon;
            decimal? coverage = bal == null ? null : outflows <= 0 ? null : Math.Round(bal.Balance / outflows * 100m, 1);
            var acct = bal?.BankAccountId != null ? accounts.FirstOrDefault(a => a.Id == bal.BankAccountId) : null;
            var accts = accounts.Where(a => a.CompanyCode == c.Code).Select(a => new BankAccountDto(a.Id, a.CompanyCode, a.BankName, a.Masked, a.AccountType, a.IsActive)).ToList();
            rows.Add(new CompanyRow(c.Code, c.Name, bal?.Balance, bal?.AsAt, bal?.Note,
                bal?.Source, bal?.VaultFileId, bal?.VaultFileId != null && files.TryGetValue(bal.VaultFileId.Value, out var fn) ? fn : null,
                bal != null && bal.VaultFileId == null, bal == null ? null : (int)(today - bal.AsAt.Date).TotalDays, acct == null ? null : $"{acct.BankName} {acct.Masked}", bal?.UpdatedByName, bal?.UpdatedAt, statementToday.Contains(c.Code),
                pay, payOk, refs.Count, dos, doLines.Count, mon, monLines.Count, outflows, coverage, (bal?.Balance ?? 0) - outflows, refs, plines, cl, accts));
        }
        var tBal = rows.Sum(r => r.Balance ?? 0); var tOut = rows.Sum(r => r.Outflows);
        var totals = new Totals(tBal, rows.Sum(r => r.Payments), rows.Sum(r => r.PaymentsApproved), rows.Sum(r => r.DebitOrders), rows.Sum(r => r.Monthly), tOut,
            tOut > 0 ? Math.Round(tBal / tOut * 100m, 1) : null, rows.Sum(r => r.Closing));
        var captured = rows.Where(r => r.Balance != null).ToList();
        var oldest = captured.Count == 0 ? (DateTime?)null : captured.Min(r => r.BalanceAsAt);
        var summary = new Summary(totals.Closing, rows.Count(r => r.Closing < 0), rows.Count, tBal, captured.Count, oldest, oldest == null ? null : (int)(today - oldest.Value.Date).TotalDays,
            totals.Payments, rows.Sum(r => r.BatchCount), totals.DebitOrders, rows.Count(r => r.DebitOrders > 0), totals.Monthly, rows.Count(r => r.Monthly > 0),
            rows.Count(r => r.Balance == null && r.Outflows > 0));
        return new Cashflow(asAt, DateTime.UtcNow, rows, totals, summary, await CanEditAsync(), grants, matrix.StaleAmber, matrix.StaleRed);
    }

    private static DateTime ParseAsAt(string? asAt) => DateTime.TryParse(asAt, out var d) ? d.Date.AddDays(1).AddTicks(-1) : DateTime.UtcNow.Date.AddDays(1).AddTicks(-1);

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string? asAt = null)
    {
        var cf = await BuildAsync(ParseAsAt(asAt));
        if (!cf.Grants.View) return StatusCode(403, new { message = "You do not have access to the Cashflow tab." });
        return Ok(cf);
    }

    // ───────── balances (append-only captures) ─────────
    public class BalanceDto { public string CompanyCode { get; set; } = ""; public DateTime AsAt { get; set; } = DateTime.UtcNow.Date; public decimal Balance { get; set; } public string? Note { get; set; } }

    /// <summary>Legacy quick entry (Admin settings / Treasury page). Still append-only; marked Manual with the note as reason.</summary>
    [HttpPut("balance")]
    public async Task<IActionResult> SetBalance([FromBody] BalanceDto dto)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Capture && !await CanEditAsync()) return Forbid();
        if (!(await ScopeAsync()).Allows(dto.CompanyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        if (!await _db.CreditorCompanies.AnyAsync(c => c.Code == dto.CompanyCode)) return BadRequest(new { message = "Unknown company." });
        if (string.IsNullOrWhiteSpace(dto.Note)) return BadRequest(new { message = "A reason is required when no statement or proof is attached." });
        _db.CreditorCashflowBalances.Add(new CreditorCashflowBalance
        {
            CompanyCode = dto.CompanyCode, AsAt = dto.AsAt.Date, Balance = dto.Balance, Note = dto.Note?.Trim(), Reason = dto.Note?.Trim(), Source = CashBalanceSources.Manual,
            UpdatedByUserId = UserId, UpdatedByName = UserName, UpdatedByRole = grants.Role, UpdatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();
        return Ok(await BuildAsync(ParseAsAt(null)));
    }

    public record HistoryRow(int Id, string CompanyCode, DateTime AsAt, decimal Balance, string Source, string? Note, string? Reason, bool NoProof,
        int? VaultFileId, string? FileName, long? FileSize, int DownloadCount, string? BankAccount, string? CapturedBy, string? CapturedByRole, DateTime CapturedAt, string? ExtractedJson,
        bool HasAccount, string? LinesStatus, string? LinesNote, int? LinesRead);

    [HttpGet("balance/{code}/history")]
    public async Task<IActionResult> BalanceHistory(string code, [FromQuery] int take = 5)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.View) return Forbid();
        if (!(await ScopeAsync()).Allows(code)) return StatusCode(403, new { message = "You are not assigned to that company." });
        var rows = await _db.CreditorCashflowBalances.AsNoTracking().Where(b => b.CompanyCode == code && b.DeletedAt == null)
            .OrderByDescending(b => b.AsAt).ThenByDescending(b => b.Id).Take(Math.Clamp(take, 1, 500)).ToListAsync();
        var total = await _db.CreditorCashflowBalances.CountAsync(b => b.CompanyCode == code && b.DeletedAt == null);
        var fids = rows.Where(r => r.VaultFileId != null).Select(r => r.VaultFileId!.Value).ToList();
        var files = await _db.VaultFiles.AsNoTracking().Where(f => fids.Contains(f.Id)).ToDictionaryAsync(f => f.Id);
        var aids = rows.Where(r => r.BankAccountId != null).Select(r => r.BankAccountId!.Value).ToList();
        var accts = await _db.CreditorBankAccounts.AsNoTracking().Where(a => aids.Contains(a.Id)).ToDictionaryAsync(a => a.Id);
        var list = rows.Select(r =>
        {
            files.TryGetValue(r.VaultFileId ?? 0, out var f); accts.TryGetValue(r.BankAccountId ?? 0, out var a);
            return new HistoryRow(r.Id, r.CompanyCode, r.AsAt, r.Balance, r.Source, r.Note, r.Reason, r.VaultFileId == null, r.VaultFileId, f?.OriginalName, f?.SizeBytes, f?.DownloadCount ?? 0,
                a == null ? null : $"{a.BankName} {a.Masked}", r.UpdatedByName, r.UpdatedByRole, r.UpdatedAt, grants.Log ? r.ExtractedJson : null,
                r.BankAccountId != null, r.LinesStatus, r.LinesNote, r.LinesRead);
        }).ToList();
        return Ok(new { total, rows = list });
    }

    public record DeleteCaptureDto(string Reason);

    [HttpDelete("bank-balances/{id:int}")]
    public async Task<IActionResult> DeleteCapture(int id, [FromBody] DeleteCaptureDto dto)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Delete) return StatusCode(403, new { message = "Only Treasury can delete a capture." });
        if (string.IsNullOrWhiteSpace(dto?.Reason)) return BadRequest(new { message = "A reason is required." });
        var b = await _db.CreditorCashflowBalances.FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null); if (b == null) return NotFound();
        if (!(await ScopeAsync()).Allows(b.CompanyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        b.DeletedAt = DateTime.UtcNow; b.DeletedByUserId = UserId; b.DeletedByName = UserName; b.DeleteReason = dto.Reason.Trim();
        await _db.SaveChangesAsync();
        return Ok(await BuildAsync(ParseAsAt(null)));
    }

    // ───────── bank accounts ─────────
    public record BankAccountUpsert(string CompanyCode, string BankName, string AccountNumber, string? AccountType, string? BranchCode, bool IsActive = true);

    [HttpGet("bank-accounts")]
    public async Task<IActionResult> BankAccounts()
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.View) return Forbid();
        var scope = await ScopeAsync();
        var rows = await _db.CreditorBankAccounts.AsNoTracking().OrderBy(a => a.CompanyCode).ThenBy(a => a.BankName).ToListAsync();
        return Ok(rows.Where(a => scope.Allows(a.CompanyCode)).Select(a => new { a.Id, a.CompanyCode, a.BankName, a.AccountNumber, a.Masked, a.AccountType, a.BranchCode, a.IsActive }));
    }

    [HttpPost("bank-accounts")]
    public async Task<IActionResult> AddBankAccount([FromBody] BankAccountUpsert dto)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Settings && !grants.Capture) return Forbid();
        if (!(await ScopeAsync()).Allows(dto.CompanyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        var digits = new string((dto.AccountNumber ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length < 6) return BadRequest(new { message = "Account number looks too short." });
        if (string.IsNullOrWhiteSpace(dto.BankName)) return BadRequest(new { message = "Bank name is required." });
        if (await _db.CreditorBankAccounts.AnyAsync(a => a.AccountNumber == digits && a.CompanyCode != dto.CompanyCode)) return Conflict(new { message = "That account number is already linked to another company." });
        var a = new CreditorBankAccount { CompanyCode = dto.CompanyCode, BankName = dto.BankName.Trim(), AccountNumber = digits, AccountType = dto.AccountType?.Trim(), BranchCode = dto.BranchCode?.Trim(), IsActive = dto.IsActive };
        _db.CreditorBankAccounts.Add(a); await _db.SaveChangesAsync();
        return Ok(new { a.Id, a.CompanyCode, a.BankName, a.AccountNumber, a.Masked, a.AccountType, a.BranchCode, a.IsActive });
    }

    [HttpPut("bank-accounts/{id:int}")]
    public async Task<IActionResult> UpdateBankAccount(int id, [FromBody] BankAccountUpsert dto)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Settings && !grants.Capture) return Forbid();
        var a = await _db.CreditorBankAccounts.FindAsync(id); if (a == null) return NotFound();
        if (!(await ScopeAsync()).Allows(a.CompanyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        var digits = new string((dto.AccountNumber ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length < 6) return BadRequest(new { message = "Account number looks too short." });
        a.BankName = dto.BankName.Trim(); a.AccountNumber = digits; a.AccountType = dto.AccountType?.Trim(); a.BranchCode = dto.BranchCode?.Trim(); a.IsActive = dto.IsActive;
        await _db.SaveChangesAsync();
        return Ok(new { a.Id, a.CompanyCode, a.BankName, a.AccountNumber, a.Masked, a.AccountType, a.BranchCode, a.IsActive });
    }

    [HttpDelete("bank-accounts/{id:int}")]
    public async Task<IActionResult> DeleteBankAccount(int id)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Settings) return Forbid();
        var a = await _db.CreditorBankAccounts.FindAsync(id); if (a == null) return NotFound();
        if (await _db.CreditorCashflowBalances.AnyAsync(b => b.BankAccountId == id)) { a.IsActive = false; } else _db.CreditorBankAccounts.Remove(a);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    // ───────── settings: staleness thresholds + permission matrix ─────────
    public record SettingsDto(int StaleAmber, int StaleRed, Dictionary<string, string[]> Permissions);

    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings()
    {
        var m = await CashflowAccess.LoadMatrixAsync(_db);
        var grants = await CashflowAccess.ForAsync(_db, User, m);
        return Ok(new
        {
            m.StaleAmber, m.StaleRed, permissions = m.RolesFor, canEdit = grants.Settings,
            actions = CashflowAccess.Actions.Select(a => new { key = a.Key, title = a.Title, hint = a.Hint }),
            roles = CashflowAccess.Roles.Select(r => new { key = r.Key, title = r.Title }),
            defaults = CashflowAccess.Defaults
        });
    }

    [HttpPut("settings")]
    public async Task<IActionResult> SaveSettings([FromBody] SettingsDto dto)
    {
        var grants = await CashflowAccess.ForAsync(_db, User);
        if (!grants.Settings) return Forbid();
        if (dto.StaleAmber < 1 || dto.StaleRed <= dto.StaleAmber) return BadRequest(new { message = "Amber must be at least 1 day and red must be greater than amber." });
        async Task Put(string key, string value, string desc)
        {
            var row = await _db.SystemSettings.FirstOrDefaultAsync(s => s.Key == key);
            if (row == null) { row = new Models.SystemSetting { Key = key, Description = desc }; _db.SystemSettings.Add(row); }
            row.Value = value; row.UpdatedAt = DateTime.UtcNow; row.UpdatedBy = UserName;
        }
        await Put(CashflowAccess.StaleAmberKey, dto.StaleAmber.ToString(), "Cashflow: balance age in days that shows an amber pill");
        await Put(CashflowAccess.StaleRedKey, dto.StaleRed.ToString(), "Cashflow: balance age in days that shows a red pill");
        var validRoles = CashflowAccess.Roles.Select(r => r.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, title, _) in CashflowAccess.Actions)
        {
            if (dto.Permissions == null || !dto.Permissions.TryGetValue(key, out var roles)) continue;
            var clean = roles.Where(validRoles.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            await Put(CashflowAccess.SettingKey(key), string.Join(",", clean), $"Cashflow permission: {title}");
        }
        await _db.SaveChangesAsync();
        return await GetSettings();
    }

    // ───────── standing lines ─────────
    public class LineDto
    {
        public string CompanyCode { get; set; } = ""; public string Section { get; set; } = CreditorCashflowSections.DebitOrder;
        public string Payee { get; set; } = ""; public string? Reference { get; set; } public string? Description { get; set; }
        public string? Frequency { get; set; } public int? DueDay { get; set; } public decimal Amount { get; set; } public bool IsActive { get; set; } = true;
    }

    private static string? Validate(LineDto d)
    {
        if (string.IsNullOrWhiteSpace(d.Payee)) return "Payee is required.";
        if (!CreditorCashflowSections.All.Contains(d.Section)) return "Section must be DebitOrder or Monthly.";
        if (d.Amount < 0) return "Amount cannot be negative.";
        if (d.DueDay is < 1 or > 31) return "Due day must be between 1 and 31.";
        return null;
    }

    private static void Apply(CreditorCashflowLine l, LineDto d, string who)
    {
        l.Section = d.Section; l.Payee = d.Payee.Trim(); l.Reference = d.Reference?.Trim(); l.Description = d.Description?.Trim();
        l.Frequency = d.Frequency?.Trim(); l.DueDay = d.DueDay; l.Amount = d.Amount; l.IsActive = d.IsActive; l.UpdatedAt = DateTime.UtcNow; l.UpdatedByName = who;
    }

    [HttpPost("lines")]
    public async Task<IActionResult> AddLine([FromBody] LineDto dto)
    {
        if (!await CanEditAsync()) return Forbid();
        if (Validate(dto) is { } err) return BadRequest(new { message = err });
        if (!(await ScopeAsync()).Allows(dto.CompanyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        if (!await _db.CreditorCompanies.AnyAsync(c => c.Code == dto.CompanyCode)) return BadRequest(new { message = "Unknown company." });
        var l = new CreditorCashflowLine { CompanyCode = dto.CompanyCode };
        Apply(l, dto, UserName);
        l.SortOrder = (await _db.CreditorCashflowLines.Where(x => x.CompanyCode == dto.CompanyCode && x.Section == dto.Section).MaxAsync(x => (int?)x.SortOrder) ?? 0) + 1;
        _db.CreditorCashflowLines.Add(l);
        await _db.SaveChangesAsync();
        return Ok(await BuildAsync(ParseAsAt(null)));
    }

    [HttpPut("lines/{id:int}")]
    public async Task<IActionResult> UpdateLine(int id, [FromBody] LineDto dto)
    {
        if (!await CanEditAsync()) return Forbid();
        if (Validate(dto) is { } err) return BadRequest(new { message = err });
        var l = await _db.CreditorCashflowLines.FindAsync(id); if (l == null) return NotFound();
        if (!(await ScopeAsync()).Allows(l.CompanyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        Apply(l, dto, UserName);
        await _db.SaveChangesAsync();
        return Ok(await BuildAsync(ParseAsAt(null)));
    }

    [HttpDelete("lines/{id:int}")]
    public async Task<IActionResult> DeleteLine(int id)
    {
        if (!await CanEditAsync()) return Forbid();
        var l = await _db.CreditorCashflowLines.FindAsync(id); if (l == null) return NotFound();
        if (!(await ScopeAsync()).Allows(l.CompanyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        _db.CreditorCashflowLines.Remove(l);
        await _db.SaveChangesAsync();
        return Ok(await BuildAsync(ParseAsAt(null)));
    }

    // ───────── Excel (same shape as the template) ─────────
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] string? asAt = null)
    {
        var cf = await BuildAsync(ParseAsAt(asAt));
        using var wb = new XLWorkbook();
        var money = "#,##0.00;[Red]-#,##0.00";
        var head = XLColor.FromHtml("#E8EEF7");

        // SUMMARY
        var s = wb.Worksheets.Add("SUMMARY");
        s.Range(1, 1, 1, 8).Merge().Value = "GROUP CASHFLOW"; s.Cell(1, 1).Style.Font.Bold = true; s.Cell(1, 1).Style.Font.FontSize = 16; s.Cell(1, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        s.Cell(2, 1).Value = $"As at {cf.AsAt:dd MMM yyyy} · generated {cf.GeneratedAt:dd MMM yyyy HH:mm}"; s.Range(2, 1, 2, 8).Merge().Style.Font.Italic = true;
        string[] cols = { "#", "COMPANY", "BALANCE", "BALANCE DATE", "PACKS PAID", "DEBIT ORDERS", "MONTHLY", "CLOSING BALANCE", "OUTFLOWS", "COVERAGE %", "BALANCE SOURCE", "BALANCE AGE (DAYS)" };
        for (var c = 0; c < cols.Length; c++) s.Cell(4, c + 1).Value = cols[c];
        s.Range(4, 1, 4, cols.Length).Style.Font.Bold = true; s.Range(4, 1, 4, cols.Length).Style.Fill.BackgroundColor = head; s.Range(4, 1, 4, cols.Length).Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        var r = 5; var first = r;
        foreach (var co in cf.Companies)
        {
            s.Cell(r, 1).Value = r - first + 1; s.Cell(r, 2).Value = co.Name.ToUpperInvariant();
            if (co.Balance.HasValue) s.Cell(r, 3).Value = co.Balance.Value;
            if (co.BalanceAsAt.HasValue) { s.Cell(r, 4).Value = co.BalanceAsAt.Value; s.Cell(r, 4).Style.DateFormat.Format = "dd/MM/yyyy"; }
            // E..G (payments / debit orders / monthly) are linked to the company sheet totals below, once those rows are known.
            s.Cell(r, 8).FormulaA1 = $"C{r}-E{r}-F{r}-G{r}";
            s.Cell(r, 9).FormulaA1 = $"E{r}+F{r}+G{r}";
            s.Cell(r, 10).FormulaA1 = $"IF(I{r}=0,\"\",IF(C{r}=\"\",\"\",ROUND(C{r}/I{r}*100,1)))";
            s.Cell(r, 11).Value = co.Balance.HasValue ? (co.BalanceSource ?? "Manual") + (co.BalanceNoProof ? " (no proof)" : co.BalanceFileName != null ? " · " + co.BalanceFileName : "") : "not captured";
            if (co.BalanceAgeDays.HasValue) s.Cell(r, 12).Value = co.BalanceAgeDays.Value;
            r++;
        }
        var last = r - 1; r++;
        s.Cell(r, 2).Value = "TOTAL"; s.Cell(r, 2).Style.Font.Bold = true;
        foreach (var c in new[] { 3, 5, 6, 7, 8, 9 }) { s.Cell(r, c).FormulaA1 = $"SUM({(char)('A' + c - 1)}{first}:{(char)('A' + c - 1)}{last})"; s.Cell(r, c).Style.Font.Bold = true; }
        s.Cell(r, 10).FormulaA1 = $"IF(I{r}=0,\"\",ROUND(C{r}/I{r}*100,1))"; s.Cell(r, 10).Style.Font.Bold = true;
        s.Range(r, 1, r, cols.Length).Style.Border.TopBorder = XLBorderStyleValues.Double;
        s.Range(first, 3, r, 9).Style.NumberFormat.Format = money;
        s.Columns().AdjustToContents(); s.Column(2).Width = Math.Max(s.Column(2).Width, 28); s.SheetView.FreezeRows(4);

        // One sheet per company — payment schedule, debit orders, monthly payments.
        foreach (var co in cf.Companies)
        {
            var ws = wb.Worksheets.Add(Sheet(co.Code));
            ws.Range(1, 2, 1, 10).Merge().Value = co.Name.ToUpperInvariant(); ws.Cell(1, 2).Style.Font.Bold = true; ws.Cell(1, 2).Style.Font.FontSize = 14;
            ws.Range(2, 2, 2, 10).Merge().Value = "Payment Schedule"; ws.Cell(2, 2).Style.Font.Bold = true;
            ws.Range(3, 2, 3, 10).Merge().Value = $"Date : {cf.AsAt:dd/MM/yyyy}";
            ws.Cell(1, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center; ws.Cell(2, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center; ws.Cell(3, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            // Payments (from packs)
            var rr = 5;
            string[] ph = { "No.", "Supplier Name", "Date", "Document Number", "Description", "PAID ON", "Payment Amount", "Batch", "Status" };
            for (var c = 0; c < ph.Length; c++) ws.Cell(rr, c + 2).Value = ph[c];
            Hdr(ws.Range(rr, 2, rr, ph.Length + 1), head);
            var pStart = rr + 1;
            foreach (var l in co.PaymentLines)
            {
                rr++;
                ws.Cell(rr, 2).Value = l.No; ws.Cell(rr, 3).Value = l.Supplier;
                if (l.InvoiceDate.HasValue) { ws.Cell(rr, 4).Value = l.InvoiceDate.Value; ws.Cell(rr, 4).Style.DateFormat.Format = "dd.MM.yyyy"; }
                ws.Cell(rr, 5).Value = l.DocumentNumber; ws.Cell(rr, 6).Value = l.Description ?? "";
                ws.Cell(rr, 7).Value = l.PayableBy; ws.Cell(rr, 7).Style.DateFormat.Format = "dd.MM.yyyy";
                ws.Cell(rr, 8).Value = l.Amount; ws.Cell(rr, 9).Value = l.BatchNumber; ws.Cell(rr, 10).Value = CreditorWorkflow.Title(l.Status);
            }
            if (co.PaymentLines.Count == 0) rr++;
            rr++;
            ws.Cell(rr, 7).Value = "Total Payable:"; ws.Cell(rr, 7).Style.Font.Bold = true;
            ws.Cell(rr, 8).FormulaA1 = $"SUM(H{pStart}:H{rr - 1})"; ws.Cell(rr, 8).Style.Font.Bold = true;
            var payTotal = $"H{rr}";

            // Debit orders
            rr += 3;
            ws.Cell(rr, 3).Value = "Debit orders"; ws.Cell(rr, 3).Style.Font.Bold = true; rr++;
            string[] dh = { "No.", "Payee", "Reference / Account", "Frequency", "Description", "Due", "Amount (R)" };
            for (var c = 0; c < dh.Length; c++) ws.Cell(rr, c + 2).Value = dh[c];
            Hdr(ws.Range(rr, 2, rr, dh.Length + 1), head);
            var dStart = rr + 1; var n = 0;
            foreach (var l in co.Lines.Where(x => x.Section == CreditorCashflowSections.DebitOrder))
            {
                rr++; ws.Cell(rr, 2).Value = ++n; ws.Cell(rr, 3).Value = l.Payee; ws.Cell(rr, 4).Value = l.Reference ?? ""; ws.Cell(rr, 4).Style.NumberFormat.Format = "@";
                ws.Cell(rr, 5).Value = l.Frequency ?? ""; ws.Cell(rr, 6).Value = l.Description ?? ""; ws.Cell(rr, 7).Value = l.DueDay.HasValue ? $"Day {l.DueDay}" : ""; ws.Cell(rr, 8).Value = l.Amount;
            }
            if (n == 0) rr++;
            rr++; ws.Cell(rr, 7).Value = "TOTAL"; ws.Cell(rr, 7).Style.Font.Bold = true; ws.Cell(rr, 8).FormulaA1 = $"SUM(H{dStart}:H{rr - 1})"; ws.Cell(rr, 8).Style.Font.Bold = true;
            var doTotal = $"H{rr}";

            // Monthly payments
            rr += 3;
            ws.Cell(rr, 3).Value = "MONTHLY PAYMENTS"; ws.Cell(rr, 3).Style.Font.Bold = true; rr++;
            for (var c = 0; c < dh.Length; c++) ws.Cell(rr, c + 2).Value = dh[c];
            Hdr(ws.Range(rr, 2, rr, dh.Length + 1), head);
            var mStart = rr + 1; n = 0;
            foreach (var l in co.Lines.Where(x => x.Section == CreditorCashflowSections.Monthly))
            {
                rr++; ws.Cell(rr, 2).Value = ++n; ws.Cell(rr, 3).Value = l.Payee; ws.Cell(rr, 4).Value = l.Reference ?? ""; ws.Cell(rr, 4).Style.NumberFormat.Format = "@";
                ws.Cell(rr, 5).Value = l.Frequency ?? ""; ws.Cell(rr, 6).Value = l.Description ?? ""; ws.Cell(rr, 7).Value = l.DueDay.HasValue ? $"Day {l.DueDay}" : ""; ws.Cell(rr, 8).Value = l.Amount;
            }
            if (n == 0) rr++;
            rr++; ws.Cell(rr, 7).Value = "TOTAL"; ws.Cell(rr, 7).Style.Font.Bold = true; ws.Cell(rr, 8).FormulaA1 = $"SUM(H{mStart}:H{rr - 1})"; ws.Cell(rr, 8).Style.Font.Bold = true;
            var monTotal = $"H{rr}";

            ws.Column(8).Style.NumberFormat.Format = money;
            ws.Columns().AdjustToContents(); ws.Column(3).Width = Math.Max(ws.Column(3).Width, 28); ws.Column(6).Width = Math.Min(Math.Max(ws.Column(6).Width, 20), 50);

            // Patch the SUMMARY formulas with the actual total cells for this sheet.
            var sr = first + cf.Companies.IndexOf(co);
            s.Cell(sr, 5).FormulaA1 = $"'{Sheet(co.Code)}'!{payTotal}"; s.Cell(sr, 6).FormulaA1 = $"'{Sheet(co.Code)}'!{doTotal}"; s.Cell(sr, 7).FormulaA1 = $"'{Sheet(co.Code)}'!{monTotal}";
        }

        using var ms = new MemoryStream(); wb.SaveAs(ms);
        return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Group-cashflow-{cf.AsAt:yyyy-MM-dd}.xlsx");
    }

    private static string Sheet(string code) => code.Length > 31 ? code[..31] : code;
    private static void Hdr(IXLRange rg, XLColor bg) { rg.Style.Font.Bold = true; rg.Style.Fill.BackgroundColor = bg; rg.Style.Border.BottomBorder = XLBorderStyleValues.Thin; }
}
