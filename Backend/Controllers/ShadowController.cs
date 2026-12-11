using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Welly;
using ProjectTracker.API.Services;
using ProjectTracker.API.Services.Welly;

namespace ProjectTracker.API.Controllers
{
    /// <summary>
    /// Welly Shadow: capture how chosen staff use the intranet, and let Welly group the steps into named tasks that
    /// can become a recorded task or a flow. Admins and directors choose who is shadowed and see the results; the
    /// capture endpoints only store anything for a person an admin has turned on. Typed values are never stored.
    /// </summary>
    [Authorize]
    [ApiController]
    [Route("api/welly/shadow")]
    public class ShadowController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly ISystemMapService _map;
        private readonly ShadowGrouper _grouper;
        private readonly ILogger<ShadowController> _log;
        private int Uid => User.GetUserId() ?? 0;
        private bool CanManage => User.IsAdmin() || User.IsInRole(AppRoles.Director);

        private readonly IServiceScopeFactory _scopes;
        public ShadowController(ApplicationDbContext db, ISystemMapService map, ShadowGrouper grouper, ILogger<ShadowController> log, IServiceScopeFactory scopes) { _db = db; _map = map; _grouper = grouper; _log = log; _scopes = scopes; }

        // Never store a value that looks like a secret, even though the client already drops values.
        private static readonly Regex Sensitive = new(@"pass(word|code)?|\bpin\b|otp|one.?time|cvv|cvc|card.?(no|num)|secret|token|api.?key|iban|account.?(no|num)|id.?number",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly HashSet<string> Kinds = new() { "navigate", "click", "fill", "select", "check" };

        // ── Silent capture (the shadowed person's browser) ──────────────────────────

        /// <summary>Is the caller being shadowed right now? The capture script asks this on load; it reveals nothing else.</summary>
        [HttpGet("status")]
        public async Task<IActionResult> Status()
        {
            var on = await _db.ShadowSubjects.AsNoTracking().AnyAsync(s => s.UserId == Uid && s.Enabled);
            return Ok(new { on });
        }

        public class EventIn
        {
            public string? SessionKey { get; set; }
            public int Seq { get; set; }
            public string? Kind { get; set; }
            public string? Label { get; set; }
            public string? Route { get; set; }
            public JsonElement? Target { get; set; }
        }
        public class EventsBatch { public List<EventIn> Events { get; set; } = new(); }

        /// <summary>Store a batch of events — only for a person an admin has turned on; ignored otherwise.</summary>
        [HttpPost("events")]
        public async Task<IActionResult> Ingest([FromBody] EventsBatch body)
        {
            var subject = await _db.ShadowSubjects.FirstOrDefaultAsync(s => s.UserId == Uid && s.Enabled);
            if (subject == null) return Ok(new { stored = 0 });   // not shadowed: silently accept and drop
            var me = await _db.Users.AsNoTracking().Where(u => u.UserId == Uid).Select(u => u.Name + " " + u.Surname).FirstOrDefaultAsync();
            var now = DateTime.UtcNow; var stored = 0;
            foreach (var e in body.Events.Take(500))
            {
                var kind = (e.Kind ?? "").Trim().ToLowerInvariant();
                if (!Kinds.Contains(kind) || string.IsNullOrWhiteSpace(e.SessionKey)) continue;
                var label = Clip(e.Label, 200);
                if (Sensitive.IsMatch(label)) label = "(private field)";
                var route = Clip(e.Route, 200);
                _db.ShadowEvents.Add(new ShadowEvent
                {
                    UserId = Uid, UserName = me, SessionKey = Clip(e.SessionKey, 40)!, Seq = e.Seq, Kind = kind,
                    Label = label ?? "", Route = route, Module = route == null ? null : _map.MatchPage(route)?.Module,
                    TargetJson = CleanTarget(e.Target), At = now
                });
                stored++;
            }
            if (stored > 0) { subject.LastEventAt = now; await _db.SaveChangesAsync(); }
            return Ok(new { stored });
        }

        private static string? CleanTarget(JsonElement? t)
        {
            if (t is not JsonElement el || el.ValueKind != JsonValueKind.Object) return null;
            // keep only the clues that find a control again — never a typed value
            var o = new JsonObject();
            foreach (var k in new[] { "welly", "id", "aria", "name", "label", "text", "role", "tag", "placeholder", "css" })
                if (el.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String)
                {
                    var s = v.GetString();
                    if (!string.IsNullOrWhiteSpace(s) && !Sensitive.IsMatch(s)) o[k] = Clip(s, 120);
                }
            return o.Count == 0 ? null : o.ToJsonString();
        }
        private static string? Clip(string? s, int n) => string.IsNullOrEmpty(s) ? s : (s.Length > n ? s[..n] : s);

        // ── Admin: who is shadowed ───────────────────────────────────────────────────

        [HttpGet("subjects")]
        public async Task<IActionResult> Subjects()
        {
            if (!CanManage) return Forbid();
            var subs = await _db.ShadowSubjects.AsNoTracking().ToDictionaryAsync(s => s.UserId);
            var counts = await _db.ShadowEvents.AsNoTracking().GroupBy(e => e.UserId).Select(g => new { g.Key, n = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.n);
            var users = await _db.Users.AsNoTracking().Where(u => u.IsActive)
                .Select(u => new { u.UserId, name = u.Name + " " + u.Surname, u.Role, u.Title, dept = u.Department!.Name }).OrderBy(u => u.name).ToListAsync();
            return Ok(users.Select(u =>
            {
                subs.TryGetValue(u.UserId, out var s);
                return new { u.UserId, u.name, u.Role, u.Title, u.dept, on = s?.Enabled ?? false, note = s?.Note, lastEventAt = s?.LastEventAt, events = counts.GetValueOrDefault(u.UserId) };
            }));
        }

        public class SubjectIn { public bool Enabled { get; set; } public string? Note { get; set; } }

        [HttpPut("subjects/{userId:int}")]
        public async Task<IActionResult> SetSubject(int userId, [FromBody] SubjectIn req)
        {
            if (!CanManage) return Forbid();
            if (!await _db.Users.AnyAsync(u => u.UserId == userId && u.IsActive)) return NotFound();
            var s = await _db.ShadowSubjects.FirstOrDefaultAsync(x => x.UserId == userId);
            var me = await _db.Users.AsNoTracking().Where(u => u.UserId == Uid).Select(u => u.Name + " " + u.Surname).FirstOrDefaultAsync();
            if (s == null) { s = new ShadowSubject { UserId = userId, AddedByUserId = Uid, AddedByName = me }; _db.ShadowSubjects.Add(s); }
            s.Enabled = req.Enabled; s.Note = Clip(req.Note, 300); s.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return Ok(new { s.UserId, on = s.Enabled, s.Note });
        }

        // ── Admin: Welly groups events into named tasks ──────────────────────────────

        /// <summary>Overview for the Cortex Shadow page: who's on, how much is captured, and the categories found.</summary>
        [HttpGet("overview")]
        public async Task<IActionResult> Overview()
        {
            if (!CanManage) return Forbid();
            var now = DateTime.UtcNow;
            var segs = await _db.ShadowSegments.AsNoTracking().Where(s => s.Status != "dismissed")
                .GroupBy(s => s.Category).Select(g => new { category = g.Key, count = g.Count() }).ToListAsync();
            return Ok(new
            {
                watching = await _db.ShadowSubjects.CountAsync(s => s.Enabled),
                events = await _db.ShadowEvents.CountAsync(),
                ungrouped = await _db.ShadowEvents.CountAsync(e => e.SegmentId == null),
                newSegments = await _db.ShadowSegments.CountAsync(s => s.Status == "new"),
                suggested = await _db.ShadowSegments.CountAsync(s => s.Status == "suggested"),
                skipped = await _db.ShadowSegments.CountAsync(s => s.Status == "skipped"),
                madeTasks = await _db.ShadowSegments.CountAsync(s => s.Status == "made_task"),
                oldestEvent = await _db.ShadowEvents.OrderBy(e => e.At).Select(e => (DateTime?)e.At).FirstOrDefaultAsync(),
                categories = ShadowGrouper.Categories.Select(c => new { key = c.Key, label = c.Label, count = segs.FirstOrDefault(s => s.category == c.Key)?.count ?? 0 })
            });
        }

        /// <summary>Group new activity now (it also happens by itself every hour). A run still in progress waits until it goes quiet.</summary>
        [HttpPost("categorize")]
        public async Task<IActionResult> Categorize()
        {
            if (!CanManage) return Forbid();
            var made = await _grouper.GroupAsync();
            return Ok(new { created = made });
        }

        // ── Welly › Analyse: which grouped tasks are real workflows ───────────────────

        /// <summary>
        /// Start Welly's analysis of every task still to review (it runs in the background: several AI calls).
        /// Real workflows become "suggested" drafts with a name, the workflow they follow, why, and the steps to keep;
        /// repeats are merged under one; the rest are "skipped" with a reason. Raw steps are not changed.
        /// </summary>
        [HttpPost("analyze")]
        public async Task<IActionResult> Analyze()
        {
            if (!CanManage) return Forbid();
            var cfg = HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            if (string.IsNullOrWhiteSpace(cfg["Claude:ApiKey"]))
                return BadRequest(new { message = "Welly can't analyse yet: no Claude API key is configured on the server (Claude:ApiKey). Add it to the backend settings and restart." });
            var me = await _db.Users.AsNoTracking().Where(u => u.UserId == Uid).Select(u => u.Name + " " + u.Surname).FirstOrDefaultAsync();
            if (!ShadowAnalyzer.TryStart(me)) return Ok(ShadowAnalyzer.State);
            _ = Task.Run(async () =>
            {
                using var scope = _scopes.CreateScope();
                var sp = scope.ServiceProvider;
                var analyzer = new ShadowAnalyzer(sp.GetRequiredService<ApplicationDbContext>(), sp.GetRequiredService<ProjectTracker.API.Services.AI.IAiModelRouter>(),
                    sp.GetRequiredService<ILoggerFactory>().CreateLogger<ShadowAnalyzer>());
                await analyzer.RunAsync();
            });
            return Ok(ShadowAnalyzer.State);
        }

        /// <summary>Progress of the analysis (poll while Running).</summary>
        [HttpGet("analyze")]
        public IActionResult AnalyzeStatus() => CanManage ? Ok(ShadowAnalyzer.State) : Forbid();

        /// <summary>The candidate tasks Welly grouped, newest first. Filter by status or category.</summary>
        [HttpGet("segments")]
        public async Task<IActionResult> Segments([FromQuery] string? status = "new", [FromQuery] string? category = null, [FromQuery] int? userId = null)
        {
            if (!CanManage) return Forbid();
            var q = _db.ShadowSegments.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(status) && status != "all") q = q.Where(s => s.Status == status);
            else q = q.Where(s => s.Status != "dismissed");
            if (!string.IsNullOrWhiteSpace(category)) q = q.Where(s => s.Category == category);
            if (userId is int u) q = q.Where(s => s.UserId == u);
            var rows = await q.OrderByDescending(s => s.EndedAt).Take(200).ToListAsync();
            return Ok(rows.Select(Dto));
        }

        [HttpGet("segments/{id:long}")]
        public async Task<IActionResult> Segment(long id)
        {
            if (!CanManage) return Forbid();
            var s = await _db.ShadowSegments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            return s == null ? NotFound() : Ok(new { s.Id, s.Title, s.Category, s.Module, s.UserName, s.StepCount, s.StartedAt, s.EndedAt, s.Status, s.RecordedTaskId, steps = JsonNode.Parse(s.StepsJson), welly = Welly(s) });
        }

        public class SegmentPatch { public string? Title { get; set; } public string? Category { get; set; } public string? Status { get; set; } }
        /// <summary>Make-task body: the reviewed name, description, who can run it, and the edited steps (optional).</summary>
        public class MakeTaskIn : SegmentPatch { public string? Description { get; set; } public string? Visibility { get; set; } public JsonElement? Steps { get; set; } }

        [HttpPut("segments/{id:long}")]
        public async Task<IActionResult> PatchSegment(long id, [FromBody] SegmentPatch req)
        {
            if (!CanManage) return Forbid();
            var s = await _db.ShadowSegments.FirstOrDefaultAsync(x => x.Id == id);
            if (s == null) return NotFound();
            if (!string.IsNullOrWhiteSpace(req.Title)) s.Title = Clip(req.Title, 150)!;
            if (!string.IsNullOrWhiteSpace(req.Category) && ShadowGrouper.Categories.Any(c => c.Key == req.Category)) s.Category = req.Category!;
            if (req.Status is "new" or "kept" or "dismissed" or "suggested") s.Status = req.Status;
            s.UpdatedAt = DateTime.UtcNow; s.UpdatedByUserId = Uid;
            await _db.SaveChangesAsync();
            return Ok(Dto(s));
        }

        /// <summary>Turn a grouped task into a recorded task Welly can walk through (or an agent can run later).</summary>
        [HttpPost("segments/{id:long}/make-task")]
        public async Task<IActionResult> MakeTask(long id, [FromBody] MakeTaskIn? req)
        {
            if (!CanManage) return Forbid();
            var s = await _db.ShadowSegments.FirstOrDefaultAsync(x => x.Id == id);
            if (s == null) return NotFound();
            var welly = Welly(s);
            var steps = ReviewedSteps(req?.Steps) ?? KeptSteps(s, welly);
            if (steps.Count == 0) return BadRequest(new { message = "This task has no usable steps." });
            var me = await _db.Users.AsNoTracking().Where(u => u.UserId == Uid).Select(u => u.Name + " " + u.Surname).FirstOrDefaultAsync();
            var startUrl = (steps.FirstOrDefault(x => x?["kind"]?.GetValue<string>() == "navigate")?["url"])?.GetValue<string>();
            var task = new Models.Welly.RecordedTask
            {
                Name = string.IsNullOrWhiteSpace(req?.Title) ? s.Title : Clip(req!.Title!.Trim(), 150)!,
                Description = Clip(!string.IsNullOrWhiteSpace(req?.Description) ? req!.Description!.Trim()
                    : (Str(welly?["description"]) is { Length: > 0 } wd ? wd + " " : "") + $"Learned by Welly Shadow from {s.UserName}'s work on {s.StartedAt:d MMM yyyy}.", 1000),
                StepsJson = steps.ToJsonString(), StartUrl = startUrl, Visibility = req?.Visibility == "private" ? "private" : "shared",
                CreatedByUserId = Uid, CreatedByName = me
            };
            _db.RecordedTasks.Add(task);
            await _db.SaveChangesAsync();
            s.Status = "made_task"; s.RecordedTaskId = task.Id; s.UpdatedAt = DateTime.UtcNow; s.UpdatedByUserId = Uid;
            // Repeats Welly merged under this one are covered by the same task.
            var dupKey = "\"duplicateOf\":" + s.Id;
            foreach (var d in await _db.ShadowSegments.Where(x => x.Status == "merged" && x.WellyJson != null && x.WellyJson.Contains(dupKey)).ToListAsync())
            { d.Status = "made_task"; d.RecordedTaskId = task.Id; d.UpdatedAt = DateTime.UtcNow; d.UpdatedByUserId = Uid; }
            await _db.SaveChangesAsync();
            return Ok(new { recordedTaskId = task.Id, task.Name });
        }

        private object Dto(ShadowSegment s) => new { s.Id, s.Title, s.Category, s.Module, s.UserName, s.StepCount, s.StartedAt, s.EndedAt, s.Status, s.RecordedTaskId, welly = Welly(s) };

        private static JsonObject? Welly(ShadowSegment s)
        {
            if (string.IsNullOrWhiteSpace(s.WellyJson)) return null;
            try { return JsonNode.Parse(s.WellyJson) as JsonObject; } catch (JsonException) { return null; }
        }
        private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

        /// <summary>The raw steps, minus the ones Welly said to drop (when it analysed this task).</summary>
        private static JsonArray KeptSteps(ShadowSegment s, JsonObject? welly)
        {
            var steps = JsonNode.Parse(string.IsNullOrWhiteSpace(s.StepsJson) ? "[]" : s.StepsJson) as JsonArray ?? new JsonArray();
            if (welly?["keepSteps"] is not JsonArray keep || keep.Count == 0) return steps;
            var idx = keep.Select(k => k is JsonValue v && v.TryGetValue<int>(out var i) ? i : -1).Where(i => i >= 0 && i < steps.Count).Distinct().ToList();
            return idx.Count == 0 ? steps : new JsonArray(idx.Select(i => steps[i]!.DeepClone()).ToArray());
        }

        /// <summary>Steps edited in the review dialog: only the fields a recorded task uses; never a typed value.</summary>
        private static JsonArray? ReviewedSteps(JsonElement? body)
        {
            if (body is not JsonElement el || el.ValueKind != JsonValueKind.Array || el.GetArrayLength() == 0) return null;
            var arr = new JsonArray();
            foreach (var st in el.EnumerateArray().Take(300))
            {
                if (st.ValueKind != JsonValueKind.Object) continue;
                var kind = st.TryGetProperty("kind", out var k) ? k.GetString() : null;
                if (kind == null || !Kinds.Contains(kind)) continue;
                var o = new JsonObject { ["kind"] = kind, ["label"] = Clip(st.TryGetProperty("label", out var l) ? l.GetString() : "", 200) ?? "" };
                foreach (var f in new[] { "url", "note" })
                    if (st.TryGetProperty(f, out var v) && v.ValueKind == JsonValueKind.String) o[f] = Clip(v.GetString(), 500);
                if (st.TryGetProperty("target", out var t)) { var c = CleanTarget(t); if (c != null) o["target"] = JsonNode.Parse(c); }
                if (st.TryGetProperty("input", out var inp) && inp.ValueKind == JsonValueKind.Object) o["input"] = JsonNode.Parse(inp.GetRawText());
                arr.Add(o);
            }
            return arr.Count == 0 ? null : arr;
        }
    }
}
