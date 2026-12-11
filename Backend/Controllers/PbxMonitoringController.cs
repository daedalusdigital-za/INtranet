using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;
using ProjectTracker.API.Models.Pbx;
using ProjectTracker.API.Services.Pbx;

namespace ProjectTracker.API.Controllers
{
    /// <summary>
    /// Call monitoring for training (Settings → Phone system → Monitoring).
    ///  • Only admins choose which extensions may be monitored; agents cannot turn it on or off.
    ///  • A supervisor can Listen (silent) or Whisper (only the agent hears) — no barge.
    ///  • The agent's intranet always shows a "monitored line" light, red while someone is listening (if switched on).
    /// The listening itself is the UCM's spy feature: the supervisor's phone dials {feature code}{agent extension}.
    /// On the UCM, the monitored extensions must allow spying and the supervisors' extensions be allowed to spy.
    /// </summary>
    [ApiController]
    [Route("api/pbx/monitoring")]
    [Authorize]
    public class PbxMonitoringController : ControllerBase
    {
        private const string PolicySetting = "Pbx.Monitoring";
        private readonly ApplicationDbContext _db;
        private readonly UcmClient _ucm;
        private static (DateTime At, List<UcmCall> Calls)? _callsCache;
        private static readonly SemaphoreSlim _callsLock = new(1, 1);

        public PbxMonitoringController(ApplicationDbContext db, UcmClient ucm) { _db = db; _ucm = ucm; }

        public sealed class Policy
        {
            public List<string> Extensions { get; set; } = new();
            public string ListenCode { get; set; } = "*54";
            public string WhisperCode { get; set; } = "*55";
            /// <summary>Agents see a red "supervisor listening" light while a session runs.</summary>
            public bool ShowLive { get; set; } = true;
        }

        private async Task<(SystemSetting? Row, Policy P)> LoadAsync(CancellationToken ct)
        {
            var row = await _db.SystemSettings.FirstOrDefaultAsync(x => x.Key == PolicySetting, ct);
            Policy? p = null;
            try { if (!string.IsNullOrEmpty(row?.Value)) p = System.Text.Json.JsonSerializer.Deserialize<Policy>(row.Value); } catch { }
            return (row, p ?? new Policy());
        }

        /// <summary>Live calls, cached for 10 s so every agent's light can check without hammering the UCM.</summary>
        private async Task<List<UcmCall>> CallsAsync(CancellationToken ct)
        {
            if (_callsCache is { } c && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(10)) return c.Calls;
            await _callsLock.WaitAsync(ct);
            try
            {
                if (_callsCache is { } c2 && DateTime.UtcNow - c2.At < TimeSpan.FromSeconds(10)) return c2.Calls;
                var r = _ucm.Configured ? await _ucm.ActiveCallsAsync(ct) : null;
                var calls = r?.Ok == true ? r.Value! : new List<UcmCall>();
                _callsCache = (DateTime.UtcNow, calls);
                return calls;
            }
            finally { _callsLock.Release(); }
        }

        private static UcmCall? CallOf(List<UcmCall> calls, string ext) => calls.FirstOrDefault(c => c.From == ext || c.To == ext);

        /// <summary>Close sessions whose agent is no longer on a call (or that ran over 2 hours).</summary>
        private async Task CloseFinishedAsync(CancellationToken ct)
        {
            var open = await _db.PbxCoachingSessions.Where(s => s.EndedAt == null).ToListAsync(ct);
            if (open.Count == 0) return;
            var calls = await CallsAsync(ct);
            var now = DateTime.UtcNow;
            foreach (var s in open)
                if (now - s.StartedAt > TimeSpan.FromHours(2) || (now - s.StartedAt > TimeSpan.FromSeconds(40) && CallOf(calls, s.AgentExtension) == null))
                    s.EndedAt = now;
            await _db.SaveChangesAsync(ct);
        }

        // ── admin ──

        [HttpGet]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> Get(CancellationToken ct)
        {
            await CloseFinishedAsync(ct);
            var (_, p) = await LoadAsync(ct);
            var sessions = await _db.PbxCoachingSessions.AsNoTracking().OrderByDescending(s => s.StartedAt).Take(100).ToListAsync(ct);
            return Ok(new { policy = p, sessions });
        }

