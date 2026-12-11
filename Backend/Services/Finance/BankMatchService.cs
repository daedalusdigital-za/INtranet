using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Finance.Creditors;

namespace ProjectTracker.API.Services.Finance;

/// <summary>
/// Bank reconciliation, phase 2: suggests which remittance advice each bank deposit pays. Nothing is confirmed automatically;
/// a person confirms or rejects each suggestion (or links one by hand).
///
/// A suggestion needs the amount to agree (to the cent, or within R1) and the deposit to fall from 5 days before to 14 days after
/// the remittance's payment date (or the day the email arrived). It may not cross companies when the remittance's company is known.
/// Score: amount 60 exact / 45 within R1, date up to 25, our company +5, the payment reference in the bank text +15, the payer's
/// name in the bank text +10. Suggestions under 55 are dropped; at most 3 per deposit.
/// </summary>
public sealed class BankMatchService
{
    public const string Suggested = "Suggested", Confirmed = "Confirmed", Rejected = "Rejected";
    public const string Unmatched = "Unmatched", TxnSuggested = "Suggested", Matched = "Matched", Ignored = "Ignored";
    private const int MinScore = 55;

    private readonly ApplicationDbContext _db;
    private readonly ILogger<BankMatchService> _log;
    public BankMatchService(ApplicationDbContext db, ILogger<BankMatchService> log) { _db = db; _log = log; }

    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase) { "PTY", "LTD", "THE", "AND", "FOR", "PAYMENT", "ADVICE", "REMITTANCE", "DEPARTMENT", "OF", "SOUTH", "AFRICA", "AFRICAN" };
    private static string Alnum(string s) => Regex.Replace(s.ToUpperInvariant(), "[^A-Z0-9]", "");
    private static IEnumerable<string> Words(string? s) => s == null ? Enumerable.Empty<string>() : Regex.Matches(s.ToUpperInvariant(), "[A-Z]{4,}").Select(m => m.Value).Where(w => !Noise.Contains(w)).Distinct();

    /// <summary>Find new suggestions for unmatched deposits (one company, or all). Returns how many were added.</summary>
    public async Task<int> RunAsync(string? companyCode, CancellationToken ct = default)
    {
        var since = DateTime.UtcNow.Date.AddDays(-200);
        var deposits = await _db.BankTransactions.Where(t => t.Amount > 0 && (t.MatchStatus == Unmatched || t.MatchStatus == TxnSuggested) && t.TxnDate >= since
            && (companyCode == null || t.CompanyCode == companyCode)).ToListAsync(ct);
        if (deposits.Count == 0) return 0;

        var taken = await _db.BankMatches.AsNoTracking().Where(m => m.Status == Confirmed).Select(m => m.RemittanceEmailId).ToListAsync(ct);
        var takenSet = taken.ToHashSet();
        var rems = (await _db.RemittanceEmails.AsNoTracking().Where(r => r.Status != "Ignored" && r.TotalAmount > 0 && r.ReceivedAt >= since.AddDays(-30))
            .Select(r => new { r.Id, r.TotalAmount, r.PaymentDate, r.ReceivedAt, r.PaymentReference, r.PayerName, r.CustomerName, r.FromName, r.CompanyCode }).ToListAsync(ct))
            .Where(r => !takenSet.Contains(r.Id)).ToList();
        var depIds = deposits.Select(d => d.Id).ToList();
        var known = (await _db.BankMatches.AsNoTracking().Where(m => depIds.Contains(m.BankTransactionId)).Select(m => new { m.BankTransactionId, m.RemittanceEmailId }).ToListAsync(ct))
            .Select(m => (m.BankTransactionId, m.RemittanceEmailId)).ToHashSet();

        var added = 0;
        foreach (var d in deposits)
        {
            var text = Alnum(d.Description + " " + d.Reference);
            var picks = new List<(int RemId, int Score, string Reasons)>();
            foreach (var r in rems)
            {
                var diff = Math.Abs(r.TotalAmount!.Value - d.Amount);
                if (diff > 1.00m) continue;
                if (r.CompanyCode != null && r.CompanyCode != d.CompanyCode) continue;
                var refDate = (r.PaymentDate ?? r.ReceivedAt).Date;
                var days = (d.TxnDate.Date - refDate).Days;
                if (days < -5 || days > 14) continue;
                var reasons = new List<string>();
                var score = diff <= 0.01m ? 60 : 45;
                reasons.Add(diff <= 0.01m ? "same amount" : $"amount within R{diff:0.00}");
                score += Math.Max(0, 25 - 3 * Math.Abs(days));
                reasons.Add(days == 0 ? "same day" : days > 0 ? $"{days} day{(days == 1 ? "" : "s")} after the {(r.PaymentDate != null ? "payment date" : "email")}" : $"{-days} day{(days == -1 ? "" : "s")} before the {(r.PaymentDate != null ? "payment date" : "email")}");
                if (r.CompanyCode == d.CompanyCode) { score += 5; reasons.Add("our company agrees"); }
                var refDigits = r.PaymentReference == null ? "" : Alnum(r.PaymentReference);
                if (refDigits.Length >= 5 && text.Contains(refDigits)) { score += 15; reasons.Add("reference on the bank line"); }
                else if (refDigits.Length >= 7 && text.Contains(refDigits[^6..])) { score += 10; reasons.Add("reference on the bank line (last 6)"); }
                var payer = Words(r.PayerName).Concat(Words(r.CustomerName)).Concat(Words(r.FromName)).Distinct().FirstOrDefault(w => text.Contains(w));
                if (payer != null) { score += 10; reasons.Add($"\"{payer}\" on the bank line"); }
                if (score >= MinScore) picks.Add((r.Id, score, string.Join(", ", reasons)));
            }
            foreach (var p in picks.OrderByDescending(p => p.Score).Take(3))
            {
                if (!known.Add((d.Id, p.RemId))) continue;
                _db.BankMatches.Add(new BankMatch { BankTransactionId = d.Id, RemittanceEmailId = p.RemId, Score = Math.Min(100, p.Score), Reasons = p.Reasons.Length > 400 ? p.Reasons[..400] : p.Reasons });
                added++;
            }
            if (d.MatchStatus == Unmatched && (picks.Count > 0 || known.Any(k => k.Item1 == d.Id))) d.MatchStatus = TxnSuggested;
        }
        await _db.SaveChangesAsync(ct);
        // Deposits whose suggestions were all rejected go back to Unmatched.
        var open = (await _db.BankMatches.AsNoTracking().Where(m => depIds.Contains(m.BankTransactionId) && m.Status == Suggested).Select(m => m.BankTransactionId).Distinct().ToListAsync(ct)).ToHashSet();
        foreach (var d in deposits.Where(d => d.MatchStatus == TxnSuggested && !open.Contains(d.Id))) d.MatchStatus = Unmatched;
        await _db.SaveChangesAsync(ct);
        if (added > 0) _log.LogInformation("Bank matching{Company}: {N} new suggestions", companyCode == null ? "" : " for " + companyCode, added);
        return added;
    }

    /// <summary>Confirm a suggestion: the deposit is matched, and other open suggestions for the deposit or the remittance are dropped.</summary>
    public async Task ConfirmAsync(BankMatch m, int userId, string userName, CancellationToken ct = default)
    {
        if (await _db.BankMatches.AnyAsync(x => x.Id != m.Id && x.Status == Confirmed && (x.BankTransactionId == m.BankTransactionId || x.RemittanceEmailId == m.RemittanceEmailId), ct))
            throw new InvalidOperationException("That deposit or remittance is already matched. Undo that match first.");
        m.Status = Confirmed; m.DecidedByUserId = userId; m.DecidedByName = userName; m.DecidedAt = DateTime.UtcNow;
        var others = await _db.BankMatches.Where(x => x.Id != m.Id && x.Status == Suggested && (x.BankTransactionId == m.BankTransactionId || x.RemittanceEmailId == m.RemittanceEmailId)).ToListAsync(ct);
        _db.BankMatches.RemoveRange(others);
        var txn = await _db.BankTransactions.FirstAsync(t => t.Id == m.BankTransactionId, ct);
        txn.MatchStatus = Matched;
        await _db.SaveChangesAsync(ct);
        await RefreshStatusAsync(others.Select(o => o.BankTransactionId).Where(id => id != txn.Id).Distinct().ToList(), ct);
    }

    /// <summary>A deposit's status follows its matches: Matched, Suggested (open suggestions), else Unmatched. Ignored is left alone.</summary>
    public async Task RefreshStatusAsync(IReadOnlyCollection<int> txnIds, CancellationToken ct = default)
    {
        if (txnIds.Count == 0) return;
        var txns = await _db.BankTransactions.Where(t => txnIds.Contains(t.Id) && t.MatchStatus != Ignored).ToListAsync(ct);
        var ms = await _db.BankMatches.AsNoTracking().Where(m => txnIds.Contains(m.BankTransactionId) && m.Status != Rejected).Select(m => new { m.BankTransactionId, m.Status }).ToListAsync(ct);
        foreach (var t in txns)
            t.MatchStatus = ms.Any(m => m.BankTransactionId == t.Id && m.Status == Confirmed) ? Matched : ms.Any(m => m.BankTransactionId == t.Id) ? TxnSuggested : Unmatched;
        await _db.SaveChangesAsync(ct);
    }
}
