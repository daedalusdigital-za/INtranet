using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;
using ProjectTracker.API.Models.Flows;

namespace ProjectTracker.API.Services.Flows
{
    public interface IFlowEngine
    {
        Task<FlowRun> StartRunAsync(FlowDefinition def, JsonObject context, string triggerSource, int? startedByUserId, string? entityType = null, string? entityKey = null, string? title = null, CancellationToken ct = default);
        Task AdvanceAsync(int runId, CancellationToken ct = default);
        Task<FlowTask> CompleteTaskAsync(int taskId, int userId, string? decision, JsonObject? result, string? comment, CancellationToken ct = default);
        Task CancelRunAsync(int runId, int? userId, string? reason, CancellationToken ct = default);
        Task ReassignTaskAsync(int taskId, int userId, int? toUserId, string? toRole, int? toDepartmentId, CancellationToken ct = default);
        /// <summary>Timers, overdue escalation, schedule triggers. Called by the scheduler.</summary>
        Task TickAsync(CancellationToken ct = default);
        /// <summary>Dispatch a business event to every enabled event-triggered flow.</summary>
        Task DispatchEventAsync(string eventName, JsonObject payload, string? entityType, string? entityKey, CancellationToken ct = default);
        Task<int> RunScheduledNowAsync(int definitionId, CancellationToken ct = default);
        /// <summary>A person says Welly's suggestion on a task is wrong: logs a labelled example and leaves the task to them.</summary>
        Task<FlowTask> RejectWellySuggestionAsync(int taskId, int userId, string reason, CancellationToken ct = default);
    }

    /// <summary>
    /// Executes flow graphs. Everything a step does is written to the run's audit trail; human
    /// steps park the run in <c>waiting</c> until the task/approval is completed, then it resumes.
    /// </summary>
    public class FlowEngine : IFlowEngine
    {
        private readonly ApplicationDbContext _db;
        private readonly IServiceProvider _sp;
        private readonly ILogger<FlowEngine> _logger;
        private const int MaxStepsPerAdvance = 60;

        public FlowEngine(ApplicationDbContext db, IServiceProvider sp, ILogger<FlowEngine> logger)
        {
            _db = db; _sp = sp; _logger = logger;
        }

        // ── Public API ────────────────────────────────────────────────────────────────

        public async Task<FlowRun> StartRunAsync(FlowDefinition def, JsonObject context, string triggerSource, int? startedByUserId, string? entityType = null, string? entityKey = null, string? title = null, CancellationToken ct = default)
        {
            var graph = ParseGraph(def);
            var trigger = ParseTrigger(def);

            var run = new FlowRun
            {
                FlowDefinitionId = def.Id,
                DefinitionVersion = def.Version,
                RunNumber = await NextRunNumberAsync(ct),
                Status = FlowRunStatus.Running,
                TriggerSource = triggerSource,
                EntityType = entityType,
                EntityKey = entityKey,
                StartedByUserId = startedByUserId,
                StartedAt = DateTime.UtcNow,
                CurrentStepId = graph.StartStepId ?? graph.Steps.FirstOrDefault()?.Id,
                GraphJson = def.GraphJson
            };

            // Run-level info available to templates
            var starter = startedByUserId.HasValue ? await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == startedByUserId, ct) : null;
            context["run"] = new JsonObject
            {
                ["number"] = run.RunNumber,
                ["flowName"] = def.Name,
                ["startedAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"),
                ["startedBy"] = starter?.FullName ?? (triggerSource.StartsWith("schedule") ? "Scheduler" : "System"),
                ["startedByEmail"] = starter?.Email,
                ["startedByUserId"] = startedByUserId,
                ["startedByDepartmentId"] = starter?.DepartmentId
            };
            context["now"] = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm");

            var resolvedTitle = title
                ?? (string.IsNullOrWhiteSpace(trigger.TitleTemplate) ? null : FlowExpressions.Render(trigger.TitleTemplate, context))
                ?? def.Name;
            run.Title = Truncate(resolvedTitle, 300);
            ((JsonObject)context["run"]!)["title"] = run.Title;
            run.ContextJson = context.ToJsonString();

            _db.FlowRuns.Add(run);
            await _db.SaveChangesAsync(ct);
            ((JsonObject)context["run"]!)["url"] = $"/flows?run={run.Id}";
            run.ContextJson = context.ToJsonString();

            Audit(run, null, "run.started", $"Run started ({triggerSource})", startedByUserId, starter?.FullName);
            await _db.SaveChangesAsync(ct);

            await AdvanceInternalAsync(run, ct);
            return run;
        }

        public async Task AdvanceAsync(int runId, CancellationToken ct = default)
        {
            var run = await _db.FlowRuns.Include(r => r.Definition).FirstOrDefaultAsync(r => r.Id == runId, ct);
            if (run == null) return;
            await AdvanceInternalAsync(run, ct);
        }

        public async Task<FlowTask> CompleteTaskAsync(int taskId, int userId, string? decision, JsonObject? result, string? comment, CancellationToken ct = default)
        {
            var task = await _db.FlowTasks.Include(t => t.Run).ThenInclude(r => r.Definition).FirstOrDefaultAsync(t => t.Id == taskId, ct)
                       ?? throw new InvalidOperationException("Task not found");
            if (task.Status != FlowTaskStatus.Open && task.Status != FlowTaskStatus.Escalated)
                throw new InvalidOperationException("Task is already closed");

            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId, ct)
                       ?? throw new InvalidOperationException("User not found");
            if (!await CanActOnTaskAsync(task, user, ct))
                throw new UnauthorizedAccessException("You are not an assignee of this task");

            var isApproval = task.Kind == "approval";
            var normalized = (decision ?? "").Trim().ToLowerInvariant();
            if (isApproval && normalized != "approved" && normalized != "rejected")
                throw new InvalidOperationException("Approval decision must be 'approved' or 'rejected'");

            task.Status = isApproval ? normalized : FlowTaskStatus.Completed;
            task.CompletedAt = DateTime.UtcNow;
            task.CompletedByUserId = userId;
            task.Comment = Truncate(comment, 2000);
            task.ResultJson = (result ?? new JsonObject()).ToJsonString();

            // Record into run context: steps.<stepId> = { decision, comment, by, at, ...fields }
            var ctx = ParseContext(task.Run);
            var steps = ctx["steps"] as JsonObject ?? new JsonObject();
            var stepResult = new JsonObject
            {
                ["decision"] = isApproval ? normalized : "completed",
                ["comment"] = comment,
                ["completedBy"] = user.FullName,
                ["completedByUserId"] = userId,
                ["completedAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"),
                ["taskId"] = task.Id
            };
            if (result != null)
                foreach (var kv in result) stepResult[kv.Key] = kv.Value?.DeepClone();
            steps[task.StepId] = stepResult;
            ctx["steps"] = steps;
            ctx["lastDecision"] = stepResult["decision"]!.DeepClone();
            task.Run.ContextJson = ctx.ToJsonString();

            // Mirror todo
            if (task.TodoTaskId.HasValue)
            {
                var todo = await _db.TodoTasks.FindAsync(new object[] { task.TodoTaskId.Value }, ct);
                if (todo != null && !todo.IsCompleted) { todo.IsCompleted = true; todo.Status = "Completed"; todo.CompletedAt = DateTime.UtcNow; }
            }

            var wellyOutcome = RecordWellyOutcome(task, user, result);
            Audit(task.Run, task.StepId, isApproval ? "approval.decided" : "task.completed",
                isApproval ? $"{user.FullName} {normalized} \"{task.Title}\""
                    : wellyOutcome == "accepted" ? $"{user.FullName} accepted Welly's suggestion and completed \"{task.Title}\""
                    : wellyOutcome == "edited" ? $"{user.FullName} changed Welly's suggestion and completed \"{task.Title}\""
                    : $"{user.FullName} completed \"{task.Title}\"",
                userId, user.FullName, new { decision = normalized, comment, result, welly = wellyOutcome });
            await _db.SaveChangesAsync(ct);

