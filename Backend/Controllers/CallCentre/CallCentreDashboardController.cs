using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.CallCentre;
using ProjectTracker.API.Services.CallCentre;

namespace ProjectTracker.API.Controllers.CallCentre
{
    /// <summary>Call Centre dashboards: "My day" for one agent and "Team" (leaderboard, province grid, government vs private).</summary>
    [ApiController]
    [Route("api/call-centre")]
    [Authorize]
    [RequireModule("call_centre")]
    public class CallCentreDashboardController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly CallCentreAccess _access;
        private readonly CallCentreSalesService _sales;
        private readonly CallCentreCallsService _calls;
        private readonly CallCentrePeopleService _people;

        public CallCentreDashboardController(ApplicationDbContext db, CallCentreAccess access, CallCentreSalesService sales,
                                             CallCentreCallsService calls, CallCentrePeopleService people)
        { _db = db; _access = access; _sales = sales; _calls = calls; _people = people; }

        [HttpGet("my-day")]
        public async Task<ActionResult> MyDay([FromQuery] int? agentId)
        {
            var v = await _access.ForAsync(User);
            var uid = v.UserId;
            if (agentId is int a && a != v.UserId)
            {
                if (!(await _access.VisibleAgentIdsAsync(v, a)).Contains(a)) return NotFound();
                uid = a;
            }
            var agent = await _db.CallCentreAgents.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == uid && x.IsActive);
            var now = CallCentreAccess.NowSast; var today = now.Date; var monthStart = new DateTime(now.Year, now.Month, 1);

            var credited = await _sales.CreditedAsync(monthStart, monthStart.AddMonths(1));
            var mine = credited.Where(c => c.AgentUserId == uid).ToList();

            var ext = await _access.ExtensionsByUserAsync(new[] { uid });
            var calls = await _calls.AgentCallsAsync(ext, today, today.AddDays(1));
            var recent = await _calls.AgentCallsAsync(ext, today.AddDays(-14), today.AddDays(1));
            var recent8 = recent.Where(c => !c.Missed).Take(8).ToList();
            var recentIds = recent8.Select(c => c.Id).ToList();
            var tr = (await _db.CallTranscripts.AsNoTracking().Where(t => recentIds.Contains(t.CallRecordId))
                .Select(t => new { t.CallRecordId, t.Summary, t.Mood, t.FollowUp }).ToListAsync()).GroupBy(t => t.CallRecordId).ToDictionary(g => g.Key, g => g.First());
            var clientsByKey = await ClientsByPhoneAsync(recent8.Select(c => c.Outside));

            var endToday = today.AddDays(1);
            var fu = await _db.CallCentreFollowUps.AsNoTracking().Where(f => f.AgentUserId == uid && !f.Done && f.DueAt < endToday)
                .OrderBy(f => f.DueAt).Take(30).ToListAsync();
            var fuClients = fu.Where(f => f.ClientId != null).Select(f => f.ClientId!.Value).Distinct().ToList();
            var fuNames = await _db.CallCentreClients.AsNoTracking().Where(c => fuClients.Contains(c.Id))
                .Select(c => new { c.Id, c.Name, c.Phone, c.Mobile }).ToDictionaryAsync(c => c.Id);

            var stale = now.AddDays(-7);
            var hot = await _db.CallCentreClients.AsNoTracking()
                .Where(c => c.OwnerUserId == uid && c.Status == ClientStatuses.Interested && (c.LastContactAt == null || c.LastContactAt < stale))
                .OrderBy(c => c.LastContactAt).Take(10)
                .Select(c => new { c.Id, c.Name, c.Phone, c.Mobile, c.Town, c.Province, c.LastContactAt }).ToListAsync();

            var emailsToday = await _db.EmailSentDailies.AsNoTracking().Where(e => e.UserId == uid && e.Day == today).Select(e => (int?)e.Sent).FirstOrDefaultAsync();
            var waMine = await _db.WhatsAppConversations.AsNoTracking().Where(c => c.AssignedUserId == uid).SumAsync(c => (int?)c.UnreadCount) ?? 0;
            var waPool = await _db.WhatsAppConversations.AsNoTracking().CountAsync(c => c.AssignedUserId == null && c.Status == "open");

            var counts = await _db.CallCentreClients.AsNoTracking().Where(c => c.OwnerUserId == uid)
                .GroupBy(c => c.Status).Select(g => new { status = g.Key, n = g.Count() }).ToListAsync();

