using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;
using ProjectTracker.API.Models.AI;

namespace ProjectTracker.API.Services.AI
{
    // ─────────────────────────────────────────────────────────────────────────────────────────────
    // AI workers: each one takes over a routine a real person was recorded doing (Shadow) or describes in their
    // blueprint. Workers run on a schedule, many at once, each on the model the admin picked for its task key
    // (Admin settings › AI models & tasks). Safe, reversible steps Welly does itself ("done"); everything else is
    // prepared for a person to approve in the Welly inbox, and the change then runs as that person.
    // All workers ship switched off. Catalog + rationale: side-session notes "ai-workers-catalog.md".
    // ─────────────────────────────────────────────────────────────────────────────────────────────

    public sealed record AiWorkerInfo(
        string Key, string Slug, string Title, string Department, string Module, string Imitates, string Evidence,
        string WhatItDoes, string Mode, string Schedule, string? DefaultModel, string? FallbackModel, bool Vision = false);

    public interface IAiWorker
    {
        AiWorkerInfo Info { get; }
        /// <summary>Due now? <paramref name="lastRunSast"/> is null when it never ran.</summary>
        bool IsDue(DateTime sastNow, DateTime? lastRunSast);
        Task RunAsync(AiWorkerRun run);
    }

    public static class AiSchedule
    {
        public static DateTime SastNow() => DateTime.UtcNow.AddHours(2);
        /// <summary>Once a day at hh:mm SAST (optionally weekdays only).</summary>
        public static bool Daily(DateTime now, DateTime? last, int hh, int mm, bool weekdaysOnly = true)
        {
            if (weekdaysOnly && now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return false;
            if (now.TimeOfDay < new TimeSpan(hh, mm, 0)) return false;
            return last == null || last.Value.Date < now.Date;
        }
        /// <summary>Every N minutes, only between from and to (SAST hours, may cross midnight).</summary>
        public static bool Every(DateTime now, DateTime? last, int minutes, int fromHour = 0, int toHour = 24)
        {
            var h = now.Hour;
            var inside = fromHour <= toHour ? h >= fromHour && h < toHour : h >= fromHour || h < toHour;
            return inside && (last == null || now - last.Value >= TimeSpan.FromMinutes(minutes));
        }
    }

    /// <summary>Per-model parallel gate (AiModel.MaxParallel), shared by every worker so one slow PC is never flooded.</summary>
    public static class AiModelGate
    {
        private static readonly ConcurrentDictionary<int, SemaphoreSlim> Gates = new();
        public static SemaphoreSlim For(AiModel m) => Gates.GetOrAdd(m.Id, _ => new SemaphoreSlim(Math.Max(1, m.MaxParallel)));
    }

    /// <summary>One run of one worker: database, AI calls on the worker's task key, and the proposal store.</summary>
    public sealed class AiWorkerRun
    {
        public required IAiWorker Worker { get; init; }
        public required IServiceProvider Services { get; init; }
        public required ApplicationDbContext Db { get; init; }
        public required IAiModelRouter Router { get; init; }
        public required ILogger Log { get; init; }
        public required CancellationToken Ct { get; init; }
        /// <summary>The admin who switched the worker on (or pressed Run now): "done" steps run as this person.</summary>
        public int? ActAsUserId { get; init; }
        public int Items, Done, Prepared, Noted, Failed, AiCalls, AiFailures;
        public readonly ConcurrentBag<string> ModelsUsed = new();
        public string? Note;
        private int _rr;

        public string Key => Worker.Info.Key;

        /// <summary>
        /// Ask the worker's model. Uses the assigned model if it is inside its working window, else the fallback, else
        /// any enabled model; on failure the whole fallback chain. Returns null (never throws) when nothing answers.
        /// With <paramref name="spread"/> the primary and fallback take turns, so a batch runs on two machines at once.
        /// </summary>
        public async Task<string?> AskAsync(string system, string prompt, int maxTokens = 800, bool spread = false)
        {
            Interlocked.Increment(ref AiCalls);
            var chain = await ChainAsync(spread);
            foreach (var m in chain)
            {
                var gate = AiModelGate.For(m);
                await gate.WaitAsync(Ct);
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(m.TimeoutSeconds, 60, 900)));
                    var c = await Router.CompleteAsync(m, system, prompt, maxTokens, 0.2f, cts.Token);
                    ModelsUsed.Add(m.Name);
                    return c.Text;
                }
                catch (OperationCanceledException) when (Ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { Log.LogInformation("{Key}: {Model} failed ({Msg}), trying the next model", Key, m.Name, ex.Message); }
                finally { gate.Release(); }
            }
            Interlocked.Increment(ref AiFailures);
            return null;
        }