            // Resume the run from the step after the task
            if (task.Run.Status == FlowRunStatus.Waiting || task.Run.Status == FlowRunStatus.Running)
            {
                var graph = ParseGraph(task.Run);
                var step = graph.Steps.FirstOrDefault(s => s.Id == task.StepId);
                string? next = null;
                if (step != null)
                {
                    if (isApproval)
                        next = normalized == "approved"
                            ? FlowExpressions.GetString(step.Config, "approvedStepId") ?? step.NextStepId
                            : FlowExpressions.GetString(step.Config, "rejectedStepId") ?? step.NextStepId;
                    else
                        next = step.NextStepId;
                }
                task.Run.CurrentStepId = next;
                task.Run.Status = FlowRunStatus.Running;
                await _db.SaveChangesAsync(ct);
                await AdvanceInternalAsync(task.Run, ct);
            }
            return task;
        }

        public async Task ReassignTaskAsync(int taskId, int userId, int? toUserId, string? toRole, int? toDepartmentId, CancellationToken ct = default)
        {
            var task = await _db.FlowTasks.Include(t => t.Run).FirstOrDefaultAsync(t => t.Id == taskId, ct)
                       ?? throw new InvalidOperationException("Task not found");
            var by = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId, ct);
            task.AssignedToUserId = toUserId; task.AssignedToRole = toRole; task.AssignedToDepartmentId = toDepartmentId;
            task.AssigneeLabel = await AssigneeLabelAsync(toUserId, toRole, toDepartmentId, ct);
            Audit(task.Run, task.StepId, "task.reassigned", $"{by?.FullName ?? "System"} reassigned \"{task.Title}\" to {task.AssigneeLabel}", userId, by?.FullName);
            await _db.SaveChangesAsync(ct);
            await NotifyAssigneesAsync(task, $"Task reassigned to you: {task.Title}", task.Run, ct);
        }

        public async Task CancelRunAsync(int runId, int? userId, string? reason, CancellationToken ct = default)
        {
            var run = await _db.FlowRuns.Include(r => r.Tasks).FirstOrDefaultAsync(r => r.Id == runId, ct);
            if (run == null || run.Status is FlowRunStatus.Completed or FlowRunStatus.Cancelled) return;
            var by = userId.HasValue ? await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId, ct) : null;
            run.Status = FlowRunStatus.Cancelled;
            run.CompletedAt = DateTime.UtcNow;
            run.Outcome = "cancelled";
            foreach (var t in run.Tasks.Where(t => t.Status is FlowTaskStatus.Open or FlowTaskStatus.Escalated))
                t.Status = FlowTaskStatus.Cancelled;
            Audit(run, run.CurrentStepId, "run.cancelled", $"Cancelled by {by?.FullName ?? "system"}{(string.IsNullOrWhiteSpace(reason) ? "" : $": {reason}")}", userId, by?.FullName);
            await _db.SaveChangesAsync(ct);
        }

        public async Task TickAsync(CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;

            // 1. Resume timers
            var due = await _db.FlowRuns.Include(r => r.Definition)
                .Where(r => r.Status == FlowRunStatus.Waiting && r.ResumeAt != null && r.ResumeAt <= now)
                .Take(50).ToListAsync(ct);
            foreach (var run in due)
            {
                run.ResumeAt = null;
                run.Status = FlowRunStatus.Running;
                var graph = ParseGraph(run);
                var step = graph.Steps.FirstOrDefault(s => s.Id == run.CurrentStepId);
                run.CurrentStepId = step?.NextStepId;
                Audit(run, step?.Id, "step.completed", "Wait finished");
                await _db.SaveChangesAsync(ct);
                await AdvanceInternalAsync(run, ct);
            }

            // 2. Overdue tasks → mark + escalate once
            var overdue = await _db.FlowTasks.Include(t => t.Run).ThenInclude(r => r.Definition)
                .Where(t => (t.Status == FlowTaskStatus.Open) && t.DueAt != null && t.DueAt <= now && !t.IsOverdue)
                .Take(100).ToListAsync(ct);
            foreach (var task in overdue)
            {
                task.IsOverdue = true;
                var graph = ParseGraph(task.Run);
                var step = graph.Steps.FirstOrDefault(s => s.Id == task.StepId);
                var escalateTo = step == null ? null : FlowExpressions.GetElement(step.Config, "escalateTo");
                var ctx = ParseContext(task.Run);
                if (escalateTo != null)
                {
                    var (uid, role, deptId) = await ResolveAssigneeAsync(escalateTo.Value, ctx, ct);
                    task.Status = FlowTaskStatus.Escalated;
                    task.EscalationCount++;
                    task.EscalatedAt = now;
                    var prev = task.AssigneeLabel;
                    task.AssignedToUserId = uid; task.AssignedToRole = role; task.AssignedToDepartmentId = deptId;
                    task.AssigneeLabel = await AssigneeLabelAsync(uid, role, deptId, ct);
                    task.Priority = "Urgent";
                    Audit(task.Run, task.StepId, "task.escalated", $"\"{task.Title}\" overdue — escalated from {prev} to {task.AssigneeLabel}");
                    await _db.SaveChangesAsync(ct);
                    await NotifyAssigneesAsync(task, $"⚠️ Escalated: {task.Title} (overdue)", task.Run, ct);
                }
                else
                {
                    Audit(task.Run, task.StepId, "task.overdue", $"\"{task.Title}\" is overdue");
                    await _db.SaveChangesAsync(ct);
                    await NotifyAssigneesAsync(task, $"⏰ Overdue: {task.Title}", task.Run, ct);
                }
            }

            // 3. Schedules
            var scheduled = await _db.FlowDefinitions
                .Where(d => d.IsEnabled && !d.IsTemplate && d.TriggerType == FlowTriggerType.Schedule)
                .ToListAsync(ct);
            foreach (var def in scheduled)
            {
                var trig = ParseTrigger(def);
                if (!IsScheduleDue(def, trig, now)) continue;
                def.LastScheduledRunAt = now;
                await _db.SaveChangesAsync(ct);
                try { await RunScheduleAsync(def, trig, ct); }
                catch (Exception ex) { _logger.LogError(ex, "Flow schedule {Flow} failed", def.Name); }
            }
        }

        /// <summary>
        /// Interval schedules run every IntervalMinutes. Daily schedules (DailyAt, South African time, UTC+2)
        /// run once per SAST day once that time has passed, optionally only on weekdays.
        /// </summary>
        internal static bool IsScheduleDue(FlowDefinition def, FlowTriggerConfig trig, DateTime utcNow)
        {
            if (!string.IsNullOrWhiteSpace(trig.DailyAt) && TimeSpan.TryParse(trig.DailyAt, out var at))
            {
                var sast = utcNow.AddHours(2);
                if (trig.WeekdaysOnly && sast.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return false;
                if (sast.TimeOfDay < at) return false;
                return !def.LastScheduledRunAt.HasValue || def.LastScheduledRunAt.Value.AddHours(2).Date < sast.Date;
            }
            var interval = TimeSpan.FromMinutes(Math.Max(1, trig.IntervalMinutes ?? 30));
            return !def.LastScheduledRunAt.HasValue || def.LastScheduledRunAt.Value + interval <= utcNow;
        }

        private static bool IsEmail(string s) =>
            s.Count(c => c == '@') == 1 && System.Net.Mail.MailAddress.TryCreate(s, out var a) && a.Address.Equals(s, StringComparison.OrdinalIgnoreCase);

        public async Task<int> RunScheduledNowAsync(int definitionId, CancellationToken ct = default)
        {
            var def = await _db.FlowDefinitions.FirstOrDefaultAsync(d => d.Id == definitionId, ct)
                      ?? throw new InvalidOperationException("Flow not found");
            def.LastScheduledRunAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return await RunScheduleAsync(def, ParseTrigger(def), ct);
        }

        public async Task DispatchEventAsync(string eventName, JsonObject payload, string? entityType, string? entityKey, CancellationToken ct = default)
        {
            var defs = await _db.FlowDefinitions
                .Where(d => d.IsEnabled && !d.IsTemplate && d.TriggerType == FlowTriggerType.Event)
                .ToListAsync(ct);
            foreach (var def in defs)
            {
                var trig = ParseTrigger(def);
                if (!string.Equals(trig.Event, eventName, StringComparison.OrdinalIgnoreCase)) continue;

                var ctx = new JsonObject { ["event"] = payload.DeepClone(), ["entity"] = payload.DeepClone(), ["trigger"] = new JsonObject { ["type"] = "event", ["name"] = eventName } };
                if (!string.IsNullOrWhiteSpace(trig.Filter) && !FlowExpressions.Evaluate(trig.Filter, ctx, out _)) continue;
                if (trig.DedupeByEntity && entityKey != null && await HasOpenRunAsync(def.Id, entityType, entityKey, ct)) continue;

                try { await StartRunAsync(def, ctx, $"event:{eventName}", null, entityType, entityKey, null, ct); }
                catch (Exception ex) { _logger.LogError(ex, "Flow {Flow} failed to start from event {Event}", def.Name, eventName); }
            }
        }

        // ── Scheduling / data sources ─────────────────────────────────────────────────

        private async Task<int> RunScheduleAsync(FlowDefinition def, FlowTriggerConfig trig, CancellationToken ct)
        {
            var source = _sp.GetRequiredService<IFlowDataSources>();
            var sourceParams = trig.Params?.ToDictionary(kv => kv.Key, kv => kv.Value is JsonElement je ? (je.ValueKind == JsonValueKind.String ? je.GetString() ?? "" : je.GetRawText()) : kv.Value?.ToString() ?? "");
            var items = await source.QueryAsync(trig.DataSource ?? "none", sourceParams, ct);
            var started = 0;
            foreach (var item in items)
            {
                if (trig.DedupeByEntity && item.EntityKey != null && await HasOpenRunAsync(def.Id, item.EntityType, item.EntityKey, ct)) continue;
                var ctx = new JsonObject
                {
                    ["entity"] = item.Data,
                    ["trigger"] = new JsonObject { ["type"] = "schedule", ["dataSource"] = trig.DataSource }
                };
                try { await StartRunAsync(def, ctx, "schedule", null, item.EntityType, item.EntityKey, null, ct); started++; }
                catch (Exception ex) { _logger.LogError(ex, "Flow {Flow} failed to start from schedule", def.Name); }
            }
            return started;
        }

        private Task<bool> HasOpenRunAsync(int defId, string? entityType, string entityKey, CancellationToken ct) =>
            _db.FlowRuns.AnyAsync(r => r.FlowDefinitionId == defId && r.EntityType == entityType && r.EntityKey == entityKey
                                      && (r.Status == FlowRunStatus.Running || r.Status == FlowRunStatus.Waiting), ct);

        // ── Execution loop ────────────────────────────────────────────────────────────

        private async Task AdvanceInternalAsync(FlowRun run, CancellationToken ct)
        {
            if (run.Definition == null) await _db.Entry(run).Reference(r => r.Definition).LoadAsync(ct);
            var graph = ParseGraph(run);
            var ctx = ParseContext(run);
            var guard = 0;

            while (run.Status == FlowRunStatus.Running && guard++ < MaxStepsPerAdvance)
            {
                if (string.IsNullOrEmpty(run.CurrentStepId))
                {
                    await FinishAsync(run, ctx, "completed", ct);
                    return;
                }
                var step = graph.Steps.FirstOrDefault(s => s.Id == run.CurrentStepId);
                if (step == null)
                {
                    await FailAsync(run, $"Step '{run.CurrentStepId}' not found in flow definition", ct);
                    return;
                }

                Audit(run, step.Id, "step.started", $"{Label(step)}");
                StepOutcome outcome;
                try
                {
                    outcome = await ExecuteStepAsync(run, step, ctx, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Flow run {Run} step {Step} failed", run.RunNumber, step.Id);
                    await FailAsync(run, $"{Label(step)}: {ex.Message}", ct);
                    return;
                }

                run.ContextJson = ctx.ToJsonString();
                switch (outcome.Kind)
                {
                    case StepOutcomeKind.Next:
                        Audit(run, step.Id, "step.completed", outcome.Message ?? $"{Label(step)} done", data: outcome.Data);
                        run.CurrentStepId = outcome.NextStepId;
                        break;
                    case StepOutcomeKind.Wait:
                        Audit(run, step.Id, "step.waiting", outcome.Message ?? $"Waiting at {Label(step)}", data: outcome.Data);
                        run.Status = FlowRunStatus.Waiting;
                        run.ResumeAt = outcome.ResumeAt;
                        break;
                    case StepOutcomeKind.End:
                        await _db.SaveChangesAsync(ct);
                        await FinishAsync(run, ctx, outcome.Outcome ?? "completed", ct);
                        return;
                }
                await _db.SaveChangesAsync(ct);
            }

            if (guard >= MaxStepsPerAdvance && run.Status == FlowRunStatus.Running)
                await FailAsync(run, "Step limit exceeded (possible loop in flow definition)", ct);
        }

        private async Task FinishAsync(FlowRun run, JsonObject ctx, string outcome, CancellationToken ct)
        {
            run.Status = FlowRunStatus.Completed;
            run.CompletedAt = DateTime.UtcNow;
            run.Outcome = Truncate(outcome, 100);
            run.CurrentStepId = null;
            run.ContextJson = ctx.ToJsonString();
            Audit(run, null, "run.completed", $"Run completed — {outcome}");
            await _db.SaveChangesAsync(ct);
        }

        private async Task FailAsync(FlowRun run, string error, CancellationToken ct)
        {
            run.Status = FlowRunStatus.Failed;
            run.CompletedAt = DateTime.UtcNow;
            run.Error = Truncate(error, 2000);
            run.Outcome = "failed";
            Audit(run, run.CurrentStepId, "run.failed", error);
            await _db.SaveChangesAsync(ct);
            // Let whoever started it (or admins) know
            try
            {
                var notifier = _sp.GetRequiredService<INotificationBroadcaster>();
                var targets = run.StartedByUserId.HasValue
                    ? new List<int> { run.StartedByUserId.Value }
                    : await _db.Users.Where(u => u.IsActive && (u.Role == "Admin" || u.Role == "Super Admin")).Select(u => u.UserId).Take(5).ToListAsync(ct);
                await notifier.NotifyUsersAsync(targets, new NotificationPayload { Type = "flow", Title = $"Flow failed: {run.Title}", Body = error, Url = $"/flows?run={run.Id}" });
            }
            catch { /* best effort */ }
        }

        // ── Step executors ────────────────────────────────────────────────────────────

        private enum StepOutcomeKind { Next, Wait, End }
        private sealed record StepOutcome(StepOutcomeKind Kind, string? NextStepId = null, DateTime? ResumeAt = null, string? Outcome = null, string? Message = null, object? Data = null);

        private async Task<StepOutcome> ExecuteStepAsync(FlowRun run, FlowStep step, JsonObject ctx, CancellationToken ct)
        {
            var cfg = step.Config;
            switch (step.Type)
            {
                case "condition":
                    {
                        var expr = FlowExpressions.GetString(cfg, "expression") ?? "true";
                        var ok = FlowExpressions.Evaluate(expr, ctx, out var err);
                        if (err != null) throw new InvalidOperationException($"Condition error: {err}");
                        var next = ok ? FlowExpressions.GetString(cfg, "trueStepId") : FlowExpressions.GetString(cfg, "falseStepId");
                        return new StepOutcome(StepOutcomeKind.Next, next ?? step.NextStepId, Message: $"{Label(step)} → {(ok ? "yes" : "no")}", Data: new { expression = expr, result = ok });
                    }

                case "set":
                    {
                        var key = FlowExpressions.GetString(cfg, "key") ?? "value";
                        var value = FlowExpressions.Render(FlowExpressions.GetString(cfg, "value"), ctx);
                        var vars = ctx["vars"] as JsonObject ?? new JsonObject();
                        vars[key] = value;
                        ctx["vars"] = vars;
                        return new StepOutcome(StepOutcomeKind.Next, step.NextStepId, Message: $"Set {key} = {Truncate(value, 80)}");
                    }

                case "wait":
                    {
                        var minutes = FlowExpressions.GetNumber(cfg, "minutes") ?? (FlowExpressions.GetNumber(cfg, "hours") ?? 0) * 60;
                        if (minutes <= 0) return new StepOutcome(StepOutcomeKind.Next, step.NextStepId);
                        var until = DateTime.UtcNow.AddMinutes(minutes);
                        return new StepOutcome(StepOutcomeKind.Wait, ResumeAt: until, Message: $"Waiting until {until:yyyy-MM-dd HH:mm} UTC");
                    }

                case "end":
                    return new StepOutcome(StepOutcomeKind.End, Outcome: FlowExpressions.Render(FlowExpressions.GetString(cfg, "outcome"), ctx) is { Length: > 0 } o ? o : "completed");

                case "notify":
                    {
                        var notifier = _sp.GetRequiredService<INotificationBroadcaster>();
                        var toEl = FlowExpressions.GetElement(cfg, "to");
                        var userIds = toEl == null ? new List<int>() : await ResolveUserIdsAsync(toEl.Value, ctx, ct);
                        var title = FlowExpressions.Render(FlowExpressions.GetString(cfg, "title") ?? run.Title, ctx);
                        var body = FlowExpressions.Render(FlowExpressions.GetString(cfg, "body"), ctx);
                        var url = FlowExpressions.Render(FlowExpressions.GetString(cfg, "url"), ctx);
                        if (userIds.Count > 0)
                            await notifier.NotifyUsersAsync(userIds, new NotificationPayload { Type = "flow", Title = title, Body = body, Url = string.IsNullOrWhiteSpace(url) ? $"/flows?run={run.Id}" : url });
                        return new StepOutcome(StepOutcomeKind.Next, step.NextStepId, Message: $"Notified {userIds.Count} user(s): {Truncate(title, 80)}", Data: new { userIds, title });
                    }

                case "email":
                    {
                        var email = _sp.GetRequiredService<IEmailService>();
                        var toRaw = FlowExpressions.Render(FlowExpressions.GetString(cfg, "to"), ctx);
                        var to = toRaw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Contains('@')).ToList();
                        // "to" may also be an assignee object
                        var toEl = FlowExpressions.GetElement(cfg, "to");
                        if (toEl is { ValueKind: JsonValueKind.Object })
                        {
                            var ids = await ResolveUserIdsAsync(toEl.Value, ctx, ct);
                            to.AddRange(await _db.Users.Where(u => ids.Contains(u.UserId)).Select(u => u.Email).ToListAsync(ct));
                        }
                        var subject = FlowExpressions.Render(FlowExpressions.GetString(cfg, "subject") ?? run.Title, ctx);
                        // format "html": the body is an HTML template (no line-break conversion); otherwise plain text with line breaks
                        var isHtmlBody = string.Equals(FlowExpressions.GetString(cfg, "format"), "html", StringComparison.OrdinalIgnoreCase);
                        var urgent = FlowExpressions.GetBool(cfg, "urgent");
                        var body = isHtmlBody
                            ? FlowExpressions.RenderHtml(FlowExpressions.GetString(cfg, "body"), ctx)
                            : FlowExpressions.Render(FlowExpressions.GetString(cfg, "body"), ctx, FlowExpressions.HtmlEscape);
                        to = to.Where(IsEmail).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        var cc = FlowExpressions.Render(FlowExpressions.GetString(cfg, "cc"), ctx)
                            .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim())
                            .Where(IsEmail).Distinct(StringComparer.OrdinalIgnoreCase)
                            .Where(c => !to.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();
                        var html = isHtmlBody ? body : body.Replace("\n", "<br>");
                        var sent = false;
                        if (cc.Count > 0 && to.Count > 0)
                            sent = await email.SendEmailAsync(to, subject, html, true, null, cc, urgent);   // one message, everyone sees who it went to
                        else
                            foreach (var addr in to)
                                sent |= await email.SendEmailAsync(new List<string> { addr }, subject, html, true, null, null, urgent);
                        var who = string.Join(", ", to) + (cc.Count > 0 ? $" (cc {string.Join(", ", cc)})" : "");
                        return new StepOutcome(StepOutcomeKind.Next, step.NextStepId, Message: sent ? $"Email sent to {who}" : $"Email not sent ({(to.Count == 0 ? "no recipients" : "mail error")})", Data: new { to, cc, subject, sent });
                    }

                case "task":
                case "approval":
                    {
                        var task = await CreateHumanTaskAsync(run, step, ctx, ct);
                        return new StepOutcome(StepOutcomeKind.Wait, Message: $"{(step.Type == "approval" ? "Approval" : "Task")} \"{task.Title}\" assigned to {task.AssigneeLabel}", Data: new { taskId = task.Id, task.AssigneeLabel, task.DueAt });
                    }

                case "ai_analyze":
                    {
                        var router = _sp.GetRequiredService<Services.AI.IAiModelRouter>();
                        var outputKey = FlowExpressions.GetString(cfg, "outputKey") ?? "ai";
                        var prompt = FlowExpressions.Render(FlowExpressions.GetString(cfg, "prompt"), ctx);
                        var fields = new List<(string key, string desc)>();
                        if (FlowExpressions.GetElement(cfg, "fields") is { ValueKind: JsonValueKind.Array } arr)
                            foreach (var f in arr.EnumerateArray())
                                fields.Add((f.TryGetProperty("key", out var k) ? k.GetString() ?? "value" : "value", f.TryGetProperty("description", out var d) ? d.GetString() ?? "" : ""));
                        if (fields.Count == 0) fields.Add(("summary", "A 1-2 sentence summary"));

                        var dataForAi = new JsonObject();
                        foreach (var key in new[] { "entity", "event", "inputs", "vars", "steps" })
                            if (ctx[key] != null) dataForAi[key] = ctx[key]!.DeepClone();

                        var system = "You are Welly, an operations analyst for ProMed Technologies / Rocket Freight. " +
                                     "Analyse the JSON data and instructions and reply with ONLY a JSON object (no prose, no markdown fences) with exactly these keys:\n" +
                                     string.Join("\n", fields.Select(f => $"- \"{f.key}\": {f.desc}")) +
                                     "\nUse plain strings/numbers/booleans. If something is unknown use null. Priorities must be one of Low, Normal, High, Urgent.";
                        var user = $"INSTRUCTIONS:\n{prompt}\n\nDATA:\n{dataForAi.ToJsonString(new JsonSerializerOptions { WriteIndented = true })}";

                        // Which model: the step's own pin (modelId), else this flow's assignment (flow:{id}), else the default flow-step model.
                        var pinned = FlowExpressions.GetElement(cfg, "modelId") is { ValueKind: JsonValueKind.Number } mid ? mid.GetInt32() : (int?)null;
                        var model = pinned != null ? await router.GetAsync(pinned.Value, ct) : null;
                        // A step may name its own AI task key (e.g. ai.flow.pod_chase) so the admin picks its model under AI models & tasks;
                        // it then runs with that task's fallback chain.
                        var stepTaskKey = FlowExpressions.GetString(cfg, "taskKey");
                        model ??= await router.ResolveAsync(string.IsNullOrWhiteSpace(stepTaskKey) ? $"flow:{run.FlowDefinitionId}" : stepTaskKey, false, ct);

                        JsonObject parsed;
                        if (model == null)
                        {
                            parsed = new JsonObject { ["error"] = "AI unavailable — no model configured" };
                            foreach (var f in fields) parsed[f.key] = null;
                        }
                        else
                        {
                            try
                            {
                                var c = pinned == null && !string.IsNullOrWhiteSpace(stepTaskKey)
                                    ? await router.CompleteWithFallbackAsync(stepTaskKey, system, user, ct)
                                    : await router.CompleteAsync(model, system, user, null, 0.3f, ct);
                                model = c.Model;
                                parsed = ExtractJsonObject(c.Text) ?? new JsonObject { ["raw"] = c.Text };
                                parsed["_model"] = model.Name;
                            }
                            catch (Exception ex)
                            {
                                parsed = new JsonObject { ["error"] = $"{model.Name}: {ex.Message}" };
                                foreach (var f in fields) parsed[f.key] = null;
                            }
                        }
                        ctx[outputKey] = parsed;
                        Audit(run, step.Id, "ai.analyzed", $"Welly ({model?.Name ?? "no model"}) analysed: {Truncate(FlowExpressions.NodeToString(parsed["summary"] ?? parsed[fields[0].key]), 200)}", data: parsed);
                        if (!string.IsNullOrWhiteSpace(stepTaskKey))
                        {
                            // Steps with their own task key show up in AI models & tasks (done / failed in the last 7 days). Logged finished, never "running".
                            var failed = parsed["error"] != null;
                            _db.AiJobs.Add(new Models.AI.AiJob
                            {
                                TaskKey = stepTaskKey, Title = Truncate(run.Title ?? step.Name ?? stepTaskKey, 190), When = "now", Source = "flow", FlowRunId = run.Id, FlowStepId = step.Id,
                                Status = failed ? Models.AI.AiJobStatus.Failed : Models.AI.AiJobStatus.Done, Prompt = Truncate(prompt, 4000),
                                Summary = failed ? null : Truncate(FlowExpressions.NodeToString(parsed["summary"] ?? parsed[fields[0].key]), 290),
                                ResultJson = parsed.ToJsonString(), Error = failed ? Truncate(FlowExpressions.NodeToString(parsed["error"]), 990) : null,
                                RanOnModelName = model?.Name, Attempts = 1, EntityType = run.EntityType, EntityKey = run.EntityKey,
                                CreatedAt = DateTime.UtcNow, StartedAt = DateTime.UtcNow, FinishedAt = DateTime.UtcNow, Acknowledged = true
                            });
                        }
                        return new StepOutcome(StepOutcomeKind.Next, step.NextStepId, Message: $"AI analysis stored in {outputKey}");
                    }

                case "ai_worker":
                    {
                        // Start an AI worker (Services/AI/AiWorkers.cs) in the background; its work lands in the Welly inbox.
                        var host = _sp.GetRequiredService<Services.AI.IAiWorkerHost>();
                        var key = FlowExpressions.GetString(cfg, "worker") ?? "";
                        var worker = host.Find(key) ?? throw new InvalidOperationException($"No AI worker '{key}'.");
                        if (run.Definition == null) await _db.Entry(run).Reference(r => r.Definition).LoadAsync(ct);
                        var actAs = run.StartedByUserId ?? run.Definition?.UpdatedByUserId ?? run.Definition?.CreatedByUserId;
                        var started = host.Start(worker, actAs, "flow");
                        Audit(run, step.Id, "ai.worker", started ? $"AI worker {worker.Info.Title} started" : $"AI worker {worker.Info.Title} was already running");
                        return new StepOutcome(StepOutcomeKind.Next, step.NextStepId, Message: started ? "AI worker started" : "AI worker already running");
                    }

                case "ai_job":
                    {
                        // Queue the work for a background model (e.g. the night worker) and carry on; the result arrives as the
                        // ai.job.completed event (payload.jobId / summary / fields) which another flow can listen for.
                        var jobs = _sp.GetRequiredService<Services.AI.IAiJobService>();
                        var prompt = FlowExpressions.Render(FlowExpressions.GetString(cfg, "prompt"), ctx);
                        var title = FlowExpressions.Render(FlowExpressions.GetString(cfg, "title") ?? run.Title ?? run.Definition?.Name ?? "Welly job", ctx);
                        var fields = new List<Services.AI.AiJobField>();
                        if (FlowExpressions.GetElement(cfg, "fields") is { ValueKind: JsonValueKind.Array } farr)
                            foreach (var f in farr.EnumerateArray())
                                fields.Add(new Services.AI.AiJobField(f.TryGetProperty("key", out var k) ? k.GetString() ?? "value" : "value", f.TryGetProperty("description", out var d) ? d.GetString() ?? "" : ""));
                        var dataForAi = new JsonObject();
                        foreach (var key in new[] { "entity", "event", "inputs", "vars", "steps" })
                            if (ctx[key] != null) dataForAi[key] = ctx[key]!.DeepClone();
                        var pinned = FlowExpressions.GetElement(cfg, "modelId") is { ValueKind: JsonValueKind.Number } mid ? mid.GetInt32() : (int?)null;
                        var job = await jobs.EnqueueAsync(new Services.AI.AiJobRequest
                        {
                            TaskKey = FlowExpressions.GetString(cfg, "taskKey") ?? $"flow:{run.FlowDefinitionId}", Title = title, Prompt = prompt,
                            Input = dataForAi, Fields = fields.Count > 0 ? fields : null,
                            When = FlowExpressions.GetString(cfg, "when") ?? "overnight", Priority = FlowExpressions.GetElement(cfg, "priority") is { ValueKind: JsonValueKind.Number } pr ? pr.GetInt32() : 5,
                            ModelId = pinned, Source = "flow", FlowRunId = run.Id, FlowStepId = step.Id, EntityType = run.EntityType, EntityKey = run.EntityKey,
                            Department = FlowExpressions.Render(FlowExpressions.GetString(cfg, "department") ?? run.Definition?.DepartmentName ?? "", ctx) is { Length: > 0 } dep ? dep : null,
                            NotifyUserId = FlowExpressions.GetElement(cfg, "notifyUserId") is { ValueKind: JsonValueKind.Number } nu ? nu.GetInt32() : run.StartedByUserId,
                            CompletionEvent = FlowExpressions.GetString(cfg, "completionEvent") ?? "ai.job.completed"
                        }, ct);
                        var outKey = FlowExpressions.GetString(cfg, "outputKey") ?? "aiJob";
                        ctx[outKey] = new JsonObject { ["jobId"] = job.Id, ["status"] = job.Status, ["when"] = job.When };
                        Audit(run, step.Id, "ai.job_queued", $"Welly job #{job.Id} queued ({job.When}): {Truncate(title, 150)}", data: new { job.Id, job.TaskKey, job.When });
                        return new StepOutcome(StepOutcomeKind.Next, step.NextStepId, Message: $"AI job #{job.Id} queued ({job.When})");
                    }

                case "welly_action":
                    {
                        var actions = _sp.GetRequiredService<IAIActionService>();
                        var action = (FlowExpressions.GetString(cfg, "action") ?? "").ToUpperInvariant();
                        var payloadEl = FlowExpressions.GetElement(cfg, "payload");
                        var payloadJson = payloadEl == null ? "{}" : FlowExpressions.Render(payloadEl.Value.GetRawText(), ctx, FlowExpressions.JsonStringEscape);
                        var actor = await SystemActorAsync(run, ct);
                        var results = await actions.ProcessActionsAsync($"[ACTION:{action}] {payloadJson} [/ACTION]", actor);
                        var r = results.FirstOrDefault();
                        var outKey = FlowExpressions.GetString(cfg, "outputKey") ?? "action";
                        var stepsObj = ctx["steps"] as JsonObject ?? new JsonObject();
                        stepsObj[step.Id] = new JsonObject { ["action"] = action, ["success"] = r?.Success ?? false, ["message"] = r?.Message, ["entityId"] = r?.EntityId };
                        ctx["steps"] = stepsObj;
                        ctx[outKey] = stepsObj[step.Id]!.DeepClone();
                        Audit(run, step.Id, "action.executed", $"{action}: {(r?.Success == true ? "OK" : "FAILED")} — {Truncate(r?.Message, 200)}", data: new { action, payload = payloadJson, r?.Success, r?.Message, r?.EntityId });
                        if (r?.Success != true && FlowExpressions.GetBool(cfg, "failOnError"))
                            throw new InvalidOperationException($"{action} failed: {r?.Message}");
                        return new StepOutcome(StepOutcomeKind.Next, step.NextStepId, Message: $"{action} {(r?.Success == true ? "succeeded" : "failed")}");
                    }

                default:
                    throw new InvalidOperationException($"Unknown step type '{step.Type}'");
            }
        }

        private async Task<FlowTask> CreateHumanTaskAsync(FlowRun run, FlowStep step, JsonObject ctx, CancellationToken ct)
        {
            var cfg = step.Config;
            var assignEl = FlowExpressions.GetElement(cfg, "assignTo");
            var (uid, role, deptId) = assignEl == null ? (run.StartedByUserId, null, null) : await ResolveAssigneeAsync(assignEl.Value, ctx, ct);
            if (uid == null && role == null && deptId == null) uid = run.StartedByUserId;

            var priority = FlowExpressions.Render(FlowExpressions.GetString(cfg, "priority"), ctx);
            if (string.IsNullOrWhiteSpace(priority) || priority is not ("Low" or "Normal" or "High" or "Urgent")) priority = run.Priority;
            var dueHours = FlowExpressions.GetNumber(cfg, "dueInHours");
            var dueStr = FlowExpressions.Render(FlowExpressions.GetString(cfg, "dueInHoursExpr"), ctx);
            if (double.TryParse(dueStr, out var dh)) dueHours = dh;

            var task = new FlowTask
            {
                FlowRunId = run.Id,
                StepId = step.Id,
                Kind = step.Type,
                Title = Truncate(FlowExpressions.Render(FlowExpressions.GetString(cfg, "title") ?? step.Name ?? run.Title, ctx), 300),
                Description = FlowExpressions.Render(FlowExpressions.GetString(cfg, "description"), ctx),
                AssignedToUserId = uid, AssignedToRole = role, AssignedToDepartmentId = deptId,
                AssigneeLabel = await AssigneeLabelAsync(uid, role, deptId, ct),
                Priority = priority,
                DueAt = dueHours.HasValue && dueHours > 0 ? DateTime.UtcNow.AddHours(dueHours.Value) : null,
                FormJson = FlowExpressions.GetElement(cfg, "form")?.GetRawText()
            };
            _db.FlowTasks.Add(task);
            await _db.SaveChangesAsync(ct);

            // Mirror on the person's dashboard todo list when assigned to a single person
            if (uid.HasValue && FlowExpressions.GetBool(cfg, "mirrorTodo", true))
            {
                var creator = run.StartedByUserId ?? uid.Value;
                var todo = new TodoTask
                {
                    Title = Truncate($"[{run.RunNumber}] {task.Title}", 500),
                    Description = Truncate(task.Description, 2000),
                    DueDate = (task.DueAt ?? DateTime.UtcNow.AddDays(1)).Date,
                    CreatedByUserId = creator,
                    AssignedToUserId = uid.Value,
                    Priority = priority,
                    Category = "Flow",
                    Status = "Accepted"
                };
                _db.TodoTasks.Add(todo);
                await _db.SaveChangesAsync(ct);
                task.TodoTaskId = todo.Id;
            }

            Audit(run, step.Id, "task.created", $"{(task.Kind == "approval" ? "Approval" : "Task")} \"{task.Title}\" → {task.AssigneeLabel}{(task.DueAt.HasValue ? $", due {task.DueAt:dd MMM HH:mm}" : "")}", data: new { taskId = task.Id });
            if (task.Kind == "task" && FlowExpressions.GetElement(cfg, "welly") is { ValueKind: JsonValueKind.Object } wellyCfg)
                await PrepareWellyAsync(run, step, task, wellyCfg, ctx, ct);
            run.Status = FlowRunStatus.Waiting;
            await _db.SaveChangesAsync(ct);
            await NotifyAssigneesAsync(task, $"{(task.Kind == "approval" ? "Approval needed" : "New task")}: {task.Title}", run, ct);
            return task;
        }

        // ── Assignment helpers ────────────────────────────────────────────────────────

        /// <summary>assignTo: { userId } | { role } | { departmentId } | { departmentName } | { email } | { expression:"{{...}}" (user id or email) } | { starter:true }</summary>
        private async Task<(int? userId, string? role, int? deptId)> ResolveAssigneeAsync(JsonElement el, JsonObject ctx, CancellationToken ct)
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                var s = FlowExpressions.Render(el.GetString(), ctx);
                return await ResolveAssigneeStringAsync(s, ctx, ct);
            }
            if (el.ValueKind != JsonValueKind.Object) return (null, null, null);

            if (el.TryGetProperty("starter", out var st) && st.ValueKind == JsonValueKind.True)
                return (FlowExpressions.Resolve(ctx, "run.startedByUserId") is JsonValue v && v.TryGetValue<int>(out var sid) ? sid : null, null, null);
            if (el.TryGetProperty("userId", out var u) && u.ValueKind == JsonValueKind.Number) return (u.GetInt32(), null, null);
            // A role may narrow a department ("Managers in Stock"), so read it alongside either department key.
            var role = el.TryGetProperty("role", out var r) && r.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(r.GetString()) ? r.GetString() : null;
            if (el.TryGetProperty("departmentId", out var d) && d.ValueKind == JsonValueKind.Number) return (null, role, d.GetInt32());
            if (el.TryGetProperty("departmentName", out var dn) && dn.ValueKind == JsonValueKind.String)
            {
                var name = FlowExpressions.Render(dn.GetString(), ctx).Trim();
                var dept = name.Length == 0 ? null : await _db.Departments.FirstOrDefaultAsync(x => x.Name.ToLower() == name.ToLower(), ct);
                if (dept != null) return (null, role, dept.DepartmentId);
                if (role != null) return (null, role, null);
                return (null, null, null);
            }
            if (role != null) return (null, role, null);
            if (el.TryGetProperty("email", out var e) && e.ValueKind == JsonValueKind.String)
            {
                var email = FlowExpressions.Render(e.GetString(), ctx).ToLower();
                var user = await _db.Users.FirstOrDefaultAsync(x => x.Email.ToLower() == email && x.IsActive, ct);
                return (user?.UserId, null, null);
            }
            if (el.TryGetProperty("expression", out var ex) && ex.ValueKind == JsonValueKind.String)
                return await ResolveAssigneeStringAsync(FlowExpressions.Render(ex.GetString(), ctx), ctx, ct);
            if (el.TryGetProperty("starterManager", out var sm) && sm.ValueKind == JsonValueKind.True)
            {
                // Department manager of the starter: Department.ManagerName matched to a user
                var deptId = FlowExpressions.Resolve(ctx, "run.startedByDepartmentId") is JsonValue dv && dv.TryGetValue<int>(out var did) ? did : (int?)null;
                if (deptId != null)
                {
                    var dept = await _db.Departments.FindAsync(new object[] { deptId.Value }, ct);
                    if (!string.IsNullOrWhiteSpace(dept?.ManagerName))
                    {
                        var mgr = await _db.Users.FirstOrDefaultAsync(x => x.IsActive && (x.Name + " " + x.Surname).ToLower() == dept.ManagerName.ToLower(), ct);
                        if (mgr != null) return (mgr.UserId, null, null);
                    }
                    return (null, "Manager", deptId);
                }
                return (null, "Manager", null);
            }
            return (null, null, null);
        }

        private async Task<(int? userId, string? role, int? deptId)> ResolveAssigneeStringAsync(string s, JsonObject ctx, CancellationToken ct)
        {
            s = (s ?? "").Trim();
            if (s.Length == 0) return (null, null, null);
            if (int.TryParse(s, out var id)) return (id, null, null);
            if (s.Contains('@'))
            {
                var user = await _db.Users.FirstOrDefaultAsync(x => x.Email.ToLower() == s.ToLower() && x.IsActive, ct);
                return (user?.UserId, null, null);
            }
            if (s.StartsWith("role:", StringComparison.OrdinalIgnoreCase)) return (null, s.Substring(5).Trim(), null);
            if (s.StartsWith("dept:", StringComparison.OrdinalIgnoreCase))
            {
                var name = s.Substring(5).Trim();
                var dept = await _db.Departments.FirstOrDefaultAsync(x => x.Name.ToLower() == name.ToLower(), ct);
                return (null, null, dept?.DepartmentId);
            }
            var byName = await _db.Users.FirstOrDefaultAsync(x => x.IsActive && (x.Name + " " + x.Surname).ToLower() == s.ToLower(), ct);
            if (byName != null) return (byName.UserId, null, null);
            var byDept = await _db.Departments.FirstOrDefaultAsync(x => x.Name.ToLower() == s.ToLower(), ct);
            return byDept != null ? (null, null, byDept.DepartmentId) : (null, s, null);
        }

        private async Task<List<int>> ResolveUserIdsAsync(JsonElement el, JsonObject ctx, CancellationToken ct)
        {
            var (uid, role, deptId) = await ResolveAssigneeAsync(el, ctx, ct);
            return await UserIdsForAsync(uid, role, deptId, ct);
        }

        private async Task<List<int>> UserIdsForAsync(int? uid, string? role, int? deptId, CancellationToken ct)
        {
            if (uid.HasValue) return new List<int> { uid.Value };
            var q = _db.Users.Where(u => u.IsActive);
            if (deptId.HasValue) q = q.Where(u => u.DepartmentId == deptId);
            if (!string.IsNullOrWhiteSpace(role)) q = q.Where(u => u.Role == role);
            if (!deptId.HasValue && string.IsNullOrWhiteSpace(role)) return new List<int>();
            return await q.Select(u => u.UserId).Take(50).ToListAsync(ct);
        }

        private async Task<string> AssigneeLabelAsync(int? uid, string? role, int? deptId, CancellationToken ct)
        {
            if (uid.HasValue)
            {
                var u = await _db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == uid, ct);
                return u?.FullName ?? $"User #{uid}";
            }
            string? dept = null;
            if (deptId.HasValue) dept = (await _db.Departments.FindAsync(new object[] { deptId.Value }, ct))?.Name ?? $"Dept #{deptId}";
            if (dept != null && role != null) return $"{role}s in {dept}";
            if (dept != null) return dept;
            if (role != null) return $"Any {role}";
            return "Unassigned";
        }

        private async Task<bool> CanActOnTaskAsync(FlowTask task, User user, CancellationToken ct)
        {
            if (user.Role is "Admin" or "Super Admin") return true;
            if (task.AssignedToUserId.HasValue) return task.AssignedToUserId == user.UserId;
            if (task.AssignedToDepartmentId.HasValue && user.DepartmentId != task.AssignedToDepartmentId) return false;
            if (!string.IsNullOrWhiteSpace(task.AssignedToRole) && !string.Equals(user.Role, task.AssignedToRole, StringComparison.OrdinalIgnoreCase)) return false;
            await Task.CompletedTask;
            return task.AssignedToDepartmentId.HasValue || !string.IsNullOrWhiteSpace(task.AssignedToRole);
        }

        private async Task NotifyAssigneesAsync(FlowTask task, string title, FlowRun run, CancellationToken ct)
        {
            try
            {
                var ids = await UserIdsForAsync(task.AssignedToUserId, task.AssignedToRole, task.AssignedToDepartmentId, ct);
                if (ids.Count == 0) return;
                var notifier = _sp.GetRequiredService<INotificationBroadcaster>();
                await notifier.NotifyUsersAsync(ids, new NotificationPayload
                {
                    Type = "flow",
                    Title = title,
                    Body = $"{run.RunNumber} · {run.Title}{(task.DueAt.HasValue ? $" · due {task.DueAt:dd MMM HH:mm}" : "")}",
                    Url = $"/flows?task={task.Id}"
                });
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Flow notify failed"); }
        }

        /// <summary>
        /// Who a system action runs as. Manual runs act as the person who started them. Event / schedule runs act as
        /// whoever last saved the flow, so a flow can never do more than its designer could do themselves.
        /// </summary>
        private async Task<ChatUserContext> SystemActorAsync(FlowRun run, CancellationToken ct)
        {
            if (run.Definition == null) await _db.Entry(run).Reference(r => r.Definition).LoadAsync(ct);
            var actorId = run.StartedByUserId ?? run.Definition?.UpdatedByUserId ?? run.Definition?.CreatedByUserId;
            var u = actorId.HasValue
                ? await _db.Users.Include(x => x.Department).AsNoTracking().FirstOrDefaultAsync(x => x.UserId == actorId && x.IsActive, ct)
                : null;
            if (u == null)
                throw new InvalidOperationException("No active user to run this action as. Open the flow and save it so it runs as you.");
            return new ChatUserContext
            {
                UserId = u.UserId,
                Name = u.Name,
                Surname = u.Surname,
                Email = u.Email,
                Role = u.Role,
                Department = u.Department?.Name ?? "",
                DepartmentId = u.DepartmentId
            };
        }

        // ── Welly on human steps ──────────────────────────────────────────────────────

        /// <summary>
        /// A task step handed to Welly (<c>config.welly = { skill, inputs, trust }</c>). Only the Suggest trust level exists
        /// for now: Welly runs the skill as the run's starter (so it can never see more than they can), stores what it found
        /// and prepared on the task, and the person still clicks "Do it". If the skill is missing, refused or fails, the step
        /// is simply a normal task and the Timeline says why. Never throws: Welly must not break the flow.
        /// </summary>
        private async Task PrepareWellyAsync(FlowRun run, FlowStep step, FlowTask task, JsonElement wellyCfg, JsonObject ctx, CancellationToken ct)
        {
            var skillKey = wellyCfg.TryGetProperty("skill", out var sk) && sk.ValueKind == JsonValueKind.String ? sk.GetString() ?? "" : "";
            try
            {
                var registry = _sp.GetRequiredService<Welly.IWellySkillRegistry>();
                var inputsJson = wellyCfg.TryGetProperty("inputs", out var inEl) && inEl.ValueKind == JsonValueKind.Object
                    ? FlowExpressions.Render(inEl.GetRawText(), ctx, FlowExpressions.JsonStringEscape) : "{}";
                var inputs = (JsonNode.Parse(inputsJson) as JsonObject) ?? new JsonObject();

                int? runnerId = null;
                try { runnerId = (await SystemActorAsync(run, ct)).UserId; } catch (InvalidOperationException) { }

                var outcome = runnerId == null
                    ? new Welly.WellySkillRun { Refused = "No active person to run Welly as." }
                    : await registry.RunAsync(skillKey, runnerId.Value, inputs, ct);
                var skill = outcome.Skill;
                var title = skill?.Title ?? skillKey;

                if (outcome.Refused != null || outcome.Result == null || !outcome.Result.Ok)
                {
                    var why = outcome.Refused ?? outcome.Result?.Summary ?? "Welly couldn't run.";
                    task.WellyJson = new JsonObject
                    {
                        ["skill"] = skillKey, ["title"] = title, ["trust"] = "suggest", ["status"] = "fallback",
                        ["summary"] = why, ["at"] = DateTime.UtcNow.ToString("o")
                    }.ToJsonString();
                    Audit(run, step.Id, "welly.fallback", $"Welly couldn't do \"{title}\": {Truncate(why, 300)} It's with {task.AssigneeLabel}.", userName: "Welly", actorKind: "welly", skillKey: skillKey);
                    return;
                }

                var r = outcome.Result;
                var evidence = new JsonArray();
                foreach (var e in r.Evidence) evidence.Add(new JsonObject { ["label"] = e.Label, ["value"] = e.Value, ["url"] = e.Url });
                task.WellyJson = new JsonObject
                {
                    ["skill"] = skill!.Key, ["title"] = title, ["kind"] = skill.Kind.ToString().ToLowerInvariant(),
                    ["trust"] = "suggest", ["status"] = "suggested",
                    ["summary"] = r.Summary, ["confidence"] = r.Confidence, ["evidence"] = evidence,
                    ["prefill"] = r.Prefill.DeepClone(), ["output"] = r.Output.DeepClone(), ["inputs"] = inputs.DeepClone(),
                    ["at"] = DateTime.UtcNow.ToString("o")
                }.ToJsonString();
                Audit(run, step.Id, "welly.suggested", $"Welly · {title}: {Truncate(r.Summary, 400)}", userName: "Welly",
                    data: new { skill = skill.Key, r.Confidence, prefill = r.Prefill, evidence = r.Evidence }, actorKind: "welly", skillKey: skill.Key);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Welly step {Step} on run {Run} failed", step.Id, run.Id);
                task.WellyJson = new JsonObject { ["skill"] = skillKey, ["trust"] = "suggest", ["status"] = "fallback", ["summary"] = "Welly hit an error; do this step as usual." }.ToJsonString();
                Audit(run, step.Id, "welly.fallback", $"Welly hit an error on \"{skillKey}\"; the step is with {task.AssigneeLabel}.", userName: "Welly", actorKind: "welly", skillKey: skillKey);
            }
        }

        /// <summary>On completion of a task Welly prepared: accepted (submitted exactly what Welly prefilled) or edited. Logs a labelled example.</summary>
        private string? RecordWellyOutcome(FlowTask task, User user, JsonObject? result)
        {
            if (string.IsNullOrEmpty(task.WellyJson)) return null;
            JsonObject? w;
            try { w = JsonNode.Parse(task.WellyJson) as JsonObject; } catch { return null; }
            if (w == null || (string?)w["status"] != "suggested") return null;

            var prefill = w["prefill"] as JsonObject ?? new JsonObject();
            var changed = prefill.Any(kv => !string.Equals(Norm(kv.Value), Norm(result?[kv.Key]), StringComparison.Ordinal));
            var outcome = changed ? "edited" : "accepted";
            w["status"] = outcome;
            w["decidedBy"] = user.FullName;
            w["decidedAt"] = DateTime.UtcNow.ToString("o");
            task.WellyJson = w.ToJsonString();
            _db.WellyFeedback.Add(new Models.Welly.WellyFeedback
            {
                SkillKey = (string?)w["skill"] ?? "", FlowRunId = task.FlowRunId, FlowTaskId = task.Id, StepId = task.StepId,
                Outcome = outcome, ProposalJson = task.WellyJson, FinalJson = result?.ToJsonString(),
                UserId = user.UserId, UserName = user.FullName, Model = "rules"
            });
            return outcome;

            static string Norm(JsonNode? n) => n == null ? "" : (n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToJsonString()).Trim();
        }

        public async Task<FlowTask> RejectWellySuggestionAsync(int taskId, int userId, string reason, CancellationToken ct = default)
        {
            var task = await _db.FlowTasks.Include(t => t.Run).ThenInclude(r => r.Definition).FirstOrDefaultAsync(t => t.Id == taskId, ct)
                       ?? throw new InvalidOperationException("Task not found");
            if (task.Status != FlowTaskStatus.Open && task.Status != FlowTaskStatus.Escalated)
                throw new InvalidOperationException("Task is already closed");
            if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("Please say what's wrong, so Welly can learn from it.");
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId, ct) ?? throw new InvalidOperationException("User not found");
            if (!await CanActOnTaskAsync(task, user, ct)) throw new UnauthorizedAccessException("You are not an assignee of this task");

            var w = string.IsNullOrEmpty(task.WellyJson) ? null : JsonNode.Parse(task.WellyJson) as JsonObject;
            if (w == null || (string?)w["status"] != "suggested") throw new InvalidOperationException("There's no Welly suggestion on this task.");
            w["status"] = "rejected";
            w["decidedBy"] = user.FullName;
            w["decidedAt"] = DateTime.UtcNow.ToString("o");
            w["reason"] = Truncate(reason.Trim(), 1000);
            task.WellyJson = w.ToJsonString();
            var skillKey = (string?)w["skill"] ?? "";
            _db.WellyFeedback.Add(new Models.Welly.WellyFeedback
            {
                SkillKey = skillKey, FlowRunId = task.FlowRunId, FlowTaskId = task.Id, StepId = task.StepId,
                Outcome = "rejected", ProposalJson = task.WellyJson, Reason = Truncate(reason.Trim(), 1000),
                UserId = user.UserId, UserName = user.FullName, Model = "rules"
            });
            Audit(task.Run, task.StepId, "welly.rejected", $"{user.FullName} said Welly's suggestion was wrong: {Truncate(reason.Trim(), 300)}", userId, user.FullName, actorKind: "person", skillKey: skillKey);
            await _db.SaveChangesAsync(ct);
            return task;
        }

        // ── Misc helpers ──────────────────────────────────────────────────────────────

        public static FlowGraph ParseGraph(FlowDefinition def)
        {
            try { return JsonSerializer.Deserialize<FlowGraph>(def.GraphJson, FlowExpressions.JsonOpts) ?? new FlowGraph(); }
            catch { return new FlowGraph(); }
        }

        /// <summary>The graph a run executes: its own snapshot, or the live definition for runs started before snapshots.</summary>
        public static FlowGraph ParseGraph(FlowRun run)
        {
            if (run.GraphJson == null) return ParseGraph(run.Definition);
            try { return JsonSerializer.Deserialize<FlowGraph>(run.GraphJson, FlowExpressions.JsonOpts) ?? new FlowGraph(); }
            catch { return new FlowGraph(); }
        }

        public static FlowTriggerConfig ParseTrigger(FlowDefinition def)
        {
            try { return JsonSerializer.Deserialize<FlowTriggerConfig>(def.TriggerJson, FlowExpressions.JsonOpts) ?? new FlowTriggerConfig(); }
            catch { return new FlowTriggerConfig(); }
        }

        public static JsonObject ParseContext(FlowRun run)
        {
            try { return JsonNode.Parse(run.ContextJson) as JsonObject ?? new JsonObject(); }
            catch { return new JsonObject(); }
        }

        private static JsonObject? ExtractJsonObject(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var start = raw.IndexOf('{'); var end = raw.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            try { return JsonNode.Parse(raw.Substring(start, end - start + 1)) as JsonObject; }
            catch { return null; }
        }

        private void Audit(FlowRun run, string? stepId, string type, string message, int? userId = null, string? userName = null, object? data = null, string? actorKind = null, string? skillKey = null)
        {
            _db.FlowAuditEvents.Add(new FlowAuditEvent
            {
                FlowRunId = run.Id,
                Run = run,
                StepId = stepId,
                Type = type,
                Message = Truncate(message, 1000),
                UserId = userId,
                UserName = userName,
                ActorKind = actorKind ?? (userId != null ? "person" : "system"),
                SkillKey = skillKey,
                DataJson = data == null ? null : JsonSerializer.Serialize(data, FlowExpressions.JsonOpts),
                OccurredAt = DateTime.UtcNow
            });
        }

        private async Task<string> NextRunNumberAsync(CancellationToken ct)
        {
            var seq = await _db.Set<Models.Logistics.Shipments.NumberSequence>().FindAsync(new object[] { "FL" }, ct);
            if (seq == null)
            {
                seq = new Models.Logistics.Shipments.NumberSequence { Key = "FL", NextValue = 1 };
                _db.Add(seq);
            }
            var n = seq.NextValue++;
            await _db.SaveChangesAsync(ct);
            return $"FL-{n:000000}";
        }

        private static string Label(FlowStep s) => string.IsNullOrWhiteSpace(s.Name) ? $"{s.Type} ({s.Id})" : s.Name!;
        private static string Truncate(string? s, int max) => string.IsNullOrEmpty(s) ? (s ?? "") : (s.Length <= max ? s : s.Substring(0, max - 1) + "…");
    }
}
