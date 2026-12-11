using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Services.CallCentre;

namespace ProjectTracker.API.Controllers.CallCentre
{
    /// <summary>
    /// Call Centre calls and email. Calls come from the UCM call records with the AI summary, mood and follow-up flag;
    /// recordings play for the agent on the call and for supervisors (every play is logged, as in Settings › Phone system).
    /// Email: sent-per-day counts and a live look at an agent's recent sent mail or inbox, matched to their clients.
    /// </summary>
    [ApiController]
    [Route("api/call-centre")]
    [Authorize]
    [RequireModule("call_centre")]
    public class CallCentreCommsController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly CallCentreAccess _access;
        private readonly CallCentreCallsService _calls;
        private readonly EmailSentCounterService _email;
        private readonly ILogger<CallCentreCommsController> _log;

        public CallCentreCommsController(ApplicationDbContext db, CallCentreAccess access, CallCentreCallsService calls,
                                         EmailSentCounterService email, ILogger<CallCentreCommsController> log)
        { _db = db; _access = access; _calls = calls; _email = email; _log = log; }

        [HttpGet("calls")]
        public async Task<ActionResult> Calls([FromQuery] int? agentId, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
                                              [FromQuery] string? direction, [FromQuery] string? q, [FromQuery] bool missedOnly = false)
        {
            var v = await _access.ForAsync(User);
            var ids = await _access.VisibleAgentIdsAsync(v, agentId);
            var today = CallCentreAccess.NowSast.Date;
            var f = (from ?? today.AddDays(-6)).Date; var t = (to ?? today).Date.AddDays(1);
            if ((t - f).TotalDays > 93) f = t.AddDays(-93);
            var ext = await _access.ExtensionsByUserAsync(ids);
            var calls = await _calls.AgentCallsAsync(ext, f, t);
            if (!string.IsNullOrWhiteSpace(direction)) calls = calls.Where(c => c.Direction.Equals(direction, StringComparison.OrdinalIgnoreCase)).ToList();
            if (missedOnly) calls = calls.Where(c => c.Missed).ToList();

            var keys = calls.Select(c => CallCentreRules.NormalisePhone(c.Outside)).Where(k => k != null).Select(k => k!).Distinct().ToList();
            // Each key appears three times in the SQL, so batches stay well under SQL Server's parameter limit.
            var clients = (await Batching.InChunksAsync(keys, chunk => _db.CallCentreClients.AsNoTracking()
                .Where(c => (c.PhoneKey != null && chunk.Contains(c.PhoneKey)) || (c.MobileKey != null && chunk.Contains(c.MobileKey)) || (c.WhatsAppKey != null && chunk.Contains(c.WhatsAppKey)))
                .Select(c => new { c.Id, c.Name, c.OwnerUserId, c.Company, c.PhoneKey, c.MobileKey, c.WhatsAppKey }).ToListAsync(), 500))
                .DistinctBy(c => c.Id).ToList();
            var byKey = new Dictionary<string, (int Id, string Name)>();
            foreach (var c in clients.Where(c => ClientAccess.CanSee(v, c.OwnerUserId, c.Company)))
                foreach (var k in new[] { c.PhoneKey, c.MobileKey, c.WhatsAppKey }) if (k != null) byKey.TryAdd(k, (c.Id, c.Name));

            var callIds = calls.Select(c => c.Id).ToList();
            var tr = new Dictionary<long, (string? Summary, string? Mood, string? Tags, bool FollowUp)>();
            foreach (var chunk in callIds.Chunk(1000))
            {
                var part = await _db.CallTranscripts.AsNoTracking().Where(x => chunk.Contains(x.CallRecordId))
                    .Select(x => new { x.CallRecordId, x.Summary, x.Mood, x.Tags, x.FollowUp }).ToListAsync();
                foreach (var x in part) tr.TryAdd(x.CallRecordId, (x.Summary, x.Mood, x.Tags, x.FollowUp));
            }
            var names = await _access.UserNamesAsync(ids);

            var rows = calls.Select(c =>
            {
                var key = CallCentreRules.NormalisePhone(c.Outside);
                var cl = key != null && byKey.TryGetValue(key, out var x) ? x : ((int Id, string Name)?)null;
                var s = tr.TryGetValue(c.Id, out var y) ? y : ((string?, string?, string?, bool)?)null;
                return new
                {
                    c.Id, c.Start, c.Direction, c.Outside, c.Extension, agentUserId = c.UserId, agentName = names.GetValueOrDefault(c.UserId),
                    clientId = cl?.Id, clientName = cl?.Name, talkSec = c.TalkSec, answered = c.Answered, missed = c.Missed, hasRecording = c.HasRecording,
                    summary = s?.Item1, mood = s?.Item2, tags = s?.Item3, followUp = s?.Item4 ?? false,
                };
            });
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                rows = rows.Where(r => (r.Outside ?? "").Contains(term) || (r.clientName ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)
                                       || (r.summary ?? "").Contains(term, StringComparison.OrdinalIgnoreCase));
            }
            var list = rows.Take(1000).ToList();
            return Ok(new
            {
                from = f, to = t.AddDays(-1),
                total = list.Count, answered = list.Count(r => r.answered), missed = list.Count(r => r.missed),
                talkSeconds = list.Sum(r => r.talkSec),
                calls = list,
            });
        }

        /// <summary>Play a call recording: the agent who spoke on it, a supervisor of that agent, or an admin.</summary>
        [HttpGet("calls/{id:long}/recording")]
        public async Task<ActionResult> Recording(long id, CancellationToken ct)
        {
            var v = await _access.ForAsync(User);
            var c = await _db.CallRecords.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c == null) return NotFound();
            var lo = c.StartTime.AddMinutes(-2); var hi = (c.EndTime ?? c.StartTime).AddMinutes(30);
            var legs = await _db.CallRecords.AsNoTracking()
                .Where(x => x.Id == id || (x.StartTime >= lo && x.StartTime <= hi && ((c.UniqueId != null && x.UniqueId == c.UniqueId) || (c.Session != null && x.Session == c.Session))))
                .ToListAsync(ct);
            var parts = RecordingAccess.Participants(legs.Select(l => new CallLeg(l.CallType, l.CallerNumber, l.CalleeNumber, l.CallStatus, l.AnsweredBy)));
            var mine = (await _access.ExtensionsByUserAsync(new[] { v.UserId })).GetValueOrDefault(v.UserId, new List<string>());
            var team = new List<string>();
            if (v.IsSupervisor && !v.IsAdmin)
            {
                var ids = await _access.VisibleAgentIdsAsync(v, null);
                team = (await _access.ExtensionsByUserAsync(ids)).Values.SelectMany(x => x).ToList();
            }
            if (!RecordingAccess.CanPlay(v.IsAdmin, v.IsSupervisor, mine, team, parts)) return NotFound();
            var rec = legs.Where(l => l.RecordingFile != null).OrderByDescending(l => l.Id == id).ThenByDescending(l => l.TalkTime).FirstOrDefault();
            if (rec?.RecordingNasPath is not { Length: > 1 } nasPath)
                return NotFound(new { message = rec == null ? "This call has no recording." : "This recording is not on the NAS yet; try again in half an hour." });
            var nas = HttpContext.RequestServices.GetRequiredService<ProjectTracker.API.Services.Pbx.SynologyClient>();
            var d = await nas.DownloadAsync(nasPath, ct);
            if (!d.Ok || d.Bytes == null) return NotFound(new { message = "The NAS copy could not be read — is the NAS reachable?" });
            var who = (await _access.UserNamesAsync(new[] { v.UserId })).GetValueOrDefault(v.UserId);
            _db.PbxRecordingPlays.Add(new ProjectTracker.API.Models.Pbx.PbxRecordingPlay { CallRecordId = c.Id, UserId = v.UserId, UserName = who, Kind = "play", At = DateTime.UtcNow });
            await _db.SaveChangesAsync(ct);
            Response.Headers.CacheControl = "no-store";
            var type = nasPath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? "audio/mpeg" : "audio/wav";
            return File(d.Bytes, type, enableRangeProcessing: true);
        }

        [HttpGet("emails/daily")]
        public async Task<ActionResult> EmailsDaily([FromQuery] int? agentId, [FromQuery] int days = 30)
        {
            var v = await _access.ForAsync(User);
            var ids = await _access.VisibleAgentIdsAsync(v, agentId);
            var since = CallCentreAccess.NowSast.Date.AddDays(-Math.Clamp(days, 1, 366) + 1);
            var rows = await _db.EmailSentDailies.AsNoTracking().Where(e => ids.Contains(e.UserId) && e.Day >= since)
                .GroupBy(e => e.Day).Select(g => new { day = g.Key, sent = g.Sum(e => e.Sent) }).ToListAsync();
            var byDay = rows.ToDictionary(r => r.day.Date, r => r.sent);
            var agentsWithMail = await _db.Users.AsNoTracking().Where(u => ids.Contains(u.UserId))
                .CountAsync(u => _db.EmailAccounts.Any(e => e.IsActive && e.Email.ToLower() == u.Email.ToLower()));
            return Ok(new
            {
                connectedAgents = agentsWithMail, agents = ids.Count,
                days = Enumerable.Range(0, (CallCentreAccess.NowSast.Date - since).Days + 1).Select(i => since.AddDays(i))
                    .Select(d => new { day = d, sent = byDay.GetValueOrDefault(d) }),
            });
        }

        /// <summary>Live read of one agent's recent sent mail (folder=sent) or inbox, with clients matched by email address.</summary>
        [HttpGet("emails/recent")]
        public async Task<ActionResult> EmailsRecent([FromQuery] int? agentId, [FromQuery] string folder = "sent", [FromQuery] int take = 30, CancellationToken ct = default)
        {
            var v = await _access.ForAsync(User);
            var uid = v.UserId;
            if (agentId is int a && a != v.UserId)
            {
                if (!(await _access.VisibleAgentIdsAsync(v, a)).Contains(a)) return NotFound();
                uid = a;
            }
            var email = await _db.Users.AsNoTracking().Where(u => u.UserId == uid).Select(u => u.Email).FirstOrDefaultAsync(ct);
            var acct = email == null ? null : await _db.EmailAccounts.AsNoTracking().FirstOrDefaultAsync(e => e.IsActive && e.Email.ToLower() == email.ToLower(), ct);
            if (acct == null) return Ok(new { connected = false, message = "No mailbox is set up for this person (Settings › Email accounts).", emails = Array.Empty<object>() });
            List<MailRow> mail;
            try { mail = await _email.RecentAsync(acct.Email, acct.Password, folder != "inbox", take, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogInformation("Call Centre recent mail for {Email} failed: {Message}", acct.Email, ex.Message);
                return Ok(new { connected = false, message = "Couldn't open the mailbox right now.", emails = Array.Empty<object>() });
            }
            var addresses = mail.SelectMany(m => m.To.Append(m.FromEmail ?? "")).Where(x => x.Length > 0).Select(x => x.ToLower()).Distinct().ToList();
            var clients = await _db.CallCentreClients.AsNoTracking().Where(c => c.Email != null && addresses.Contains(c.Email.ToLower()))
                .Select(c => new { c.Id, c.Name, c.Email, c.OwnerUserId, c.Company }).ToListAsync();
            var byEmail = clients.Where(c => ClientAccess.CanSee(v, c.OwnerUserId, c.Company)).GroupBy(c => c.Email!.ToLower()).ToDictionary(g => g.Key, g => g.First());
            return Ok(new
            {
                connected = true, mailbox = acct.Email,
                emails = mail.Select(m =>
                {
                    var match = m.To.Append(m.FromEmail ?? "").Select(x => byEmail.GetValueOrDefault(x.ToLower())).FirstOrDefault(x => x != null);
                    return new { m.Uid, m.Date, m.Subject, m.FromName, m.FromEmail, m.To, m.IsRead, m.HasAttachments, clientId = match?.Id, clientName = match?.Name };
                }),
            });
        }
    }
}
