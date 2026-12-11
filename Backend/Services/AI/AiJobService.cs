using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.AI;
using ProjectTracker.API.Services.Flows;

namespace ProjectTracker.API.Services.AI
{
    public sealed class AiJobRequest
    {
        public string TaskKey { get; set; } = AiTaskCatalog.AdHoc;
        public string Title { get; set; } = string.Empty;
        public string Prompt { get; set; } = string.Empty;
        public string? SystemPrompt { get; set; }
        public JsonNode? Input { get; set; }
        /// <summary>[{key, description}] — when set the answer is parsed into ResultJson.</summary>
        public List<AiJobField>? Fields { get; set; }
        /// <summary>now | overnight</summary>
        public string When { get; set; } = "overnight";
        public int Priority { get; set; } = 5;
        public int? ModelId { get; set; }
        public string Source { get; set; } = "api";
        public int? FlowRunId { get; set; }
        public string? FlowStepId { get; set; }
        public string? EntityType { get; set; }
        public string? EntityKey { get; set; }
        public string? Department { get; set; }
        public int? RequestedByUserId { get; set; }
        public string? RequestedByName { get; set; }
        public int? NotifyUserId { get; set; }
        public string? CompletionEvent { get; set; }
    }
    public sealed record AiJobField(string Key, string Description);

    public interface IAiJobService
    {
        Task<AiJob> EnqueueAsync(AiJobRequest req, CancellationToken ct = default);
        /// <summary>Run one job right now on this thread (used by the runner and by "Run now").</summary>
        Task<AiJob> ExecuteAsync(int jobId, CancellationToken ct = default);
        /// <summary>Status snapshot for widgets / admin.</summary>
        Task<AiQueueStatus> StatusAsync(CancellationToken ct = default);
        /// <summary>Currently executing job id (0 = idle).</summary>
        int RunningJobId { get; }
    }

