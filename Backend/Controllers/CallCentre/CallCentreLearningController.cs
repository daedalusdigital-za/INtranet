using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;
using ProjectTracker.API.Models.CallCentre;
using ProjectTracker.API.Services;
using ProjectTracker.API.Services.CallCentre;

namespace ProjectTracker.API.Controllers.CallCentre
{
    /// <summary>
    /// Call Centre training library (files, links, videos; "required" items with completion ticks) and knowledge-base
    /// articles (scripts, objection handling, product FAQs). Articles are also fed into the intranet's AI knowledge base
    /// (category "Call Centre") so the assistants can answer from them. Supervisors and admins edit; everyone reads.
    /// </summary>
    [ApiController]
    [Route("api/call-centre")]
    [Authorize]
    [RequireModule("call_centre")]
    public class CallCentreLearningController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly CallCentreAccess _access;
        private readonly IKnowledgeBaseService _kb;
        private readonly ILogger<CallCentreLearningController> _log;

        public CallCentreLearningController(ApplicationDbContext db, CallCentreAccess access, IKnowledgeBaseService kb, ILogger<CallCentreLearningController> log)
        { _db = db; _access = access; _kb = kb; _log = log; }

        private static string Root(string sub) => Path.Combine(Directory.GetCurrentDirectory(), "uploads", "call-centre", sub);

        // ---------------- Training ----------------

