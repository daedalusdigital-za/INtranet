using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.AI;
using ProjectTracker.API.Services.AI;

namespace ProjectTracker.API.Controllers
{
    /// <summary>
    /// AI workers (Services/AI/AiWorkers.cs): admins switch them on and run them; everyone sees and decides the work
    /// Welly prepared for their modules (the Welly inbox) — approving runs the change as the approver.
    /// </summary>
    [Authorize]
    [ApiController]
    public class AiWorkersAutomationController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly IAiWorkerHost _host;
        private readonly IServiceProvider _sp;

        public AiWorkersAutomationController(ApplicationDbContext db, IAiWorkerHost host, IServiceProvider sp) { _db = db; _host = host; _sp = sp; }

        private int? Uid => User.GetUserId();

        // ───────────── Admin ─────────────

        [HttpGet("api/ai-workers/automations")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> List(CancellationToken ct)
        {
            await _host.EnsureAssignmentsAsync(ct);
            var keys = _host.Workers.Select(w => w.Info.Key).ToList();
            var flows = await AiWorkerFlows.LoadAsync(_db, ct);
            var assignments = await _db.AiTaskAssignments.AsNoTracking().Include(a => a.Model).Include(a => a.FallbackModel).Where(a => keys.Contains(a.TaskKey)).ToListAsync(ct);
            var jobs = await _db.AiJobs.AsNoTracking().Where(j => keys.Contains(j.TaskKey) && j.EntityType == "ai_worker").GroupBy(j => j.TaskKey)
                .Select(g => g.OrderByDescending(j => j.Id).Select(j => new { j.TaskKey, j.Status, j.Summary, j.Error, j.FinishedAt, j.RanOnModelName, j.DurationMs }).First()).ToListAsync(ct);
            var counts = await _db.AiProposals.AsNoTracking().Where(p => keys.Contains(p.AutomationKey)).GroupBy(p => new { p.AutomationKey, p.Status })
                .Select(g => new { g.Key.AutomationKey, g.Key.Status, N = g.Count() }).ToListAsync(ct);
            return Ok(_host.Workers.Select(w =>
            {
                var i = w.Info;
                var a = assignments.FirstOrDefault(x => x.TaskKey == i.Key);
                var last = jobs.FirstOrDefault(j => j.TaskKey == i.Key);
                var flow = flows.GetValueOrDefault(i.Key);
                int C(string s) => counts.Where(c => c.AutomationKey == i.Key && c.Status == s).Sum(c => c.N);
                return new
                {
                    i.Key, i.Slug, i.Title, i.Department, i.Module, i.Imitates, i.Evidence, i.WhatItDoes, i.Mode, i.Schedule, i.Vision,
                    enabled = flow?.IsEnabled == true, flowId = flow?.Id,
                    running = _host.IsRunning(i.Key), usesAi = i.DefaultModel != null,
                    modelName = a?.Model?.Name, fallbackModelName = a?.FallbackModel?.Name,
                    lastRunAt = last?.FinishedAt, lastStatus = last?.Status, lastSummary = last?.Error ?? last?.Summary, lastModel = last?.RanOnModelName, lastDurationMs = last?.DurationMs,
                    pending = C(AiProposalStatus.Pending), done = C(AiProposalStatus.Done), approved = C(AiProposalStatus.Approved), rejected = C(AiProposalStatus.Rejected)
                };
            }));
        }

        public class EnabledIn { public bool Enabled { get; set; } }

        [HttpPut("api/ai-workers/automations/{slug}/enabled")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> SetEnabled(string slug, [FromBody] EnabledIn req, CancellationToken ct)
        {
            var w = _host.Find(slug);
            if (w == null) return NotFound();
            var who = User.Identity?.Name ?? Uid?.ToString();
            await _host.EnsureAssignmentsAsync(ct);
            // The worker's flow (Flows › AI) is the switch; the setting is kept in step for reference.
            var flowId = (await AiWorkerFlows.LoadAsync(_db, ct)).GetValueOrDefault(w.Info.Key)?.Id;
            var flow = flowId == null ? null : await _db.FlowDefinitions.FirstOrDefaultAsync(f => f.Id == flowId, ct);
            if (flow == null) return Problem("The worker's flow is missing.");
            flow.IsEnabled = req.Enabled; flow.UpdatedAt = DateTime.UtcNow; flow.UpdatedByUserId = Uid;
            await AiWorkerSettings.SetAsync(_db, AiWorkerSettings.EnabledKey(w.Info.Slug), req.Enabled ? "true" : "false", who, ct);
            // "Done by Welly" steps run with the rights of the admin who switched the worker on.
            if (req.Enabled) await AiWorkerSettings.SetAsync(_db, AiWorkerSettings.ByKey(w.Info.Slug), Uid?.ToString(), who, ct);
            await _db.SaveChangesAsync(ct);
            return Ok(new { w.Info.Slug, enabled = req.Enabled });
        }

        [HttpPost("api/ai-workers/automations/{slug}/run")]
        [Authorize(Roles = "Super Admin,Admin")]
        public IActionResult RunNow(string slug)
        {
            var w = _host.Find(slug);
            if (w == null) return NotFound();
            return _host.Start(w, Uid, "manual") ? Accepted(new { started = true }) : Conflict(new { message = "Already running." });
        }

        // ───────────── Welly inbox ─────────────

        private async Task<(bool Admin, HashSet<string> Modules)> AccessAsync(CancellationToken ct)
        {
            var u = await _db.Users.AsNoTracking().Where(x => x.UserId == Uid).Select(x => new { x.Role, x.Permissions }).FirstOrDefaultAsync(ct);
            var modules = _host.Workers.Select(w => w.Info.Module).Distinct()
                .Where(m => m == "dashboard" || Services.Welly.ModuleAccess.Has(u?.Role, u?.Permissions, m)).ToHashSet();
            return (User.IsAdmin(), modules);
        }

        private IQueryable<AiProposal> Visible(HashSet<string> modules, bool admin)
        {
            var me = Uid;
            return _db.AiProposals.Where(p => p.AssignedUserId == me || (p.AssignedUserId == null && (admin || modules.Contains(p.Module))));
        }

        [HttpGet("api/welly/prepared")]
        public async Task<IActionResult> Inbox([FromQuery] string? status, [FromQuery] string? automation, [FromQuery] int take = 100, CancellationToken ct = default)
        {
            var (admin, modules) = await AccessAsync(ct);
            var q = Visible(modules, admin).AsNoTracking();
            q = status switch
            {
                null or "" or "pending" => q.Where(p => p.Status == AiProposalStatus.Pending),
                "done" => q.Where(p => p.Status == AiProposalStatus.Done),
                "decided" => q.Where(p => p.Status == AiProposalStatus.Approved || p.Status == AiProposalStatus.Rejected || p.Status == AiProposalStatus.Failed),
                "all" => q,
                _ => q.Where(p => p.Status == status)
            };
            if (!string.IsNullOrWhiteSpace(automation)) q = q.Where(p => p.AutomationKey == automation);
            var items = await q.OrderByDescending(p => p.UpdatedAt).Take(Math.Clamp(take, 1, 300)).ToListAsync(ct);
            var counts = await Visible(modules, admin).AsNoTracking().GroupBy(p => new { p.AutomationKey, p.Status }).Select(g => new { g.Key.AutomationKey, g.Key.Status, N = g.Count() }).ToListAsync(ct);
            var titles = _host.Workers.ToDictionary(w => w.Info.Key, w => new { w.Info.Title, w.Info.Department, w.Info.Mode });
            return Ok(new
            {
                items,
                workers = counts.GroupBy(c => c.AutomationKey).Select(g => new
                {
                    key = g.Key, title = titles.GetValueOrDefault(g.Key)?.Title ?? g.Key, department = titles.GetValueOrDefault(g.Key)?.Department,
                    pending = g.Where(c => c.Status == AiProposalStatus.Pending).Sum(c => c.N), done = g.Where(c => c.Status == AiProposalStatus.Done).Sum(c => c.N)
                }).OrderByDescending(x => x.pending)
            });
        }

        public class DecideIn { public string? Note { get; set; } }

        [HttpPost("api/welly/prepared/{id:int}/approve")]
        public async Task<IActionResult> Approve(int id, [FromBody] DecideIn? req, CancellationToken ct)
        {
            var (admin, modules) = await AccessAsync(ct);
            var p = await Visible(modules, admin).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p == null) return NotFound();
            if (p.Status != AiProposalStatus.Pending) return Conflict(new { message = $"Already {p.Status}." });
            try
            {
                var msg = await AiInbox.ApplyAsync(_sp, _db, p, User, ct);
                p.Status = AiProposalStatus.Approved; p.ResultMessage = AiWorkerRun.Clip(msg + (string.IsNullOrWhiteSpace(req?.Note) ? "" : $" Note: {req!.Note}"), 1000);
            }
            catch (Exception ex)
            {
                p.Status = AiProposalStatus.Failed; p.ResultMessage = AiWorkerRun.Clip(ex.Message, 1000);
            }
            await StampAsync(p, ct);
            return Ok(p);
        }

        [HttpPost("api/welly/prepared/{id:int}/reject")]
        public async Task<IActionResult> Reject(int id, [FromBody] DecideIn? req, CancellationToken ct)
        {
            var (admin, modules) = await AccessAsync(ct);
            var p = await Visible(modules, admin).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p == null) return NotFound();
            if (p.Status != AiProposalStatus.Pending) return Conflict(new { message = $"Already {p.Status}." });
            p.Status = AiProposalStatus.Rejected; p.ResultMessage = AiWorkerRun.Clip(req?.Note, 1000);
            await StampAsync(p, ct);
            return Ok(p);
        }

