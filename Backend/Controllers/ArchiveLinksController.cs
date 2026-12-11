using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Archives;
using ProjectTracker.API.Services.Archives;

namespace ProjectTracker.API.Controllers
{
    /// <summary>
    /// Who owns which NAS email archive. Users get their own linked archives (GET mine); admins review
    /// Overseer's matches: list, evidence, confirm, reassign, reject, unlink, and start a scan.
    /// </summary>
    [Authorize]
    [ApiController]
    [Route("api/archive-links")]
    public class ArchiveLinksController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly IArchiveOwnerScanner _scanner;
        private readonly ILogger<ArchiveLinksController> _log;

        public ArchiveLinksController(ApplicationDbContext db, IArchiveOwnerScanner scanner, ILogger<ArchiveLinksController> log)
        { _db = db; _scanner = scanner; _log = log; }

        private int UserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
        private string UserName => User.FindFirst(ClaimTypes.Name)?.Value ?? User.FindFirst("name")?.Value ?? User.Identity?.Name ?? "admin";

        // ───────────────────────── Signed-in user ─────────────────────────

        /// <summary>The signed-in user's archives (auto-matched or confirmed). Opened via api/archives/* with company=mine&amp;file={id}.</summary>
        [HttpGet("mine")]
        public async Task<IActionResult> Mine()
        {
            var uid = UserId;
            var list = await _db.EmailArchiveLinks.AsNoTracking()
                .Where(l => l.UserId == uid && ArchiveLinkStatus.Visible.Contains(l.Status))
                .OrderBy(l => l.Company).ThenBy(l => l.FileName)
                .Select(l => new { l.Id, l.FileName, l.Company, l.SizeBytes, l.FileModifiedAt, l.Status, l.DetectedOwnerEmail })
                .ToListAsync();
            return Ok(list);
        }

        // ───────────────────────── Admin review ─────────────────────────

