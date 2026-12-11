using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.AI;
using ProjectTracker.API.Services.AI;
using ProjectTracker.API.Services.Integrations;

namespace ProjectTracker.API.Controllers
{
    /// <summary>
    /// AI workers: model registry, task → model assignments and the background job queue.
    /// Admin endpoints manage models/assignments; any signed-in user can queue a job and see their own results.
    /// </summary>
    [Authorize]
    [ApiController]
    [Route("api/ai")]
    public class AiWorkersController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly IAiModelRouter _router;
        private readonly IAiJobService _jobs;
        private readonly ILogger<AiWorkersController> _log;

        public AiWorkersController(ApplicationDbContext db, IAiModelRouter router, IAiJobService jobs, ILogger<AiWorkersController> log)
        { _db = db; _router = router; _jobs = jobs; _log = log; }

        private int UserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
        private string UserName => User.FindFirst(ClaimTypes.Name)?.Value ?? User.FindFirst("name")?.Value ?? User.Identity?.Name ?? "user";
        private bool IsAdmin => User.IsInRole("Admin") || User.IsInRole("Super Admin");
        private async Task<string?> MyDepartmentAsync()
        {
            var uid = UserId; if (uid == 0) return null;
            return await _db.Users.AsNoTracking().Where(u => u.UserId == uid).Select(u => u.Department != null ? u.Department.Name : null).FirstOrDefaultAsync();
        }
        private const string Masked = "••••••••";

        // ───────────────────────── Models ─────────────────────────

        public record ModelDto(int Id, string Name, string Provider, string BaseUrl, string ModelId, bool HasApiKey, string Roles, string? Window,
            int MaxParallel, int ContextTokens, int MaxOutputTokens, int TimeoutSeconds, bool IsEnabled, bool IsBuiltIn, string? Notes,
            DateTime? LastCheckedAt, bool? LastCheckOk, string? LastCheckMessage, int? LastLatencyMs, double? LastTokensPerSecond, bool InWindow, DateTime UpdatedAt, string? UpdatedBy);

        private ModelDto ToDto(AiModel m) => new(m.Id, m.Name, m.Provider, m.BaseUrl, m.ModelId, !string.IsNullOrEmpty(m.ApiKeyEncrypted), m.Roles, m.Window,
            m.MaxParallel, m.ContextTokens, m.MaxOutputTokens, m.TimeoutSeconds, m.IsEnabled, m.IsBuiltIn, m.Notes,
            m.LastCheckedAt, m.LastCheckOk, m.LastCheckMessage, m.LastLatencyMs, m.LastTokensPerSecond, _router.InWindow(m), m.UpdatedAt, m.UpdatedBy);

        [HttpGet("models")]
        public async Task<IActionResult> Models()
        {
            await _router.EnsureBuiltInsAsync();
            var list = await _db.AiModels.AsNoTracking().OrderByDescending(m => m.IsBuiltIn).ThenBy(m => m.Name).ToListAsync();
            return Ok(new { models = list.Select(ToDto), providers = AiProviders.All, nowLocal = AiModelRouter.NowSast() });
        }

        public class ModelSave
        {
            public string Name { get; set; } = "";
            public string Provider { get; set; } = AiProviders.Ollama;
            public string BaseUrl { get; set; } = "";
            public string ModelId { get; set; } = "";
            /// <summary>Plain key; "••••••••" = keep; empty = clear.</summary>
            public string? ApiKey { get; set; }
            public string Roles { get; set; } = "worker";
            public string? Window { get; set; }
            public int MaxParallel { get; set; } = 1;
            public int ContextTokens { get; set; } = 8192;
            public int MaxOutputTokens { get; set; } = 2048;
            public int TimeoutSeconds { get; set; } = 600;
            public bool IsEnabled { get; set; } = true;
            public string? Notes { get; set; }
        }