        private async Task StampAsync(AiProposal p, CancellationToken ct)
        {
            var me = await _db.Users.AsNoTracking().Where(u => u.UserId == Uid).Select(u => u.Name + " " + u.Surname).FirstOrDefaultAsync(ct);
            p.DecidedAt = DateTime.UtcNow; p.DecidedByUserId = Uid; p.DecidedByName = AiWorkerRun.Clip(me, 150); p.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        /// <summary>Home action widget: what Welly prepared for me (card shape of api/home/widgets/act/*).</summary>
        [HttpGet("api/home/widgets/act/welly-prepared")]
        public async Task<IActionResult> Widget(CancellationToken ct)
        {
            var (admin, modules) = await AccessAsync(ct);
            var q = Visible(modules, admin).AsNoTracking().Where(p => p.Status == AiProposalStatus.Pending);
            var count = await q.CountAsync(ct);
            var oldest = count == 0 ? (DateTime?)null : await q.MinAsync(p => p.CreatedAt, ct);
            var rows = await q.OrderByDescending(p => p.AssignedUserId != null).ThenByDescending(p => p.Confidence).ThenByDescending(p => p.CreatedAt).Take(8)
                .Select(p => new { p.Id, p.Title, p.Summary, p.CreatedAt, p.Confidence }).ToListAsync(ct);
            var done = await Visible(modules, admin).AsNoTracking().CountAsync(p => p.Status == AiProposalStatus.Done && p.UpdatedAt > DateTime.UtcNow.AddDays(-1), ct);
            return Ok(new
            {
                count, oldestSince = oldest, scope = "mine", scopes = new[] { "mine" },
                rows = rows.Select(r => new { title = r.Title, detail = r.Summary, since = r.CreatedAt, tone = r.Confidence >= 0.8 ? "ok" : r.Confidence < 0.5 ? "warn" : "info", route = "/welly/prepared?item=" + r.Id }),
                summary = count == 0 ? (done > 0 ? $"Nothing waiting. Welly did {done} itself today." : "Nothing waiting for you.")
                                     : $"{count} item(s) Welly prepared wait for your OK" + (done > 0 ? $"; Welly did {done} itself today." : ".")
            });
        }
    }
}
