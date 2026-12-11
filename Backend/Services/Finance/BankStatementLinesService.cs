using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Finance.Creditors;

namespace ProjectTracker.API.Services.Finance;

/// <summary>
/// Bank reconciliation, phase 1: reads every transaction line of a saved bank statement with Claude and stores the lines
/// in <c>BankTransactions</c>, once per bank account (lines repeated by an overlapping daily/monthly statement are skipped).
/// Runs in the background after the statement is saved, because a month of lines can take Claude a minute or two.
/// Checks opening balance + lines = closing balance and records the result on the capture.
/// </summary>
public sealed class BankStatementLinesService : BackgroundService
{
    public const string Pending = "Pending", Reading = "Reading", Done = "Done", Mismatch = "Mismatch", Failed = "Failed";

    private readonly Channel<int> _queue = Channel.CreateUnbounded<int>();
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<BankStatementLinesService> _log;
    public BankStatementLinesService(IServiceScopeFactory scopes, ILogger<BankStatementLinesService> log) { _scopes = scopes; _log = log; }

    /// <summary>Queue a statement capture (its LinesStatus should already be Pending and saved).</summary>
    public void Enqueue(int captureId) => _queue.Writer.TryWrite(captureId);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Pick up anything left half-done by a restart.
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            foreach (var id in await db.CreditorCashflowBalances.Where(b => b.LinesStatus == Pending || b.LinesStatus == Reading).Select(b => b.Id).ToListAsync(ct)) Enqueue(id);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { _log.LogWarning(ex, "Could not resume pending statement reads"); }