        [HttpGet("training")]
        public async Task<ActionResult> Training([FromQuery] string? category, [FromQuery] string? company)
        {
            var v = await _access.ForAsync(User);
            var q = _db.TrainingItems.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(category)) q = q.Where(t => t.Category == category);
            if (!string.IsNullOrWhiteSpace(company)) { var co = CallCentreRules.CanonicalCompany(company); q = q.Where(t => t.Company == null || t.Company == co); }
            var items = (await q.OrderByDescending(t => t.Required).ThenBy(t => t.Category).ThenBy(t => t.Title).ToListAsync())
                .Where(t => v.Scope.Allows(t.Company)).ToList();
            var ids = items.Select(t => t.Id).ToList();
            var done = await _db.TrainingCompletions.AsNoTracking().Where(c => ids.Contains(c.TrainingItemId)).ToListAsync();
            var agents = await _access.VisibleAgentIdsAsync(v, null);
            return Ok(items.Select(t => new
            {
                t.Id, t.Title, t.Category, t.Company, t.Kind, t.Url, t.FileName, t.Description, t.Required, t.CreatedAt,
                hasFile = t.FilePath != null,
                completedByMe = done.Any(c => c.TrainingItemId == t.Id && c.UserId == v.UserId),
                completedCount = done.Count(c => c.TrainingItemId == t.Id && agents.Contains(c.UserId)),
                agentCount = agents.Count,
            }));
        }

        [HttpPost("training")]
        [RequestSizeLimit(105_000_000)]
        public async Task<ActionResult> AddTraining([FromForm] string title, [FromForm] string? category, [FromForm] string? company, [FromForm] string? url,
                                                    [FromForm] string? description, [FromForm] bool required, IFormFile? file)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            if (string.IsNullOrWhiteSpace(title)) return BadRequest(new { message = "Give it a title." });
            if (file == null && string.IsNullOrWhiteSpace(url)) return BadRequest(new { message = "Attach a file or paste a link." });
            if (!string.IsNullOrWhiteSpace(url) && !(Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https"))
                return BadRequest(new { message = "Links must start with http:// or https://" });
            var co = string.IsNullOrWhiteSpace(company) ? null : CallCentreRules.CanonicalCompany(company);
            var item = new TrainingItem
            {
                Title = title.Trim(), Category = category?.Trim(), Company = co != null && CallCentreAccess.Companies.Contains(co) ? co : null,
                Description = description?.Trim(), Required = required, CreatedByUserId = v.UserId, CreatedAt = CallCentreAccess.NowSast,
                Url = string.IsNullOrWhiteSpace(url) ? null : url.Trim(),
                Kind = file != null ? "file" : (url!.Contains("youtu", StringComparison.OrdinalIgnoreCase) || url.Contains("vimeo", StringComparison.OrdinalIgnoreCase) ? "video" : "link"),
            };
            if (file != null)
            {
                if (file.Length > 100_000_000) return BadRequest(new { message = "Files must be under 100 MB." });
                Directory.CreateDirectory(Root("training"));
                var safe = Path.GetFileName(file.FileName);
                var stored = $"{Guid.NewGuid():N}{Path.GetExtension(safe)}";
                await using (var fs = System.IO.File.Create(Path.Combine(Root("training"), stored))) await file.CopyToAsync(fs);
                item.FilePath = stored; item.FileName = safe;
                if (file.ContentType.StartsWith("video/")) item.Kind = "video";
            }
            _db.TrainingItems.Add(item);
            await _db.SaveChangesAsync();
            return Ok(new { item.Id });
        }

        [HttpGet("training/{id:int}/file")]
        public async Task<ActionResult> TrainingFile(int id)
        {
            var t = await _db.TrainingItems.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (t?.FilePath == null) return NotFound();
            var path = Path.Combine(Root("training"), Path.GetFileName(t.FilePath));
            if (!System.IO.File.Exists(path)) return NotFound(new { message = "The file is missing on the server." });
            new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider().TryGetContentType(t.FileName ?? path, out var type);
            return PhysicalFile(path, type ?? "application/octet-stream", t.FileName, enableRangeProcessing: true);
        }

        [HttpDelete("training/{id:int}")]
        public async Task<ActionResult> DeleteTraining(int id)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            var t = await _db.TrainingItems.FirstOrDefaultAsync(x => x.Id == id);
            if (t == null) return NotFound();
            _db.TrainingItems.Remove(t);
            await _db.SaveChangesAsync();
            if (t.FilePath != null) { try { System.IO.File.Delete(Path.Combine(Root("training"), Path.GetFileName(t.FilePath))); } catch { /* best effort */ } }
            return Ok(new { ok = true });
        }

        [HttpPost("training/{id:int}/complete")]
        public async Task<ActionResult> Complete(int id, [FromQuery] bool done = true)
        {
            var v = await _access.ForAsync(User);
            if (!await _db.TrainingItems.AnyAsync(x => x.Id == id)) return NotFound();
            var row = await _db.TrainingCompletions.FirstOrDefaultAsync(c => c.TrainingItemId == id && c.UserId == v.UserId);
            if (done && row == null) _db.TrainingCompletions.Add(new TrainingCompletion { TrainingItemId = id, UserId = v.UserId, CompletedAt = CallCentreAccess.NowSast });
            if (!done && row != null) _db.TrainingCompletions.Remove(row);
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }

        // ---------------- Knowledge base ----------------

        [HttpGet("kb")]
        public async Task<ActionResult> Articles([FromQuery] string? q, [FromQuery] string? category, [FromQuery] string? company)
        {
            var v = await _access.ForAsync(User);
            var query = _db.KbArticles.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(category)) query = query.Where(a => a.Category == category);
            if (!string.IsNullOrWhiteSpace(company)) { var co = CallCentreRules.CanonicalCompany(company); query = query.Where(a => a.Company == null || a.Company == co); }
            if (!string.IsNullOrWhiteSpace(q)) { var t = q.Trim(); query = query.Where(a => a.Title.Contains(t) || a.Body.Contains(t) || (a.Tags != null && a.Tags.Contains(t))); }
            var rows = await query.OrderBy(a => a.Category).ThenBy(a => a.Title).Take(500).ToListAsync();
            return Ok(rows.Where(a => v.Scope.Allows(a.Company)).Select(a => new { a.Id, a.Title, a.Category, a.Company, a.Body, a.Tags, a.UpdatedAt, a.UpdatedByName }));
        }

        public class ArticleIn
        {
            public string Title { get; set; } = "";
            public string? Category { get; set; }
            public string? Company { get; set; }
            public string Body { get; set; } = "";
            public string? Tags { get; set; }
        }

        [HttpPost("kb")]
        public Task<ActionResult> CreateArticle([FromBody] ArticleIn body) => SaveArticle(null, body);

        [HttpPut("kb/{id:int}")]
        public Task<ActionResult> UpdateArticle(int id, [FromBody] ArticleIn body) => SaveArticle(id, body);

        private async Task<ActionResult> SaveArticle(int? id, ArticleIn body)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            if (string.IsNullOrWhiteSpace(body.Title) || string.IsNullOrWhiteSpace(body.Body)) return BadRequest(new { message = "Title and text are required." });
            KbArticle? a;
            if (id is int existing) { a = await _db.KbArticles.FirstOrDefaultAsync(x => x.Id == existing); if (a == null) return NotFound(); }
            else { a = new KbArticle(); _db.KbArticles.Add(a); }
            var co = string.IsNullOrWhiteSpace(body.Company) ? null : CallCentreRules.CanonicalCompany(body.Company);
            a.Title = body.Title.Trim().Length > 200 ? body.Title.Trim()[..200] : body.Title.Trim();
            a.Category = body.Category?.Trim(); a.Company = co != null && CallCentreAccess.Companies.Contains(co) ? co : null;
            a.Body = body.Body; a.Tags = body.Tags?.Trim();
            a.UpdatedByUserId = v.UserId; a.UpdatedByName = (await _access.UserNamesAsync(new[] { v.UserId })).GetValueOrDefault(v.UserId);
            a.UpdatedAt = CallCentreAccess.NowSast;
            await _db.SaveChangesAsync();
            await FeedAiAsync(a);
            return Ok(new { a.Id });
        }

        /// <summary>Write the article to uploads/call-centre/kb/{id}.md and (re)index it for the AI assistants. Best effort.</summary>
        private async Task FeedAiAsync(KbArticle a)
        {
            try
            {
                Directory.CreateDirectory(Root("kb"));
                var path = Path.Combine(Root("kb"), $"article-{a.Id}.md");
                await System.IO.File.WriteAllTextAsync(path, $"# {a.Title}\n\nCategory: {a.Category}\nCompany: {a.Company ?? "All"}\nTags: {a.Tags}\n\n{a.Body}\n");
                var docId = await _kb.IngestDocumentAsync(path, new KnowledgeBaseUploadDto { Title = a.Title, Category = "Call Centre", Tags = a.Tags, Description = a.Category });
                if (docId > 0 && a.KnowledgeBaseDocumentId != docId) { a.KnowledgeBaseDocumentId = docId; await _db.SaveChangesAsync(); }
            }
            catch (Exception ex) { _log.LogWarning(ex, "Couldn't add Call Centre article {Id} to the AI knowledge base", a.Id); }
        }

        [HttpDelete("kb/{id:int}")]
        public async Task<ActionResult> DeleteArticle(int id)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            var a = await _db.KbArticles.FirstOrDefaultAsync(x => x.Id == id);
            if (a == null) return NotFound();
            _db.KbArticles.Remove(a);
            await _db.SaveChangesAsync();
            try
            {
                if (a.KnowledgeBaseDocumentId is int d) await _kb.DeleteDocumentAsync(d);
                var path = Path.Combine(Root("kb"), $"article-{a.Id}.md");
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
            catch (Exception ex) { _log.LogWarning(ex, "Couldn't remove Call Centre article {Id} from the AI knowledge base", id); }
            return Ok(new { ok = true });
        }
    }
}
