using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;
using ProjectTracker.API.Services.AI;
using ProjectTracker.API.Services.Flows;

namespace ProjectTracker.API.Controllers
{
    /// <summary>
    /// AI insights: switch the AI flows and AI Home widgets on/off (admins), and the widgets' data.
    /// Which model runs each one is set under Admin settings › AI models &amp; tasks (task keys ai.flow.* / ai.widget.*).
    /// </summary>
    [Authorize]
    [ApiController]
    public class AiInsightsController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly IAiInsightsService _svc;
        private readonly IMemoryCache _cache;
        private readonly IServiceScopeFactory _scopes;

        public AiInsightsController(ApplicationDbContext db, IAiInsightsService svc, IMemoryCache cache, IServiceScopeFactory scopes)
        { _db = db; _svc = svc; _cache = cache; _scopes = scopes; }

        private string UserName => User.Identity?.Name ?? User.GetUserId()?.ToString() ?? "admin";

        // ───────────── Admin: list / switch on / run now ─────────────

        [HttpGet("api/ai-insights")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> List(CancellationToken ct)
        {
            await _svc.EnsureSetupAsync(ct);
            var keys = AiInsightCatalog.All.Select(f => f.Key).ToList();
            var assignments = await _db.AiTaskAssignments.AsNoTracking().Include(a => a.Model).Include(a => a.FallbackModel).Where(a => keys.Contains(a.TaskKey)).ToListAsync(ct);
            var flowNames = AiInsightCatalog.All.Where(f => f.FlowName != null).Select(f => f.FlowName!).ToList();
            var flows = await _db.FlowDefinitions.AsNoTracking().Where(d => !d.IsTemplate && flowNames.Contains(d.Name))
                .Select(d => new { d.Id, d.Name, d.IsEnabled, d.LastScheduledRunAt }).ToListAsync(ct);
            var settingKeys = AiInsightCatalog.All.Select(AiInsightCatalog.SettingKey).ToList();
            var settings = await _db.SystemSettings.AsNoTracking().Where(s => settingKeys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
            var jobs = await _db.AiJobs.AsNoTracking().Where(j => keys.Contains(j.TaskKey)).GroupBy(j => j.TaskKey)
                .Select(g => g.OrderByDescending(j => j.Id).Select(j => new { j.TaskKey, j.Status, j.Summary, j.Error, j.FinishedAt, j.RanOnModelName }).First()).ToListAsync(ct);

            return Ok(AiInsightCatalog.All.Select(f =>
            {
                var a = assignments.FirstOrDefault(x => x.TaskKey == f.Key);
                var flow = f.FlowName == null ? null : flows.FirstOrDefault(x => x.Name == f.FlowName);
                var last = jobs.FirstOrDefault(j => j.TaskKey == f.Key);
                var enabled = f.Kind == AiInsightCatalog.FlowKind ? flow?.IsEnabled == true
                    : string.Equals(settings.GetValueOrDefault(AiInsightCatalog.SettingKey(f)), "true", StringComparison.OrdinalIgnoreCase);
                return new
                {
                    f.Key, f.Slug, f.Kind, f.Title, f.Question, f.Description, f.Gap, f.Schedule, enabled,
                    flowId = flow?.Id, defaultModel = f.DefaultModel, defaultFallback = f.FallbackModel,
                    modelId = a?.ModelId, modelName = a?.Model?.Name, modelEnabled = a?.Model?.IsEnabled, fallbackModelName = a?.FallbackModel?.Name,
                    lastRunAt = last?.FinishedAt, lastStatus = last?.Status, lastSummary = last?.Summary ?? last?.Error, lastModel = last?.RanOnModelName
                };
            }));
        }

        public record EnabledDto(bool Enabled);

        [HttpPut("api/ai-insights/{slug}/enabled")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> SetEnabled(string slug, [FromBody] EnabledDto d, CancellationToken ct)
        {
            var f = AiInsightCatalog.Find(slug);
            if (f == null) return NotFound(new { message = "Unknown AI insight." });
            await _svc.EnsureSetupAsync(ct);
            if (f.Kind == AiInsightCatalog.FlowKind)
            {
                var def = await _db.FlowDefinitions.FirstOrDefaultAsync(x => !x.IsTemplate && x.Name == f.FlowName, ct);
                if (def == null) return NotFound(new { message = $"The flow \"{f.FlowName}\" was deleted. Restart the backend to create it again." });
                if (d.Enabled && !def.IsEnabled) def.LastScheduledRunAt = DateTime.UtcNow; // first run at its next scheduled time, not the moment it is switched on
                def.IsEnabled = d.Enabled; def.UpdatedAt = DateTime.UtcNow; def.UpdatedByUserId = User.GetUserId();
            }
            else
            {
                var key = AiInsightCatalog.SettingKey(f);
                var s = await _db.SystemSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
                if (s == null) { s = new SystemSetting { Key = key, Description = $"AI insights: {f.Title} shown on Home" }; _db.SystemSettings.Add(s); }
                s.Value = d.Enabled ? "true" : "false"; s.UpdatedAt = DateTime.UtcNow;
                s.UpdatedBy = UserName.Length > 200 ? UserName[..200] : UserName;
                _cache.Remove("ai-insights:enabled");
            }
            await _db.SaveChangesAsync(ct);
            return Ok(new { f.Slug, enabled = d.Enabled });
        }

        /// <summary>Run a flow now (one run a day per flow; a second call the same day is skipped while that run is open), or re-word a widget.</summary>
        [HttpPost("api/ai-insights/{slug}/run")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> RunNow(string slug, CancellationToken ct)
        {
            var f = AiInsightCatalog.Find(slug);
            if (f == null) return NotFound(new { message = "Unknown AI insight." });
            await _svc.EnsureSetupAsync(ct);
            if (f.Kind == AiInsightCatalog.FlowKind)
            {
                var def = await _db.FlowDefinitions.AsNoTracking().FirstOrDefaultAsync(x => !x.IsTemplate && x.Name == f.FlowName, ct);
                if (def == null) return NotFound(new { message = "The flow was deleted." });
                // In the background: the model may take minutes (or time out) and the page should not wait.
                var id = def.Id;
                _ = Task.Run(async () =>
                {
                    using var scope = _scopes.CreateScope();
                    var engine = scope.ServiceProvider.GetRequiredService<IFlowEngine>();
                    var log = scope.ServiceProvider.GetRequiredService<ILogger<AiInsightsController>>();
                    try { var n = await engine.RunScheduledNowAsync(id); log.LogInformation("AI insight {Flow}: {N} run(s) started by hand", f.FlowName, n); }
                    catch (Exception ex) { log.LogWarning(ex, "AI insight {Flow}: run now failed", f.FlowName); }
                });
                return Ok(new { started = true, flowId = id, message = "Started. If there is something to report, a run appears on the Flows page and its task goes to the team." });
            }
            var data = await AiInsightData.ForAsync(f, _db, ct);
            var ai = _svc.WidgetText(f, data, force: true);
            return Ok(new { started = true, message = data.Count == 0 ? "Nothing to report right now, so the model was not asked." : "The model is wording it; the widget shows it when ready.", ai });
        }

        /// <summary>Which AI widgets are switched on (so Home only offers those).</summary>
        [HttpGet("api/ai-insights/enabled")]
        public async Task<IActionResult> Enabled(CancellationToken ct)
        {
            var list = await _cache.GetOrCreateAsync("ai-insights:enabled", async e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
                var keys = AiInsightCatalog.All.Where(f => f.Kind == AiInsightCatalog.WidgetKind).ToDictionary(AiInsightCatalog.SettingKey, f => f.Slug);
                var on = await _db.SystemSettings.AsNoTracking().Where(s => keys.Keys.Contains(s.Key) && s.Value == "true").Select(s => s.Key).ToListAsync(ct);
                return on.Select(k => keys[k]).ToList();
            });
            return Ok(list);
        }

        // ───────────── Home widgets (same card shape as api/home/widgets/act/*) ─────────────

        [HttpGet("api/home/widgets/act/ai-handoff-brief")]
        [Authorize(Roles = "Super Admin,Admin")]
        public Task<IActionResult> HandoffBrief(CancellationToken ct) => Widget(AiInsightCatalog.HandoffBrief, ct);

        [HttpGet("api/home/widgets/act/ai-overdue-plan")]
        [RequireModule("sales", "logistics")]
        public Task<IActionResult> OverduePlan(CancellationToken ct) => Widget(AiInsightCatalog.OverduePlan, ct);

        [HttpGet("api/home/widgets/act/ai-shadow-repeats")]
        [Authorize(Roles = "Super Admin,Admin")]
        public Task<IActionResult> ShadowRepeats(CancellationToken ct) => Widget(AiInsightCatalog.ShadowRepeats, ct);

        private async Task<IActionResult> Widget(string key, CancellationToken ct)
        {
            var f = AiInsightCatalog.Find(key)!;
            if (!await _svc.IsWidgetEnabledAsync(f, ct))
                return Ok(new { disabled = true, count = 0, rows = Array.Empty<object>(), scope = "all", scopes = new[] { "all" } });
            var data = await _cache.GetOrCreateAsync($"ai-insights:data:{f.Slug}", async e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(3);
                return await AiInsightData.ForAsync(f, _db, ct);
            });
            var ai = _svc.WidgetText(f, data!);
            var oldest = data!.Rows.Where(r => r.Since != null).OrderBy(r => r.Since).FirstOrDefault();
            return Ok(new
            {
                disabled = false, count = data.Count, value = data.Value, summary = data.Summary,
                oldestSince = oldest?.Since, oldestLabel = oldest?.Title,
                rows = data.Rows.Select(r => new { title = r.Title, detail = r.Detail, since = r.Since, daysLeft = r.DaysLeft, amount = r.Amount, tone = r.Tone, route = r.Route }),
                scope = "all", scopes = new[] { "all" },
                ai = ai == null ? null : new { text = ai.Text, model = ai.Model, at = ai.At, pending = ai.Pending, error = ai.Error }
            });
        }
    }
}