        [HttpGet]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? q)
        {
            var query = _db.EmailArchiveLinks.AsNoTracking().AsQueryable();
            if (status == "linked") query = query.Where(l => l.UserId != null && ArchiveLinkStatus.Visible.Contains(l.Status));
            else if (status == "unlinked") query = query.Where(l => !(l.UserId != null && ArchiveLinkStatus.Visible.Contains(l.Status)));
            else if (!string.IsNullOrWhiteSpace(status) && status != "all") query = query.Where(l => l.Status == status);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var t = q.Trim();
                query = query.Where(l => l.RelativePath.Contains(t) || (l.DetectedOwnerEmail != null && l.DetectedOwnerEmail.Contains(t)) || (l.DetectedOwnerName != null && l.DetectedOwnerName.Contains(t))
                                         || (l.User != null && (l.User.Name.Contains(t) || l.User.Surname.Contains(t) || l.User.Email.Contains(t))));
            }
            var items = await query
                .OrderBy(l => l.Status == ArchiveLinkStatus.NeedsReview ? 0 : l.Status == ArchiveLinkStatus.AutoMatched ? 1 : l.Status == ArchiveLinkStatus.Unreadable ? 2 : 3)
                .ThenByDescending(l => l.Confidence).ThenBy(l => l.RelativePath)
                .Select(l => new
                {
                    l.Id, l.RelativePath, l.FileName, l.Company, l.SizeBytes, l.DetectedOwnerName, l.DetectedOwnerEmail, l.UserId,
                    userName = l.User != null ? l.User.Name + " " + l.User.Surname : null, userEmail = l.User != null ? l.User.Email : null,
                    l.Confidence, l.Status, l.Reason, l.Error, hasAiOpinion = l.AiOpinionJson != null, l.ScannedAt, l.ReviewedAt, l.ReviewedBy
                }).ToListAsync();
            var counts = await _db.EmailArchiveLinks.AsNoTracking().GroupBy(l => l.Status).Select(g => new { status = g.Key, count = g.Count() }).ToListAsync();
            var linked = await _db.EmailArchiveLinks.AsNoTracking().CountAsync(l => l.UserId != null && ArchiveLinkStatus.Visible.Contains(l.Status));
            var linkedUsers = await _db.EmailArchiveLinks.AsNoTracking().Where(l => l.UserId != null && ArchiveLinkStatus.Visible.Contains(l.Status)).Select(l => l.UserId).Distinct().CountAsync();
            return Ok(new { items, counts, linked, linkedUsers, onNas = NasCount(), scan = _scanner.Status });
        }

        [HttpGet("{id:int}")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> Get(int id)
        {
            var l = await _db.EmailArchiveLinks.AsNoTracking().Include(x => x.User).FirstOrDefaultAsync(x => x.Id == id);
            if (l == null) return NotFound();
            var events = await _db.EmailArchiveLinkEvents.AsNoTracking().Where(e => e.LinkId == id).OrderByDescending(e => e.At).Take(100).ToListAsync();
            return Ok(new
            {
                l.Id, l.RelativePath, l.FileName, l.Company, l.SizeBytes, l.FileModifiedAt, l.DetectedOwnerName, l.DetectedOwnerEmail, l.UserId,
                userName = l.User != null ? l.User.Name + " " + l.User.Surname : null, userEmail = l.User?.Email,
                l.Confidence, l.Status, l.Reason, l.Error, l.ScannedAt, l.ScannedBy, l.ReviewedAt, l.ReviewedBy,
                evidence = Parse(l.EvidenceJson), aiOpinion = Parse(l.AiOpinionJson), events
            });
        }

        public record DecisionDto(int? UserId, string? Note);

        /// <summary>Confirm the suggested owner (or the given user).</summary>
        [HttpPost("{id:int}/confirm")]
        [Authorize(Roles = "Super Admin,Admin")]
        public Task<IActionResult> Confirm(int id, [FromBody] DecisionDto? d) => Decide(id, d?.UserId, d?.Note, reassign: false);

        /// <summary>Give the archive to another user (confirmed).</summary>
        [HttpPost("{id:int}/reassign")]
        [Authorize(Roles = "Super Admin,Admin")]
        public Task<IActionResult> Reassign(int id, [FromBody] DecisionDto d) => Decide(id, d?.UserId, d?.Note, reassign: true);

        private async Task<IActionResult> Decide(int id, int? userId, string? note, bool reassign)
        {
            var l = await _db.EmailArchiveLinks.FirstOrDefaultAsync(x => x.Id == id);
            if (l == null) return NotFound();
            var target = userId ?? l.UserId;
            if (target == null) return BadRequest(new { message = "Pick the user this archive belongs to." });
            if (reassign && userId == null) return BadRequest(new { message = "Pick the user to reassign the archive to." });
            var user = await _db.Users.AsNoTracking().Where(u => u.UserId == target).Select(u => new { u.UserId, u.Name, u.Surname, u.Email }).FirstOrDefaultAsync();
            if (user == null) return BadRequest(new { message = "That user does not exist." });

            var from = l.UserId;
            var changed = from != target;
            l.UserId = target; l.Status = ArchiveLinkStatus.Confirmed; l.ReviewedAt = DateTime.UtcNow; l.ReviewedBy = UserName; l.UpdatedAt = DateTime.UtcNow;
            _db.EmailArchiveLinkEvents.Add(new EmailArchiveLinkEvent
            {
                LinkId = l.Id, Actor = UserName, Action = changed ? "reassigned" : "confirmed", FromUserId = from, ToUserId = target, Confidence = l.Confidence,
                Detail = ArchiveOwnerScanner.Short($"{(changed ? "Reassigned to" : "Confirmed")} {user.Name} {user.Surname} <{user.Email}>{(string.IsNullOrWhiteSpace(note) ? "" : ": " + note.Trim())}", 1000)
            });
            await _db.SaveChangesAsync();
            _log.LogInformation("Archive link {Id} ({Path}) {Action} by {By}: user {From} -> {To}", l.Id, l.RelativePath, changed ? "reassigned" : "confirmed", UserName, from, target);
            return Ok(new { l.Id, l.Status, l.UserId });
        }

        /// <summary>This archive belongs to nobody on the intranet. Overseer leaves it alone from now on.</summary>
        [HttpPost("{id:int}/reject")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> Reject(int id, [FromBody] DecisionDto? d)
        {
            var l = await _db.EmailArchiveLinks.FirstOrDefaultAsync(x => x.Id == id);
            if (l == null) return NotFound();
            var from = l.UserId;
            l.UserId = null; l.Status = ArchiveLinkStatus.Rejected; l.ReviewedAt = DateTime.UtcNow; l.ReviewedBy = UserName; l.UpdatedAt = DateTime.UtcNow;
            _db.EmailArchiveLinkEvents.Add(new EmailArchiveLinkEvent { LinkId = l.Id, Actor = UserName, Action = "rejected", FromUserId = from, Detail = ArchiveOwnerScanner.Short("No intranet owner" + (string.IsNullOrWhiteSpace(d?.Note) ? "" : ": " + d!.Note!.Trim()), 1000) });
            await _db.SaveChangesAsync();
            _log.LogInformation("Archive link {Id} ({Path}) rejected by {By}", l.Id, l.RelativePath, UserName);
            return Ok(new { l.Id, l.Status });
        }

        /// <summary>Take the archive away from its user and put it back in the review queue.</summary>
        [HttpPost("{id:int}/unlink")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> Unlink(int id, [FromBody] DecisionDto? d)
        {
            var l = await _db.EmailArchiveLinks.FirstOrDefaultAsync(x => x.Id == id);
            if (l == null) return NotFound();
            var from = l.UserId;
            l.UserId = null; l.Status = ArchiveLinkStatus.NeedsReview; l.ReviewedAt = DateTime.UtcNow; l.ReviewedBy = UserName; l.UpdatedAt = DateTime.UtcNow;
            _db.EmailArchiveLinkEvents.Add(new EmailArchiveLinkEvent { LinkId = l.Id, Actor = UserName, Action = "unlinked", FromUserId = from, Detail = ArchiveOwnerScanner.Short("Unlinked" + (string.IsNullOrWhiteSpace(d?.Note) ? "" : ": " + d!.Note!.Trim()), 1000) });
            await _db.SaveChangesAsync();
            _log.LogInformation("Archive link {Id} ({Path}) unlinked by {By} (was user {From})", l.Id, l.RelativePath, UserName, from);
            return Ok(new { l.Id, l.Status });
        }

        /// <summary>Read one archive again now. Only for archives without an admin decision.</summary>
        [HttpPost("{id:int}/rescan")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> Rescan(int id, [FromQuery] bool ai = true, CancellationToken ct = default)
        {
            var l = await _db.EmailArchiveLinks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (l == null) return NotFound();
            if (ArchiveLinkStatus.IsHumanDecision(l.Status)) return Conflict(new { message = "An admin already decided this archive. Unlink it first to let Overseer look again." });
            try { await _scanner.RescanOneAsync(id, ai, ct); }
            catch (FileNotFoundException ex) { return NotFound(new { message = ex.Message }); }
            return await Get(id);
        }

        public record ScanDto(string? Mode, bool? AskOverseer);

        [HttpPost("scan")]
        [Authorize(Roles = "Super Admin,Admin")]
        public IActionResult Scan([FromBody] ScanDto? d)
        {
            var started = _scanner.Start(d?.Mode ?? "new", d?.AskOverseer ?? true, UserId, UserName);
            if (!started) return Conflict(new { message = "Overseer is already scanning the archives.", scan = _scanner.Status });
            return Accepted(new { scan = _scanner.Status });
        }

        [HttpGet("scan")]
        [Authorize(Roles = "Super Admin,Admin")]
        public IActionResult ScanStatus() => Ok(_scanner.Status);

        [HttpPost("scan/stop")]
        [Authorize(Roles = "Super Admin,Admin")]
        public IActionResult StopScan() { _scanner.Stop(); return Ok(_scanner.Status); }

        /// <summary>Users to pick from when reassigning.</summary>
        [HttpGet("users")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> Users() => Ok(await _db.Users.AsNoTracking().Where(u => u.IsActive)
            .OrderBy(u => u.Name).ThenBy(u => u.Surname).Select(u => new { id = u.UserId, name = u.Name + " " + u.Surname, u.Email }).ToListAsync());

        private static (int Count, DateTime At) _nasCache;
        /// <summary>How many PST files are on the NAS (cached 5 minutes; listing the share is not free).</summary>
        private int? NasCount()
        {
            if (DateTime.UtcNow - _nasCache.At < TimeSpan.FromMinutes(5)) return _nasCache.Count;
            try
            {
                var root = HttpContext.RequestServices.GetRequiredService<IConfiguration>()["Archives:Path"] ?? "/app/archives";
                if (!Directory.Exists(root)) return null;
                _nasCache = (PstArchiveReader.EnumeratePstFiles(root).Count(), DateTime.UtcNow);
                return _nasCache.Count;
            }
            catch (Exception ex) { _log.LogWarning(ex, "Could not count archives on the NAS"); return null; }
        }

        private static JsonNode? Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JsonNode.Parse(json); } catch { return null; }
        }
    }
}
