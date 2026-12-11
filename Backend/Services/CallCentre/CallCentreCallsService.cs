using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;

namespace ProjectTracker.API.Services.CallCentre
{
    /// <summary>One call as it concerns one agent. Times are UCM local time (SAST).</summary>
    public record AgentCall(long Id, int UserId, string Extension, DateTime Start, string Direction, string? Outside,
                            bool Answered, bool Missed, int TalkSec, bool HasRecording);

    /// <summary>
    /// Agents' calls from the UCM call records. Outbound: the agent's extension is the caller. Inbound: the agent's extension
    /// answered it; or it rang the agent and nobody at all answered (a real missed call — ring groups ring many phones).
    /// Several legs of one call (same session/unique id) count once per agent.
    /// </summary>
    public class CallCentreCallsService
    {
        private readonly ApplicationDbContext _db;
        public CallCentreCallsService(ApplicationDbContext db) { _db = db; }

        public async Task<List<AgentCall>> AgentCallsAsync(Dictionary<int, List<string>> extByUser, DateTime from, DateTime to)
        {
            var extToUser = new Dictionary<string, int>();
            foreach (var (u, list) in extByUser) foreach (var e in list) extToUser.TryAdd(e, u);
            if (extToUser.Count == 0) return new List<AgentCall>();
            var exts = extToUser.Keys.ToList();

            var legs = await _db.CallRecords.AsNoTracking()
                .Where(c => c.StartTime >= from && c.StartTime < to && (c.CallType == "Inbound" || c.CallType == "Outbound")
                            && (exts.Contains(c.CallerNumber) || exts.Contains(c.CalleeNumber) || (c.AnsweredBy != null && exts.Contains(c.AnsweredBy))))
                .Select(c => new { c.Id, c.StartTime, c.CallType, c.CallerNumber, c.CalleeNumber, c.AnsweredBy, c.CallStatus, c.TalkTime, c.Session, c.UniqueId, c.RecordingFile })
                .ToListAsync();
            var answeredGroups = (await _db.CallRecords.AsNoTracking()
                    .Where(c => c.StartTime >= from && c.StartTime < to && c.CallType == "Inbound" && c.CallStatus == "ANSWERED")
                    .Select(c => c.Session ?? c.UniqueId).ToListAsync())
                .Where(k => k != null).ToHashSet();

            var best = new Dictionary<(string, int), AgentCall>();
            foreach (var l in legs)
            {
                var group = l.Session ?? l.UniqueId ?? l.Id.ToString();
                var answered = l.CallStatus == "ANSWERED";
                var rec = !string.IsNullOrEmpty(l.RecordingFile);
                AgentCall? call = null;
                if (l.CallType == "Outbound" && extToUser.TryGetValue(l.CallerNumber, out var ou))
                    call = new AgentCall(l.Id, ou, l.CallerNumber, l.StartTime, "Outbound", l.CalleeNumber, answered, false, answered ? l.TalkTime : 0, rec);
                else if (l.CallType == "Inbound")
                {
                    if (answered && l.AnsweredBy != null && extToUser.TryGetValue(l.AnsweredBy, out var au))
                        call = new AgentCall(l.Id, au, l.AnsweredBy, l.StartTime, "Inbound", l.CallerNumber, true, false, l.TalkTime, rec);
                    else if (answered && extToUser.TryGetValue(l.CalleeNumber, out var cu))
                        call = new AgentCall(l.Id, cu, l.CalleeNumber, l.StartTime, "Inbound", l.CallerNumber, true, false, l.TalkTime, rec);
                    else if (!answered && extToUser.TryGetValue(l.CalleeNumber, out var mu) && !answeredGroups.Contains(group))
                        call = new AgentCall(l.Id, mu, l.CalleeNumber, l.StartTime, "Inbound", l.CallerNumber, false, true, 0, false);
                }
                if (call == null) continue;
                var key = (group, call.UserId);
                if (!best.TryGetValue(key, out var prev) || (call.Answered && !prev.Answered) || (call.Answered == prev.Answered && call.TalkSec > prev.TalkSec))
                    best[key] = call;
            }
            return best.Values.OrderByDescending(c => c.Start).ToList();
        }
    }
}
