using System.Globalization;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.CallCentre;
using ProjectTracker.API.Services.CallCentre;

namespace ProjectTracker.API.Controllers.CallCentre
{
    /// <summary>
    /// Call Centre clients: each agent's own private leads and customers, their ERP customer-code links (claiming a code that
    /// already buys needs a supervisor's approval), reassignment with ownership history, notes and one timeline.
    /// Agents only ever see their own clients; any other id answers 404.
    /// </summary>
    [ApiController]
    [Route("api/call-centre/clients")]
    [Authorize]
    [RequireModule("call_centre")]
    public class CallCentreClientsController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly CallCentreAccess _access;
        private readonly CallCentreSalesService _sales;

        public CallCentreClientsController(ApplicationDbContext db, CallCentreAccess access, CallCentreSalesService sales)
        { _db = db; _access = access; _sales = sales; }

        public class ClientIn
        {
            public string Name { get; set; } = "";
            public string? ContactPerson { get; set; }
            public string? Phone { get; set; }
            public string? Mobile { get; set; }
            public string? Email { get; set; }
            public string? WhatsApp { get; set; }
            public string? Province { get; set; }
            public string? Town { get; set; }
            public string? Company { get; set; }
            public string? Type { get; set; }
            public string? Status { get; set; }
            public string? Source { get; set; }
            public string? Notes { get; set; }
            /// <summary>Supervisors may create a client for another agent.</summary>
            public int? OwnerUserId { get; set; }
        }

        private static string? Clean(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : (s.Trim().Length > max ? s.Trim()[..max] : s.Trim());

        private static void Apply(CallCentreClient c, ClientIn b)
        {
            c.Name = Clean(b.Name, 200) ?? c.Name;
            c.ContactPerson = Clean(b.ContactPerson, 150);
            c.Phone = Clean(b.Phone, 50); c.Mobile = Clean(b.Mobile, 50); c.Email = Clean(b.Email, 200); c.WhatsApp = Clean(b.WhatsApp, 50);
            c.PhoneKey = CallCentreRules.NormalisePhone(c.Phone);
            c.MobileKey = CallCentreRules.NormalisePhone(c.Mobile);
            c.WhatsAppKey = CallCentreRules.NormalisePhone(c.WhatsApp) ?? c.MobileKey;
            c.Province = Clean(b.Province, 50); c.Town = Clean(b.Town, 100);
            var co = CallCentreRules.CanonicalCompany(b.Company);
            c.Company = CallCentreAccess.Companies.Contains(co) ? co : null;
            c.Type = Clean(b.Type, 50);
            c.Source = Clean(b.Source, 20) ?? c.Source;
            c.Notes = string.IsNullOrWhiteSpace(b.Notes) ? c.Notes : b.Notes.Trim();
        }

        private async Task<string?> DuplicateOwnerAsync(CallCentreClient c)
        {
            var keys = new[] { c.PhoneKey, c.MobileKey, c.WhatsAppKey }.Where(k => k != null).Distinct().ToList();
            if (keys.Count == 0) return null;
            var other = await _db.CallCentreClients.AsNoTracking()
                .Where(x => x.Id != c.Id && ((x.PhoneKey != null && keys.Contains(x.PhoneKey)) || (x.MobileKey != null && keys.Contains(x.MobileKey)) || (x.WhatsAppKey != null && keys.Contains(x.WhatsAppKey))))
                .Select(x => new { x.Name, x.OwnerUserId }).FirstOrDefaultAsync();
            if (other == null) return null;
            var names = await _access.UserNamesAsync(new[] { other.OwnerUserId });
            return $"That number already belongs to {other.Name} ({names.GetValueOrDefault(other.OwnerUserId, "another agent")}).";
        }

        private async Task AddActivityAsync(int clientId, string kind, string text)
        {
            var uid = User.GetUserId();
            var name = uid == null ? null : (await _access.UserNamesAsync(new[] { uid.Value })).GetValueOrDefault(uid.Value);
            _db.CallCentreActivities.Add(new CallCentreActivity { ClientId = clientId, UserId = uid, UserName = name, Kind = kind, Text = text, At = CallCentreAccess.NowSast });
        }

        private async Task<(CallCentreViewer v, CallCentreClient? c)> LoadAsync(int id, bool track = false)
        {
            var v = await _access.ForAsync(User);
            var q = track ? _db.CallCentreClients : _db.CallCentreClients.AsNoTracking();
            var c = await q.FirstOrDefaultAsync(x => x.Id == id);
            if (c == null || !ClientAccess.CanSee(v, c.OwnerUserId, c.Company)) return (v, null);
            return (v, c);
        }

        private IQueryable<CallCentreClient> Visible(CallCentreViewer v, int? agentId)
        {
            var q = _db.CallCentreClients.AsNoTracking();
            if (!v.IsSupervisor) return q.Where(c => c.OwnerUserId == v.UserId);
            if (agentId is int a) q = q.Where(c => c.OwnerUserId == a);
            return q;
        }

        [HttpGet]
        public async Task<ActionResult> List([FromQuery] string? q, [FromQuery] string? status, [FromQuery] string? province,
                                             [FromQuery] string? company, [FromQuery] int? agentId)
        {
            var v = await _access.ForAsync(User);
            var query = Visible(v, agentId);
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(province)) query = query.Where(c => c.Province == province);
            if (!string.IsNullOrWhiteSpace(company)) { var co = CallCentreRules.CanonicalCompany(company); query = query.Where(c => c.Company == co); }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var t = q.Trim(); var key = CallCentreRules.NormalisePhone(t);
                query = query.Where(c => c.Name.Contains(t) || (c.ContactPerson != null && c.ContactPerson.Contains(t)) || (c.Email != null && c.Email.Contains(t))
                                         || (c.Town != null && c.Town.Contains(t)) || (key != null && (c.PhoneKey == key || c.MobileKey == key))
                                         || c.Codes.Any(x => x.ErpCode.Contains(t)));
            }
            var rows = await query.OrderByDescending(c => c.LastContactAt ?? c.CreatedAt).Take(2000)
                .Select(c => new
                {
                    c.Id, c.Name, c.ContactPerson, c.Phone, c.Mobile, c.Email, c.WhatsApp, c.Province, c.Town, c.Company, c.Type,
                    c.OwnerUserId, c.Status, c.Source, c.CreatedAt, c.LastContactAt,
                    codes = c.Codes.Where(x => x.Status != CodeStatuses.Rejected).Select(x => new { x.Id, x.Company, x.ErpCode, x.Status }).ToList(),
                }).ToListAsync();
            rows = rows.Where(r => ClientAccess.CanSee(v, r.OwnerUserId, r.Company)).ToList();