            return Ok(new
            {
                userId = uid,
                name = (await _access.UserNamesAsync(new[] { uid })).GetValueOrDefault(uid),
                isAgent = agent != null,
                target = agent?.MonthlyTarget ?? 0,
                salesMonth = mine.Sum(c => c.Sale.Net),
                salesToday = mine.Where(c => c.Sale.Date.Date == today).Sum(c => c.Sale.Net),
                callsToday = calls.Count(c => !c.Missed),
                outboundToday = calls.Count(c => c.Direction == "Outbound"),
                inboundToday = calls.Count(c => c.Direction == "Inbound" && !c.Missed),
                missedToday = calls.Count(c => c.Missed),
                talkSecondsToday = calls.Sum(c => c.TalkSec),
                emailsToday = emailsToday,
                whatsappUnread = waMine,
                whatsappUnassigned = waPool,
                overdueCount = fu.Count(f => f.DueAt < today),
                followUpsDue = fu.Select(f => new
                {
                    f.Id, f.ClientId, clientName = f.ClientId is int c && fuNames.TryGetValue(c, out var cl) ? cl.Name : null,
                    phone = f.ClientId is int c2 && fuNames.TryGetValue(c2, out var cl2) ? (cl2.Mobile ?? cl2.Phone) : null,
                    f.DueAt, f.Note, f.Source, f.CallRecordId, overdue = f.DueAt < today,
                }),
                hotLeads = hot,
                pipeline = counts,
                recentCalls = recent8.Select(c => new
                {
                    c.Id, c.Start, c.Direction, c.Outside, c.TalkSec, c.HasRecording,
                    clientId = clientsByKey.GetValueOrDefault(CallCentreRules.NormalisePhone(c.Outside) ?? "")?.Id,
                    clientName = clientsByKey.GetValueOrDefault(CallCentreRules.NormalisePhone(c.Outside) ?? "")?.Name,
                    summary = tr.GetValueOrDefault(c.Id)?.Summary, mood = tr.GetValueOrDefault(c.Id)?.Mood, followUp = tr.GetValueOrDefault(c.Id)?.FollowUp ?? false,
                }),
            });
        }

        public record ClientRef(int Id, string Name, int OwnerUserId);

        /// <summary>Normalised phone → client, for labelling calls.</summary>
        private async Task<Dictionary<string, ClientRef>> ClientsByPhoneAsync(IEnumerable<string?> numbers)
        {
            var keys = numbers.Select(CallCentreRules.NormalisePhone).Where(k => k != null).Select(k => k!).Distinct().ToList();
            if (keys.Count == 0) return new();
            var rows = await _db.CallCentreClients.AsNoTracking()
                .Where(c => (c.PhoneKey != null && keys.Contains(c.PhoneKey)) || (c.MobileKey != null && keys.Contains(c.MobileKey)) || (c.WhatsAppKey != null && keys.Contains(c.WhatsAppKey)))
                .Select(c => new { c.Id, c.Name, c.OwnerUserId, c.PhoneKey, c.MobileKey, c.WhatsAppKey }).ToListAsync();
            var map = new Dictionary<string, ClientRef>();
            foreach (var r in rows)
                foreach (var k in new[] { r.PhoneKey, r.MobileKey, r.WhatsAppKey })
                    if (k != null) map.TryAdd(k, new ClientRef(r.Id, r.Name, r.OwnerUserId));
            return map;
        }

        [HttpGet("team")]
        public async Task<ActionResult> Team([FromQuery] string? company, [FromQuery] string? province, [FromQuery] string? month)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            var now = CallCentreAccess.NowSast;
            var monthStart = DateTime.TryParseExact(month + "-01", "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var m)
                ? m : new DateTime(now.Year, now.Month, 1);
            var monthEnd = monthStart.AddMonths(1);
            var co = string.IsNullOrWhiteSpace(company) ? null : CallCentreRules.CanonicalCompany(company);
            var settings = await _access.SettingsAsync();

            var ids = await _access.VisibleAgentIdsAsync(v, null);
            var agents = await _db.CallCentreAgents.AsNoTracking().Where(a => ids.Contains(a.UserId)).ToListAsync();
            if (co != null) agents = agents.Where(a => CallCentreAccess.SplitList(a.Companies).Contains(co)).ToList();
            if (!string.IsNullOrWhiteSpace(province))
                agents = agents.Where(a => CallCentreAccess.SplitList(a.Provinces) is var p && (p.Count == 0 || p.Contains(province))).ToList();
            var agentIds = agents.Select(a => a.UserId).ToList();
            var names = await _access.UserNamesAsync(agentIds);
            var ext = await _access.ExtensionsByUserAsync(agentIds);

            var credited = await _sales.CreditedAsync(monthStart, monthEnd);
            var salesBy = credited.Where(c => co == null || CallCentreRules.CanonicalCompany(c.Sale.Company) == co)
                                  .GroupBy(c => c.AgentUserId).ToDictionary(g => g.Key, g => g.Sum(c => c.Sale.Net));
            var calls = await _calls.AgentCallsAsync(ext, monthStart, monthEnd);
            var callsBy = calls.GroupBy(c => c.UserId).ToDictionary(g => g.Key, g => g.ToList());
            var emails = await _db.EmailSentDailies.AsNoTracking().Where(e => agentIds.Contains(e.UserId) && e.Day >= monthStart && e.Day < monthEnd)
                .GroupBy(e => e.UserId).Select(g => new { g.Key, n = g.Sum(e => e.Sent) }).ToDictionaryAsync(x => x.Key, x => x.n);
            var leads = await _db.CallCentreClients.AsNoTracking().Where(c => agentIds.Contains(c.OwnerUserId) && c.CreatedAt >= monthStart && c.CreatedAt < monthEnd)
                .GroupBy(c => c.OwnerUserId).Select(g => new { g.Key, n = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.n);
            var conv = await _db.CallCentreActivities.AsNoTracking()
                .Where(a => a.Kind == "status" && a.Text != null && a.Text.EndsWith("→ " + ClientStatuses.Customer) && a.At >= monthStart && a.At < monthEnd)
                .Join(_db.CallCentreClients, a => a.ClientId, c => c.Id, (a, c) => c.OwnerUserId)
                .Where(o => agentIds.Contains(o)).GroupBy(o => o).Select(g => new { g.Key, n = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.n);

            var today = now.Date;
            var att = await _people.AttendanceAsync(agentIds, today, today, CallCentrePeopleService.ParseLateAfter(settings.LateAfter));
            var emp = await _people.EmpIdsAsync(agentIds);
            var leave = await _people.LeaveAsync(agentIds, today, today);

            var board = agents.Select(a =>
            {
                var cs = callsBy.GetValueOrDefault(a.UserId, new List<AgentCall>());
                var day = att.GetValueOrDefault(a.UserId)?.FirstOrDefault();
                var lv = leave.FirstOrDefault(l => l.UserId == a.UserId && l.Status == "Approved");
                return new
                {
                    a.UserId, name = names.GetValueOrDefault(a.UserId, $"User {a.UserId}"),
                    extensions = ext.GetValueOrDefault(a.UserId, new List<string>()),
                    companies = CallCentreAccess.SplitList(a.Companies), a.IsSupervisor,
                    target = a.MonthlyTarget, sales = salesBy.GetValueOrDefault(a.UserId),
                    calls = cs.Count(c => !c.Missed), outbound = cs.Count(c => c.Direction == "Outbound"), talkSeconds = cs.Sum(c => c.TalkSec), missed = cs.Count(c => c.Missed),
                    emails = emails.GetValueOrDefault(a.UserId), leadsAdded = leads.GetValueOrDefault(a.UserId), conversions = conv.GetValueOrDefault(a.UserId),
                    clockLinked = emp.ContainsKey(a.UserId), clockIn = day?.In?.ToString("HH:mm"), late = day?.Late ?? false,
                    onLeave = lv != null, leaveType = lv?.LeaveType,
                };
            }).OrderByDescending(x => x.sales).ThenByDescending(x => x.calls).ToList();

            // Whole-company context: every invoice line this month, classed government / private (intercompany left out).
            var lines = await _sales.LinesAsync(monthStart, monthEnd);
            var rows = await _sales.ToSaleRowsAsync(lines);
            var scoped = lines.Zip(rows).Where(x => v.Scope.Allows(x.First.Company) && x.Second.Kind != CustomerKind.Intercompany)
                .Select(x => new
                {
                    company = CallCentreRules.CanonicalCompany(x.First.Company), x.Second.Kind, x.Second.Net,
                    province = CallCentreRules.NormaliseProvince(x.First.Province) ?? CallCentreRules.ProvinceFromCode(x.First.CustomerNumber) ?? "Unknown",
                })
                .Where(x => co == null || x.company == co).ToList();
            var split = scoped.GroupBy(x => x.company).Select(g => new
            {
                company = g.Key,
                government = g.Where(x => x.Kind == CustomerKind.Government).Sum(x => x.Net),
                @private = g.Where(x => x.Kind == CustomerKind.Private).Sum(x => x.Net),
            }).OrderBy(x => x.company).ToList();
            var grid = scoped.Where(x => x.Kind == CustomerKind.Private && (string.IsNullOrWhiteSpace(province) || x.province == province))
                .GroupBy(x => new { x.province, x.company })
                .Select(g => new { g.Key.province, g.Key.company, privateSales = g.Sum(x => x.Net) }).ToList();
            var privateTotal = split.Sum(s => s.@private);
            var creditedTotal = credited.Where(c => (co == null || CallCentreRules.CanonicalCompany(c.Sale.Company) == co) && v.Scope.Allows(c.Sale.Company)).Sum(c => c.Sale.Net);

            return Ok(new
            {
                month = monthStart.ToString("yyyy-MM"),
                agents = board,
                provinceGrid = grid,
                split,
                privateTotal,
                linkedPrivate = creditedTotal,
                unlinkedPrivate = privateTotal - creditedTotal,
                pendingCodes = await _db.CallCentreClientCodes.CountAsync(x => x.Status == CodeStatuses.Pending),
            });
        }
    }
}