        [HttpPut]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> Save([FromBody] Policy body, CancellationToken ct)
        {
            static string Code(string? c, string fallback) => System.Text.RegularExpressions.Regex.IsMatch(c ?? "", @"^[*#0-9]{2,6}$") ? c! : fallback;
            var (row, _) = await LoadAsync(ct);
            var p = new Policy
            {
                Extensions = (body.Extensions ?? new()).Select(e => e.Trim()).Where(e => System.Text.RegularExpressions.Regex.IsMatch(e, @"^\d{2,6}$")).Distinct().OrderBy(e => e.Length).ThenBy(e => e).ToList(),
                ListenCode = Code(body.ListenCode, "*54"), WhisperCode = Code(body.WhisperCode, "*55"), ShowLive = body.ShowLive,
            };
            if (row == null) { row = new SystemSetting { Key = PolicySetting, Description = "Phone system: which extensions may be monitored for training, and the UCM spy codes" }; _db.SystemSettings.Add(row); }
            row.Value = System.Text.Json.JsonSerializer.Serialize(p); row.UpdatedAt = DateTime.UtcNow; row.UpdatedBy = User.Identity?.Name ?? "admin";
            await _db.SaveChangesAsync(ct);
            return Ok(new { policy = p, message = $"{p.Extensions.Count} extensions can be monitored." });
        }

        public sealed record StartIn(string Extension, string Mode, string? Via);

        /// <summary>Start listening or whispering: returns what the supervisor's phone must dial.</summary>
        [HttpPost("start")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> Start([FromBody] StartIn body, CancellationToken ct)
        {
            var (_, p) = await LoadAsync(ct);
            var ext = (body.Extension ?? "").Trim();
            var mode = body.Mode == "whisper" ? "whisper" : "listen";
            if (!p.Extensions.Contains(ext)) return BadRequest(new { message = $"Extension {ext} is not set to be monitored (Monitoring tab)." });
            var call = CallOf(await CallsAsync(ct), ext);
            if (call == null) { _callsCache = null; call = CallOf(await CallsAsync(ct), ext); }
            if (call == null) return BadRequest(new { message = $"Extension {ext} is not on a call right now." });
            var uid = User.GetUserId() ?? 0;
            var me = await _db.Users.AsNoTracking().Where(u => u.UserId == uid).Select(u => (u.Name + " " + u.Surname).Trim()).FirstOrDefaultAsync(ct);
            var agent = await _db.Extensions.AsNoTracking().Include(e => e.User).Where(e => e.ExtensionNumber == ext && e.IsActive).Select(e => e.User != null ? e.User.Name + " " + e.User.Surname : e.Label).FirstOrDefaultAsync(ct);
            // Close this supervisor's earlier open session (switching from listen to whisper starts a new one).
            foreach (var old in await _db.PbxCoachingSessions.Where(s => s.SupervisorUserId == uid && s.EndedAt == null).ToListAsync(ct)) old.EndedAt = DateTime.UtcNow;
            var s = new PbxCoachingSession
            {
                AgentExtension = ext, AgentName = agent?.Trim(), Mode = mode, SupervisorUserId = uid, SupervisorName = me,
                SupervisorExtension = string.IsNullOrWhiteSpace(body.Via) ? null : body.Via.Trim(),
                OtherParty = call.From == ext ? call.To : call.From, CallId = call.Id, StartedAt = DateTime.UtcNow,
            };
            _db.PbxCoachingSessions.Add(s);
            await _db.SaveChangesAsync(ct);
            return Ok(new { session = s, dial = (mode == "whisper" ? p.WhisperCode : p.ListenCode) + ext });
        }

        public sealed record NotesIn(string? Notes, bool Stop);

        [HttpPut("{id:int}")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> Notes(int id, [FromBody] NotesIn body, CancellationToken ct)
        {
            var s = await _db.PbxCoachingSessions.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s == null) return NotFound();
            s.Notes = string.IsNullOrWhiteSpace(body.Notes) ? null : body.Notes.Trim();
            if (body.Stop && s.EndedAt == null) s.EndedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(s);
        }

        // ── every agent ──

        /// <summary>For the agent's light: is my line monitored, and is someone listening right now?</summary>
        [HttpGet("me")]
        public async Task<ActionResult> Me(CancellationToken ct)
        {
            var uid = User.GetUserId();
            if (uid == null) return Ok(new { monitored = false });
            var mine = await _db.Extensions.AsNoTracking().Where(e => e.UserId == uid && e.IsActive).Select(e => e.ExtensionNumber).ToListAsync(ct);
            var (_, p) = await LoadAsync(ct);
            var monitored = mine.Where(e => p.Extensions.Contains(e)).ToList();
            if (monitored.Count == 0) return Ok(new { monitored = false });
            var live = false; string? mode = null;
            if (p.ShowLive)
            {
                var open = await _db.PbxCoachingSessions.AsNoTracking().Where(s => s.EndedAt == null && monitored.Contains(s.AgentExtension)).OrderByDescending(s => s.StartedAt).FirstOrDefaultAsync(ct);
                if (open != null)
                {
                    var calls = await CallsAsync(ct);
                    live = CallOf(calls, open.AgentExtension) != null || DateTime.UtcNow - open.StartedAt < TimeSpan.FromSeconds(40);
                    mode = live ? open.Mode : null;
                }
            }
            return Ok(new { monitored = true, extensions = monitored, live, mode, showLive = p.ShowLive });
        }
    }
}