            var now = CallCentreAccess.NowSast; var monthStart = new DateTime(now.Year, now.Month, 1);
            var ids = rows.Select(r => r.Id).ToList();
            var sales = ids.Count == 0 ? new Dictionary<int, decimal>() : await _sales.NetSalesByClientAsync(monthStart, monthStart.AddMonths(1), ids);
            var open = await _db.CallCentreFollowUps.AsNoTracking().Where(f => !f.Done && f.ClientId != null && ids.Contains(f.ClientId.Value))
                .GroupBy(f => f.ClientId!.Value).Select(g => new { g.Key, n = g.Count(), next = g.Min(f => f.DueAt) }).ToDictionaryAsync(x => x.Key);
            var names = await _access.UserNamesAsync(rows.Select(r => r.OwnerUserId));
            return Ok(rows.Select(r => new
            {
                r.Id, r.Name, r.ContactPerson, r.Phone, r.Mobile, r.Email, r.WhatsApp, r.Province, r.Town, r.Company, r.Type,
                r.OwnerUserId, ownerName = names.GetValueOrDefault(r.OwnerUserId), r.Status, r.Source, r.CreatedAt, r.LastContactAt, r.codes,
                salesThisMonth = sales.GetValueOrDefault(r.Id),
                openFollowUps = open.TryGetValue(r.Id, out var f) ? f.n : 0,
                nextFollowUp = open.TryGetValue(r.Id, out var f2) ? f2.next : (DateTime?)null,
            }));
        }

        [HttpGet("{id:int}")]
        public async Task<ActionResult> Get(int id)
        {
            var (_, c) = await LoadAsync(id);
            if (c == null) return NotFound();
            var codes = await _db.CallCentreClientCodes.AsNoTracking().Where(x => x.ClientId == id && x.Status != CodeStatuses.Rejected).ToListAsync();
            var names = await _access.UserNamesAsync(new[] { c.OwnerUserId });
            var now = CallCentreAccess.NowSast; var monthStart = new DateTime(now.Year, now.Month, 1);
            var month = await _sales.NetSalesByClientAsync(monthStart, monthStart.AddMonths(1), new[] { id });
            var year = await _sales.NetSalesByClientAsync(new DateTime(now.Year, 1, 1), now.AddDays(1), new[] { id });
            return Ok(new
            {
                client = c, ownerName = names.GetValueOrDefault(c.OwnerUserId),
                codes = codes.Select(x => new { x.Id, x.Company, x.ErpCode, x.Status, x.CreditFrom }),
                salesThisMonth = month.GetValueOrDefault(id), salesThisYear = year.GetValueOrDefault(id),
            });
        }

        [HttpPost]
        public async Task<ActionResult> Create([FromBody] ClientIn body)
        {
            if (string.IsNullOrWhiteSpace(body.Name)) return BadRequest(new { message = "Name is required." });
            var v = await _access.ForAsync(User);
            var owner = v.UserId;
            if (body.OwnerUserId is int o && o != v.UserId)
            {
                if (!v.IsSupervisor || !(await _access.VisibleAgentIdsAsync(v, o)).Contains(o)) return BadRequest(new { message = "You can't create clients for that agent." });
                owner = o;
            }
            var now = CallCentreAccess.NowSast;
            var c = new CallCentreClient { OwnerUserId = owner, CreatedAt = now, Source = "ColdCall" };
            Apply(c, body);
            c.Status = ClientStatuses.All.Contains(body.Status) ? body.Status! : ClientStatuses.Lead;
            if (c.Company != null && !v.Scope.Allows(c.Company)) return BadRequest(new { message = "You don't have access to that company." });
            if (await DuplicateOwnerAsync(c) is string dup) return Conflict(new { message = dup });
            _db.CallCentreClients.Add(c);
            await _db.SaveChangesAsync();
            _db.CallCentreClientOwnerships.Add(new CallCentreClientOwnership { ClientId = c.Id, AgentUserId = owner, From = now.Date });
            await AddActivityAsync(c.Id, "created", $"Added as {c.Status}");
            await _db.SaveChangesAsync();
            return Ok(new { c.Id });
        }

        [HttpPut("{id:int}")]
        public async Task<ActionResult> Update(int id, [FromBody] ClientIn body)
        {
            var (v, c) = await LoadAsync(id, track: true);
            if (c == null) return NotFound();
            var oldStatus = c.Status;
            Apply(c, body);
            if (c.Company != null && !v.Scope.Allows(c.Company)) return BadRequest(new { message = "You don't have access to that company." });
            if (await DuplicateOwnerAsync(c) is string dup) return Conflict(new { message = dup });
            if (body.Status != null && ClientStatuses.All.Contains(body.Status) && body.Status != oldStatus)
            {
                c.Status = body.Status;
                await AddActivityAsync(c.Id, "status", $"{oldStatus} → {c.Status}");
            }
            c.UpdatedAt = CallCentreAccess.NowSast;
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }

        public class TextIn { public string Text { get; set; } = ""; }

        /// <summary>Adds a note to the timeline and counts as contact.</summary>
        [HttpPost("{id:int}/notes")]
        public async Task<ActionResult> AddNote(int id, [FromBody] TextIn body)
        {
            if (string.IsNullOrWhiteSpace(body.Text)) return BadRequest(new { message = "Write something first." });
            var (_, c) = await LoadAsync(id, track: true);
            if (c == null) return NotFound();
            await AddActivityAsync(id, "note", body.Text.Trim());
            c.LastContactAt = CallCentreAccess.NowSast;
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }

        public class ReassignIn { public int AgentUserId { get; set; } }

        [HttpPost("{id:int}/reassign")]
        public async Task<ActionResult> Reassign(int id, [FromBody] ReassignIn body)
        {
            var (v, c) = await LoadAsync(id, track: true);
            if (c == null) return NotFound();
            if (!v.IsSupervisor) return Forbid();
            if (c.OwnerUserId == body.AgentUserId) return Ok(new { ok = true });
            if (!(await _access.VisibleAgentIdsAsync(v, body.AgentUserId)).Contains(body.AgentUserId)) return BadRequest(new { message = "Pick an active agent you supervise." });
            var today = CallCentreAccess.NowSast.Date;
            var open = await _db.CallCentreClientOwnerships.Where(o => o.ClientId == id && o.To == null).ToListAsync();
            foreach (var o in open) o.To = today;
            _db.CallCentreClientOwnerships.Add(new CallCentreClientOwnership { ClientId = id, AgentUserId = body.AgentUserId, From = today });
            var names = await _access.UserNamesAsync(new[] { c.OwnerUserId, body.AgentUserId });
            await AddActivityAsync(id, "reassigned", $"{names.GetValueOrDefault(c.OwnerUserId)} → {names.GetValueOrDefault(body.AgentUserId)}");
            c.OwnerUserId = body.AgentUserId;
            // Open follow-ups move with the client.
            var fus = await _db.CallCentreFollowUps.Where(f => f.ClientId == id && !f.Done).ToListAsync();
            foreach (var f in fus) f.AgentUserId = body.AgentUserId;
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }

        /// <summary>Calls, invoices, notes/status changes and WhatsApp messages for one client, newest first.</summary>
        [HttpGet("{id:int}/timeline")]
        public async Task<ActionResult> Timeline(int id)
        {
            var (_, c) = await LoadAsync(id);
            if (c == null) return NotFound();
            var items = new List<object>();

            var acts = await _db.CallCentreActivities.AsNoTracking().Where(a => a.ClientId == id).OrderByDescending(a => a.At).Take(200).ToListAsync();
            items.AddRange(acts.Select(a => (object)new { kind = a.Kind, at = a.At, text = a.Text, by = a.UserName }));

            var variants = new[] { c.PhoneKey, c.MobileKey, c.WhatsAppKey }.Where(k => k != null).Distinct().SelectMany(k => CallCentreRules.PhoneVariants(k!)).ToList();
            if (variants.Count > 0)
            {
                var calls = await _db.CallRecords.AsNoTracking()
                    .Where(r => (r.CallType == "Inbound" && variants.Contains(r.CallerNumber)) || (r.CallType == "Outbound" && variants.Contains(r.CalleeNumber)))
                    .OrderByDescending(r => r.StartTime).Take(100)
                    .Select(r => new { r.Id, r.StartTime, r.CallType, r.CallStatus, r.TalkTime, r.CallerNumber, r.CalleeNumber, r.AnsweredBy, hasRecording = r.RecordingFile != null && r.RecordingFile != "" })
                    .ToListAsync();
                var callIds = calls.Select(x => x.Id).ToList();
                var tr = await _db.CallTranscripts.AsNoTracking().Where(t => callIds.Contains(t.CallRecordId))
                    .Select(t => new { t.CallRecordId, t.Summary, t.Mood, t.FollowUp, t.Tags }).ToListAsync();
                var trBy = tr.GroupBy(t => t.CallRecordId).ToDictionary(g => g.Key, g => g.First());
                items.AddRange(calls.Select(x => (object)new
                {
                    kind = "call", at = x.StartTime, callId = x.Id, direction = x.CallType, status = x.CallStatus, talkSec = x.TalkTime,
                    extension = x.CallType == "Outbound" ? x.CallerNumber : (x.AnsweredBy ?? x.CalleeNumber), x.hasRecording,
                    summary = trBy.GetValueOrDefault(x.Id)?.Summary, mood = trBy.GetValueOrDefault(x.Id)?.Mood,
                    followUp = trBy.GetValueOrDefault(x.Id)?.FollowUp ?? false, tags = trBy.GetValueOrDefault(x.Id)?.Tags,
                }));
            }

            var codes = await _db.CallCentreClientCodes.AsNoTracking().Where(x => x.ClientId == id && x.Status == CodeStatuses.Linked).ToListAsync();
            if (codes.Count > 0)
            {
                var codeList = codes.Select(x => x.ErpCode).Distinct().ToList();
                var inv = await _db.ImportedInvoices.AsNoTracking().Where(i => codeList.Contains(i.CustomerNumber))
                    .OrderByDescending(i => i.TransactionDate).Take(500)
                    .Select(i => new { i.SourceCompany, i.CustomerNumber, i.TransactionNumber, i.TransactionDate, Net = i.SalesAmount - i.SalesReturns, i.ProductDescription })
                    .ToListAsync();
                var allowed = codes.Select(x => CallCentreRules.LinkKey(x.Company, x.ErpCode)).ToHashSet();
                items.AddRange(inv.Where(i => allowed.Contains(CallCentreRules.LinkKey(i.SourceCompany, i.CustomerNumber)))
                    .GroupBy(i => new { i.SourceCompany, i.TransactionNumber })
                    .Take(60)
                    .Select(g => (object)new
                    {
                        kind = "invoice", at = g.Max(i => i.TransactionDate), company = g.Key.SourceCompany, number = g.Key.TransactionNumber,
                        net = g.Sum(i => i.Net), lines = g.Count(), text = string.Join(", ", g.Select(i => i.ProductDescription).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct().Take(3)),
                    }));
            }

            var wa = await _db.WhatsAppMessages.AsNoTracking()
                .Where(m => _db.WhatsAppConversations.Any(cv => cv.Id == m.ConversationId && cv.ClientId == id))
                .OrderByDescending(m => m.At).Take(100)
                .Select(m => new { m.ConversationId, m.At, m.Direction, m.Type, m.Body, m.SentByName }).ToListAsync();
            items.AddRange(wa.Select(m => (object)new { kind = "whatsapp", at = m.At, conversationId = m.ConversationId, direction = m.Direction, type = m.Type, text = m.Body, by = m.SentByName }));

            return Ok(items.OrderByDescending(i => (DateTime)i.GetType().GetProperty("at")!.GetValue(i)!));
        }

        // ---------------- ERP code links ----------------

        public class CodeIn { public string? Company { get; set; } public string ErpCode { get; set; } = ""; }

        /// <summary>
        /// Link an ERP customer code to this client. A code with private sales in the last 12 months is "Pending" until a
        /// supervisor approves it; otherwise it links at once. Credit only counts from the link/approval date.
        /// </summary>
        [HttpPost("{id:int}/codes")]
        public async Task<ActionResult> AddCode(int id, [FromBody] CodeIn body)
        {
            var (v, c) = await LoadAsync(id);
            if (c == null) return NotFound();
            var code = (body.ErpCode ?? "").Trim().ToUpperInvariant();
            var company = CallCentreRules.CanonicalCompany(body.Company ?? c.Company);
            if (code.Length == 0 || !CallCentreAccess.Companies.Contains(company)) return BadRequest(new { message = "Give the company and the ERP customer code." });

            var sample = await _db.ImportedInvoices.AsNoTracking().Where(i => i.CustomerNumber == code)
                .Select(i => new { i.SourceCompany, i.CustomerName }).Take(50).ToListAsync();
            var name = sample.FirstOrDefault(s => CallCentreRules.CanonicalCompany(s.SourceCompany) == company)?.CustomerName;
            var kind = await _sales.ClassifyAsync(company, code, name);
            if (kind != CustomerKind.Private)
                return BadRequest(new { message = kind == CustomerKind.Government
                    ? $"{code} ({name}) is a government customer, so it can't be credited to an agent. If it is really private, an admin can set its type to Private on Customers."
                    : $"{code} ({name}) is one of our own group companies." });

            var taken = await _db.CallCentreClientCodes.AsNoTracking()
                .Where(x => x.ErpCode == code && x.Company == company && x.Status != CodeStatuses.Rejected)
                .Select(x => new { x.ClientId, x.Status, ClientName = x.Client!.Name, Owner = x.Client.OwnerUserId }).FirstOrDefaultAsync();
            if (taken != null)
            {
                var owner = (await _access.UserNamesAsync(new[] { taken.Owner })).GetValueOrDefault(taken.Owner);
                return Conflict(new { message = taken.ClientId == id ? "Already linked to this client." : $"{code} is already linked to {taken.ClientName} ({owner})." });
            }

            var pending = await _sales.HasRecentPrivateSalesAsync(company, code);
            var now = CallCentreAccess.NowSast;
            var row = new CallCentreClientCode
            {
                ClientId = id, Company = company, ErpCode = code, RequestedByUserId = v.UserId, CreatedAt = now,
                Status = pending ? CodeStatuses.Pending : CodeStatuses.Linked, CreditFrom = pending ? null : now.Date,
            };
            _db.CallCentreClientCodes.Add(row);
            await AddActivityAsync(id, "code", pending ? $"Asked to link {company} {code} (already buying — waiting for a supervisor)" : $"Linked {company} {code}");
            try { await _db.SaveChangesAsync(); }
            catch (DbUpdateException) { return Conflict(new { message = $"{code} was just linked to another client." }); }
            return Ok(new { row.Id, row.Status });
        }

        [HttpDelete("{id:int}/codes/{codeId:int}")]
        public async Task<ActionResult> RemoveCode(int id, int codeId)
        {
            var (_, c) = await LoadAsync(id);
            if (c == null) return NotFound();
            var row = await _db.CallCentreClientCodes.FirstOrDefaultAsync(x => x.Id == codeId && x.ClientId == id);
            if (row == null) return NotFound();
            _db.CallCentreClientCodes.Remove(row);
            await AddActivityAsync(id, "code", $"Unlinked {row.Company} {row.ErpCode}");
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }

        [HttpGet("codes/pending")]
        public async Task<ActionResult> PendingCodes()
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Ok(Array.Empty<object>());
            var rows = await _db.CallCentreClientCodes.AsNoTracking().Where(x => x.Status == CodeStatuses.Pending)
                .Select(x => new { x.Id, x.ClientId, x.Company, x.ErpCode, x.CreatedAt, x.RequestedByUserId, ClientName = x.Client!.Name, x.Client.OwnerUserId, ClientCompany = x.Client.Company })
                .ToListAsync();
            rows = rows.Where(r => ClientAccess.CanSee(v, r.OwnerUserId, r.Company)).ToList();
            var names = await _access.UserNamesAsync(rows.Select(r => r.RequestedByUserId));
            var codes = rows.Select(r => r.ErpCode).Distinct().ToList();
            var since = CallCentreAccess.NowSast.AddMonths(-12);
            var hist = await _db.ImportedInvoices.AsNoTracking().Where(i => codes.Contains(i.CustomerNumber) && i.TransactionDate >= since)
                .Select(i => new { i.SourceCompany, i.CustomerNumber, i.CustomerName, Net = i.SalesAmount - i.SalesReturns }).ToListAsync();
            return Ok(rows.Select(r =>
            {
                var h = hist.Where(i => CallCentreRules.LinkKey(i.SourceCompany, i.CustomerNumber) == CallCentreRules.LinkKey(r.Company, r.ErpCode)).ToList();
                return new { r.Id, r.ClientId, r.ClientName, r.Company, r.ErpCode, r.CreatedAt, requestedBy = names.GetValueOrDefault(r.RequestedByUserId),
                             erpName = h.FirstOrDefault()?.CustomerName, last12Months = h.Sum(i => i.Net) };
            }));
        }

        [HttpPost("codes/{codeId:int}/approve")]
        public Task<ActionResult> Approve(int codeId) => Decide(codeId, true);

        [HttpPost("codes/{codeId:int}/reject")]
        public Task<ActionResult> Reject(int codeId) => Decide(codeId, false);

        private async Task<ActionResult> Decide(int codeId, bool approve)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            var row = await _db.CallCentreClientCodes.Include(x => x.Client).FirstOrDefaultAsync(x => x.Id == codeId);
            if (row == null || row.Client == null || !ClientAccess.CanSee(v, row.Client.OwnerUserId, row.Company)) return NotFound();
            if (row.Status != CodeStatuses.Pending) return BadRequest(new { message = "Already decided." });
            row.Status = approve ? CodeStatuses.Linked : CodeStatuses.Rejected;
            row.ApprovedByUserId = v.UserId;
            row.CreditFrom = approve ? CallCentreAccess.NowSast.Date : null;
            await AddActivityAsync(row.ClientId, "code", approve ? $"Supervisor approved {row.Company} {row.ErpCode}; sales count from today" : $"Supervisor declined {row.Company} {row.ErpCode}");
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }

        /// <summary>
        /// Private ERP customers (invoiced in the last 90 days, not linked to anyone) that look like one of the viewer's clients:
        /// same phone, same email or a very similar name. The agent confirms each link.
        /// </summary>
        [HttpGet("erp-suggestions")]
        public async Task<ActionResult> ErpSuggestions([FromQuery] int? agentId)
        {
            var v = await _access.ForAsync(User);
            var clients = await Visible(v, agentId).Where(c => c.Status != ClientStatuses.DoNotCall)
                .Select(c => new { c.Id, c.Name, c.PhoneKey, c.MobileKey, c.Email, c.Company, c.OwnerUserId }).ToListAsync();
            clients = clients.Where(c => ClientAccess.CanSee(v, c.OwnerUserId, c.Company)).ToList();
            if (clients.Count == 0) return Ok(Array.Empty<object>());

            var since = CallCentreAccess.NowSast.AddDays(-90);
            var lines = await _db.ImportedInvoices.AsNoTracking().Where(i => i.TransactionDate >= since)
                .GroupBy(i => new { i.SourceCompany, i.CustomerNumber })
                .Select(g => new { g.Key.SourceCompany, g.Key.CustomerNumber, Name = g.Max(i => i.CustomerName), Phone = g.Max(i => i.ContactPhone), Email = g.Max(i => i.ContactEmail),
                                   Net = g.Sum(i => i.SalesAmount - i.SalesReturns) })
                .ToListAsync();
            var linked = (await _db.CallCentreClientCodes.AsNoTracking().Where(x => x.Status != CodeStatuses.Rejected).Select(x => new { x.Company, x.ErpCode }).ToListAsync())
                .Select(x => CallCentreRules.LinkKey(x.Company, x.ErpCode)).ToHashSet();
            var results = new List<object>();
            foreach (var l in lines)
            {
                if (linked.Contains(CallCentreRules.LinkKey(l.SourceCompany, l.CustomerNumber))) continue;
                if (await _sales.ClassifyAsync(l.SourceCompany, l.CustomerNumber, l.Name) != CustomerKind.Private) continue;
                var phone = CallCentreRules.NormalisePhone(l.Phone);
                foreach (var c in clients)
                {
                    string? why = null;
                    if (phone != null && (phone == c.PhoneKey || phone == c.MobileKey)) why = "same phone";
                    else if (!string.IsNullOrWhiteSpace(l.Email) && string.Equals(l.Email.Trim(), c.Email?.Trim(), StringComparison.OrdinalIgnoreCase)) why = "same email";
                    else if (CallCentreRules.NameSimilarity(l.Name ?? "", c.Name) >= 0.8) why = "similar name";
                    if (why == null) continue;
                    results.Add(new { clientId = c.Id, clientName = c.Name, company = CallCentreRules.CanonicalCompany(l.SourceCompany), erpCode = l.CustomerNumber, erpName = l.Name, net90 = l.Net, why });
                }
                if (results.Count >= 100) break;
            }
            return Ok(results);
        }

        // ---------------- Import ----------------

        /// <summary>Import leads from Excel/CSV. Columns (any order, header row): Name, Contact, Phone, Mobile, Email, Province, Town, Company, Type.</summary>
        [HttpPost("import")]
        [RequestSizeLimit(10_000_000)]
        public async Task<ActionResult> Import(IFormFile file, [FromForm] int? ownerUserId)
        {
            if (file == null || file.Length == 0) return BadRequest(new { message = "Choose a file." });
            var v = await _access.ForAsync(User);
            var owner = v.UserId;
            if (ownerUserId is int o && o != v.UserId)
            {
                if (!v.IsSupervisor || !(await _access.VisibleAgentIdsAsync(v, o)).Contains(o)) return BadRequest(new { message = "You can't import for that agent." });
                owner = o;
            }

            List<Dictionary<string, string>> rows;
            try { rows = ReadTable(file); }
            catch (Exception ex) { return BadRequest(new { message = "Couldn't read that file: " + ex.Message }); }

            var now = CallCentreAccess.NowSast;
            var addedRows = new List<CallCentreClient>(); var skipped = new List<string>();
            var existingKeys = (await _db.CallCentreClients.AsNoTracking().Select(c => new[] { c.PhoneKey, c.MobileKey }).ToListAsync())
                .SelectMany(k => k).Where(k => k != null).ToHashSet();
            foreach (var r in rows.Take(5000))
            {
                string G(params string[] keys) { foreach (var k in keys) if (r.TryGetValue(k, out var val) && !string.IsNullOrWhiteSpace(val)) return val.Trim(); return ""; }
                var name = G("name", "client", "customer", "business", "practice");
                if (name.Length == 0) continue;
                var c = new CallCentreClient { OwnerUserId = owner, CreatedAt = now, Status = ClientStatuses.Lead, Source = "Import" };
                Apply(c, new ClientIn
                {
                    Name = name, ContactPerson = G("contact", "contactperson", "contact person"), Phone = G("phone", "tel", "telephone"),
                    Mobile = G("mobile", "cell", "cellphone"), Email = G("email", "e-mail"), Province = NormaliseProvince(G("province")),
                    Town = G("town", "city"), Company = G("company") is { Length: > 0 } co ? co : null, Type = G("type"),
                });
                if (c.Company != null && !v.Scope.Allows(c.Company)) c.Company = null;
                var keys = new[] { c.PhoneKey, c.MobileKey }.Where(k => k != null).ToList();
                if (keys.Any(existingKeys.Contains)) { skipped.Add($"{name} (number already on the list)"); continue; }
                foreach (var k in keys) existingKeys.Add(k);
                _db.CallCentreClients.Add(c);
                addedRows.Add(c);
            }
            await _db.SaveChangesAsync();
            foreach (var c in addedRows) _db.CallCentreClientOwnerships.Add(new CallCentreClientOwnership { ClientId = c.Id, AgentUserId = owner, From = now.Date });
            await _db.SaveChangesAsync();
            return Ok(new { added = addedRows.Count, skipped = skipped.Count, skippedNames = skipped.Take(50) });
        }

        private static string? NormaliseProvince(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            var n = new string(p.Where(char.IsLetter).ToArray()).ToUpperInvariant();
            var map = new Dictionary<string, string>
            {
                ["KZN"] = "KwaZulu-Natal", ["GP"] = "Gauteng", ["LP"] = "Limpopo", ["NW"] = "North West", ["FS"] = "Free State",
                ["WC"] = "Western Cape", ["EC"] = "Eastern Cape", ["NC"] = "Northern Cape", ["MP"] = "Mpumalanga",
            };
            if (map.TryGetValue(n, out var m)) return m;
            return CallCentreRules.Provinces.FirstOrDefault(x => new string(x.Where(char.IsLetter).ToArray()).ToUpperInvariant() == n) ?? p.Trim();
        }

        private static List<Dictionary<string, string>> ReadTable(IFormFile file)
        {
            var result = new List<Dictionary<string, string>>();
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (ext is ".xlsx" or ".xlsm")
            {
                using var s = file.OpenReadStream();
                using var wb = new XLWorkbook(s);
                var ws = wb.Worksheets.First();
                var used = ws.RangeUsed();
                if (used == null) return result;
                var headers = used.FirstRow().Cells().Select(c => c.GetString().Trim().ToLowerInvariant()).ToList();
                foreach (var row in used.RowsUsed().Skip(1))
                {
                    var d = new Dictionary<string, string>();
                    for (var i = 0; i < headers.Count; i++) d[headers[i]] = row.Cell(i + 1).GetFormattedString();
                    result.Add(d);
                }
                return result;
            }
            using var reader = new StreamReader(file.OpenReadStream());
            var lines = new List<List<string>>();
            string? line;
            while ((line = reader.ReadLine()) != null) if (line.Trim().Length > 0) lines.Add(SplitCsv(line));
            if (lines.Count == 0) return result;
            var h = lines[0].Select(x => x.Trim().ToLowerInvariant()).ToList();
            foreach (var l in lines.Skip(1))
            {
                var d = new Dictionary<string, string>();
                for (var i = 0; i < h.Count && i < l.Count; i++) d[h[i]] = l[i];
                result.Add(d);
            }
            return result;
        }

        private static List<string> SplitCsv(string line)
        {
            var sep = line.Count(ch => ch == ';') > line.Count(ch => ch == ',') ? ';' : ',';
            var res = new List<string>(); var cur = new System.Text.StringBuilder(); var q = false;
            for (var i = 0; i < line.Length; i++)
            {
                var ch = line[i];
                if (ch == '"') { if (q && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; } else q = !q; }
                else if (ch == sep && !q) { res.Add(cur.ToString()); cur.Clear(); }
                else cur.Append(ch);
            }
            res.Add(cur.ToString());
            return res;
        }
    }
}
