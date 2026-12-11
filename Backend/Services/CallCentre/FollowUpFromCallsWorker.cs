using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.CallCentre;

namespace ProjectTracker.API.Services.CallCentre
{
    /// <summary>
    /// Every 10 minutes: when the AI summary of an agent's recorded call says it needs a follow-up, add one for that agent,
    /// due 09:00 the next working day, with the summary as the note and the client matched by phone number. Each call
    /// creates at most one follow-up (unique index on CallRecordId), and agents can edit or delete it.
    /// </summary>
    public class FollowUpFromCallsWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<FollowUpFromCallsWorker> _log;

        public FollowUpFromCallsWorker(IServiceScopeFactory scopes, ILogger<FollowUpFromCallsWorker> log) { _scopes = scopes; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await RunOnceAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "Call Centre follow-ups from calls failed"); }
                await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);
            }
        }

        public async Task<int> RunOnceAsync(CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var agentIds = await db.CallCentreAgents.AsNoTracking().Where(a => a.IsActive).Select(a => a.UserId).ToListAsync(ct);
            if (agentIds.Count == 0) return 0;
            var extToUser = (await db.Extensions.AsNoTracking().Where(e => e.IsActive && e.UserId != null && agentIds.Contains(e.UserId.Value))
                    .Select(e => new { e.ExtensionNumber, UserId = e.UserId!.Value }).ToListAsync(ct))
                .GroupBy(e => e.ExtensionNumber).ToDictionary(g => g.Key, g => g.First().UserId);
            if (extToUser.Count == 0) return 0;

            var since = CallCentreAccess.NowSast.AddDays(-3);
            var flagged = await db.CallTranscripts.AsNoTracking()
                .Where(t => t.FollowUp && t.CallStart >= since && !db.CallCentreFollowUps.Any(f => f.CallRecordId == t.CallRecordId))
                .Select(t => new { t.CallRecordId, t.CallStart, t.Summary }).ToListAsync(ct);
            if (flagged.Count == 0) return 0;

            var ids = flagged.Select(f => f.CallRecordId).Distinct().ToList();
            var calls = await db.CallRecords.AsNoTracking().Where(c => ids.Contains(c.Id))
                .Select(c => new { c.Id, c.CallType, c.CallerNumber, c.CalleeNumber, c.AnsweredBy }).ToDictionaryAsync(c => c.Id, ct);

            var added = 0;
            foreach (var t in flagged.GroupBy(f => f.CallRecordId).Select(g => g.First()))
            {
                if (!calls.TryGetValue(t.CallRecordId, out var call)) continue;
                var (ext, outside) = call.CallType == "Outbound" ? (call.CallerNumber, call.CalleeNumber) : (call.AnsweredBy ?? call.CalleeNumber, call.CallerNumber);
                if (ext == null || !extToUser.TryGetValue(ext, out var agent)) continue;
                var key = CallCentreRules.NormalisePhone(outside);
                int? clientId = key == null ? null : await db.CallCentreClients.AsNoTracking()
                    .Where(c => c.OwnerUserId == agent && (c.PhoneKey == key || c.MobileKey == key || c.WhatsAppKey == key))
                    .Select(c => (int?)c.Id).FirstOrDefaultAsync(ct);
                db.CallCentreFollowUps.Add(new CallCentreFollowUp
                {
                    AgentUserId = agent, ClientId = clientId, CallRecordId = t.CallRecordId, Source = "call",
                    DueAt = CallCentreRules.NextWorkingDayAt9(t.CallStart), CreatedAt = CallCentreAccess.NowSast,
                    Note = string.IsNullOrWhiteSpace(t.Summary) ? $"Follow up on call with {outside}" : (t.Summary.Length > 1000 ? t.Summary[..1000] : t.Summary),
                });
                added++;
            }
            if (added > 0)
            {
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException ex) { _log.LogInformation(ex, "Follow-up already created for a call; skipping this round"); return 0; }
            }
            return added;
        }
    }
}
