using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;

namespace ProjectTracker.API.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class PbxController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<PbxController> _logger;
        private readonly ProjectTracker.API.Services.Pbx.UcmClient _ucm;
        private readonly ProjectTracker.API.Services.Pbx.UcmSyncService _sync;

        public PbxController(ApplicationDbContext context, ILogger<PbxController> logger,
            ProjectTracker.API.Services.Pbx.UcmClient ucm, ProjectTracker.API.Services.Pbx.UcmSyncService sync)
        {
            _context = context;
            _logger = logger;
            _ucm = ucm; _sync = sync;
        }

        /// <summary>Pull extensions and new call records from the Grandstream UCM now (admins).</summary>
        [HttpPost("sync")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> SyncNow(CancellationToken ct)
        {
            if (!_ucm.Configured) return Ok(new { success = false, message = "The Grandstream UCM is not set up yet (Admin settings → Integrations)." });
            var (ok, message) = await _sync.SyncOnceAsync(ct);
            return Ok(new { success = ok, message });
        }

        // GET: api/pbx/cdr
        [HttpGet("cdr")]
        public async Task<ActionResult<CdrResponse>> GetCallHistory(
            [FromQuery] DateTime? startDate,
            [FromQuery] DateTime? endDate,
            [FromQuery] string? extension,
            [FromQuery] string? callerNumber,
            [FromQuery] string? calleeNumber,
            [FromQuery] string? direction,
            [FromQuery] string? disposition,
            [FromQuery] int? minDuration,
            [FromQuery] int? maxDuration,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            [FromQuery] string? q = null,
            [FromQuery] bool mainOnly = false)
        {
            try
            {
                var query = _context.CallRecords.AsNoTracking().AsQueryable();
                // Grandstream writes one row per leg of a transferred/ring-group call; the legs have no call type.
                if (mainOnly) query = query.Where(c => c.CallType != "");
                // Free text: a number (any part) or a caller name.
                if (!string.IsNullOrWhiteSpace(q))
                {
                    var t = q.Trim();
                    // Also what was said: transcripts and AI notes (call ids whose recordings mention it).
                    var said = t.Length >= 3
                        ? _context.CallTranscripts.Where(x => (x.Text != null && x.Text.Contains(t)) || (x.Summary != null && x.Summary.Contains(t)) || (x.Tags != null && x.Tags.Contains(t))).Select(x => x.RecordingFile)
                        : _context.CallTranscripts.Where(x => false).Select(x => x.RecordingFile);
                    var saidCalls = _context.CallRecords.Where(r => r.RecordingFile != null && said.Contains(r.RecordingFile)).Select(r => r.UniqueId);
                    query = query.Where(c => c.CallerNumber.Contains(t) || c.CalleeNumber.Contains(t) || (c.CallerName != null && c.CallerName.Contains(t))
                        || (c.CallerId != null && c.CallerId.Contains(t)) || (c.AnsweredBy != null && c.AnsweredBy.Contains(t))
                        || (c.UniqueId != null && saidCalls.Contains(c.UniqueId)));
                }
                pageSize = Math.Clamp(pageSize, 1, 500); page = Math.Max(1, page);

                // Date range filter
                if (startDate.HasValue)
                    query = query.Where(c => c.StartTime >= startDate.Value);
                if (endDate.HasValue)
                    query = query.Where(c => c.StartTime <= endDate.Value);

                // Extension filter - matches caller, callee, or premier caller
                if (!string.IsNullOrWhiteSpace(extension))
                {
                    query = query.Where(c =>
                        c.CallerNumber == extension ||
                        c.CalleeNumber == extension ||
                        c.PremierCaller == extension ||
                        c.AnsweredBy == extension ||
                        c.DestChannelExtension == extension);
                }

                // Specific caller/callee filters
                if (!string.IsNullOrWhiteSpace(callerNumber))
                    query = query.Where(c => c.CallerNumber == callerNumber);
                if (!string.IsNullOrWhiteSpace(calleeNumber))
                    query = query.Where(c => c.CalleeNumber == calleeNumber);

                // Direction/call type filter
                if (!string.IsNullOrWhiteSpace(direction))
                    query = query.Where(c => c.CallType.ToLower() == direction.ToLower());

                // Disposition/status filter
                if (!string.IsNullOrWhiteSpace(disposition))
                    query = query.Where(c => c.CallStatus == disposition);

                // Duration filters
                if (minDuration.HasValue)
                    query = query.Where(c => c.TalkTime >= minDuration.Value);
                if (maxDuration.HasValue)
                    query = query.Where(c => c.TalkTime <= maxDuration.Value);

                // Get total count for pagination
                var totalRecords = await query.CountAsync();

                // Order by start time descending (most recent first) and paginate
                var records = await query
                    .OrderByDescending(c => c.StartTime)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync();

                // Look up extension-to-user mappings for caller/callee names
                var extensionUsers = await _context.Extensions
                    .AsNoTracking()
                    .Include(e => e.User)
                    .Include(e => e.Department)
                    .Where(e => e.IsActive)
                    .ToListAsync();

                var extLookup = extensionUsers
                    .GroupBy(e => e.ExtensionNumber)
                    .ToDictionary(
                        g => g.Key,
                        g => g.First()
                    );

                var cdrRecords = records.Select(r => MapToDto(r, extLookup)).ToList();
                // A call's recording can sit on one of its legs (ring groups, transfers): mark calls that have one anywhere.
                var uids = records.Where(x => x.UniqueId != null).Select(x => x.UniqueId!).Distinct().ToList();
                var sess = records.Where(x => x.Session != null).Select(x => x.Session!).Distinct().ToList();
                if (uids.Count + sess.Count > 0)
                {
                    var withRec = await _context.CallRecords.AsNoTracking()
                        .Where(x => x.RecordingFile != null && ((x.UniqueId != null && uids.Contains(x.UniqueId)) || (x.Session != null && sess.Contains(x.Session))))
                        .Select(x => new { x.UniqueId, x.Session }).ToListAsync();
                    var u = withRec.Where(x => x.UniqueId != null).Select(x => x.UniqueId!).ToHashSet();
                    var se = withRec.Where(x => x.Session != null).Select(x => x.Session!).ToHashSet();
                    for (var i = 0; i < records.Count; i++)
                        if (records[i].RecordingFile != null || (records[i].UniqueId != null && u.Contains(records[i].UniqueId!)) || (records[i].Session != null && se.Contains(records[i].Session!)))
                            cdrRecords[i].RecordingUrl = $"pbx/recordings/{records[i].Id}";

                    // AI notes on the call (from any of its recorded legs).
                    var legFiles = await _context.CallRecords.AsNoTracking()
                        .Where(x => x.RecordingFile != null && ((x.UniqueId != null && uids.Contains(x.UniqueId)) || (x.Session != null && sess.Contains(x.Session))))
                        .Select(x => new { x.UniqueId, x.Session, x.RecordingFile }).ToListAsync();
                    var fileList = legFiles.Select(x => x.RecordingFile!).Distinct().ToList();
                    var notes = fileList.Count == 0 ? new() : await _context.CallTranscripts.AsNoTracking().Where(t => fileList.Contains(t.RecordingFile) && t.Summary != null)
                        .Select(t => new { t.RecordingFile, t.Summary, t.Tags, t.FollowUp, t.Mood, t.DurationSec }).ToListAsync();
                    if (notes.Count > 0)
                        for (var i = 0; i < records.Count; i++)
                        {
                            var mine = legFiles.Where(x => (records[i].UniqueId != null && x.UniqueId == records[i].UniqueId) || (records[i].Session != null && x.Session == records[i].Session)).Select(x => x.RecordingFile).ToHashSet();
                            var n = notes.Where(x => mine.Contains(x.RecordingFile)).OrderByDescending(x => x.DurationSec).FirstOrDefault();
                            if (n != null) { cdrRecords[i].Summary = n.Summary; cdrRecords[i].Tags = n.Tags; cdrRecords[i].FollowUp = n.FollowUp; cdrRecords[i].Mood = n.Mood; }
                        }
                }

                return Ok(new CdrResponse
                {
                    Records = cdrRecords,
                    TotalRecords = totalRecords,
                    Page = page,
                    PageSize = pageSize,
                    TotalPages = (int)Math.Ceiling((double)totalRecords / pageSize)
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching call history");
                return StatusCode(500, new { error = "Failed to fetch call history" });
            }
        }

        // ── Browser phone (WebRTC): an extension a person uses from the intranet with their headset ──

        private const string SoftphonesSetting = "Pbx.Softphones";
        public sealed class SoftphoneRow { public int UserId { get; set; } public string Extension { get; set; } = ""; public string? PasswordEnc { get; set; } public DateTime UpdatedAt { get; set; } }
        public sealed record SoftphoneIn(int UserId, string Extension, string? Password);

        private async Task<(SystemSetting? Row, List<SoftphoneRow> List)> LoadSoftphonesAsync(CancellationToken ct)
        {
            var row = await _context.SystemSettings.FirstOrDefaultAsync(x => x.Key == SoftphonesSetting, ct);
            var list = new List<SoftphoneRow>();
            try { if (!string.IsNullOrEmpty(row?.Value)) list = System.Text.Json.JsonSerializer.Deserialize<List<SoftphoneRow>>(row.Value) ?? new(); } catch { }
            return (row, list);
        }

        private async Task SaveSoftphonesAsync(SystemSetting? row, List<SoftphoneRow> list, CancellationToken ct)
        {
            if (row == null) { row = new SystemSetting { Key = SoftphonesSetting, Description = "Phone system: browser phones (person → extension, SIP password encrypted)" }; _context.SystemSettings.Add(row); }
            row.Value = System.Text.Json.JsonSerializer.Serialize(list); row.UpdatedAt = DateTime.UtcNow; row.UpdatedBy = User.Identity?.Name ?? "admin";
            await _context.SaveChangesAsync(ct);
        }

        /// <summary>Admins: who has a browser phone, on which extension (passwords never leave the server here).</summary>
        /// <summary>Admins: read-only look at a UCM API action (get…/list… only) — for checking feature codes and extension options.</summary>
        [HttpGet("probe")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> Probe([FromQuery] string action, [FromQuery] string? key, [FromQuery] string? value, CancellationToken ct)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(action ?? "", @"^(get|list)[A-Za-z]{2,40}$")) return BadRequest(new { message = "Only get… or list… actions." });
            var args = string.IsNullOrWhiteSpace(key) ? null : new Dictionary<string, string> { [key!] = value ?? "" };
            var r = await _ucm.ActionAsync(action!, args, ct);
            if (!r.Ok) return StatusCode(502, new { message = r.Error });
            var json = r.Value!.ToJsonString();
            // never echo secrets
            json = System.Text.RegularExpressions.Regex.Replace(json, "\"([a-z_]*(secret|password|passwd|pin)[a-z_]*)\":\"[^\"]*\"", "\"$1\":\"***\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return Content(json, "application/json");
        }

        /// <summary>Admins: recent CDR rows that carry a recording, and whether the UCM hands the first one over.</summary>
        [HttpGet("recording-probe")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> RecordingProbe(CancellationToken ct)
        {
            var now = DateTime.UtcNow.AddHours(2);
            var r = await _ucm.CdrAsync(now.AddHours(-3), now, 200, ct);
            if (!r.Ok) return StatusCode(502, new { message = r.Error });
            var withRec = r.Value!.Where(x => !string.IsNullOrWhiteSpace(x["recordfiles"]?.ToString())).ToList();
            var keys = r.Value!.FirstOrDefault()?.Select(kv => kv.Key).ToList();
            object? test = "recordings are read from the NAS";
            return Ok(new { rows = r.Value!.Count, withRecording = withRec.Count, keys, samples = withRec.Take(3).Select(x => x["recordfiles"]?.ToString()), test });
        }

        /// <summary>
        /// Admins: a call's recording (from the NAS copy when filed, else straight from the UCM). Every play is logged.
        /// The call's own leg is used, or the longest answered leg of the same call that was recorded.
        /// </summary>
        [HttpGet("recordings/{id:long}")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> Recording(long id, [FromQuery] bool download, CancellationToken ct)
        {
            var c = await _context.CallRecords.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c == null) return NotFound(new { message = "Call not found." });
            var rec = c;
            if (rec.RecordingFile == null)
            {
                var lo = c.StartTime.AddMinutes(-2); var hi = (c.EndTime ?? c.StartTime).AddMinutes(30);
                rec = await _context.CallRecords.AsNoTracking()
                    .Where(x => x.RecordingFile != null && x.StartTime >= lo && x.StartTime <= hi && ((c.UniqueId != null && x.UniqueId == c.UniqueId) || (c.Session != null && x.Session == c.Session)))
                    .OrderByDescending(x => x.TalkTime).FirstOrDefaultAsync(ct) ?? c;
            }
            if (rec.RecordingFile == null) return NotFound(new { message = "This call has no recording." });

            byte[]? bytes = null; string type = "audio/wav"; string name = "recording.wav";
            if (rec.RecordingNasPath is { Length: > 1 } nasPath)
            {
                var nas = HttpContext.RequestServices.GetRequiredService<ProjectTracker.API.Services.Pbx.SynologyClient>();
                var d = await nas.DownloadAsync(nasPath, ct);
                if (d.Ok) { bytes = d.Bytes; name = Path.GetFileName(nasPath); }
            }
            if (bytes == null)
                return StatusCode(404, new { message = rec.RecordingNasPath is { Length: > 1 } ? "The NAS copy could not be read — is the NAS reachable?" : "This recording is not on the NAS yet. The phone system's Data Sync copies recordings there; the intranet picks them up within 30 minutes." });
            if (name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) type = "audio/mpeg"; else if (!type.StartsWith("audio")) type = "audio/wav";

            var uid = ProjectTracker.API.Authorization.ClaimsPrincipalExtensions.GetUserId(User) ?? 0;
            var who = await _context.Users.AsNoTracking().Where(u => u.UserId == uid).Select(u => (u.Name + " " + u.Surname).Trim()).FirstOrDefaultAsync(ct);
            _context.PbxRecordingPlays.Add(new ProjectTracker.API.Models.Pbx.PbxRecordingPlay { CallRecordId = c.Id, UserId = uid, UserName = who, Kind = download ? "download" : "play", At = DateTime.UtcNow });
            await _context.SaveChangesAsync(ct);
            Response.Headers.CacheControl = "no-store";
            return download ? File(bytes, type, name) : File(bytes, type, enableRangeProcessing: true);
        }

        /// <summary>Admins: what was said on a call (Whisper) and its AI notes, for every recorded leg of the call.</summary>
        [HttpGet("calls/{id:long}/transcript")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> Transcript(long id, CancellationToken ct)
        {
            var c = await _context.CallRecords.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c == null) return NotFound();
            var lo = c.StartTime.AddMinutes(-2); var hi = (c.EndTime ?? c.StartTime).AddMinutes(30);
            var files = await _context.CallRecords.AsNoTracking()
                .Where(x => x.RecordingFile != null && x.StartTime >= lo && x.StartTime <= hi && (x.Id == c.Id || (c.UniqueId != null && x.UniqueId == c.UniqueId) || (c.Session != null && x.Session == c.Session)))
                .Select(x => x.RecordingFile!).Distinct().ToListAsync(ct);
            var rows = await _context.CallTranscripts.AsNoTracking().Where(t => files.Contains(t.RecordingFile)).OrderBy(t => t.CallStart).ToListAsync(ct);
            return Ok(new { recordings = files.Count, transcripts = rows });
        }

        /// <summary>Admins: how far transcription has got, and switch it on or off.</summary>
        [HttpGet("transcripts/status")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> TranscriptStatus(CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddHours(2).AddDays(-30);
            var on = await ProjectTracker.API.Services.Pbx.CallTranscriberService.EnabledAsync(_context, ct);
            var recorded = await _context.CallRecords.Where(c => c.RecordingFile != null && c.StartTime >= since && c.TalkTime >= 8).Select(c => c.RecordingFile).Distinct().CountAsync(ct);
            var done = await _context.CallTranscripts.CountAsync(t => t.CallStart >= since && t.TranscribedAt != null, ct);
            var summarised = await _context.CallTranscripts.CountAsync(t => t.CallStart >= since && t.SummarisedAt != null, ct);
            return Ok(new
            {
                on, recorded, transcribed = done, summarised,
                running = ProjectTracker.API.Services.Pbx.CallTranscriberService.Running,
                speed = ProjectTracker.API.Services.Pbx.CallTranscriberService.Speed,
                lastMessage = ProjectTracker.API.Services.Pbx.CallTranscriberService.LastMessage,
            });
        }

        public sealed record OnOff(bool On);
        [HttpPut("transcripts/status")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> SetTranscribe([FromBody] OnOff body, CancellationToken ct)
        {
            var row = await _context.SystemSettings.FirstOrDefaultAsync(x => x.Key == ProjectTracker.API.Services.Pbx.CallTranscriberService.Setting, ct);
            if (row == null) { row = new SystemSetting { Key = ProjectTracker.API.Services.Pbx.CallTranscriberService.Setting, Description = "Phone system: write out recorded calls with Whisper (on/off)" }; _context.SystemSettings.Add(row); }
            row.Value = body.On ? "on" : "off"; row.UpdatedAt = DateTime.UtcNow; row.UpdatedBy = User.Identity?.Name ?? "admin";
            await _context.SaveChangesAsync(ct);
            return Ok(new { message = body.On ? "Calls will be written out." : "Writing out calls is off." });
        }

        /// <summary>Admins: who played a call's recording.</summary>
        [HttpGet("recordings/{id:long}/plays")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> RecordingPlays(long id, CancellationToken ct) =>
            Ok(await _context.PbxRecordingPlays.AsNoTracking().Where(p => p.CallRecordId == id).OrderByDescending(p => p.At).Take(50).ToListAsync(ct));

        /// <summary>Admins: how far filing recordings onto the NAS has got.</summary>
        [HttpGet("recordings/filing")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> Filing(CancellationToken ct)
        {
            var nas = HttpContext.RequestServices.GetRequiredService<ProjectTracker.API.Services.Pbx.SynologyClient>();
            var withRec = await _context.CallRecords.CountAsync(c => c.RecordingFile != null, ct);
            var filed = await _context.CallRecords.CountAsync(c => c.RecordingNasPath != null && c.RecordingNasPath != "-", ct);
            var gone = await _context.CallRecords.CountAsync(c => c.RecordingNasPath == "-", ct);
            return Ok(new
            {
                configured = nas.Configured, folder = nas.Folder, nasUrl = nas.BaseUrl, withRecording = withRec, filed, missing = gone,
                running = ProjectTracker.API.Services.Pbx.RecordingFilerService.Running,
                lastRunAt = ProjectTracker.API.Services.Pbx.RecordingFilerService.LastRunAt,
                lastMessage = ProjectTracker.API.Services.Pbx.RecordingFilerService.LastMessage,
            });
        }

        [HttpPost("recordings/filing/run")]
        [Authorize(Roles = "Super Admin,Admin")]
        public ActionResult RunFiling()
        {
            var svc = HttpContext.RequestServices.GetRequiredService<ProjectTracker.API.Services.Pbx.RecordingFilerService>();
            _ = Task.Run(() => svc.RunOnceAsync(CancellationToken.None));
            return Ok(new { message = "Looking for new recordings on the NAS." });
        }

        [HttpGet("softphones")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> Softphones(CancellationToken ct)
        {
            var (_, list) = await LoadSoftphonesAsync(ct);
            var ids = list.Select(x => x.UserId).ToList();
            var users = await _context.Users.AsNoTracking().Where(u => ids.Contains(u.UserId)).Select(u => new { u.UserId, name = (u.Name + " " + u.Surname).Trim() }).ToListAsync(ct);
            var people = await _context.Users.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.Name).Select(u => new { id = u.UserId, name = (u.Name + " " + u.Surname).Trim() }).ToListAsync(ct);
            return Ok(new
            {
                wsUrl = WsUrl(),
                phones = list.Select(x => new { x.UserId, name = users.FirstOrDefault(u => u.UserId == x.UserId)?.name, x.Extension, hasPassword = !string.IsNullOrEmpty(x.PasswordEnc), x.UpdatedAt }),
                people
            });
        }

        [HttpPut("softphones")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> SaveSoftphone([FromBody] SoftphoneIn body, CancellationToken ct)
        {
            var ext = (body.Extension ?? "").Trim();
            if (body.UserId <= 0 || !System.Text.RegularExpressions.Regex.IsMatch(ext, @"^\d{2,6}$")) return BadRequest(new { message = "Choose a person and an extension number." });
            var (row, list) = await LoadSoftphonesAsync(ct);
            var other = list.FirstOrDefault(x => x.Extension == ext && x.UserId != body.UserId);
            if (other != null) return BadRequest(new { message = $"Extension {ext} is already someone else's browser phone." });
            var mine = list.FirstOrDefault(x => x.UserId == body.UserId);
            if (mine == null) { mine = new SoftphoneRow { UserId = body.UserId }; list.Add(mine); }
            if (mine.Extension != ext && string.IsNullOrEmpty(body.Password)) mine.PasswordEnc = null;
            mine.Extension = ext;
            if (!string.IsNullOrEmpty(body.Password)) mine.PasswordEnc = ProjectTracker.API.Services.Integrations.SecretProtector.Protect(body.Password);
            mine.UpdatedAt = DateTime.UtcNow;
            await SaveSoftphonesAsync(row, list, ct);
            return Ok(new { message = string.IsNullOrEmpty(mine.PasswordEnc) ? $"Saved — add extension {ext}'s SIP password so it can sign in." : $"Browser phone on extension {ext} saved." });
        }

        [HttpDelete("softphones/{userId:int}")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> DeleteSoftphone(int userId, CancellationToken ct)
        {
            var (row, list) = await LoadSoftphonesAsync(ct);
            list.RemoveAll(x => x.UserId == userId);
            await SaveSoftphonesAsync(row, list, ct);
            return Ok(new { message = "Browser phone removed." });
        }

        /// <summary>The signed-in person's browser phone: where to connect and the extension's SIP login (only their own).</summary>
        [HttpGet("softphone/me")]
        public async Task<ActionResult> MySoftphone(CancellationToken ct)
        {
            var uid = ProjectTracker.API.Authorization.ClaimsPrincipalExtensions.GetUserId(User);
            if (uid == null || !_ucm.Configured) return Ok(new { assigned = false });
            var (_, list) = await LoadSoftphonesAsync(ct);
            var mine = list.FirstOrDefault(x => x.UserId == uid);
            if (mine == null || string.IsNullOrEmpty(mine.PasswordEnc)) return Ok(new { assigned = false });
            var pw = ProjectTracker.API.Services.Integrations.SecretProtector.Unprotect(mine.PasswordEnc);
            if (string.IsNullOrEmpty(pw)) return Ok(new { assigned = false });
            var host = new Uri(_ucm.BaseUrl).Host;
            var name = await _context.Users.AsNoTracking().Where(u => u.UserId == uid).Select(u => (u.Name + " " + u.Surname).Trim()).FirstOrDefaultAsync(ct);
            Response.Headers.CacheControl = "no-store";
            return Ok(new { assigned = true, wsUrl = WsUrl(), domain = host, extension = mine.Extension, password = pw, displayName = name, certUrl = _ucm.BaseUrl });
        }

        private string WsUrl() { var u = new Uri(_ucm.BaseUrl); return $"wss://{u.Host}:{u.Port}/ws"; }

        /// <summary>The signed-in person's own extension (from Extensions) — where click-to-call rings first.</summary>
        [HttpGet("me")]
        public async Task<ActionResult> Me(CancellationToken ct)
        {
            var uid = ProjectTracker.API.Authorization.ClaimsPrincipalExtensions.GetUserId(User);
            var mine = uid == null ? new List<string>() : await _context.Extensions.AsNoTracking()
                .Where(e => e.UserId == uid && e.IsActive).OrderByDescending(e => e.IsPrimary).Select(e => e.ExtensionNumber).ToListAsync(ct);
            var admin = User.IsInRole("Super Admin") || User.IsInRole("Admin");
            return Ok(new { configured = _ucm.Configured, extension = mine.FirstOrDefault(), extensions = mine, canUseAny = admin });
        }

        public sealed record DialIn(string To, string? From);

        /// <summary>
        /// Click-to-call: your phone rings first; pick it up and the UCM dials the number. People call from their own
        /// extension; admins may pick any.
        /// </summary>
        [HttpPost("dial")]
        public async Task<ActionResult> Dial([FromBody] DialIn body, CancellationToken ct)
        {
            if (!_ucm.Configured) return BadRequest(new { message = "The phone system is not connected yet." });
            var to = ProjectTracker.API.Services.Pbx.UcmClient.CleanNumber(body.To);
            if (to == null) return BadRequest(new { message = "That is not a number the phone system can dial." });
            var uid = ProjectTracker.API.Authorization.ClaimsPrincipalExtensions.GetUserId(User);
            var mine = uid == null ? new List<string>() : await _context.Extensions.AsNoTracking()
                .Where(e => e.UserId == uid && e.IsActive).OrderByDescending(e => e.IsPrimary).Select(e => e.ExtensionNumber).ToListAsync(ct);
            var admin = User.IsInRole("Super Admin") || User.IsInRole("Admin");
            var from = string.IsNullOrWhiteSpace(body.From) ? mine.FirstOrDefault() : body.From.Trim();
            if (string.IsNullOrEmpty(from)) return BadRequest(new { message = "You have no extension linked to your account — choose the extension to ring first." });
            if (!admin && !mine.Contains(from)) return StatusCode(403, new { message = "You can only call from your own extension." });
            if (from == to) return BadRequest(new { message = "That is the same extension." });
            var r = await _ucm.DialAsync(from, to, ct);
            _logger.LogInformation("Click-to-call by user {User}: {From} → {To} ({Result})", uid, from, to, r.Ok ? "ok" : r.Error);
            return r.Ok ? Ok(new { message = $"Extension {from} is ringing — pick it up to call {to}." }) : StatusCode(502, new { message = r.Error });
        }

        private static (DateTime At, object Body)? _liveCache;
        private static readonly SemaphoreSlim _liveLock = new(1, 1);

        /// <summary>
        /// The live board: every extension's state right now and each call in progress (who with, how long),
        /// straight from the UCM. Cached 4 s so several supervisors watching costs the UCM one request.
        /// </summary>
        [HttpGet("live")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> Live(CancellationToken ct)
        {
            if (_liveCache is { } c0 && DateTime.UtcNow - c0.At < TimeSpan.FromSeconds(10)) return Ok(c0.Body);
            await _liveLock.WaitAsync(ct);
            try
            {
                if (_liveCache is { } c1 && DateTime.UtcNow - c1.At < TimeSpan.FromSeconds(10)) return Ok(c1.Body);
                if (!_ucm.Configured) return Ok(new { ok = false, error = "The phone system is not connected (Settings › Integrations › Grandstream)." });
                var exts = await _ucm.ExtensionsAsync(ct);
                if (!exts.Ok) return Ok(new { ok = false, error = exts.Error });
                var calls = await _ucm.ActiveCallsAsync(ct);
                var known = await _context.Extensions.AsNoTracking().Include(e => e.User).Include(e => e.Department).Where(e => e.IsActive).ToListAsync(ct);
                var byNumber = known.GroupBy(e => e.ExtensionNumber).ToDictionary(g => g.Key, g => g.First());
                var nowSast = DateTime.UtcNow.AddHours(2);
                int Secs(DateTime? t) => t is { } x ? Math.Max(0, (int)(nowSast - x).TotalSeconds) : 0;
                string? NameOf(string n, string? ucmName) => byNumber.TryGetValue(n, out var k) ? (k.User?.FullName ?? (string.IsNullOrWhiteSpace(ucmName) ? k.Label : ucmName)) : (string.IsNullOrWhiteSpace(ucmName) ? null : ucmName);

                var callList = (calls.Ok ? calls.Value! : new List<ProjectTracker.API.Services.Pbx.UcmCall>()).Select(c => new
                {
                    id = c.Id, from = c.From, fromName = NameOf(c.From, c.FromName), to = c.To, toName = NameOf(c.To, c.ToName),
                    state = c.State, direction = c.Direction, seconds = Secs(c.Since),
                }).OrderByDescending(c => c.seconds).ToList();

                var extList = exts.Value!.Select(e =>
                {
                    var call = callList.FirstOrDefault(c => c.from == e.Extension || c.to == e.Extension);
                    byNumber.TryGetValue(e.Extension, out var k);
                    var other = call == null ? null : call.from == e.Extension ? call.to : call.from;
                    var otherName = call == null ? null : call.from == e.Extension ? call.toName : call.fromName;
                    var status = call != null ? (call.state == "talking" ? "On a call" : "Ringing") : e.Status;
                    return new
                    {
                        extension = e.Extension, name = NameOf(e.Extension, e.Name), department = k?.Department?.Name,
                        status, other, otherName, seconds = call?.seconds, callDirection = call == null ? null : (call.from == e.Extension ? "out" : "in"),
                    };
                }).OrderBy(e => e.extension.Length).ThenBy(e => e.extension).ToList();

                var body = new
                {
                    ok = true, error = calls.Ok ? null : calls.Error, at = DateTime.UtcNow,
                    counts = new
                    {
                        onCall = extList.Count(e => e.status == "On a call"), ringing = extList.Count(e => e.status == "Ringing"),
                        available = extList.Count(e => e.status == "Available"), offline = extList.Count(e => e.status == "Offline"),
                        calls = callList.Count, inbound = callList.Count(c => c.direction == "Inbound"), outbound = callList.Count(c => c.direction == "Outbound"), internalCalls = callList.Count(c => c.direction == "Internal"),
                    },
                    calls = callList, extensions = extList,
                };
                _liveCache = (DateTime.UtcNow, body);
                return Ok(body);
            }
            finally { _liveLock.Release(); }
        }

        /// <summary>
        /// Admin settings → Phone system: the UCM's state, every extension with its live status, IP, the user it
        /// belongs to, where its phone plugs in (Cortex › Network) and its calls today, plus the busiest outside
        /// numbers and calls per hour. Times are UCM local time (SAST).
        /// </summary>
        [HttpGet("overview")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> Overview(CancellationToken ct)
        {
            var today = DateTime.UtcNow.AddHours(2).Date;
            var week = today.AddDays(-6);
            var month = today.AddDays(-29);

            var live = _ucm.Configured ? await _ucm.ExtensionsAsync(ct) : null;
            var calls = live?.Ok == true ? await _ucm.ActiveCallsAsync(ct) : null;
            var known = await _context.Extensions.AsNoTracking().Include(e => e.User).Include(e => e.Department).Where(e => e.IsActive).ToListAsync(ct);
            var byNumber = known.GroupBy(e => e.ExtensionNumber).ToDictionary(g => g.Key, g => g.First());

            var numbers = (live?.Value?.Select(x => x.Extension) ?? Enumerable.Empty<string>()).Union(known.Select(k => k.ExtensionNumber)).Distinct().ToList();
            // Calls per extension: today and last 7 days, as caller or callee (main rows only).
            var weekRows = await _context.CallRecords.AsNoTracking().Where(c => c.StartTime >= week && c.CallType != "")
                .Select(c => new { c.CallerNumber, c.CalleeNumber, c.CallStatus, c.CallType, c.StartTime, c.TalkTime, c.AnsweredBy }).ToListAsync(ct);
            var ips = live?.Value?.Where(x => x.Ip != null).Select(x => x.Ip!).Distinct().ToList() ?? new();
            var phones = await _context.NetworkDevices.AsNoTracking().Where(d => ips.Contains(d.Ip))
                .Select(d => new { d.Ip, d.Mac, d.Vendor, d.SwitchIp, d.SwitchPort, d.PoeWatts, d.Id }).ToListAsync(ct);

            var extensions = numbers.Select(n =>
            {
                var l = live?.Value?.FirstOrDefault(x => x.Extension == n);
                byNumber.TryGetValue(n, out var k);
                var mine = weekRows.Where(c => c.CallerNumber == n || c.CalleeNumber == n || c.AnsweredBy == n).ToList();
                var t = mine.Where(c => c.StartTime >= today).ToList();
                var phone = l?.Ip == null ? null : phones.FirstOrDefault(p => p.Ip == l.Ip);
                return new
                {
                    extension = n,
                    name = k?.User?.FullName ?? (string.IsNullOrWhiteSpace(l?.Name) ? k?.Label : l!.Name),
                    userId = k?.UserId,
                    department = k?.Department?.Name,
                    status = l?.Status ?? (live?.Ok == true ? "Not on the UCM" : "Unknown"),
                    ip = l?.Ip, accountType = l?.AccountType, phoneModel = k?.PhoneModel,
                    mac = phone?.Mac, deviceId = phone?.Id, switchIp = phone?.SwitchIp, switchPort = phone?.SwitchPort, poeWatts = phone?.PoeWatts,
                    callsToday = t.Count,
                    missedToday = t.Count(c => c.CalleeNumber == n && c.CallStatus != "ANSWERED"),
                    talkToday = t.Where(c => c.CallStatus == "ANSWERED").Sum(c => c.TalkTime),
                    callsWeek = mine.Count,
                    lastCall = mine.Count == 0 ? (DateTime?)null : mine.Max(c => c.StartTime),
                };
            }).OrderBy(e => e.extension.Length).ThenBy(e => e.extension).ToList();

            // Outside numbers (not extensions) that call or are called most, last 30 days.
            static bool IsExt(string n) => n.Length is >= 2 and <= 5 && n.All(char.IsDigit);
            var monthRows = await _context.CallRecords.AsNoTracking().Where(c => c.StartTime >= month && c.CallType != "")
                .Select(c => new { c.CallerNumber, c.CalleeNumber, c.CallerName, c.CallType, c.CallStatus, c.StartTime }).ToListAsync(ct);
            var outside = monthRows
                .Select(c => c.CallType == "Inbound" ? new { number = c.CallerNumber, name = c.CallerName, inbound = true, c.CallStatus, c.StartTime }
                                                     : new { number = c.CalleeNumber, name = (string?)null, inbound = false, c.CallStatus, c.StartTime })
                .Where(x => !string.IsNullOrWhiteSpace(x.number) && !IsExt(x.number))
                .GroupBy(x => x.number)
                .Select(g => new
                {
                    number = g.Key, name = g.Select(x => x.name).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x) && x != g.Key),
                    calls = g.Count(), inbound = g.Count(x => x.inbound), outbound = g.Count(x => !x.inbound),
                    missed = g.Count(x => x.inbound && x.CallStatus != "ANSWERED"), last = g.Max(x => x.StartTime)
                })
                .OrderByDescending(x => x.calls).Take(25).ToList();

            var todayRows = weekRows.Where(c => c.StartTime >= today).ToList();
            var hours = Enumerable.Range(6, 14).Select(h => new
            {
                hour = h,
                inbound = todayRows.Count(c => c.StartTime.Hour == h && c.CallType == "Inbound"),
                outbound = todayRows.Count(c => c.StartTime.Hour == h && c.CallType == "Outbound"),
                @internal = todayRows.Count(c => c.StartTime.Hour == h && c.CallType == "Internal"),
            }).ToList();
            var days = Enumerable.Range(0, 7).Select(i => week.AddDays(i)).Select(d => new
            {
                date = d,
                calls = weekRows.Count(c => c.StartTime.Date == d),
                missed = weekRows.Count(c => c.StartTime.Date == d && c.CallType == "Inbound" && c.CallStatus != "ANSWERED"),
            }).ToList();

            var total = await _context.CallRecords.CountAsync(ct);
            var first = total == 0 ? (DateTime?)null : await _context.CallRecords.MinAsync(c => c.StartTime, ct);
            var last = total == 0 ? (DateTime?)null : await _context.CallRecords.MaxAsync(c => c.StartTime, ct);
            var inToday = todayRows.Where(c => c.CallType == "Inbound").ToList();

            return Ok(new
            {
                ucm = new
                {
                    configured = _ucm.Configured, connected = live?.Ok == true, error = live?.Error, address = _ucm.BaseUrl,
                    model = "Grandstream UCM6302A",
                    extensions = live?.Value?.Count ?? 0, online = live?.Value?.Count(x => x.Status != "Offline") ?? 0,
                    lastSync = ProjectTracker.API.Services.Pbx.UcmSyncService.LastCdrSyncAt,
                    lastAdded = ProjectTracker.API.Services.Pbx.UcmSyncService.LastCdrAdded,
                },
                records = new { total, first, last },
                today = new
                {
                    calls = todayRows.Count, inbound = inToday.Count, missed = inToday.Count(c => c.CallStatus != "ANSWERED"),
                    outbound = todayRows.Count(c => c.CallType == "Outbound"), @internal = todayRows.Count(c => c.CallType == "Internal"),
                    talkSeconds = todayRows.Where(c => c.CallStatus == "ANSWERED").Sum(c => c.TalkTime),
                },
                activeCalls = calls?.Value ?? new List<ProjectTracker.API.Services.Pbx.UcmCall>(),
                extensions, outside, hours, days
            });
        }

/// <summary>Every leg the UCM recorded for one call (same unique id or session): rings, transfers, who answered.</summary>
        [HttpGet("calls/{callId}")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<ActionResult> CallLegs(string callId, CancellationToken ct)
        {
            var main = await _context.CallRecords.AsNoTracking().Where(c => c.UniqueId == callId || c.Id.ToString() == callId).OrderBy(c => c.StartTime).FirstOrDefaultAsync(ct);
            if (main == null) return NotFound();
            var lo = main.StartTime.AddMinutes(-2); var hi = (main.EndTime ?? main.StartTime).AddMinutes(30);
            var legs = await _context.CallRecords.AsNoTracking()
                .Where(c => c.StartTime >= lo && c.StartTime <= hi && (c.UniqueId == main.UniqueId || (main.Session != null && c.Session == main.Session)))
                .OrderBy(c => c.StartTime).ThenBy(c => c.Id).ToListAsync(ct);
            return Ok(legs);
        }

        // GET: api/pbx/active-calls
        [HttpGet("active-calls")]
        public async Task<ActionResult<ActiveCallsResponse>> GetActiveCalls(CancellationToken ct)
        {
            if (_ucm.Configured)
            {
                var live = await _ucm.ActiveCallsAsync(ct);
                if (live.Ok)
                {
                    var now = DateTime.UtcNow.AddHours(2); // UCM times are SAST
                    var calls = live.Value!.Select(c =>
                    {
                        var secs = c.Since is { } t ? Math.Max(0, (int)(now - t).TotalSeconds) : 0;
                        var ext = c.Direction == "Inbound" ? c.To : c.From;
                        return new ActiveCallDto
                        {
                            CallId = c.Id, CallerNumber = c.From, CallerName = c.FromName ?? "", CalleeNumber = c.To, CalleeName = c.ToName ?? "",
                            Direction = c.Direction, Status = c.State, StartTime = c.Since ?? now, Duration = secs,
                            DurationFormatted = TimeSpan.FromSeconds(secs).ToString(secs >= 3600 ? @"h\:mm\:ss" : @"m\:ss"),
                            Extension = ext, ExtensionName = c.Direction == "Inbound" ? c.ToName ?? "" : c.FromName ?? "",
                            Answered = c.State == "talking"
                        };
                    }).ToList();
                    return Ok(new ActiveCallsResponse
                    {
                        Live = true,
                        Calls = calls, TotalCalls = calls.Count,
                        InboundCalls = calls.Count(c => c.Direction == "Inbound"), OutboundCalls = calls.Count(c => c.Direction == "Outbound"),
                        InternalCalls = calls.Count(c => c.Direction == "Internal"), Timestamp = DateTime.UtcNow
                    });
                }
                return Ok(new ActiveCallsResponse { Error = live.Error, Timestamp = DateTime.UtcNow });
            }
            // No live PBX connection - return empty
            return Ok(new ActiveCallsResponse
            {
                Calls = new List<ActiveCallDto>(),
                TotalCalls = 0,
                InboundCalls = 0,
                OutboundCalls = 0,
                InternalCalls = 0,
                Timestamp = DateTime.UtcNow
            });
        }

        // GET: api/pbx/extension-status
        [HttpGet("extension-status")]
        public async Task<ActionResult<IEnumerable<ExtensionStatusDto>>> GetExtensionStatuses()
        {
            try
            {
                var extensions = await _context.Extensions
                    .AsNoTracking()
                    .Include(e => e.User)
                    .Include(e => e.Department)
                    .Where(e => e.IsActive)
                    .OrderBy(e => e.ExtensionNumber)
                    .ToListAsync();

                // Live status from the Grandstream UCM when it is set up (fresh read, else the last sync's).
                var live = _ucm.Configured ? await _ucm.ExtensionsAsync() : null;
                var liveList = live?.Ok == true ? live.Value : ProjectTracker.API.Services.Pbx.UcmSyncService.Extensions;
                if (liveList != null)
                {
                    var byNumber = extensions.GroupBy(e => e.ExtensionNumber).ToDictionary(g => g.Key, g => g.First());
                    var at = live?.Ok == true ? DateTime.UtcNow : ProjectTracker.API.Services.Pbx.UcmSyncService.ExtensionsAt ?? DateTime.UtcNow;
                    return Ok(liveList.Select(u =>
                    {
                        byNumber.TryGetValue(u.Extension, out var e);
                        return new ExtensionStatusDto
                        {
                            Extension = u.Extension,
                            Name = e?.User != null ? e.User.FullName : !string.IsNullOrWhiteSpace(u.Name) ? u.Name! : e?.Label ?? "Unassigned",
                            Status = u.Status, StatusText = u.Status, IpAddress = u.Ip ?? "", DeviceType = e?.PhoneModel ?? u.AccountType ?? "",
                            CallerIdName = u.Name, Registered = u.Status != "Offline", LastSeen = at, CurrentCallId = "",
                            DepartmentId = e?.DepartmentId ?? (e?.User?.DepartmentId ?? 0), DepartmentName = e?.Department?.Name ?? ""
                        };
                    }).ToList());
                }

                var result = extensions.Select(e => new ExtensionStatusDto
                {
                    Extension = e.ExtensionNumber,
                    Name = e.User != null ? e.User.FullName : e.Label ?? "Unassigned",
                    Status = "Available", // No live PBX data
                    StatusText = "Available",
                    IpAddress = "",
                    DeviceType = e.PhoneModel ?? "",
                    Registered = true,
                    LastSeen = DateTime.UtcNow,
                    CurrentCallId = "",
                    DepartmentId = e.DepartmentId ?? (e.User?.DepartmentId ?? 0),
                    DepartmentName = e.Department?.Name ?? ""
                }).ToList();

                return Ok(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching extension statuses");
                return StatusCode(500, new { error = "Failed to fetch extension statuses" });
            }
        }

        // GET: api/pbx/status
        [HttpGet("status")]
        public async Task<ActionResult<PbxStatusDto>> GetPbxStatus()
        {
            try
            {
                if (_ucm.Configured)
                {
                    var ext = await _ucm.ExtensionsAsync();
                    var calls = ext.Ok ? await _ucm.ActiveCallsAsync() : null;
                    var records = await _context.CallRecords.CountAsync();
                    return Ok(new PbxStatusDto
                    {
                        Connected = ext.Ok,
                        PbxModel = "Grandstream UCM",
                        FirmwareVersion = ext.Ok ? "Live API" : ext.Error ?? "Not connected",
                        Uptime = $"{records:N0} call records synced" + (ProjectTracker.API.Services.Pbx.UcmSyncService.LastCdrSyncAt is { } s ? $", last pulled {s.AddHours(2):HH:mm}" : ""),
                        ActiveChannels = calls?.Value?.Count ?? 0,
                        RegisteredExtensions = ext.Value?.Count(e => e.Status != "Offline") ?? 0,
                        TotalExtensions = ext.Value?.Count ?? 0,
                        LastUpdated = DateTime.UtcNow
                    });
                }
                var totalExtensions = await _context.Extensions.CountAsync();
                var activeExtensions = await _context.Extensions.CountAsync(e => e.IsActive);
                var totalRecords = await _context.CallRecords.CountAsync();

                var earliest = await _context.CallRecords
                    .OrderBy(c => c.StartTime)
                    .Select(c => c.StartTime)
                    .FirstOrDefaultAsync();

                var latest = await _context.CallRecords
                    .OrderByDescending(c => c.StartTime)
                    .Select(c => c.StartTime)
                    .FirstOrDefaultAsync();

                return Ok(new PbxStatusDto
                {
                    Connected = true,
                    PbxModel = "3CX Phone System",
                    FirmwareVersion = "CDR Import",
                    Uptime = earliest != default ? $"Data from {earliest:yyyy-MM-dd} to {latest:yyyy-MM-dd} ({totalRecords:N0} records)" : "No data",
                    ActiveChannels = 0,
                    MaxChannels = 0,
                    RegisteredExtensions = activeExtensions,
                    TotalExtensions = totalExtensions,
                    LastUpdated = latest != default ? latest : DateTime.UtcNow
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching PBX status");
                return StatusCode(500, new { error = "Failed to fetch PBX status" });
            }
        }

        // GET: api/pbx/test-connection
        [HttpGet("test-connection")]
        public async Task<ActionResult> TestConnection()
        {
            try
            {
                if (_ucm.Configured)
                {
                    var ext = await _ucm.ExtensionsAsync();
                    return Ok(new { success = ext.Ok, message = ext.Ok ? $"Connected to the Grandstream UCM — {ext.Value!.Count} extensions, {ext.Value.Count(e => e.Status != "Offline")} online." : ext.Error });
                }
                var count = await _context.CallRecords.CountAsync();
                return Ok(new
                {
                    success = true,
                    message = $"Connected. {count:N0} call records available."
                });
            }
            catch (Exception ex)
            {
                return Ok(new
                {
                    success = false,
                    message = $"Error: {ex.Message}"
                });
            }
        }

        // GET: api/pbx/stats
        [HttpGet("stats")]
        public async Task<ActionResult> GetCallStats(
            [FromQuery] string? extension,
            [FromQuery] DateTime? startDate,
            [FromQuery] DateTime? endDate)
        {
            try
            {
                var query = _context.CallRecords.AsNoTracking().AsQueryable();

                if (startDate.HasValue)
                    query = query.Where(c => c.StartTime >= startDate.Value);
                if (endDate.HasValue)
                    query = query.Where(c => c.StartTime <= endDate.Value);

                if (!string.IsNullOrWhiteSpace(extension))
                {
                    query = query.Where(c =>
                        c.CallerNumber == extension ||
                        c.CalleeNumber == extension ||
                        c.PremierCaller == extension ||
                        c.AnsweredBy == extension);
                }

                var total = await query.CountAsync();
                var answered = await query.CountAsync(c => c.CallStatus == "ANSWERED");
                var noAnswer = await query.CountAsync(c => c.CallStatus == "NO ANSWER");
                var busy = await query.CountAsync(c => c.CallStatus == "BUSY");
                var failed = await query.CountAsync(c => c.CallStatus == "FAILED");

                var inbound = await query.CountAsync(c => c.CallType == "Inbound");
                var outbound = await query.CountAsync(c => c.CallType == "Outbound");
                var internalCalls = await query.CountAsync(c => c.CallType == "Internal");

                var avgTalkTime = total > 0 ? await query.Where(c => c.TalkTime > 0).AverageAsync(c => (double?)c.TalkTime) ?? 0 : 0;

                return Ok(new
                {
                    totalCalls = total,
                    answered,
                    noAnswer,
                    busy,
                    failed,
                    inbound,
                    outbound,
                    internalCalls,
                    averageTalkTimeSeconds = Math.Round(avgTalkTime, 1),
                    averageTalkTimeFormatted = FormatDuration((int)avgTalkTime),
                    answerRate = total > 0 ? Math.Round((double)answered / total * 100, 1) : 0
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching call stats");
                return StatusCode(500, new { error = "Failed to fetch call stats" });
            }
        }

        #region Helper Methods

        private CdrRecordDto MapToDto(CallRecord r, Dictionary<string, Extension> extLookup)
        {
            var callerExt = extLookup.GetValueOrDefault(r.CallerNumber);
            var calleeExt = extLookup.GetValueOrDefault(r.CalleeNumber);
            var answeredByExt = !string.IsNullOrEmpty(r.AnsweredBy) ? extLookup.GetValueOrDefault(r.AnsweredBy) : null;

            // Determine the extension and extension name for this record
            string ext = "";
            string extName = "";
            if (r.CallerNumber.Length is > 0 and <= 3 && char.IsDigit(r.CallerNumber[0]))
            {
                ext = r.CallerNumber;
                extName = callerExt?.User != null ? callerExt.User.FullName : r.CallerName ?? "";
            }
            else if (r.CalleeNumber.Length is > 0 and <= 3 && char.IsDigit(r.CalleeNumber[0]))
            {
                ext = r.CalleeNumber;
                extName = calleeExt?.User != null ? calleeExt.User.FullName : "";
            }

            // Caller name - prefer user name from extension lookup
            string callerName = callerExt?.User != null
                ? callerExt.User.FullName
                : r.CallerName ?? r.CallerNumber;

            // Callee name
            string calleeName = "";
            if (answeredByExt?.User != null)
                calleeName = answeredByExt.User.FullName;
            else if (calleeExt?.User != null)
                calleeName = calleeExt.User.FullName;
            else
                calleeName = r.AnsweredBy ?? r.CalleeNumber;

            // Trunk name
            string trunkName = !string.IsNullOrEmpty(r.SourceTrunkName) ? r.SourceTrunkName :
                              !string.IsNullOrEmpty(r.DestinationTrunkName) ? r.DestinationTrunkName : "";

            return new CdrRecordDto
            {
                CallId = r.UniqueId ?? r.Id.ToString(),
                CallerNumber = r.CallerNumber,
                CallerName = callerName,
                CallerDepartment = callerExt?.Department?.Name ?? callerExt?.User?.Department?.Name ?? "",
                CalleeNumber = r.CalleeNumber,
                CalleeName = calleeName,
                CalleeDepartment = calleeExt?.Department?.Name ?? calleeExt?.User?.Department?.Name ?? "",
                Direction = r.CallType?.ToLower() ?? "unknown",
                StartTime = r.StartTime,
                AnswerTime = r.AnswerTime ?? r.StartTime,
                EndTime = r.EndTime ?? r.StartTime,
                Duration = r.CallTime,
                DurationFormatted = FormatDuration(r.CallTime),
                BillableSeconds = r.TalkTime,
                Disposition = r.CallStatus,
                TrunkName = trunkName,
                Extension = ext,
                ExtensionName = extName,
                RecordingUrl = r.RecordingFile != null ? $"pbx/recordings/{r.Id}" : "",
                DidNumber = "",
                QueueName = "",
                Source = r.CallerNumber,
                Destination = r.CalleeNumber,
                CallerIdNum = r.PremierCaller ?? r.CallerNumber,
                CallDate = r.StartTime,
                Status = r.CallStatus
            };
        }

        private static string FormatDuration(int totalSeconds)
        {
            if (totalSeconds <= 0) return "0:00";
            var hours = totalSeconds / 3600;
            var minutes = (totalSeconds % 3600) / 60;
            var seconds = totalSeconds % 60;
            if (hours > 0)
                return $"{hours}:{minutes:D2}:{seconds:D2}";
            return $"{minutes}:{seconds:D2}";
        }

        #endregion

        #region DTOs

        public class CdrResponse
        {
            public List<CdrRecordDto> Records { get; set; } = new();
            public int TotalRecords { get; set; }
            public int Page { get; set; }
            public int PageSize { get; set; }
            public int TotalPages { get; set; }
        }

        public class CdrRecordDto
        {
            public string CallId { get; set; } = "";
            public string CallerNumber { get; set; } = "";
            public string CallerName { get; set; } = "";
            public string? CallerDepartment { get; set; }
            public string CalleeNumber { get; set; } = "";
            public string CalleeName { get; set; } = "";
            public string? CalleeDepartment { get; set; }
            public string Direction { get; set; } = "";
            public DateTime StartTime { get; set; }
            public DateTime AnswerTime { get; set; }
            public DateTime EndTime { get; set; }
            public int Duration { get; set; }
            public string DurationFormatted { get; set; } = "";
            public int BillableSeconds { get; set; }
            public string Disposition { get; set; } = "";
            public string TrunkName { get; set; } = "";
            public string Extension { get; set; } = "";
            public string ExtensionName { get; set; } = "";
            public string RecordingUrl { get; set; } = "";
            public string? Summary { get; set; }
            public string? Tags { get; set; }
            public bool FollowUp { get; set; }
            public string? Mood { get; set; }
            public string DidNumber { get; set; } = "";
            public string QueueName { get; set; } = "";
            public string? Source { get; set; }
            public string? Destination { get; set; }
            public string? CallerIdNum { get; set; }
            public DateTime? CallDate { get; set; }
            public string? Status { get; set; }
        }

        public class ActiveCallsResponse
        {
            /// <summary>True when the calls came from the Grandstream UCM just now.</summary>
            public bool Live { get; set; }
            /// <summary>Why live calls could not be read (UCM set up but refused/unreachable).</summary>
            public string? Error { get; set; }
            public List<ActiveCallDto> Calls { get; set; } = new();
            public int TotalCalls { get; set; }
            public int InboundCalls { get; set; }
            public int OutboundCalls { get; set; }
            public int InternalCalls { get; set; }
            public DateTime Timestamp { get; set; }
        }

        public class ActiveCallDto
        {
            public string CallId { get; set; } = "";
            public string CallerNumber { get; set; } = "";
            public string CallerName { get; set; } = "";
            public string CalleeNumber { get; set; } = "";
            public string CalleeName { get; set; } = "";
            public string Direction { get; set; } = "";
            public string Status { get; set; } = "";
            public DateTime StartTime { get; set; }
            public int Duration { get; set; }
            public string DurationFormatted { get; set; } = "";
            public string TrunkName { get; set; } = "";
            public string Extension { get; set; } = "";
            public string ExtensionName { get; set; } = "";
            public bool Answered { get; set; }
            public bool OnHold { get; set; }
            public bool IsRecording { get; set; }
        }

        public class ExtensionStatusDto
        {
            public string Extension { get; set; } = "";
            public string Name { get; set; } = "";
            public string Status { get; set; } = "";
            public string StatusText { get; set; } = "";
            public string IpAddress { get; set; } = "";
            public string DeviceType { get; set; } = "";
            public string? UserAgent { get; set; }
            public string? CallerIdName { get; set; }
            public bool Registered { get; set; }
            public DateTime LastSeen { get; set; }
            public string CurrentCallId { get; set; } = "";
            public int DepartmentId { get; set; }
            public string DepartmentName { get; set; } = "";
        }

        public class PbxStatusDto
        {
            public bool Connected { get; set; }
            public string PbxModel { get; set; } = "";
            public string FirmwareVersion { get; set; } = "";
            public string Uptime { get; set; } = "";
            public int ActiveChannels { get; set; }
            public int MaxChannels { get; set; }
            public int RegisteredExtensions { get; set; }
            public int TotalExtensions { get; set; }
            public DateTime LastUpdated { get; set; }
        }

        #endregion
    }
}