    public sealed class AiQueueStatus
    {
        public int Queued { get; set; }
        public int Running { get; set; }
        public int DoneToday { get; set; }
        public int FailedToday { get; set; }
        public int? RunningJobId { get; set; }
        public string? RunningTitle { get; set; }
        public DateTime? RunningSince { get; set; }
        public List<AiWorkerStatus> Workers { get; set; } = new();
        public DateTime NowLocal { get; set; }
    }
    public sealed class AiWorkerStatus
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Provider { get; set; } = "";
        public string ModelId { get; set; } = "";
        public string? Window { get; set; }
        public bool Enabled { get; set; }
        public bool InWindow { get; set; }
        public bool? Online { get; set; }
        public string? LastCheckMessage { get; set; }
        public DateTime? LastCheckedAt { get; set; }
        public double? TokensPerSecond { get; set; }
        public int QueuedFor { get; set; }
        public string? WindowOpensIn { get; set; }
    }

    public sealed class AiJobService : IAiJobService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly IAiModelRouter _router;
        private readonly ILogger<AiJobService> _log;
        private volatile int _running;
        public int RunningJobId => _running;

        public AiJobService(IServiceScopeFactory scopes, IAiModelRouter router, ILogger<AiJobService> log)
        { _scopes = scopes; _router = router; _log = log; }

        public async Task<AiJob> EnqueueAsync(AiJobRequest r, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(r.Prompt)) throw new ArgumentException("A prompt is required.");
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var job = new AiJob
            {
                TaskKey = string.IsNullOrWhiteSpace(r.TaskKey) ? AiTaskCatalog.AdHoc : r.TaskKey,
                Title = string.IsNullOrWhiteSpace(r.Title) ? Truncate(r.Prompt, 120) : Truncate(r.Title, 200),
                Prompt = r.Prompt, SystemPrompt = r.SystemPrompt,
                InputJson = r.Input?.ToJsonString(),
                FieldsJson = r.Fields is { Count: > 0 } ? JsonSerializer.Serialize(r.Fields) : null,
                When = r.When == "now" ? "now" : "overnight", Priority = Math.Clamp(r.Priority, 1, 9),
                ModelId = r.ModelId, Source = r.Source, FlowRunId = r.FlowRunId, FlowStepId = r.FlowStepId,
                EntityType = r.EntityType, EntityKey = r.EntityKey, Department = r.Department,
                RequestedByUserId = r.RequestedByUserId, RequestedByName = r.RequestedByName, NotifyUserId = r.NotifyUserId,
                CompletionEvent = r.CompletionEvent ?? "ai.job.completed"
            };
            db.AiJobs.Add(job);
            await db.SaveChangesAsync(ct);
            _log.LogInformation("AI job {Id} queued ({Task}, {When}): {Title}", job.Id, job.TaskKey, job.When, job.Title);
            return job;
        }

        public async Task<AiJob> ExecuteAsync(int jobId, CancellationToken ct = default)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var job = await db.AiJobs.FirstOrDefaultAsync(j => j.Id == jobId, ct) ?? throw new KeyNotFoundException("Job not found");
            if (job.Status is AiJobStatus.Running) return job;

            var model = job.ModelId != null ? await _router.GetAsync(job.ModelId.Value, ct) : null;
            model ??= await _router.ResolveAsync(job.TaskKey, requireAvailableNow: false, ct);
            if (model == null)
            {
                job.Status = AiJobStatus.Failed; job.Error = "No AI model is configured for this task."; job.FinishedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct); return job;
            }

            job.Status = AiJobStatus.Running; job.StartedAt = DateTime.UtcNow; job.Attempts++; job.Error = null;
            await db.SaveChangesAsync(ct);
            _running = job.Id;
            try
            {
                var fields = string.IsNullOrWhiteSpace(job.FieldsJson) ? null : JsonSerializer.Deserialize<List<AiJobField>>(job.FieldsJson);
                var system = job.SystemPrompt ?? DefaultSystem(fields);
                var user = string.IsNullOrWhiteSpace(job.InputJson) ? job.Prompt : $"INSTRUCTIONS:\n{job.Prompt}\n\nDATA:\n{PrettyJson(job.InputJson, model.ContextTokens)}";
                var c = await _router.CompleteAsync(model, system, user, null, 0.3f, ct);

                job.ResultText = c.Text; job.PromptTokens = c.PromptTokens; job.CompletionTokens = c.CompletionTokens; job.DurationMs = c.DurationMs;
                job.RanOnModelId = model.Id; job.RanOnModelName = model.Name;
                if (fields is { Count: > 0 })
                {
                    var parsed = IAiModelRouter.ExtractJsonObject(c.Text);
                    job.ResultJson = parsed?.ToJsonString();
                    job.Summary = Truncate(parsed?["summary"]?.ToString() ?? parsed?[fields[0].Key]?.ToString() ?? FirstLine(c.Text), 300);
                }
                else job.Summary = Truncate(FirstLine(c.Text), 300);
                job.Status = AiJobStatus.Done; job.FinishedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                _log.LogInformation("AI job {Id} done on {Model} in {Ms} ms", job.Id, model.Name, job.DurationMs);
                await AfterDoneAsync(scope.ServiceProvider, job, true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                job.Error = Truncate(ex.Message, 1000);
                job.Status = job.Attempts >= 3 ? AiJobStatus.Failed : AiJobStatus.Queued; // retry up to 3 times
                job.NotBefore = job.Status == AiJobStatus.Queued ? DateTime.UtcNow.AddMinutes(10) : null;
                if (job.Status == AiJobStatus.Failed) job.FinishedAt = DateTime.UtcNow;
                job.RanOnModelId = model.Id; job.RanOnModelName = model.Name;
                await db.SaveChangesAsync(CancellationToken.None);
                _log.LogWarning(ex, "AI job {Id} attempt {N} failed on {Model}", job.Id, job.Attempts, model.Name);
                if (job.Status == AiJobStatus.Failed) await AfterDoneAsync(scope.ServiceProvider, job, false);
            }
            finally { _running = 0; }
            return job;
        }

        private async Task AfterDoneAsync(IServiceProvider sp, AiJob job, bool ok)
        {
            try
            {
                var ids = new[] { job.RequestedByUserId, job.NotifyUserId }.Where(i => i is > 0).Select(i => i!.Value).Distinct().ToList();
                if (ids.Count > 0)
                {
                    var notify = sp.GetService<INotificationBroadcaster>();
                    if (notify != null)
                        await notify.NotifyUsersAsync(ids, new NotificationPayload
                        {
                            Type = "info",
                            Title = ok ? $"Welly finished: {job.Title}" : $"Welly couldn't finish: {job.Title}",
                            Body = ok ? (job.Summary ?? "Result ready.") + $" — by {job.RanOnModelName}" : job.Error ?? "Failed",
                            Url = $"/dashboard?aiJob={job.Id}"
                        });
                }
                var events = sp.GetService<IFlowEventPublisher>();
                if (events != null && !string.IsNullOrWhiteSpace(job.CompletionEvent))
                {
                    var payload = new JsonObject
                    {
                        ["jobId"] = job.Id, ["taskKey"] = job.TaskKey, ["title"] = job.Title, ["status"] = job.Status, ["summary"] = job.Summary,
                        ["result"] = job.ResultText, ["model"] = job.RanOnModelName, ["department"] = job.Department,
                        ["entityType"] = job.EntityType, ["entityKey"] = job.EntityKey, ["flowRunId"] = job.FlowRunId, ["source"] = job.Source
                    };
                    if (!string.IsNullOrWhiteSpace(job.ResultJson)) { try { payload["fields"] = JsonNode.Parse(job.ResultJson); } catch { } }
                    events.Publish(job.CompletionEvent, payload, "ai_job", job.Id.ToString());
                }
            }
            catch (Exception ex) { _log.LogWarning(ex, "AI job {Id} post-processing failed", job.Id); }
        }

        public async Task<AiQueueStatus> StatusAsync(CancellationToken ct = default)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var nowLocal = AiModelRouter.NowSast();
            var dayStartUtc = TimeZoneInfo.ConvertTimeToUtc(nowLocal.Date, TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "South Africa Standard Time" : "Africa/Johannesburg"));
            var s = new AiQueueStatus
            {
                Queued = await db.AiJobs.CountAsync(j => j.Status == AiJobStatus.Queued, ct),
                Running = await db.AiJobs.CountAsync(j => j.Status == AiJobStatus.Running, ct),
                DoneToday = await db.AiJobs.CountAsync(j => j.Status == AiJobStatus.Done && j.FinishedAt >= dayStartUtc, ct),
                FailedToday = await db.AiJobs.CountAsync(j => j.Status == AiJobStatus.Failed && j.FinishedAt >= dayStartUtc, ct),
                NowLocal = nowLocal
            };
            var running = await db.AiJobs.AsNoTracking().Where(j => j.Status == AiJobStatus.Running).OrderBy(j => j.StartedAt).FirstOrDefaultAsync(ct);
            if (running != null) { s.RunningJobId = running.Id; s.RunningTitle = running.Title; s.RunningSince = running.StartedAt; }

            var models = await db.AiModels.AsNoTracking().OrderByDescending(m => m.IsBuiltIn).ThenBy(m => m.Name).ToListAsync(ct);
            var assignments = await db.AiTaskAssignments.AsNoTracking().ToListAsync(ct);
            var queued = await db.AiJobs.AsNoTracking().Where(j => j.Status == AiJobStatus.Queued).Select(j => new { j.TaskKey, j.ModelId }).ToListAsync(ct);
            foreach (var m in models)
            {
                var keys = assignments.Where(a => a.ModelId == m.Id).Select(a => a.TaskKey).ToHashSet();
                s.Workers.Add(new AiWorkerStatus
                {
                    Id = m.Id, Name = m.Name, Provider = m.Provider, ModelId = m.ModelId, Window = m.Window, Enabled = m.IsEnabled,
                    InWindow = _router.InWindow(m, nowLocal), Online = m.LastCheckOk, LastCheckMessage = m.LastCheckMessage, LastCheckedAt = m.LastCheckedAt,
                    TokensPerSecond = m.LastTokensPerSecond,
                    QueuedFor = queued.Count(q => q.ModelId == m.Id || (q.ModelId == null && keys.Contains(q.TaskKey))),
                    WindowOpensIn = OpensIn(m, nowLocal)
                });
            }
            return s;
        }

        private string? OpensIn(AiModel m, DateTime nowLocal)
        {
            if (!m.IsEnabled || string.IsNullOrWhiteSpace(m.Window) || _router.InWindow(m, nowLocal)) return null;
            if (!AiModelRouter.TryParseWindow(m.Window, out var from, out _)) return null;
            var next = nowLocal.Date.Add(from); if (next <= nowLocal) next = next.AddDays(1);
            var d = next - nowLocal; return d.TotalHours >= 1 ? $"{(int)d.TotalHours}h {d.Minutes:00}m" : $"{d.Minutes}m";
        }

        private static string DefaultSystem(List<AiJobField>? fields)
        {
            var baseText = "You are Welly, the operations analyst for ProMed Technologies / Rocket Freight. Work carefully from the data you are given; never invent figures. Write in plain South African business English.";
            if (fields is not { Count: > 0 }) return baseText;
            return baseText + "\nReply with ONLY a JSON object (no prose, no markdown fences) with exactly these keys:\n" + string.Join("\n", fields.Select(f => $"- \"{f.Key}\": {f.Description}")) + "\nUse plain strings/numbers/booleans. If something is unknown use null.";
        }

        private static string PrettyJson(string json, int contextTokens)
        {
            // Keep the data well inside the model's context (≈4 chars/token, leave half for the prompt + answer).
            var budget = Math.Max(4000, contextTokens * 4 / 2);
            try { json = JsonNode.Parse(json)?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? json; } catch { }
            return json.Length <= budget ? json : json[..budget] + "\n… (truncated)";
        }

        private static string FirstLine(string s) { var t = (s ?? "").Trim(); var i = t.IndexOf('\n'); return i > 0 ? t[..i] : t; }
        private static string Truncate(string? s, int n) => string.IsNullOrEmpty(s) ? "" : s.Length <= n ? s : s[..n] + "…";
    }

    /// <summary>
    /// Drains the AI job queue. "now" jobs run as soon as any usable model is enabled; "overnight" jobs wait until the
    /// assigned model's time window is open (e.g. the Qwen PC from 00:00 to 06:00). One job at a time per model.
    /// Also probes every enabled model every 10 minutes so the admin page and widgets show live status.
    /// </summary>
    public sealed class AiJobRunner : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly IAiJobService _jobs;
        private readonly IAiModelRouter _router;
        private readonly ILogger<AiJobRunner> _log;
        private DateTime _lastProbe = DateTime.MinValue;

        public AiJobRunner(IServiceScopeFactory scopes, IAiJobService jobs, IAiModelRouter router, ILogger<AiJobRunner> log)
        { _scopes = scopes; _jobs = jobs; _router = router; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(20), ct);
            try { await _router.EnsureBuiltInsAsync(ct); } catch (Exception ex) { _log.LogWarning(ex, "AI model seeding failed"); }
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (DateTime.UtcNow - _lastProbe > TimeSpan.FromMinutes(10)) { await ProbeAllAsync(ct); _lastProbe = DateTime.UtcNow; }
                    var ran = await RunNextAsync(ct);
                    await Task.Delay(ran ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(30), ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception ex) { _log.LogError(ex, "AI job runner loop error"); await Task.Delay(TimeSpan.FromMinutes(1), ct); }
            }
        }

        private async Task<bool> RunNextAsync(CancellationToken ct)
        {
            int jobId;
            using (var scope = _scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                if (await db.AiJobs.AnyAsync(j => j.Status == AiJobStatus.Running, ct))
                {
                    // Recover a job stuck in "running" after a restart (older than 2 h)
                    var stuck = await db.AiJobs.Where(j => j.Status == AiJobStatus.Running && j.StartedAt < DateTime.UtcNow.AddHours(-2)).ToListAsync(ct);
                    foreach (var s in stuck) { s.Status = AiJobStatus.Queued; s.Error = "Recovered after restart"; }
                    if (stuck.Count > 0) await db.SaveChangesAsync(ct);
                    if (_jobs.RunningJobId != 0 || stuck.Count == 0) return false;
                }
                var now = DateTime.UtcNow;
                var candidates = await db.AiJobs.AsNoTracking()
                    .Where(j => j.Status == AiJobStatus.Queued && (j.NotBefore == null || j.NotBefore <= now))
                    .OrderBy(j => j.Priority).ThenBy(j => j.CreatedAt).Take(25).ToListAsync(ct);
                if (candidates.Count == 0) return false;

                jobId = 0;
                foreach (var j in candidates)
                {
                    var m = j.ModelId != null ? await _router.GetAsync(j.ModelId.Value, ct) : await _router.ResolveAsync(j.TaskKey, requireAvailableNow: j.When == "overnight", ct);
                    if (m == null || !m.IsEnabled) continue;
                    // Overnight jobs honour the model's window; "now" jobs run whenever the model is enabled.
                    if (j.When == "overnight" && !_router.InWindow(m)) continue;
                    if (m.LastCheckOk == false && m.LastCheckedAt > DateTime.UtcNow.AddMinutes(-5)) continue; // known offline right now
                    jobId = j.Id; break;
                }
                if (jobId == 0) return false;
            }
            await _jobs.ExecuteAsync(jobId, ct);
            return true;
        }

        private async Task ProbeAllAsync(CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var models = await db.AiModels.Where(m => m.IsEnabled).ToListAsync(ct);
            foreach (var m in models)
            {
                var r = await _router.ProbeAsync(m, fullRoundTrip: false, ct);
                m.LastCheckedAt = DateTime.UtcNow; m.LastCheckOk = r.Ok; m.LastCheckMessage = r.Message; m.LastLatencyMs = r.LatencyMs;
            }
            await db.SaveChangesAsync(ct);
        }
    }
}
