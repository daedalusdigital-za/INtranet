using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.CallCentre;
using ProjectTracker.API.Services.CallCentre;

namespace ProjectTracker.API.Controllers.CallCentre
{
    /// <summary>Follow-ups: agents' own reminders, plus ones created automatically from AI call summaries ("from call").</summary>
    [ApiController]
    [Route("api/call-centre/follow-ups")]
    [Authorize]
    [RequireModule("call_centre")]
    public class CallCentreFollowUpsController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly CallCentreAccess _access;

        public CallCentreFollowUpsController(ApplicationDbContext db, CallCentreAccess access) { _db = db; _access = access; }

        /// <summary>due = today (due by end of today, incl. overdue), overdue, upcoming, all (open only unless done=true).</summary>
        [HttpGet]
        public async Task<ActionResult> List([FromQuery] string? due, [FromQuery] int? agentId, [FromQuery] int? clientId, [FromQuery] bool done = false)
        {
            var v = await _access.ForAsync(User);
            var agents = await _access.VisibleAgentIdsAsync(v, agentId);
            if (!v.IsSupervisor) agents = new List<int> { v.UserId };
            var q = _db.CallCentreFollowUps.AsNoTracking().Where(f => agents.Contains(f.AgentUserId) && f.Done == done);
            if (clientId is int cid) q = q.Where(f => f.ClientId == cid);
            var now = CallCentreAccess.NowSast; var endToday = now.Date.AddDays(1);
            q = due switch
            {
                "today" => q.Where(f => f.DueAt < endToday),
                "overdue" => q.Where(f => f.DueAt < now.Date),
                "upcoming" => q.Where(f => f.DueAt >= endToday),
                _ => q,
            };
            var rows = await q.OrderBy(f => f.DueAt).Take(500).ToListAsync();
            var clientIds = rows.Where(r => r.ClientId != null).Select(r => r.ClientId!.Value).Distinct().ToList();
            var clients = await _db.CallCentreClients.AsNoTracking().Where(c => clientIds.Contains(c.Id))
                .Select(c => new { c.Id, c.Name, c.Phone, c.Mobile }).ToDictionaryAsync(c => c.Id);
            var names = await _access.UserNamesAsync(rows.Select(r => r.AgentUserId));
            return Ok(rows.Select(f => new
            {
                f.Id, f.ClientId, clientName = f.ClientId is int c && clients.TryGetValue(c, out var cl) ? cl.Name : null,
                phone = f.ClientId is int c2 && clients.TryGetValue(c2, out var cl2) ? (cl2.Mobile ?? cl2.Phone) : null,
                f.AgentUserId, agentName = names.GetValueOrDefault(f.AgentUserId), f.DueAt, f.Note, f.Done, f.DoneAt, f.Source, f.CallRecordId,
                overdue = !f.Done && f.DueAt < now.Date,
            }));
        }

        public class FollowUpIn
        {
            public int? ClientId { get; set; }
            public DateTime? DueAt { get; set; }
            public string? Note { get; set; }
            public bool? Done { get; set; }
            public int? AgentUserId { get; set; }
        }

        [HttpPost]
        public async Task<ActionResult> Create([FromBody] FollowUpIn body)
        {
            var v = await _access.ForAsync(User);
            var agent = v.UserId;
            if (body.ClientId is int cid)
            {
                var c = await _db.CallCentreClients.AsNoTracking().FirstOrDefaultAsync(x => x.Id == cid);
                if (c == null || !ClientAccess.CanSee(v, c.OwnerUserId, c.Company)) return NotFound();
                agent = c.OwnerUserId;
            }
            else if (body.AgentUserId is int a && a != v.UserId)
            {
                if (!(await _access.VisibleAgentIdsAsync(v, a)).Contains(a)) return BadRequest(new { message = "You can't add follow-ups for that agent." });
                agent = a;
            }
            var f = new CallCentreFollowUp
            {
                ClientId = body.ClientId, AgentUserId = agent, Note = body.Note?.Trim(), Source = "manual",
                DueAt = body.DueAt ?? CallCentreRules.NextWorkingDayAt9(CallCentreAccess.NowSast), CreatedAt = CallCentreAccess.NowSast,
            };
            _db.CallCentreFollowUps.Add(f);
            await _db.SaveChangesAsync();
            return Ok(new { f.Id });
        }

        private async Task<(CallCentreViewer v, CallCentreFollowUp? f)> LoadAsync(int id)
        {
            var v = await _access.ForAsync(User);
            var f = await _db.CallCentreFollowUps.FirstOrDefaultAsync(x => x.Id == id);
            if (f == null) return (v, null);
            if (f.AgentUserId == v.UserId) return (v, f);
            if (v.IsSupervisor && (await _access.VisibleAgentIdsAsync(v, f.AgentUserId)).Contains(f.AgentUserId)) return (v, f);
            return (v, null);
        }

        [HttpPut("{id:int}")]
        public async Task<ActionResult> Update(int id, [FromBody] FollowUpIn body)
        {
            var (_, f) = await LoadAsync(id);
            if (f == null) return NotFound();
            if (body.DueAt is DateTime d) f.DueAt = d;
            if (body.Note != null) f.Note = body.Note.Trim();
            if (body.Done is bool done && done != f.Done)
            {
                f.Done = done; f.DoneAt = done ? CallCentreAccess.NowSast : null;
                if (done && f.ClientId is int cid)
                {
                    var c = await _db.CallCentreClients.FirstOrDefaultAsync(x => x.Id == cid);
                    if (c != null) c.LastContactAt = CallCentreAccess.NowSast;
                }
            }
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }

        [HttpDelete("{id:int}")]
        public async Task<ActionResult> Delete(int id)
        {
            var (_, f) = await LoadAsync(id);
            if (f == null) return NotFound();
            _db.CallCentreFollowUps.Remove(f);
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }
    }
}