        [HttpPost("models")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> CreateModel([FromBody] ModelSave s)
        {
            var err = Validate(s); if (err != null) return BadRequest(new { message = err });
            if (await _db.AiModels.AnyAsync(m => m.Name == s.Name.Trim())) return Conflict(new { message = "A model with that name already exists." });
            var m = new AiModel { CreatedAt = DateTime.UtcNow };
            Apply(m, s);
            _db.AiModels.Add(m);
            await _db.SaveChangesAsync();
            return Ok(ToDto(m));
        }

        [HttpPut("models/{id:int}")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> UpdateModel(int id, [FromBody] ModelSave s)
        {
            var m = await _db.AiModels.FindAsync(id); if (m == null) return NotFound();
            var err = Validate(s); if (err != null) return BadRequest(new { message = err });
            if (await _db.AiModels.AnyAsync(x => x.Id != id && x.Name == s.Name.Trim())) return Conflict(new { message = "A model with that name already exists." });
            Apply(m, s);
            await _db.SaveChangesAsync();
            return Ok(ToDto(m));
        }

        [HttpDelete("models/{id:int}")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> DeleteModel(int id)
        {
            var m = await _db.AiModels.FindAsync(id); if (m == null) return NotFound();
            if (m.IsBuiltIn) return BadRequest(new { message = "Built-in models can be disabled but not deleted." });
            _db.AiModels.Remove(m);
            await _db.SaveChangesAsync();
            return NoContent();
        }

        /// <summary>Probe: quick = reachable + model listed; full = generates a short reply and measures tok/s.</summary>
        [HttpPost("models/{id:int}/test")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> TestModel(int id, [FromQuery] bool full = true, CancellationToken ct = default)
        {
            var m = await _db.AiModels.FindAsync(id); if (m == null) return NotFound();
            var r = await _router.ProbeAsync(m, full, ct);
            m.LastCheckedAt = DateTime.UtcNow; m.LastCheckOk = r.Ok; m.LastCheckMessage = r.Message; m.LastLatencyMs = r.LatencyMs;
            if (r.TokensPerSecond != null) m.LastTokensPerSecond = r.TokensPerSecond;
            await _db.SaveChangesAsync(ct);
            return Ok(new { r.Ok, r.Message, r.LatencyMs, r.TokensPerSecond, r.AvailableModels, model = ToDto(m) });
        }

        /// <summary>Try a URL before saving: lists the models the server offers.</summary>
        [HttpPost("models/discover")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> Discover([FromBody] ModelSave s, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(s.BaseUrl)) return BadRequest(new { message = "Enter the server URL first." });
            var probe = new AiModel { Name = "probe", Provider = s.Provider, BaseUrl = s.BaseUrl.Trim(), ModelId = s.ModelId ?? "", TimeoutSeconds = 15, ApiKeyEncrypted = string.IsNullOrWhiteSpace(s.ApiKey) || s.ApiKey == Masked ? null : SecretProtector.Protect(s.ApiKey) };
            var r = await _router.ProbeAsync(probe, false, ct);
            return Ok(new { r.Ok, r.Message, r.LatencyMs, r.AvailableModels });
        }

        private static string? Validate(ModelSave s)
        {
            if (string.IsNullOrWhiteSpace(s.Name) || s.Name.Trim().Length < 3) return "Give the model a name (at least 3 characters).";
            if (!AiProviders.All.Contains(s.Provider)) return "Unknown provider.";
            if (s.Provider != AiProviders.Claude && !Uri.TryCreate(s.BaseUrl?.Trim(), UriKind.Absolute, out var u) ) return "Server URL must be a full URL, e.g. http://192.168.10.60:11434";
            if (string.IsNullOrWhiteSpace(s.ModelId)) return "Model id is required (e.g. qwen2.5:14b-instruct-q4_K_M).";
            if (!string.IsNullOrWhiteSpace(s.Window) && !AiModelRouter.TryParseWindow(s.Window, out _, out _)) return "Window must look like 00:00-06:00.";
            return null;
        }

        private void Apply(AiModel m, ModelSave s)
        {
            m.Name = s.Name.Trim(); m.Provider = s.Provider; m.BaseUrl = (s.BaseUrl ?? "").Trim().TrimEnd('/'); m.ModelId = s.ModelId.Trim();
            m.Roles = string.IsNullOrWhiteSpace(s.Roles) ? "worker" : string.Join(",", s.Roles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.ToLowerInvariant()).Distinct());
            m.Window = string.IsNullOrWhiteSpace(s.Window) ? null : s.Window.Trim();
            m.MaxParallel = Math.Clamp(s.MaxParallel, 1, 8); m.ContextTokens = Math.Clamp(s.ContextTokens, 1024, 400000); m.MaxOutputTokens = Math.Clamp(s.MaxOutputTokens, 128, 32000); m.TimeoutSeconds = Math.Clamp(s.TimeoutSeconds, 30, 3600);
            m.IsEnabled = s.IsEnabled; m.Notes = s.Notes?.Trim();
            if (s.ApiKey == null || s.ApiKey == Masked) { /* keep */ }
            else if (s.ApiKey.Length == 0) m.ApiKeyEncrypted = null;
            else m.ApiKeyEncrypted = SecretProtector.Protect(s.ApiKey.Trim());
            m.UpdatedAt = DateTime.UtcNow; m.UpdatedBy = UserName;
        }

        // ───────────────────────── Tasks / assignments ─────────────────────────

        [HttpGet("tasks")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> Tasks()
        {
            await _router.EnsureBuiltInsAsync();
            var assignments = await _db.AiTaskAssignments.AsNoTracking().ToListAsync();
            var flows = await _db.FlowDefinitions.AsNoTracking().Where(f => !f.IsTemplate && f.GraphJson.Contains("\"ai_analyze\"") && !f.GraphJson.Contains("\"taskKey\":\"ai.")).Select(f => new { f.Id, f.Name, f.TriggerType, f.IsEnabled, f.Category }).ToListAsync();
            var since = DateTime.UtcNow.AddDays(-7);
            var stats = await _db.AiJobs.AsNoTracking().Where(j => j.CreatedAt >= since).GroupBy(j => j.TaskKey)
                .Select(g => new { Key = g.Key, Done = g.Count(j => j.Status == AiJobStatus.Done), Failed = g.Count(j => j.Status == AiJobStatus.Failed), Queued = g.Count(j => j.Status == AiJobStatus.Queued), Last = g.Max(j => j.FinishedAt) }).ToListAsync();

            object Row(string key, string title, string description, string group, string defaultRole, bool overnightable, int? flowId)
            {
                var a = assignments.FirstOrDefault(x => x.TaskKey == key);
                var st = stats.FirstOrDefault(x => x.Key == key);
                return new { key, title, description, group, defaultRole, overnightable, flowId, modelId = a?.ModelId, fallbackModelId = a?.FallbackModelId, runOvernight = a?.RunOvernight ?? false, isEnabled = a?.IsEnabled ?? true, done7d = st?.Done ?? 0, failed7d = st?.Failed ?? 0, queued = st?.Queued ?? 0, lastRunAt = st?.Last };
            }
            var rows = AiTaskCatalog.BuiltIn.Select(t => Row(t.Key, t.Title, t.Description, t.Group, t.DefaultRole, t.Overnightable, null)).ToList();
            rows.AddRange(flows.Select(f => Row($"flow:{f.Id}", f.Name, $"Flow ({f.TriggerType}{(f.IsEnabled ? "" : ", disabled")}) — its Welly-analyses steps. Unassigned = uses the default flow step model.", "Flows · " + (f.Category ?? "General"), "worker", true, f.Id)));
            return Ok(rows);
        }

        public record AssignDto(int? ModelId, int? FallbackModelId, bool RunOvernight, bool IsEnabled);

        [HttpPut("tasks/{key}")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> Assign(string key, [FromBody] AssignDto d)
        {
            if (!AiTaskCatalog.BuiltIn.Any(t => t.Key == key) && !AiTaskCatalog.IsFlowKey(key)) return BadRequest(new { message = "Unknown task." });
            if (d.ModelId != null && !await _db.AiModels.AnyAsync(m => m.Id == d.ModelId)) return BadRequest(new { message = "Model not found." });
            if (d.FallbackModelId != null && !await _db.AiModels.AnyAsync(m => m.Id == d.FallbackModelId)) return BadRequest(new { message = "Fallback model not found." });
            var a = await _db.AiTaskAssignments.FirstOrDefaultAsync(x => x.TaskKey == key);
            if (a == null) { a = new AiTaskAssignment { TaskKey = key }; _db.AiTaskAssignments.Add(a); }
            a.ModelId = d.ModelId; a.FallbackModelId = d.FallbackModelId == d.ModelId ? null : d.FallbackModelId; a.RunOvernight = d.RunOvernight; a.IsEnabled = d.IsEnabled; a.UpdatedAt = DateTime.UtcNow; a.UpdatedBy = UserName;
            await _db.SaveChangesAsync();
            return Ok(new { a.TaskKey, a.ModelId, a.FallbackModelId, a.RunOvernight, a.IsEnabled });
        }

        // ───────────────────────── Jobs ─────────────────────────

        public class EnqueueDto
        {
            public string? TaskKey { get; set; }
            public string? Title { get; set; }
            public string Prompt { get; set; } = "";
            public string? SystemPrompt { get; set; }
            public JsonNode? Input { get; set; }
            public List<AiJobField>? Fields { get; set; }
            public string When { get; set; } = "overnight";
            public int Priority { get; set; } = 5;
            public int? ModelId { get; set; }
            public string? Department { get; set; }
            public string? EntityType { get; set; }
            public string? EntityKey { get; set; }
            public string Source { get; set; } = "widget";
        }

        [HttpPost("jobs")]
        public async Task<IActionResult> Enqueue([FromBody] EnqueueDto d, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(d.Prompt)) return BadRequest(new { message = "Tell Welly what to do." });
            if (d.Prompt.Length > 20000) return BadRequest(new { message = "The instructions are too long (20 000 characters max)." });
            var dept = d.Department ?? await MyDepartmentAsync();
            var job = await _jobs.EnqueueAsync(new AiJobRequest
            {
                TaskKey = d.TaskKey ?? AiTaskCatalog.AdHoc, Title = d.Title ?? "", Prompt = d.Prompt, SystemPrompt = d.SystemPrompt, Input = d.Input, Fields = d.Fields,
                When = d.When, Priority = d.Priority, ModelId = IsAdmin ? d.ModelId : null, Source = d.Source, Department = dept,
                EntityType = d.EntityType, EntityKey = d.EntityKey, RequestedByUserId = UserId, RequestedByName = UserName, NotifyUserId = UserId
            }, ct);
            var model = job.ModelId != null ? await _router.GetAsync(job.ModelId.Value, ct) : await _router.ResolveAsync(job.TaskKey, false, ct);
            return Ok(new { job.Id, job.Status, job.When, model = model?.Name, window = model?.Window, willRun = model == null ? "no model configured" : job.When == "now" ? "as soon as the model is free" : _router.InWindow(model) ? "now (window open)" : $"when {model.Name}'s window opens ({model.Window})" });
        }

        /// <summary>Jobs list. Admins see everything; others see their own and their department's findings.</summary>
        [HttpGet("jobs")]
        public async Task<IActionResult> Jobs([FromQuery] string? status, [FromQuery] string? department, [FromQuery] string? taskKey, [FromQuery] bool mine = false, [FromQuery] int take = 50, [FromQuery] DateTime? since = null)
        {
            var q = _db.AiJobs.AsNoTracking().AsQueryable();
            if (!IsAdmin || mine)
            {
                var dept = await MyDepartmentAsync();
                var uid = UserId;
                q = mine ? q.Where(j => j.RequestedByUserId == uid) : q.Where(j => j.RequestedByUserId == uid || j.NotifyUserId == uid || (dept != null && j.Department == dept));
            }
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(j => j.Status == status);
            if (!string.IsNullOrWhiteSpace(department)) q = q.Where(j => j.Department == department);
            if (!string.IsNullOrWhiteSpace(taskKey)) q = q.Where(j => j.TaskKey == taskKey);
            if (since != null) q = q.Where(j => (j.FinishedAt ?? j.CreatedAt) >= since);
            var list = await q.OrderByDescending(j => j.FinishedAt ?? j.CreatedAt).Take(Math.Clamp(take, 1, 500))
                .Select(j => new { j.Id, j.TaskKey, j.Title, j.Status, j.When, j.Priority, j.Summary, j.Error, j.RanOnModelName, j.Source, j.Department, j.RequestedByName, j.CreatedAt, j.StartedAt, j.FinishedAt, j.DurationMs, j.CompletionTokens, j.Acknowledged, j.EntityType, j.EntityKey, j.FlowRunId })
                .ToListAsync();
            return Ok(list);
        }

        [HttpGet("jobs/{id:int}")]
        public async Task<IActionResult> Job(int id)
        {
            var j = await _db.AiJobs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (j == null) return NotFound();
            if (!IsAdmin && j.RequestedByUserId != UserId && j.NotifyUserId != UserId && j.Department != await MyDepartmentAsync()) return Forbid();
            return Ok(j);
        }

        [HttpPost("jobs/{id:int}/ack")]
        public async Task<IActionResult> Ack(int id) { var j = await _db.AiJobs.FindAsync(id); if (j == null) return NotFound(); j.Acknowledged = true; await _db.SaveChangesAsync(); return NoContent(); }

        [HttpPost("jobs/{id:int}/cancel")]
        public async Task<IActionResult> Cancel(int id)
        {
            var j = await _db.AiJobs.FindAsync(id); if (j == null) return NotFound();
            if (!IsAdmin && j.RequestedByUserId != UserId) return Forbid();
            if (j.Status != AiJobStatus.Queued) return Conflict(new { message = "Only queued jobs can be cancelled." });
            j.Status = AiJobStatus.Cancelled; j.FinishedAt = DateTime.UtcNow; await _db.SaveChangesAsync(); return NoContent();
        }

        /// <summary>Re-queue a failed job, or run a queued one immediately (ignores the window).</summary>
        [HttpPost("jobs/{id:int}/run")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> RunNow(int id, CancellationToken ct)
        {
            var j = await _db.AiJobs.FindAsync(id); if (j == null) return NotFound();
            if (j.Status == AiJobStatus.Running) return Conflict(new { message = "Already running." });
            j.Status = AiJobStatus.Queued; j.When = "now"; j.NotBefore = null; j.Attempts = Math.Min(j.Attempts, 2); await _db.SaveChangesAsync(ct);
            _ = Task.Run(() => _jobs.ExecuteAsync(id, CancellationToken.None));
            return Accepted(new { j.Id, j.Status });
        }

        [HttpGet("status")]
        public async Task<IActionResult> Status(CancellationToken ct) => Ok(await _jobs.StatusAsync(ct));

        /// <summary>The catalog of built-in task kinds (for widgets / Welly tooling).</summary>
        [HttpGet("catalog")]
        public IActionResult Catalog() => Ok(AiTaskCatalog.BuiltIn);
    }
}
