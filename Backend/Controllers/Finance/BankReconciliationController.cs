using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Finance.Creditors;
using ProjectTracker.API.Services.Finance;

namespace ProjectTracker.API.Controllers.Finance;

/// <summary>
/// Bank reconciliation, phase 2: bank deposits matched to remittance advices. The matcher only suggests;
/// people with the cashflow Capture grant confirm, reject, link by hand or set a deposit aside.
/// </summary>
[Authorize]
[ApiController]
[Route("api/finance/creditors/cashflow/reconcile")]
[RequireModule("finance", AlsoAllowRoles = "Finance,Manager,Admin")]
public class BankReconciliationController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly BankMatchService _match;
    private readonly IRemittanceSweepService _sweep;
    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _cache;
    public BankReconciliationController(ApplicationDbContext db, BankMatchService match, IRemittanceSweepService sweep, Microsoft.Extensions.Caching.Memory.IMemoryCache cache)
    { _db = db; _match = match; _sweep = sweep; _cache = cache; }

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

    private async Task<IActionResult?> CheckAsync(string companyCode, bool write)
    {
        var g = await CashflowAccess.ForAsync(_db, User);
        if (write ? !g.Capture : !g.View) return StatusCode(403, new { message = write ? "You do not have permission to match bank lines." : "You do not have access to the cashflow." });
        if (!(await CompanyAccess.ForUserAsync(_db, User, _cache)).Allows(companyCode)) return StatusCode(403, new { message = "You are not assigned to that company." });
        return null;
    }

    public record RemDto(int Id, string? Subject, string? From, DateTime ReceivedAt, DateTime? PaymentDate, string? PaymentReference, string? Payer, decimal? Total, int InvoiceCount, string? ReadBy, string? CompanyCode);
    public record MatchDto(int Id, int Score, string? Reasons, string Status, string? DecidedBy, DateTime? DecidedAt, RemDto Remittance);
    public record DepositDto(int Id, int BankAccountId, DateTime Date, string Description, string? Reference, decimal Amount, string MatchStatus, List<MatchDto> Matches);

    private static RemDto ToDto(Models.Finance.RemittanceEmail r) =>
        new(r.Id, r.Subject, r.FromName ?? r.FromEmail, r.ReceivedAt, r.PaymentDate, r.PaymentReference, r.PayerName ?? r.CustomerName, r.TotalAmount, r.InvoiceCount, r.ReadBy, r.CompanyCode);

    /// <summary>GET reconcile?companyCode=SBT&amp;status=open|Matched|Ignored|all&amp;days=120 → deposits with their suggestions or match.</summary>
    [HttpGet]
    public async Task<IActionResult> Deposits([FromQuery] string companyCode, [FromQuery] string? status = "open", [FromQuery] int days = 120)
    {
        if (await CheckAsync(companyCode, false) is { } deny) return deny;
        var since = DateTime.UtcNow.Date.AddDays(-Math.Clamp(days, 7, 400));
        var all = _db.BankTransactions.AsNoTracking().Where(t => t.CompanyCode == companyCode && t.Amount > 0 && t.TxnDate >= since);
        var counts = await all.GroupBy(t => t.MatchStatus).Select(g => new { status = g.Key, n = g.Count(), amount = g.Sum(x => x.Amount) }).ToListAsync();
        var q = status switch
        {
            "open" => all.Where(t => t.MatchStatus == BankMatchService.Unmatched || t.MatchStatus == BankMatchService.TxnSuggested),
            "all" or null or "" => all,
            _ => all.Where(t => t.MatchStatus == status),
        };
        var txns = await q.OrderByDescending(t => t.TxnDate).ThenByDescending(t => t.Id).Take(500).ToListAsync();
        var ids = txns.Select(t => t.Id).ToList();
        var ms = await _db.BankMatches.AsNoTracking().Where(m => ids.Contains(m.BankTransactionId) && m.Status != BankMatchService.Rejected).ToListAsync();
        var remIds = ms.Select(m => m.RemittanceEmailId).Distinct().ToList();
        var rems = await _db.RemittanceEmails.AsNoTracking().Where(r => remIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id);
        var unmatchedRemittances = await _db.RemittanceEmails.AsNoTracking()
            .Where(r => r.CompanyCode == companyCode && r.TotalAmount > 0 && r.Status != "Ignored" && r.ReceivedAt >= since
                && !_db.BankMatches.Any(m => m.RemittanceEmailId == r.Id && m.Status == BankMatchService.Confirmed)).CountAsync();
        return Ok(new
        {
            counts, unmatchedRemittances, rereading = _sweep.Rereading,
            deposits = txns.Select(t => new DepositDto(t.Id, t.BankAccountId, t.TxnDate, t.Description, t.Reference, t.Amount, t.MatchStatus,
                ms.Where(m => m.BankTransactionId == t.Id && rems.ContainsKey(m.RemittanceEmailId)).OrderByDescending(m => m.Status == BankMatchService.Confirmed).ThenByDescending(m => m.Score)
                  .Select(m => new MatchDto(m.Id, m.Score, m.Reasons, m.Status, m.DecidedByName, m.DecidedAt, ToDto(rems[m.RemittanceEmailId]))).ToList()))
        });
    }

    /// <summary>GET reconcile/deposits/{id}/candidates?search= → remittances that could be linked by hand (not already matched).</summary>
    [HttpGet("deposits/{id:int}/candidates")]
    public async Task<IActionResult> Candidates(int id, [FromQuery] string? search)
    {
        var t = await _db.BankTransactions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (t == null) return NotFound();
        if (await CheckAsync(t.CompanyCode, false) is { } deny) return deny;
        var from = t.TxnDate.AddDays(-60); var to = t.TxnDate.AddDays(10);
        var q = _db.RemittanceEmails.AsNoTracking().Where(r => r.Status != "Ignored" && (r.CompanyCode == null || r.CompanyCode == t.CompanyCode) && r.ReceivedAt >= from && r.ReceivedAt <= to
            && !_db.BankMatches.Any(m => m.RemittanceEmailId == r.Id && m.Status == BankMatchService.Confirmed));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(r => (r.Subject != null && r.Subject.Contains(s)) || (r.FromName != null && r.FromName.Contains(s)) || (r.PayerName != null && r.PayerName.Contains(s))
                          || (r.CustomerName != null && r.CustomerName.Contains(s)) || (r.PaymentReference != null && r.PaymentReference.Contains(s)) || (r.ExtractedJson != null && r.ExtractedJson.Contains(s)));
        }
        var rows = await q.Take(400).ToListAsync();
        // Closest amount first, then nearest date.
        var list = rows.OrderBy(r => r.TotalAmount == null ? decimal.MaxValue : Math.Abs(r.TotalAmount.Value - t.Amount))
                       .ThenBy(r => Math.Abs(((r.PaymentDate ?? r.ReceivedAt).Date - t.TxnDate.Date).TotalDays)).Take(40).Select(ToDto);
        return Ok(list);
    }

    private async Task<(BankMatch? m, IActionResult? err)> LoadMatchAsync(int id)
    {
        var m = await _db.BankMatches.FirstOrDefaultAsync(x => x.Id == id); if (m == null) return (null, NotFound());
        var t = await _db.BankTransactions.AsNoTracking().FirstAsync(x => x.Id == m.BankTransactionId);
        return (m, await CheckAsync(t.CompanyCode, true));
    }

    [HttpPost("matches/{id:int}/confirm")]
    public async Task<IActionResult> Confirm(int id)
    {
        var (m, err) = await LoadMatchAsync(id); if (err != null) return err;
        try { await _match.ConfirmAsync(m!, UserId, UserName); }
        catch (InvalidOperationException e) { return Conflict(new { message = e.Message }); }
        return Ok(new { m!.Id, m.Status });
    }

    [HttpPost("matches/{id:int}/reject")]
    public async Task<IActionResult> Reject(int id)
    {
        var (m, err) = await LoadMatchAsync(id); if (err != null) return err;
        if (m!.Status != BankMatchService.Suggested) return Conflict(new { message = "Only suggestions can be rejected. Undo a confirmed match instead." });
        m.Status = BankMatchService.Rejected; m.DecidedByUserId = UserId; m.DecidedByName = UserName; m.DecidedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await _match.RefreshStatusAsync(new[] { m.BankTransactionId });
        return Ok(new { m.Id, m.Status });
    }

    /// <summary>Undo a confirmed match: the link is removed, so the matcher may suggest it again.</summary>
    [HttpPost("matches/{id:int}/undo")]
    public async Task<IActionResult> Undo(int id)
    {
        var (m, err) = await LoadMatchAsync(id); if (err != null) return err;
        if (m!.Status != BankMatchService.Confirmed) return Conflict(new { message = "That match is not confirmed." });
        _db.BankMatches.Remove(m);
        await _db.SaveChangesAsync();
        await _match.RefreshStatusAsync(new[] { m.BankTransactionId });
        return Ok(new { m.Id });
    }

    public record LinkDto(int RemittanceId);

    /// <summary>Link a deposit to a remittance by hand (confirmed straight away).</summary>
    [HttpPost("deposits/{id:int}/link")]
    public async Task<IActionResult> Link(int id, [FromBody] LinkDto dto)
    {
        var t = await _db.BankTransactions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (t == null) return NotFound();
        if (await CheckAsync(t.CompanyCode, true) is { } deny) return deny;
        if (!await _db.RemittanceEmails.AnyAsync(r => r.Id == dto.RemittanceId)) return NotFound(new { message = "Remittance not found." });
        if (await _db.BankMatches.AnyAsync(x => x.Status == BankMatchService.Confirmed && (x.BankTransactionId == id || x.RemittanceEmailId == dto.RemittanceId)))
            return Conflict(new { message = "That deposit or remittance is already matched. Undo that match first." });
        var m = await _db.BankMatches.FirstOrDefaultAsync(x => x.BankTransactionId == id && x.RemittanceEmailId == dto.RemittanceId);
        if (m == null) { m = new BankMatch { BankTransactionId = id, RemittanceEmailId = dto.RemittanceId, Score = 0, Reasons = "linked by hand" }; _db.BankMatches.Add(m); await _db.SaveChangesAsync(); }
        try { await _match.ConfirmAsync(m, UserId, UserName); }
        catch (InvalidOperationException e) { return Conflict(new { message = e.Message }); }
        return Ok(new { m.Id, m.Status });
    }

    public record IgnoreDto(bool Ignore);

    /// <summary>Set a deposit aside (e.g. an inter-company transfer that has no remittance), or bring it back.</summary>
    [HttpPost("deposits/{id:int}/ignore")]
    public async Task<IActionResult> Ignore(int id, [FromBody] IgnoreDto dto)
    {
        var t = await _db.BankTransactions.FirstOrDefaultAsync(x => x.Id == id); if (t == null) return NotFound();
        if (await CheckAsync(t.CompanyCode, true) is { } deny) return deny;
        if (t.MatchStatus == BankMatchService.Matched) return Conflict(new { message = "Undo the match first." });
        t.MatchStatus = dto.Ignore ? BankMatchService.Ignored : BankMatchService.Unmatched;
        await _db.SaveChangesAsync();
        if (!dto.Ignore) await _match.RefreshStatusAsync(new[] { t.Id });
        return Ok(new { t.Id, t.MatchStatus });
    }

    /// <summary>Look for new suggestions now for one company.</summary>
    [HttpPost("run")]
    public async Task<IActionResult> Run([FromQuery] string companyCode)
    {
        if (await CheckAsync(companyCode, true) is { } deny) return deny;
        return Ok(new { added = await _match.RunAsync(companyCode) });
    }

    /// <summary>Read the last 200 days of remittances again with Claude (payment date, reference, total), then match. Runs in the background.</summary>
    [HttpPost("reread-remittances")]
    public async Task<IActionResult> Reread([FromQuery] bool all = false, [FromQuery] int take = 1000)
    {
        var g = await CashflowAccess.ForAsync(_db, User);
        if (!g.Capture) return StatusCode(403, new { message = "You do not have permission to match bank lines." });
        var since = DateTime.UtcNow.AddDays(-200);
        var ids = await _db.RemittanceEmails.AsNoTracking().Where(r => r.ReceivedAt >= since && (all || r.ReadBy != "claude")).OrderByDescending(r => r.ReceivedAt).Select(r => r.Id).Take(Math.Clamp(take, 1, 1000)).ToListAsync();
        if (ids.Count == 0) return Ok(new { started = false, count = 0 });
        if (!_sweep.StartReread(ids)) return Conflict(new { message = "Remittances are already being read." });
        return Ok(new { started = true, count = ids.Count });
    }
}