        await foreach (var id in _queue.Reader.ReadAllAsync(ct))
        {
            try { await ProcessAsync(id, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Reading statement lines for capture {Id} failed", id); }
        }
    }

    // ───────── Claude ─────────
    private static object Opt(string type) => new { anyOf = new object[] { new { type }, new { type = "null" } } };
    private static readonly object Schema = new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "opening_balance", "closing_balance", "transactions" },
        properties = new Dictionary<string, object>
        {
            ["opening_balance"] = Opt("number"),
            ["closing_balance"] = Opt("number"),
            ["transactions"] = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[] { "date", "description", "reference", "amount", "balance" },
                    properties = new Dictionary<string, object>
                    {
                        ["date"] = new { type = "string" },
                        ["description"] = new { type = "string" },
                        ["reference"] = Opt("string"),
                        ["amount"] = new { type = "number" },
                        ["balance"] = Opt("number"),
                    }
                }
            }
        }
    };

    private const string Instructions =
        "You transcribe South African bank statements into data for a finance team's bank reconciliation. Copy exactly what is printed; never invent, merge or skip a transaction. " +
        "List every transaction line in the order printed, across all pages. Dates are YYYY-MM-DD. amount is positive for money in (deposits, credits, receipts, interest received) and negative for money out (payments, debits, debit orders, fees, charges). " +
        "Banks mark debits with 'Dr', a minus sign or brackets, or print them in a separate debit column. " +
        "Leave out rows that are not transactions: balance brought forward, balance carried forward, opening or closing balance, page and column totals, VAT summaries. " +
        "description is the transaction text as printed with spaces collapsed; reference is a separate reference column when the statement has one, otherwise null. " +
        "balance is the running balance printed on that line (negative when overdrawn), or null. opening_balance and closing_balance are the statement's opening and closing balances, negative when overdrawn.";

    private sealed record Line(DateTime Date, string Description, string? Reference, decimal Amount, decimal? Balance);

    private async Task ProcessAsync(int captureId, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var vault = scope.ServiceProvider.GetRequiredService<VaultFileService>();
        var claude = scope.ServiceProvider.GetRequiredService<IClaudeAIService>();

        var cap = await db.CreditorCashflowBalances.FirstOrDefaultAsync(b => b.Id == captureId, ct);
        if (cap == null || cap.DeletedAt != null) return;
        void Finish(string status, string note, int? read = null, int? added = null)
        {
            cap.LinesStatus = status; cap.LinesNote = note.Length > 500 ? note[..500] : note; cap.LinesRead = read; cap.LinesAdded = added; cap.LinesAt = DateTime.UtcNow;
        }

        var file = cap.VaultFileId == null ? null : await db.VaultFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == cap.VaultFileId, ct);
        if (file == null || cap.BankAccountId == null) { Finish(Failed, "No statement file or bank account on this capture."); await db.SaveChangesAsync(ct); return; }
        var path = vault.FullPath(file);
        if (!File.Exists(path)) { Finish(Failed, "The statement file is missing on the server."); await db.SaveChangesAsync(ct); return; }
        if (!claude.IsConfigured) { Finish(Failed, "Claude is not set up (Admin settings → Integrations)."); await db.SaveChangesAsync(ct); return; }

        cap.LinesStatus = Reading; await db.SaveChangesAsync(ct);
        var data = await File.ReadAllBytesAsync(path, ct);
        var ext = Path.GetExtension(file.OriginalName).ToLowerInvariant();
        var att = ext == ".pdf" ? new ClaudeAttachment(ClaudeAttachmentKind.Pdf, file.OriginalName, "application/pdf", data, null)
            : ext is ".png" or ".jpg" or ".jpeg" ? new ClaudeAttachment(ClaudeAttachmentKind.Image, file.OriginalName, ext == ".png" ? "image/png" : "image/jpeg", data, null)
            : new ClaudeAttachment(ClaudeAttachmentKind.Text, file.OriginalName, "text/plain", null, BankStatementParser.ToText(data, file.OriginalName));

        List<Line> lines; decimal? opening, closing;
        try
        {
            var json = await claude.ExtractJsonAsync(Instructions, "List every transaction on this bank statement.", att, Schema, ct, maxTokens: 64000, stream: true);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            decimal? Num(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;
            opening = Num(r, "opening_balance"); closing = Num(r, "closing_balance");
            lines = new List<Line>();
            var skipped = 0;
            foreach (var t in r.GetProperty("transactions").EnumerateArray())
            {
                var desc = Regex.Replace(t.GetProperty("description").GetString() ?? "", @"\s+", " ").Trim();
                if (!DateTime.TryParseExact(t.GetProperty("date").GetString(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) || desc.Length == 0) { skipped++; continue; }
                var reference = t.TryGetProperty("reference", out var rf) && rf.ValueKind == JsonValueKind.String && rf.GetString() is { Length: > 0 } rs ? rs.Trim() : null;
                lines.Add(new Line(d, desc.Length > 500 ? desc[..500] : desc, reference is { Length: > 200 } ? reference[..200] : reference, Num(t, "amount") ?? 0m, Num(t, "balance")));
            }
            if (skipped > 0) _log.LogWarning("Capture {Id}: skipped {N} statement lines without a date or description", captureId, skipped);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Claude could not read the lines of capture {Id}", captureId);
            Finish(Failed, "Couldn't read the lines: " + (ex is HttpRequestException ? "the Claude request failed." : ex.Message));
            await db.SaveChangesAsync(ct); return;
        }

        // Store each line once per account. The n-th identical line on one statement keeps its own hash, so two genuine
        // identical payments on the same day are both kept, while the same line on an overlapping statement is skipped.
        var seen = new Dictionary<string, int>();
        var rows = new List<BankTransaction>();
        foreach (var l in lines)
        {
            var key = $"{cap.BankAccountId}|{l.Date:yyyy-MM-dd}|{l.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}|{Regex.Replace(l.Description.ToUpperInvariant(), @"[^A-Z0-9]", "")}";
            var n = seen[key] = seen.GetValueOrDefault(key) + 1;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{key}|{n}")));
            rows.Add(new BankTransaction { BankAccountId = cap.BankAccountId.Value, CompanyCode = cap.CompanyCode, VaultFileId = file.Id, CaptureId = cap.Id, TxnDate = l.Date, Description = l.Description, Reference = l.Reference, Amount = l.Amount, Balance = l.Balance, LineHash = hash });
        }
        var hashes = rows.Select(x => x.LineHash).ToList();
        var stored = await db.BankTransactions.AsNoTracking().Where(x => x.BankAccountId == cap.BankAccountId && hashes.Contains(x.LineHash)).Select(x => new { x.LineHash, x.VaultFileId }).ToListAsync(ct);
        var existing = stored.Select(x => x.LineHash).ToHashSet();
        var fromOther = stored.Count(x => x.VaultFileId != file.Id);
        var added = rows.Where(x => !existing.Contains(x.LineHash)).ToList();
        db.BankTransactions.AddRange(added);

        // Check the arithmetic and the balance that was saved.
        var notes = new List<string>();
        var status = Done;
        var sum = lines.Sum(l => l.Amount);
        if (opening != null && closing != null)
        {
            var diff = opening.Value + sum - closing.Value;
            if (Math.Abs(diff) > 0.01m) { status = Mismatch; notes.Add($"Opening R {opening:N2} + lines R {sum:N2} = R {opening + sum:N2}, but the closing balance is R {closing:N2} (out by R {diff:N2}). A line may be missing or misread."); }
            else notes.Add($"Opening R {opening:N2} + lines R {sum:N2} = closing R {closing:N2}. Adds up.");
        }
        else notes.Add("The statement shows no opening or closing balance, so the lines could not be checked against it.");
        if (closing != null && Math.Abs(closing.Value - cap.Balance) > 0.01m) notes.Add($"The saved balance (R {cap.Balance:N2}) differs from the statement's closing balance (R {closing:N2}).");
        if (fromOther > 0) notes.Add($"{fromOther} line{(fromOther == 1 ? " was" : "s were")} already stored from an earlier statement.");

        cap.LinesFrom = lines.Count > 0 ? lines.Min(l => l.Date) : null;
        cap.LinesTo = lines.Count > 0 ? lines.Max(l => l.Date) : null;
        Finish(status, string.Join(" ", notes), lines.Count, added.Count);
        await db.SaveChangesAsync(ct);
        _log.LogInformation("Capture {Id}: {Read} statement lines read, {Added} new, status {Status}", captureId, lines.Count, added.Count, status);
        if (added.Count > 0)
            try { await scope.ServiceProvider.GetRequiredService<BankMatchService>().RunAsync(cap.CompanyCode, ct); }
            catch (Exception e) { _log.LogWarning(e, "Matching deposits for capture {Id} failed", captureId); }
    }
}
