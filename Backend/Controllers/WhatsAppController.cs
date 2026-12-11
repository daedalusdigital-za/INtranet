using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Hubs;
using ProjectTracker.API.Models.WhatsApp;
using ProjectTracker.API.Services.CallCentre;
using ProjectTracker.API.Services.WhatsApp;

namespace ProjectTracker.API.Controllers
{
    /// <summary>
    /// Meta's webhook for the shared WhatsApp Business number. GET = Meta's verification handshake (verify token);
    /// POST = incoming messages and delivery statuses, accepted only with a valid X-Hub-Signature-256 (App Secret).
    /// New chats from a number that belongs to a Call Centre client go to that client's agent; others land in Unassigned.
    /// </summary>
    [ApiController]
    [Route("api/whatsapp/webhook")]
    [AllowAnonymous]
    public class WhatsAppWebhookController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly WhatsAppClient _wa;
        private readonly IHubContext<CallCentreHub> _hub;
        private readonly ILogger<WhatsAppWebhookController> _log;

        public WhatsAppWebhookController(ApplicationDbContext db, WhatsAppClient wa, IHubContext<CallCentreHub> hub, ILogger<WhatsAppWebhookController> log)
        { _db = db; _wa = wa; _hub = hub; _log = log; }

        [HttpGet]
        public ActionResult Verify([FromQuery(Name = "hub.mode")] string? mode, [FromQuery(Name = "hub.verify_token")] string? token,
                                   [FromQuery(Name = "hub.challenge")] string? challenge)
        {
            if (mode == "subscribe" && _wa.VerifyToken != null && token != null
                && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(token), System.Text.Encoding.UTF8.GetBytes(_wa.VerifyToken)))
                return Content(challenge ?? "", "text/plain");
            return Unauthorized();
        }

        [HttpPost]
        [RequestSizeLimit(2_000_000)]
        public async Task<ActionResult> Receive(CancellationToken ct)
        {
            byte[] body;
            using (var ms = new MemoryStream()) { await Request.Body.CopyToAsync(ms, ct); body = ms.ToArray(); }
            if (!WhatsAppSignature.IsValid(_wa.AppSecret ?? "", body, Request.Headers["X-Hub-Signature-256"].FirstOrDefault()))
            {
                _log.LogWarning("WhatsApp webhook rejected: bad or missing signature");
                return Unauthorized();
            }
            var hook = WhatsAppWebhookParser.Parse(System.Text.Encoding.UTF8.GetString(body));
            var touched = new HashSet<int>();

            foreach (var m in hook.Messages)
            {
                if (await _db.WhatsAppMessages.AnyAsync(x => x.WaMessageId == m.WaMessageId, ct)) continue;
                var conv = await _db.WhatsAppConversations.FirstOrDefaultAsync(c => c.CustomerNumber == m.From, ct);
                if (conv == null)
                {
                    conv = new WhatsAppConversation { CustomerNumber = m.From, CreatedAt = CallCentreAccess.NowSast };
                    var key = CallCentreRules.NormalisePhone(m.From);
                    var client = key == null ? null : await _db.CallCentreClients.AsNoTracking()
                        .Where(c => c.WhatsAppKey == key || c.MobileKey == key || c.PhoneKey == key).Select(c => new { c.Id, c.OwnerUserId }).FirstOrDefaultAsync(ct);
                    if (client != null) { conv.ClientId = client.Id; conv.AssignedUserId = client.OwnerUserId; }
                    _db.WhatsAppConversations.Add(conv);
                }
                conv.CustomerName = m.Name ?? conv.CustomerName;
                conv.LastMessageAt = m.AtSast; conv.LastInboundAt = m.AtSast;
                conv.LastPreview = (m.Body ?? $"[{m.Type}]") is var pv && pv.Length > 300 ? pv[..300] : pv;
                conv.UnreadCount += 1; conv.Status = "open";
                var msg = new WhatsAppMessage
                {
                    Direction = "in", WaMessageId = m.WaMessageId, Type = m.Type, Body = m.Body, MediaId = m.MediaId, MediaMime = m.MediaMime,
                    MediaFileName = m.FileName, Status = "received", At = m.AtSast,
                };
                if (m.MediaId != null)
                {
                    try
                    {
                        var (bytes, mime) = await _wa.DownloadMediaAsync(m.MediaId, ct);
                        if (bytes != null && bytes.Length <= 16_000_000) { msg.MediaData = bytes; msg.MediaMime = mime ?? msg.MediaMime; }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogInformation(ex, "WhatsApp media {Id} not downloaded yet", m.MediaId); }
                }
                await _db.SaveChangesAsync(ct);
                msg.ConversationId = conv.Id;
                _db.WhatsAppMessages.Add(msg);
                await _db.SaveChangesAsync(ct);
                touched.Add(conv.Id);
            }

            foreach (var s in hook.Statuses)
            {
                var msg = await _db.WhatsAppMessages.FirstOrDefaultAsync(x => x.WaMessageId == s.WaMessageId, ct);
                if (msg == null) continue;
                var rank = new Dictionary<string, int> { ["sent"] = 1, ["delivered"] = 2, ["read"] = 3, ["failed"] = 4 };
                if (rank.GetValueOrDefault(s.Status) >= rank.GetValueOrDefault(msg.Status)) { msg.Status = s.Status; msg.Error = s.Error ?? msg.Error; }
                touched.Add(msg.ConversationId);
            }
            await _db.SaveChangesAsync(ct);

            foreach (var id in touched)
                await _hub.Clients.Group(CallCentreHub.Group).SendAsync("wa", new { conversationId = id }, ct);
            return Ok();
        }
    }

    /// <summary>
    /// The shared WhatsApp inbox in the Call Centre. Agents see the Unassigned pool and chats assigned to them; supervisors see
    /// all. Free-text replies only inside Meta's 24-hour window after the customer's last message; otherwise an approved template.
    /// </summary>
    [ApiController]
    [Route("api/whatsapp")]
    [Authorize]
    [RequireModule("call_centre")]
    public class WhatsAppInboxController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly CallCentreAccess _access;
        private readonly WhatsAppClient _wa;
        private readonly IHubContext<CallCentreHub> _hub;

        public WhatsAppInboxController(ApplicationDbContext db, CallCentreAccess access, WhatsAppClient wa, IHubContext<CallCentreHub> hub)
        { _db = db; _access = access; _wa = wa; _hub = hub; }

        private static bool CanSee(CallCentreViewer v, WhatsAppConversation c) => v.IsSupervisor || c.AssignedUserId == null || c.AssignedUserId == v.UserId;
        private static bool CanReply(CallCentreViewer v, WhatsAppConversation c) => v.IsSupervisor || c.AssignedUserId == v.UserId;

        [HttpGet("status")]
        public async Task<ActionResult> Status()
        {
            var v = await _access.ForAsync(User);
            return Ok(new
            {
                configured = _wa.Missing().Count == 0, canSend = _wa.CanSend,
                missing = v.IsSupervisor ? _wa.Missing() : new List<string>(),
                webhookPath = "/api/whatsapp/webhook",
                conversations = await _db.WhatsAppConversations.CountAsync(),
            });
        }

        [HttpGet("conversations")]
        public async Task<ActionResult> Conversations([FromQuery] string filter = "mine", [FromQuery] string? q = null, [FromQuery] bool closed = false)
        {
            var v = await _access.ForAsync(User);
            var query = _db.WhatsAppConversations.AsNoTracking().Where(c => closed ? c.Status == "closed" : c.Status != "closed");
            query = filter switch
            {
                "unassigned" => query.Where(c => c.AssignedUserId == null),
                "all" when v.IsSupervisor => query,
                "all" => query.Where(c => c.AssignedUserId == null || c.AssignedUserId == v.UserId),
                _ => query.Where(c => c.AssignedUserId == v.UserId),
            };
            if (!string.IsNullOrWhiteSpace(q)) { var t = q.Trim(); query = query.Where(c => c.CustomerNumber.Contains(t) || (c.CustomerName != null && c.CustomerName.Contains(t)) || (c.LastPreview != null && c.LastPreview.Contains(t))); }
            var rows = await query.OrderByDescending(c => c.LastMessageAt).Take(300).ToListAsync();
            var names = await _access.UserNamesAsync(rows.Where(r => r.AssignedUserId != null).Select(r => r.AssignedUserId!.Value));
            var clientIds = rows.Where(r => r.ClientId != null).Select(r => r.ClientId!.Value).ToList();
            var clients = await _db.CallCentreClients.AsNoTracking().Where(c => clientIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name);
            var now = CallCentreAccess.NowSast;
            var unassigned = await _db.WhatsAppConversations.CountAsync(c => c.AssignedUserId == null && c.Status != "closed");
            return Ok(new
            {
                unassigned,
                conversations = rows.Select(c => new
                {
                    c.Id, c.CustomerNumber, c.CustomerName, c.ClientId, clientName = c.ClientId is int ci ? clients.GetValueOrDefault(ci) : null,
                    c.AssignedUserId, assignedName = c.AssignedUserId is int a ? names.GetValueOrDefault(a) : null,
                    c.LastMessageAt, c.LastPreview, c.UnreadCount, c.Status,
                    windowOpen = c.LastInboundAt != null && now - c.LastInboundAt.Value < TimeSpan.FromHours(24),
                }),
            });
        }

        [HttpGet("conversations/{id:int}/messages")]
        public async Task<ActionResult> Messages(int id)
        {
            var v = await _access.ForAsync(User);
            var c = await _db.WhatsAppConversations.FirstOrDefaultAsync(x => x.Id == id);
            if (c == null || !CanSee(v, c)) return NotFound();
            var msgs = await _db.WhatsAppMessages.AsNoTracking().Where(m => m.ConversationId == id).OrderBy(m => m.At).Take(1000)
                .Select(m => new { m.Id, m.Direction, m.Type, m.Body, m.MediaMime, m.MediaFileName, hasMedia = m.MediaId != null, m.Status, m.Error, m.SentByName, m.At })
                .ToListAsync();
            if (c.UnreadCount > 0 && (c.AssignedUserId == v.UserId || (c.AssignedUserId == null && !v.IsSupervisor)))
            {
                c.UnreadCount = 0; await _db.SaveChangesAsync();
                var lastIn = await _db.WhatsAppMessages.AsNoTracking().Where(m => m.ConversationId == id && m.Direction == "in").OrderByDescending(m => m.At).Select(m => m.WaMessageId).FirstOrDefaultAsync();
                if (lastIn != null) _ = _wa.MarkReadAsync(lastIn, CancellationToken.None);
            }
            var now = CallCentreAccess.NowSast;
            return Ok(new
            {
                conversation = new { c.Id, c.CustomerNumber, c.CustomerName, c.ClientId, c.AssignedUserId, c.Status,
                                     windowOpen = c.LastInboundAt != null && now - c.LastInboundAt.Value < TimeSpan.FromHours(24),
                                     windowEndsAt = c.LastInboundAt?.AddHours(24), canReply = CanReply(v, c) },
                messages = msgs,
            });
        }

        [HttpGet("media/{messageId:long}")]
        public async Task<ActionResult> Media(long messageId, CancellationToken ct)
        {
            var v = await _access.ForAsync(User);
            var m = await _db.WhatsAppMessages.FirstOrDefaultAsync(x => x.Id == messageId, ct);
            if (m?.MediaId == null) return NotFound();
            var c = await _db.WhatsAppConversations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == m.ConversationId, ct);
            if (c == null || !CanSee(v, c)) return NotFound();
            if (m.MediaData == null)
            {
                var (bytes, mime) = await _wa.DownloadMediaAsync(m.MediaId, ct);
                if (bytes == null) return NotFound(new { message = "WhatsApp no longer has this file." });
                m.MediaData = bytes; m.MediaMime = mime ?? m.MediaMime;
                await _db.SaveChangesAsync(ct);
            }
            return File(m.MediaData, m.MediaMime ?? "application/octet-stream", m.MediaFileName);
        }

        private async Task NotifyAsync(int id) => await _hub.Clients.Group(CallCentreHub.Group).SendAsync("wa", new { conversationId = id });

        [HttpPost("conversations/{id:int}/claim")]
        public async Task<ActionResult> Claim(int id)
        {
            var v = await _access.ForAsync(User);
            var c = await _db.WhatsAppConversations.FirstOrDefaultAsync(x => x.Id == id);
            if (c == null || !CanSee(v, c)) return NotFound();
            if (c.AssignedUserId != null && c.AssignedUserId != v.UserId) return Conflict(new { message = "Someone else already took this chat." });
            c.AssignedUserId = v.UserId;
            await _db.SaveChangesAsync(); await NotifyAsync(id);
            return Ok(new { ok = true });
        }

        public class AssignIn { public int? UserId { get; set; } }

        [HttpPost("conversations/{id:int}/assign")]
        public async Task<ActionResult> Assign(int id, [FromBody] AssignIn body)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            var c = await _db.WhatsAppConversations.FirstOrDefaultAsync(x => x.Id == id);
            if (c == null) return NotFound();
            if (body.UserId is int u && !(await _access.VisibleAgentIdsAsync(v, u)).Contains(u)) return BadRequest(new { message = "Pick an active agent." });
            c.AssignedUserId = body.UserId;
            await _db.SaveChangesAsync(); await NotifyAsync(id);
            return Ok(new { ok = true });
        }

        public class LinkIn { public int? ClientId { get; set; } }

        [HttpPost("conversations/{id:int}/link")]
        public async Task<ActionResult> Link(int id, [FromBody] LinkIn body)
        {
            var v = await _access.ForAsync(User);
            var c = await _db.WhatsAppConversations.FirstOrDefaultAsync(x => x.Id == id);
            if (c == null || !CanReply(v, c)) return NotFound();
            if (body.ClientId is int cid)
            {
                var cl = await _db.CallCentreClients.FirstOrDefaultAsync(x => x.Id == cid);
                if (cl == null || !ClientAccess.CanSee(v, cl.OwnerUserId, cl.Company)) return NotFound();
                if (string.IsNullOrWhiteSpace(cl.WhatsApp)) { cl.WhatsApp = "+" + c.CustomerNumber; cl.WhatsAppKey = CallCentreRules.NormalisePhone(cl.WhatsApp); }
            }
            c.ClientId = body.ClientId;
            await _db.SaveChangesAsync(); await NotifyAsync(id);
            return Ok(new { ok = true });
        }

        public class StatusIn { public string Status { get; set; } = "open"; }

        [HttpPost("conversations/{id:int}/status")]
        public async Task<ActionResult> SetStatus(int id, [FromBody] StatusIn body)
        {
            var v = await _access.ForAsync(User);
            var c = await _db.WhatsAppConversations.FirstOrDefaultAsync(x => x.Id == id);
            if (c == null || !CanReply(v, c)) return NotFound();
            c.Status = body.Status == "closed" ? "closed" : "open";
            await _db.SaveChangesAsync(); await NotifyAsync(id);
            return Ok(new { ok = true });
        }

        public class SendIn { public string Text { get; set; } = ""; }

        [HttpPost("conversations/{id:int}/send")]
        public async Task<ActionResult> Send(int id, [FromBody] SendIn body, CancellationToken ct)
        {
            var v = await _access.ForAsync(User);
            var c = await _db.WhatsAppConversations.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c == null || !CanSee(v, c)) return NotFound();
            if (c.AssignedUserId == null) c.AssignedUserId = v.UserId; // replying claims an unassigned chat
            else if (!CanReply(v, c)) return NotFound();
            var text = (body.Text ?? "").Trim();
            if (text.Length == 0 || text.Length > 4096) return BadRequest(new { message = "Messages must be 1–4096 characters." });
            if (c.LastInboundAt == null || CallCentreAccess.NowSast - c.LastInboundAt.Value >= TimeSpan.FromHours(24))
                return BadRequest(new { code = "outside24h", message = "It's more than 24 hours since the customer's last message, so WhatsApp only allows an approved template." });
            var res = await _wa.SendTextAsync(c.CustomerNumber, text, ct);
            return await RecordOutAsync(v, c, "text", text, res);
        }

        public class TemplateIn { public string Name { get; set; } = ""; public string Language { get; set; } = "en"; public List<string>? Params { get; set; } }

        [HttpPost("conversations/{id:int}/template")]
        public async Task<ActionResult> SendTemplate(int id, [FromBody] TemplateIn body, CancellationToken ct)
        {
            var v = await _access.ForAsync(User);
            var c = await _db.WhatsAppConversations.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c == null || !CanSee(v, c)) return NotFound();
            if (c.AssignedUserId == null) c.AssignedUserId = v.UserId;
            else if (!CanReply(v, c)) return NotFound();
            var p = body.Params ?? new();
            var res = await _wa.SendTemplateAsync(c.CustomerNumber, body.Name, body.Language, p, ct);
            return await RecordOutAsync(v, c, "template", $"[Template {body.Name}] {string.Join(" · ", p)}".Trim(), res);
        }

        /// <summary>Start a new chat with a client (template only — WhatsApp doesn't allow free text first).</summary>
        public class StartIn { public int ClientId { get; set; } public string Name { get; set; } = ""; public string Language { get; set; } = "en"; public List<string>? Params { get; set; } }

        [HttpPost("start")]
        public async Task<ActionResult> Start([FromBody] StartIn body, CancellationToken ct)
        {
            var v = await _access.ForAsync(User);
            var cl = await _db.CallCentreClients.AsNoTracking().FirstOrDefaultAsync(x => x.Id == body.ClientId, ct);
            if (cl == null || !ClientAccess.CanSee(v, cl.OwnerUserId, cl.Company)) return NotFound();
            var number = cl.WhatsAppKey ?? cl.MobileKey;
            if (number == null) return BadRequest(new { message = "This client has no WhatsApp or mobile number." });
            var c = await _db.WhatsAppConversations.FirstOrDefaultAsync(x => x.CustomerNumber == number, ct);
            if (c == null)
            {
                c = new WhatsAppConversation { CustomerNumber = number, CustomerName = cl.Name, ClientId = cl.Id, AssignedUserId = cl.OwnerUserId, CreatedAt = CallCentreAccess.NowSast };
                _db.WhatsAppConversations.Add(c);
                await _db.SaveChangesAsync(ct);
            }
            else if (!CanReply(v, c) && c.AssignedUserId != null) return Conflict(new { message = "This number's chat belongs to another agent." });
            else
            {
                c.AssignedUserId ??= v.UserId;   // starting the chat claims a pooled one
                c.ClientId ??= cl.Id;
            }
            var p = body.Params ?? new();
            var res = await _wa.SendTemplateAsync(number, body.Name, body.Language, p, ct);
            var result = await RecordOutAsync(v, c, "template", $"[Template {body.Name}] {string.Join(" · ", p)}".Trim(), res);
            return result is OkObjectResult ? Ok(new { conversationId = c.Id }) : result;
        }

        private async Task<ActionResult> RecordOutAsync(CallCentreViewer v, WhatsAppConversation c, string type, string text, WaSendResult res)
        {
            var who = (await _access.UserNamesAsync(new[] { v.UserId })).GetValueOrDefault(v.UserId);
            var now = CallCentreAccess.NowSast;
            _db.WhatsAppMessages.Add(new WhatsAppMessage
            {
                ConversationId = c.Id, Direction = "out", Type = type, Body = text, WaMessageId = res.WaMessageId,
                Status = res.Ok ? "sent" : "failed", Error = res.Error, SentByUserId = v.UserId, SentByName = who, At = now,
            });
            c.LastMessageAt = now; c.LastPreview = text.Length > 300 ? text[..300] : text; c.Status = "open";
            if (c.ClientId is int cid)
            {
                var cl = await _db.CallCentreClients.FirstOrDefaultAsync(x => x.Id == cid);
                if (cl != null) cl.LastContactAt = now;
            }
            await _db.SaveChangesAsync();
            await NotifyAsync(c.Id);
            return res.Ok ? Ok(new { ok = true }) : BadRequest(new { message = res.Error ?? "WhatsApp didn't accept the message." });
        }

        [HttpGet("templates")]
        public async Task<ActionResult> Templates(CancellationToken ct) => Ok(await _wa.TemplatesAsync(ct));
    }
}