        /// <summary>Like <see cref="AskAsync"/> with page images. Only models that can see (vision / Claude) should be assigned.</summary>
        public async Task<string?> AskVisionAsync(string system, string prompt, IReadOnlyList<(byte[] Data, string MediaType)> images, int maxTokens = 400)
        {
            Interlocked.Increment(ref AiCalls);
            foreach (var m in await ChainAsync(false))
            {
                var gate = AiModelGate.For(m);
                await gate.WaitAsync(Ct);
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(m.TimeoutSeconds, 60, 900)));
                    var c = await Router.CompleteVisionAsync(m, system, prompt, images, maxTokens, cts.Token);
                    ModelsUsed.Add(m.Name);
                    return c.Text;
                }
                catch (OperationCanceledException) when (Ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { Log.LogInformation("{Key}: {Model} could not read the images ({Msg})", Key, m.Name, ex.Message); }
                finally { gate.Release(); }
            }
            Interlocked.Increment(ref AiFailures);
            return null;
        }

        /// <summary>Resolve the model chain once before running calls in parallel (the database context is not thread-safe).</summary>
        public async Task WarmAsync() => await ChainAsync(false);

        private List<AiModel>? _chain;
        private async Task<List<AiModel>> ChainAsync(bool spread)
        {
            if (_chain == null)
            {
                var a = await Db.AiTaskAssignments.AsNoTracking().Include(x => x.Model).Include(x => x.FallbackModel).FirstOrDefaultAsync(x => x.TaskKey == Key && x.IsEnabled, Ct);
                var list = new List<AiModel>();
                void Add(AiModel? m) { if (m != null && m.IsEnabled && list.All(x => x.Id != m.Id)) list.Add(m); }
                // Inside their window first, then the rest (a closed window usually means the PC is off).
                var assigned = new[] { a?.Model, a?.FallbackModel }.Where(m => m != null).Select(m => m!).ToList();
                foreach (var m in assigned.Where(m => Router.InWindow(m))) Add(m);
                if (list.Count == 0)
                {
                    var any = await Router.ResolveAsync(Key, requireAvailableNow: true, Ct);
                    Add(any);
                }
                foreach (var m in assigned) Add(m);
                _chain = list;
            }
            if (!spread || _chain.Count < 2) return _chain;
            var i = Interlocked.Increment(ref _rr) % 2;
            return i == 0 ? _chain : new List<AiModel> { _chain[1], _chain[0] }.Concat(_chain.Skip(2)).ToList();
        }

        /// <summary>
        /// Create or refresh the proposal for an item. An item already decided (approved / rejected / done) in the last
        /// <paramref name="quietDays"/> days is left alone, so people are not asked twice.
        /// </summary>
        public async Task<AiProposal?> ProposeAsync(string itemKey, string title, string? summary, string? detail, string actionType, object? action,
            double confidence, string status = AiProposalStatus.Pending, IEnumerable<(string Label, string? Value, string? Url)>? evidence = null,
            string? route = null, int? assignedUserId = null, string? model = null, int quietDays = 30)
        {
            var info = Worker.Info;
            var existing = await Db.AiProposals.Where(p => p.AutomationKey == info.Key && p.ItemKey == itemKey).OrderByDescending(p => p.Id).FirstOrDefaultAsync(Ct);
            if (existing != null && existing.Status != AiProposalStatus.Pending && existing.Status != AiProposalStatus.Failed && existing.Status != AiProposalStatus.Expired
                && existing.UpdatedAt > DateTime.UtcNow.AddDays(-quietDays) && actionType != "brief") return null;
            var p = existing != null && (existing.Status == AiProposalStatus.Pending || actionType == "brief") ? existing : new AiProposal { AutomationKey = info.Key, ItemKey = itemKey, CreatedAt = DateTime.UtcNow };
            if (p.Id == 0) Db.AiProposals.Add(p);
            p.Title = Clip(title, 300)!; p.Summary = Clip(summary, 1000); p.Detail = detail; p.ActionType = actionType;
            p.ActionJson = action == null ? null : JsonSerializer.Serialize(action, JsonOpts);
            p.EvidenceJson = evidence == null ? null : JsonSerializer.Serialize(evidence.Select(e => new { label = e.Label, value = e.Value, url = e.Url }), JsonOpts);
            p.Confidence = Math.Round(Math.Clamp(confidence, 0, 1), 2); p.Status = status; p.Module = info.Module; p.Department = info.Department;
            p.AssignedUserId = assignedUserId; p.ModelName = Clip(model ?? ModelsUsed.LastOrDefault(), 80); p.Route = Clip(route, 300); p.UpdatedAt = DateTime.UtcNow;
            if (status == AiProposalStatus.Done) { p.DecidedAt = DateTime.UtcNow; p.DecidedByName = "Welly"; }
            switch (status)
            {
                case AiProposalStatus.Pending: Interlocked.Increment(ref Prepared); break;
                case AiProposalStatus.Done: Interlocked.Increment(ref Done); break;
                case AiProposalStatus.Failed: Interlocked.Increment(ref Failed); break;
                default: Interlocked.Increment(ref Noted); break;
            }
            return p;
        }

        /// <summary>Was this item looked at in the last <paramref name="days"/> days (any outcome)?</summary>
        public Task<bool> SeenAsync(string itemKey, int days) =>
            Db.AiProposals.AnyAsync(p => p.AutomationKey == Key && p.ItemKey == itemKey && p.UpdatedAt > DateTime.UtcNow.AddDays(-days), Ct);

        public static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        public static string? Clip(string? s, int n) => string.IsNullOrEmpty(s) ? s : s.Length <= n ? s : s[..(n - 1)] + "…";

        /// <summary>First JSON object or array in a model reply (models wrap JSON in prose or fences).</summary>
        public static JsonNode? Json(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            int o = raw.IndexOf('{'), a = raw.IndexOf('[');
            var start = o < 0 ? a : a < 0 ? o : Math.Min(o, a);
            if (start < 0) return null;
            var close = raw[start] == '{' ? '}' : ']';
            var end = raw.LastIndexOf(close);
            if (end <= start) return null;
            try { return JsonNode.Parse(raw.Substring(start, end - start + 1)); } catch { return null; }
        }
    }

    /// <summary>Switching workers on/off and remembering when they last ran (SystemSettings AiWorkers.{slug}.*).</summary>
    public static class AiWorkerSettings
    {
        public static string EnabledKey(string slug) => $"AiWorkers.{slug}.Enabled";
        public static string ByKey(string slug) => $"AiWorkers.{slug}.EnabledBy";
        public static string LastKey(string slug) => $"AiWorkers.{slug}.LastRunAt";

        public static async Task<Dictionary<string, string?>> AllAsync(ApplicationDbContext db, CancellationToken ct) =>
            await db.SystemSettings.AsNoTracking().Where(s => s.Key.StartsWith("AiWorkers.")).ToDictionaryAsync(s => s.Key, s => s.Value, ct);

        public static async Task SetAsync(ApplicationDbContext db, string key, string? value, string? by, CancellationToken ct)
        {
            var s = await db.SystemSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
            if (s == null) { s = new SystemSetting { Key = key, Description = "AI workers (Admin settings › AI models & tasks › AI workers)" }; db.SystemSettings.Add(s); }
            s.Value = value; s.UpdatedAt = DateTime.UtcNow; s.UpdatedBy = by;
        }
    }

    /// <summary>The flows that show each worker under Flows › AI. Found by the worker key in the graph, so admins may rename them.</summary>
    public static class AiWorkerFlows
    {
        public sealed record Row(int Id, string Name, bool IsEnabled, int? UpdatedByUserId, int? CreatedByUserId);

        public static string Marker(string key) => $"\"worker\":\"{key}\"";

        public static async Task<Dictionary<string, Row>> LoadAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var list = await db.FlowDefinitions.AsNoTracking().Where(f => !f.IsTemplate && f.GraphJson.Contains("\"ai_worker\""))
                .Select(f => new { f.Id, f.Name, f.IsEnabled, f.UpdatedByUserId, f.CreatedByUserId, f.GraphJson }).ToListAsync(ct);
            var map = new Dictionary<string, Row>();
            foreach (var w in AiWorkerList.All)
            {
                var f = list.Where(x => x.GraphJson.Contains(Marker(w.Info.Key))).OrderBy(x => x.Id).FirstOrDefault();
                if (f != null) map[w.Info.Key] = new Row(f.Id, f.Name, f.IsEnabled, f.UpdatedByUserId, f.CreatedByUserId);
            }
            return map;
        }

        public static Models.Flows.FlowDefinition Build(AiWorkerInfo i, bool enabled) => new()
        {
            Name = "AI worker: " + i.Title,
            Description = $"{i.WhatItDoes} Takes over from: {i.Imitates}. Runs {i.Schedule} while this flow is on; Run starts it now. " +
                          "Results go to the Welly inbox. Model: Admin settings › AI models & tasks › AI workers.",
            Category = "AI", Level = 2, TriggerType = Models.Flows.FlowTriggerType.Manual, IsTemplate = false, IsEnabled = enabled,
            StartPermissions = "role:Admin,role:Super Admin", DepartmentName = i.Department == "All" ? null : i.Department,
            InputsJson = "[]", TriggerJson = "{}",
            GraphJson = JsonSerializer.Serialize(new
            {
                startStepId = "run",
                steps = new object[]
                {
                    new { id = "run", type = "ai_worker", name = i.Title, nextStepId = "done", x = 80, y = 60, config = new { worker = i.Key } },
                    new { id = "done", type = "end", name = "Results in the Welly inbox", x = 80, y = 200, config = new { outcome = "started" } }
                }
            })
        };
    }

    public interface IAiWorkerHost
    {
        IReadOnlyList<IAiWorker> Workers { get; }
        IAiWorker? Find(string keyOrSlug);
        bool IsRunning(string key);
        /// <summary>Start a run in the background (Run now / scheduler). False when it is already running.</summary>
        bool Start(IAiWorker worker, int? actAsUserId, string trigger);
        Task EnsureAssignmentsAsync(CancellationToken ct);
    }

    /// <summary>Owns the workers, runs them on their schedules (many at once) and logs each run as a finished AI job.</summary>
    public sealed class AiWorkerHost : BackgroundService, IAiWorkerHost
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<AiWorkerHost> _log;
        private readonly ConcurrentDictionary<string, DateTime> _running = new();
        public IReadOnlyList<IAiWorker> Workers { get; }

        public AiWorkerHost(IEnumerable<IAiWorker> workers, IServiceScopeFactory scopes, ILogger<AiWorkerHost> log)
        { Workers = workers.ToList(); _scopes = scopes; _log = log; }

        public IAiWorker? Find(string keyOrSlug) => Workers.FirstOrDefault(w => w.Info.Key.Equals(keyOrSlug, StringComparison.OrdinalIgnoreCase) || w.Info.Slug.Equals(keyOrSlug, StringComparison.OrdinalIgnoreCase));
        public bool IsRunning(string key) => _running.ContainsKey(key);

        public async Task EnsureAssignmentsAsync(CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var models = await db.AiModels.AsNoTracking().ToListAsync(ct);
            int? ByName(string? n) => n == null ? null : models.FirstOrDefault(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase))?.Id;
            var server = models.Where(m => m.IsBuiltIn && m.Provider != AiProviders.Claude).Select(m => (int?)m.Id).FirstOrDefault();
            var have = await db.AiTaskAssignments.Select(a => a.TaskKey).ToListAsync(ct);
            foreach (var w in Workers.Where(w => w.Info.DefaultModel != null && !have.Contains(w.Info.Key)))
            {
                var primary = ByName(w.Info.DefaultModel) ?? server;
                if (primary == null) continue;
                var fb = ByName(w.Info.FallbackModel);
                db.AiTaskAssignments.Add(new AiTaskAssignment { TaskKey = w.Info.Key, ModelId = primary, FallbackModelId = fb == primary ? null : fb, IsEnabled = true, UpdatedAt = DateTime.UtcNow, UpdatedBy = "system" });
            }
            await db.SaveChangesAsync(ct);

            // One flow per worker (Flows › AI): the flow's on/off is the worker's on/off, and Run on the flow runs it now.
            var settings = await AiWorkerSettings.AllAsync(db, ct);
            var flows = await AiWorkerFlows.LoadAsync(db, ct);
            foreach (var w in Workers.Where(w => !flows.ContainsKey(w.Info.Key)))
                db.FlowDefinitions.Add(AiWorkerFlows.Build(w.Info, settings.GetValueOrDefault(AiWorkerSettings.EnabledKey(w.Info.Slug)) == "true"));
            await db.SaveChangesAsync(ct);
        }

        public bool Start(IAiWorker worker, int? actAsUserId, string trigger)
        {
            if (!_running.TryAdd(worker.Info.Key, DateTime.UtcNow)) return false;
            _ = Task.Run(async () =>
            {
                var started = DateTime.UtcNow;
                AiWorkerRun? run = null; string? error = null;
                try
                {
                    using var scope = _scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    using var cts = new CancellationTokenSource(TimeSpan.FromHours(3));
                    run = new AiWorkerRun
                    {
                        Worker = worker, Services = scope.ServiceProvider, Db = db, Router = scope.ServiceProvider.GetRequiredService<IAiModelRouter>(),
                        Log = _log, Ct = cts.Token, ActAsUserId = actAsUserId
                    };
                    await worker.RunAsync(run);
                    await db.SaveChangesAsync(cts.Token);
                }
                catch (Exception ex) { error = ex.Message; _log.LogWarning(ex, "AI worker {Key} failed", worker.Info.Key); }
                finally
                {
                    _running.TryRemove(worker.Info.Key, out _);
                    await RecordAsync(worker, run, started, trigger, error, actAsUserId);
                }
            });
            return true;
        }

        private async Task RecordAsync(IAiWorker w, AiWorkerRun? r, DateTime started, string trigger, string? error, int? by)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var summary = r == null ? null :
                    $"{r.Items} looked at · {r.Done} done by Welly · {r.Prepared} prepared for approval · {r.Noted} noted" +
                    (r.Failed > 0 ? $" · {r.Failed} failed" : "") + (r.AiCalls > 0 ? $" · {r.AiCalls - r.AiFailures}/{r.AiCalls} AI calls answered" : "") + (r.Note != null ? $" · {r.Note}" : "");
                // Finished, never "running": the AI job runner pauses its whole queue while a job is running.
                db.AiJobs.Add(new AiJob
                {
                    TaskKey = w.Info.Key, Title = w.Info.Title, When = "now", Source = "ai-worker:" + trigger, Attempts = 1,
                    Status = error == null ? AiJobStatus.Done : AiJobStatus.Failed, Prompt = w.Info.WhatItDoes,
                    Summary = AiWorkerRun.Clip(summary, 300), Error = AiWorkerRun.Clip(error, 1000),
                    RanOnModelName = AiWorkerRun.Clip(r == null ? null : string.Join(", ", r.ModelsUsed.Distinct()), 80),
                    CreatedAt = started, StartedAt = started, FinishedAt = DateTime.UtcNow, DurationMs = (int)Math.Min(int.MaxValue, (DateTime.UtcNow - started).TotalMilliseconds),
                    EntityType = "ai_worker", EntityKey = w.Info.Slug, RequestedByUserId = by, Acknowledged = true, Department = w.Info.Department
                });
                await AiWorkerSettings.SetAsync(db, AiWorkerSettings.LastKey(w.Info.Slug), AiSchedule.SastNow().ToString("o"), "system", CancellationToken.None);
                await db.SaveChangesAsync();
                // Tell the people who decide that something is waiting.
                if (r != null && r.Prepared > 0)
                {
                    var notifier = scope.ServiceProvider.GetService<INotificationBroadcaster>();
                    var ids = await AiInbox.UserIdsWithModuleAsync(db, w.Info.Module, CancellationToken.None);
                    if (notifier != null && ids.Count > 0)
                        await notifier.NotifyUsersAsync(ids, new NotificationPayload { Type = "info", Title = $"Welly prepared {r.Prepared}: {w.Info.Title}", Body = "Check and approve in the Welly inbox.", Url = "/welly/prepared" });
                }
            }
            catch (Exception ex) { _log.LogWarning(ex, "Could not record AI worker run {Key}", w.Info.Key); }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken); await EnsureAssignmentsAsync(stoppingToken); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _log.LogWarning(ex, "AI workers: could not seed task assignments"); }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var settings = await AiWorkerSettings.AllAsync(db, stoppingToken);
                    var flows = await AiWorkerFlows.LoadAsync(db, stoppingToken);
                    var now = AiSchedule.SastNow();
                    foreach (var w in Workers)
                    {
                        if (!flows.TryGetValue(w.Info.Key, out var flow) || !flow.IsEnabled || IsRunning(w.Info.Key)) continue;
                        DateTime? last = DateTime.TryParse(settings.GetValueOrDefault(AiWorkerSettings.LastKey(w.Info.Slug)), null, System.Globalization.DateTimeStyles.RoundtripKind, out var l) ? l : null;
                        if (!w.IsDue(now, last)) continue;
                        int? by = int.TryParse(settings.GetValueOrDefault(AiWorkerSettings.ByKey(w.Info.Slug)), out var u) ? u : flow.UpdatedByUserId ?? flow.CreatedByUserId;
                        Start(w, by, "schedule");
                    }
                }
                catch (Exception ex) { _log.LogWarning(ex, "AI worker scheduler tick failed"); }
                try { await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken); } catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>The Welly inbox: who may see and decide what, and applying an approved proposal as the approver.</summary>
    public static class AiInbox
    {
        public static async Task<List<int>> UserIdsWithModuleAsync(ApplicationDbContext db, string module, CancellationToken ct)
        {
            var users = await db.Users.AsNoTracking().Where(u => u.IsActive).Select(u => new { u.UserId, u.Role, u.Permissions }).ToListAsync(ct);
            return users.Where(u => Welly.ModuleAccess.Has(u.Role, u.Permissions, module)).Select(u => u.UserId).ToList();
        }

        /// <summary>
        /// Run the approved action as <paramref name="approver"/> (a real person with the module). Returns a message for the
        /// person, or throws with a reason a person can read.
        /// </summary>
        public static async Task<string> ApplyAsync(IServiceProvider sp, ApplicationDbContext db, AiProposal p, ClaimsPrincipal approver, CancellationToken ct)
        {
            var a = string.IsNullOrWhiteSpace(p.ActionJson) ? new JsonObject() : JsonNode.Parse(p.ActionJson) as JsonObject ?? new JsonObject();
            switch (p.ActionType)
            {
                case "pod.link":
                    {
                        // Same code path as the "Link invoice numbers…" menu on Finance › PODs (status → Delivered, trip sheet link, POD hand-off).
                        var podId = a["podId"]!.GetValue<int>();
                        var ids = (a["invoiceIds"] as JsonArray)?.Select(x => x!.GetValue<int>()).ToList() ?? new();
                        var pending = (a["pendingNumbers"] as JsonArray)?.Select(x => x!.GetValue<string>()).ToList();
                        var ctl = ActivatorUtilities.CreateInstance<Controllers.Logistics.PodDocumentsController>(sp);
                        ctl.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = approver, RequestServices = sp } };
                        var res = await ctl.LinkToInvoices(podId, new Controllers.Logistics.LinkPodInvoicesRequest { InvoiceIds = ids, PendingNumbers = pending });
                        return res switch
                        {
                            OkObjectResult ok => ok.Value?.GetType().GetProperty("message")?.GetValue(ok.Value) as string ?? "Linked.",
                            ObjectResult o => throw new InvalidOperationException(o.Value?.ToString() ?? "The POD could not be linked."),
                            _ => "Linked."
                        };
                    }
                case "invoice.set_address":
                    {
                        var numbers = (a["invoiceNumbers"] as JsonArray)?.Select(x => x!.GetValue<string>()).ToList() ?? new();
                        var lines = await db.ImportedInvoices.Where(i => numbers.Contains(i.TransactionNumber) && (i.DeliveryAddress == null || i.DeliveryAddress == "")).ToListAsync(ct);
                        string? S(string k) => a[k]?.GetValue<string>();
                        foreach (var l in lines)
                        {
                            l.DeliveryAddress = S("address"); l.DeliveryCity = S("city") ?? l.DeliveryCity; l.DeliveryProvince = S("province") ?? l.DeliveryProvince;
                            l.DeliveryPostalCode = S("postalCode") ?? l.DeliveryPostalCode; l.ContactPerson ??= S("contact"); l.ContactPhone ??= S("phone");
                            if (l.CustomerId == null && a["logisticsCustomerId"] is JsonValue cv && cv.TryGetValue<int>(out var cid)) l.CustomerId = cid;
                            l.UpdatedAt = DateTime.UtcNow;
                        }
                        await db.SaveChangesAsync(ct);
                        return $"Delivery address filled on {lines.Select(l => l.TransactionNumber).Distinct().Count()} invoice(s).";
                    }
                case "invoice.mark_delivered":
                    {
                        var numbers = (a["invoiceNumbers"] as JsonArray)?.Select(x => x!.GetValue<string>()).ToList() ?? new();
                        DateTime? when = a["deliveredOn"] is JsonValue dv && DateTime.TryParse(dv.GetValue<string>(), out var d) ? d : null;
                        var lines = await db.ImportedInvoices.Where(i => numbers.Contains(i.TransactionNumber) && i.Status != "Delivered" && i.Status != "Cancelled").ToListAsync(ct);
                        foreach (var l in lines) { l.Status = "Delivered"; l.LastDeliveryDate ??= when; l.UpdatedAt = DateTime.UtcNow; }
                        await db.SaveChangesAsync(ct);
                        return $"{lines.Select(l => l.TransactionNumber).Distinct().Count()} invoice(s) set to Delivered.";
                    }
                case "client.set_address":
                    {
                        // Same write as Admin › Client Locations › Verify; refuses if a person verified something else since.
                        var change = JsonSerializer.Deserialize<ClientAddressWriter.Change>(p.ActionJson!, AiWorkerRun.JsonOpts)
                                     ?? throw new InvalidOperationException("The prepared address is missing.");
                        var who = approver.FindFirst(ClaimTypes.Name)?.Value ?? approver.Identity?.Name ?? "approver";
                        return await ClientAddressWriter.ApplyAsync(db, change, who + " (via Welly)", ct, p.CreatedAt);
                    }
                case "shadow.make_task":
                    {
                        var ctl = ActivatorUtilities.CreateInstance<Controllers.ShadowController>(sp);
                        ctl.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = approver, RequestServices = sp } };
                        var res = await ctl.MakeTask(a["segmentId"]!.GetValue<long>(), new Controllers.ShadowController.MakeTaskIn
                        { Title = a["title"]?.GetValue<string>(), Description = a["description"]?.GetValue<string>(), Visibility = "shared" });
                        return res switch
                        {
                            OkObjectResult ok => $"Welly routine created (recorded task #{ok.Value?.GetType().GetProperty("recordedTaskId")?.GetValue(ok.Value)}). Anyone can run it from Welly › Tasks.",
                            ForbidResult => throw new InvalidOperationException("Only admins and directors can turn Shadow tasks into routines."),
                            ObjectResult o => throw new InvalidOperationException(o.Value?.ToString() ?? "Could not create the routine."),
                            _ => "Routine created."
                        };
                    }
                case "none":
                case "brief":
                    return "Marked as done.";
                default:
                    throw new InvalidOperationException($"Welly does not know how to apply '{p.ActionType}'.");
            }
        }
    }
}
