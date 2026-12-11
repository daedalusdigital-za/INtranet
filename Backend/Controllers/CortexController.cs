using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Cortex;
using ProjectTracker.API.Services.Cortex;

namespace ProjectTracker.API.Controllers
{
    /// <summary>
    /// Cortex: the company knowledge graph. Reads are scoped by the caller's module permissions (a node with a
    /// Permission the caller lacks is left out); writes are limited to curated content, confirming or rejecting
    /// inferred items, and setting a hand-off class by hand (flagged as curated).
    /// </summary>
    [Authorize]
    [ApiController]
    [Route("api/cortex")]
    public class CortexController : ControllerBase
    {
        /// <summary>Flows and Cortex live under Admin settings: admins only. A few endpoints stay open
        /// to everyone (marked [Authorize] only) so people can still act on flow tasks handed to them and
        /// Welly can answer "where do I find…".</summary>
        private const string AdminOnly = "Super Admin,Admin";

        private readonly ApplicationDbContext _db;
        private readonly CortexGraphBuilder _builder;
        private readonly CortexFixService _fix;
        private readonly ProjectTracker.API.Services.Welly.ISystemMapService _map;
        private readonly ILogger<CortexController> _log;
        private int Uid => User.GetUserId() ?? 0;
        /// <summary>Node types the 3D view leaves out unless asked: thousands of pages and controls would make it unreadable.</summary>
        private static readonly HashSet<string> DrillDownOnly = new() { "page", "control", "action", "skill", "recording" };

        public CortexController(ApplicationDbContext db, CortexGraphBuilder builder, CortexFixService fix, ProjectTracker.API.Services.Welly.ISystemMapService map, ILogger<CortexController> log) { _db = db; _builder = builder; _fix = fix; _map = map; _log = log; }

        // ── Read ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// The graph. <paramref name="layers"/> = comma list of layer keys to include (default: all);
        /// <paramref name="root"/> = only the subtree under this key (zooming in); <paramref name="asOf"/> = replay the graph as it was then.
        /// </summary>
        [Authorize(Roles = AdminOnly)]
        [HttpGet("graph")]
        public async Task<IActionResult> Graph([FromQuery] string? layers, [FromQuery] string? root, [FromQuery] DateTime? asOf, [FromQuery] bool includeInactive = false)
        {
            if (!await _db.CortexNodes.AnyAsync()) await _builder.RebuildAsync();
            var allowed = await AllowedModulesAsync();
            var types = await _db.CortexNodeTypes.AsNoTracking().OrderBy(t => t.SortOrder).ToListAsync();
            var typeByKey = types.ToDictionary(t => t.Key);
            var layerSet = string.IsNullOrWhiteSpace(layers) ? null : layers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var nq = _db.CortexNodes.AsNoTracking().AsQueryable();
            var eq = _db.CortexEdges.AsNoTracking().AsQueryable();
            if (asOf is DateTime at)
            {
                nq = nq.Where(n => n.CreatedAt <= at); eq = eq.Where(e => e.CreatedAt <= at);
            }
            else if (!includeInactive) { nq = nq.Where(n => n.IsActive); eq = eq.Where(e => e.IsActive); }

            var nodes = await nq.ToListAsync();
            // permission scope: node-level permission, or the module permission for anything under a module
            nodes = nodes.Where(n => n.Permission == null || allowed.Contains("all") || allowed.Contains(n.Permission)).ToList();
            if (layerSet != null) nodes = nodes.Where(n => typeByKey.TryGetValue(n.Type, out var t) && layerSet.Contains(t.Layer)).ToList();
            else nodes = nodes.Where(n => !DrillDownOnly.Contains(n.Type) && !(n.Type == "gap" && n.Key.StartsWith("gap:recording:"))).ToList();
            if (!string.IsNullOrWhiteSpace(root))
            {
                var keep = new HashSet<string> { root };
                var byParent = nodes.Where(n => n.ParentKey != null).ToLookup(n => n.ParentKey!);
                var stack = new Stack<string>(new[] { root });
                while (stack.Count > 0) foreach (var c in byParent[stack.Pop()]) if (keep.Add(c.Key)) stack.Push(c.Key);
                nodes = nodes.Where(n => keep.Contains(n.Key)).ToList();
            }
            var keys = nodes.Select(n => n.Key).ToHashSet();
            var edges = (await eq.ToListAsync()).Where(e => keys.Contains(e.FromKey) && keys.Contains(e.ToKey)).ToList();

            // replay: apply the change log backwards is costly; for asOf we hide items deactivated before that date
            if (asOf is DateTime at2)
            {
                var deact = await _db.CortexChanges.AsNoTracking().Where(c => c.Kind == "deactivated" && c.OccurredAt <= at2).Select(c => c.TargetKey).ToListAsync();
                var react = await _db.CortexChanges.AsNoTracking().Where(c => c.Kind == "reactivated" && c.OccurredAt <= at2).Select(c => c.TargetKey).ToListAsync();
                var gone = deact.Except(react).ToHashSet();
                nodes = nodes.Where(n => !gone.Contains(n.Key)).ToList();
                edges = edges.Where(e => !gone.Contains($"{e.FromKey}>{e.ToKey}:{e.Relation}")).ToList();
            }

            var now = DateTime.UtcNow;
            return Ok(new
            {
                generatedAt = now,
                asOf,
                types = types.Select(t => new { key = t.Key, t.Label, t.Layer, t.Icon, t.Color, t.AttachedType, t.ZoomLevel }),
                nodes = nodes.Select(n => Dto(n, typeByKey, now)),
                edges = edges.Select(e => new
                {
                    e.Id, from = e.FromKey, to = e.ToKey, e.Relation, e.Label, e.Handoff, e.HandoffCurated, e.CodeRef, e.Provenance, e.Source, e.Weight, e.Status,
                    e.DwellAvgHours, e.DwellMedianHours, e.DwellP90Hours, e.QueueSize, e.MetricsAt, data = e.DataJson
                }),
                counts = new
                {
                    nodes = nodes.Count, edges = edges.Count,
                    derived = nodes.Count(n => n.Provenance == CortexProvenance.Derived),
                    curated = nodes.Count(n => n.Provenance == CortexProvenance.Curated && !string.IsNullOrWhiteSpace(n.DataJson)),
                    curatedEmpty = nodes.Count(n => n.Provenance == CortexProvenance.Curated && string.IsNullOrWhiteSpace(n.DataJson)),
                    inferred = nodes.Count(n => n.Provenance == CortexProvenance.Inferred && n.Status == "pending"),
                    overdue = nodes.Count(n => n.ReviewDueAt != null && n.ReviewDueAt < now),
                    gaps = nodes.Count(n => n.Type == "gap" && n.Status != "closed"),
                    handoffs = edges.Where(e => e.Relation.StartsWith("handoff")).GroupBy(e => e.Handoff ?? "?").ToDictionary(g => g.Key, g => g.Count())
                }
            });
        }

        [Authorize(Roles = AdminOnly)]
        [HttpGet("nodes/{key}")]
        public async Task<IActionResult> Node(string key)
        {
            var n = await _db.CortexNodes.AsNoTracking().FirstOrDefaultAsync(x => x.Key == key);
            if (n == null) return NotFound();
            var allowed = await AllowedModulesAsync();
            if (n.Permission != null && !allowed.Contains("all") && !allowed.Contains(n.Permission)) return Forbid();
            var types = await _db.CortexNodeTypes.AsNoTracking().ToDictionaryAsync(t => t.Key);
            var children = await _db.CortexNodes.AsNoTracking().Where(c => c.ParentKey == key && c.IsActive).ToListAsync();
            var edges = await _db.CortexEdges.AsNoTracking().Where(e => e.IsActive && (e.FromKey == key || e.ToKey == key)).ToListAsync();
            var neighbourKeys = edges.Select(e => e.FromKey == key ? e.ToKey : e.FromKey).Distinct().ToList();
            var neighbours = await _db.CortexNodes.AsNoTracking().Where(x => neighbourKeys.Contains(x.Key)).ToListAsync();
            var history = await _db.CortexChanges.AsNoTracking().Where(c => c.TargetKey == key).OrderByDescending(c => c.OccurredAt).Take(50).ToListAsync();
            var now = DateTime.UtcNow;
            return Ok(new
            {
                node = Dto(n, types, now),
                children = children.Select(c => Dto(c, types, now)),
                edges = edges.Select(e => new { e.Id, from = e.FromKey, to = e.ToKey, e.Relation, e.Label, e.Handoff, e.HandoffCurated, e.CodeRef, e.Provenance, e.Weight, e.DwellAvgHours, e.QueueSize }),
                neighbours = neighbours.Select(c => Dto(c, types, now)),
                history = history.Select(h => new { h.Kind, h.Field, h.OldValue, h.NewValue, h.ChangedBy, h.UserName, h.OccurredAt })
            });
        }

        // ── System map: the intranet's pages and controls (drill-down below the 3D view) ──

        /// <summary>Modules → pages, with how many controls each page has and how many carry a fixed name. Scoped to the caller's modules.</summary>
        [Authorize(Roles = AdminOnly)]
        [HttpGet("map")]
        public async Task<IActionResult> SystemMap()
        {
            var map = _map.Map;
            if (map == null) return Ok(new { available = false });
            var allowed = await AllowedModulesAsync();
            bool Ok2(ProjectTracker.API.Services.Welly.MapPage p) => p.Permission == null || allowed.Contains("all") || allowed.Contains(p.Permission);
            var pages = map.Pages.Where(p => p.Route != "/**" && p.Route != "/404" && Ok2(p)).ToList();
            var recIssues = await _db.CortexNodes.AsNoTracking().CountAsync(n => n.IsActive && n.Key.StartsWith("gap:recording:"));
            object PageRow(ProjectTracker.API.Services.Welly.MapPage p) => new
            {
                p.Key, p.Route, p.Label, p.Summary, p.Parent, p.AdminOnly, p.Dynamic,
                controls = map.ControlsByPage[p.Key].Count(), named = map.ControlsByPage[p.Key].Count(c => c.Welly != null),
                dialogs = map.ControlsByPage[p.Key].Count(c => c.Kind == "dialog")
            };
            var groups = pages.GroupBy(p => p.Module ?? "other").Select(g => new
            {
                key = g.Key,
                label = map.Modules.FirstOrDefault(m => m.Key == g.Key)?.Name ?? (g.Key == "other" ? "Everyone" : g.Key),
                icon = map.Modules.FirstOrDefault(m => m.Key == g.Key)?.Icon ?? "apps",
                pages = g.OrderBy(p => p.Route).Select(PageRow).ToList()
            }).OrderBy(g => g.key == "other" ? 1 : 0).ThenBy(g => g.label).ToList();
            var visibleControls = map.Controls.Where(c => pages.Any(p => p.Key == c.Page)).ToList();

            // "Needs a fixed name": controls without one, most-used first. A recorded task using the control counts 3,
            // a Welly action or skill working on its page counts 1, so the list starts where a rename would break most.
            var welly = await _db.CortexEdges.AsNoTracking().Where(e => e.IsActive && (e.FromKey.StartsWith("recording:") || e.FromKey.StartsWith("action:") || e.FromKey.StartsWith("skill:")))
                .Select(e => new { e.FromKey, e.ToKey }).ToListAsync();
            var ctlUses = welly.Where(e => e.FromKey.StartsWith("recording:")).GroupBy(e => e.ToKey).ToDictionary(g => g.Key, g => g.Select(x => x.FromKey).Distinct().Count());
            var pageUses = welly.Where(e => !e.FromKey.StartsWith("recording:")).GroupBy(e => e.ToKey).ToDictionary(g => g.Key, g => g.Select(x => x.FromKey).Distinct().Count());
            var needsName = visibleControls.Where(c => c.Welly == null && c.Kind != "dialog")
                .Select(c => new { c, rec = ctlUses.GetValueOrDefault(c.Key), pg = pageUses.GetValueOrDefault(c.Page) })
                .Where(x => x.rec > 0 || x.pg > 0)
                .OrderByDescending(x => x.rec).ThenByDescending(x => x.pg).ThenBy(x => x.c.Kind is "button" or "upload" or "menu" ? 0 : 1).ThenBy(x => map.PageByKey[x.c.Page].Label).ThenBy(x => x.c.Label)
                .Take(40)
                .Select(x => new { x.c.Key, x.c.Label, x.c.Kind, page = x.c.Page, pageLabel = map.PageByKey[x.c.Page].Label, route = map.PageByKey[x.c.Page].Route,
                    recordings = x.rec, wellyOnPage = x.pg, x.c.Component, x.c.File, x.c.Line }).ToList();
            var byModule = groups.Select(g => new { g.key, g.label, controls = g.pages.Sum(p => ((dynamic)p).controls), named = g.pages.Sum(p => ((dynamic)p).named) }).ToList();

            return Ok(new
            {
                available = true, map.GeneratedAt, modules = groups, needsName, byModule, target = 60,
                counts = new { pages = pages.Count, controls = visibleControls.Count, named = visibleControls.Count(c => c.Welly != null), dialogs = visibleControls.Count(c => c.Kind == "dialog"), recordingIssues = recIssues }
            });
        }

        /// <summary>One page: its controls (dialog contents nested under the dialog), and the Welly actions, skills and recorded tasks that use it.</summary>
        [Authorize(Roles = AdminOnly)]
        [HttpGet("map/page")]
        public async Task<IActionResult> SystemMapPage([FromQuery] string key)
        {
            var map = _map.Map;
            if (map == null || !map.PageByKey.TryGetValue(key, out var p)) return NotFound();
            var allowed = await AllowedModulesAsync();
            if (p.Permission != null && !allowed.Contains("all") && !allowed.Contains(p.Permission)) return Forbid();
            var controls = map.ControlsByPage[p.Key].ToList();
            var keys = controls.Select(c => c.Key).Append(p.Key).ToList();
            var edges = await _db.CortexEdges.AsNoTracking().Where(e => e.IsActive && keys.Contains(e.ToKey) && (e.FromKey.StartsWith("action:") || e.FromKey.StartsWith("skill:") || e.FromKey.StartsWith("recording:"))).ToListAsync();
            var fromKeys = edges.Select(e => e.FromKey).Distinct().ToList();
            var users = await _db.CortexNodes.AsNoTracking().Where(n => n.IsActive && fromKeys.Contains(n.Key)).ToListAsync();
            users = users.Where(n => n.Permission == null || allowed.Contains("all") || allowed.Contains(n.Permission)).ToList();
            var usedBy = edges.GroupBy(e => e.ToKey).ToDictionary(g => g.Key, g => g.Select(e => e.FromKey).Distinct().ToList());
            return Ok(new
            {
                page = p,
                sections = map.Pages.Where(x => x.Parent == p.Key).Select(x => new { x.Key, x.Label, x.Route, controls = map.ControlsByPage[x.Key].Count() }),
                parent = p.Parent != null && map.PageByKey.TryGetValue(p.Parent, out var par) ? new { par.Key, par.Label, par.Route } : null,
                controls = controls.Select(c => new { c.Key, c.Kind, c.Label, c.Icon, c.Welly, c.Guard, c.Dialog, c.Component, c.File, c.Line, usedBy = usedBy.GetValueOrDefault(c.Key) }),
                usedBy = users.Select(n => new { n.Key, n.Type, n.Label, n.Summary, on = edges.Where(e => e.FromKey == n.Key).Select(e => e.ToKey).Distinct() })
            });
        }

        /// <summary>"Where do I …?": pages and controls that match the words, best first.</summary>
        [HttpGet("map/find")]
        public async Task<IActionResult> SystemMapFind([FromQuery] string q, [FromQuery] int take = 10)
        {
            var allowed = await AllowedModulesAsync();
            var hits = _map.Find(q ?? "", allowed, Math.Clamp(take, 1, 30));
            return Ok(hits.Select(h => new
            {
                h.Path, h.Score, page = new { h.Page.Key, h.Page.Route, h.Page.Label, h.Page.Dynamic },
                control = h.Control == null ? null : new { h.Control.Key, h.Control.Kind, h.Control.Label, h.Control.Welly, h.Control.Guard },
                dialog = h.Dialog == null ? null : new { h.Dialog.Key, h.Dialog.Label }
            }));
        }

        /// <summary>Gaps with owner, cost, priority and status — the to-do list. Never a named person as the problem.</summary>
        [Authorize(Roles = AdminOnly)]
        [HttpGet("gaps")]
        public async Task<IActionResult> Gaps([FromQuery] string? status = "open") => Ok(await GapRowsAsync(status));

        private async Task<List<object>> GapRowsAsync(string? status)
        {
            if (!await _db.CortexNodes.AnyAsync()) await _builder.RebuildAsync();
            var q = _db.CortexNodes.AsNoTracking().Where(n => n.Type == "gap" && n.IsActive);
            if (!string.IsNullOrWhiteSpace(status) && status != "all") q = q.Where(n => n.Status == status || (status == "open" && n.Status == "accepted"));
            var gaps = await q.ToListAsync();
            var parents = gaps.Select(g => g.ParentKey).Where(p => p != null).Distinct().ToList();
            var parentNodes = await _db.CortexNodes.AsNoTracking().Where(n => parents.Contains(n.Key)).ToDictionaryAsync(n => n.Key);
            var now = DateTime.UtcNow;
            var overdue = await _db.CortexNodes.AsNoTracking().Where(n => n.IsActive && n.ReviewDueAt != null && n.ReviewDueAt < now).ToListAsync();
            var list = gaps.Select(g =>
            {
                parentNodes.TryGetValue(g.ParentKey ?? "", out var p);
                System.Text.Json.JsonElement? data = string.IsNullOrWhiteSpace(g.DataJson) ? null : System.Text.Json.JsonDocument.Parse(g.DataJson).RootElement;
                int priority = data.HasValue && data.Value.TryGetProperty("priority", out var pr) && pr.ValueKind == System.Text.Json.JsonValueKind.Number ? pr.GetInt32() : 1;
                string kind = data.HasValue && data.Value.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "";
                return new
                {
                    key = g.Key, g.Label, detail = g.Summary, kind, priority, status = g.Status == "accepted" ? "open" : g.Status,
                    owner = g.OwnerLabel ?? p?.OwnerLabel, ownerUserId = g.OwnerUserId ?? p?.OwnerUserId, unowned = (g.OwnerLabel ?? p?.OwnerLabel) == null,
                    on = g.ParentKey, onLabel = p?.Label, onType = p?.Type, g.Provenance, g.Rationale, data = g.DataJson, g.UpdatedAt
                };
            })
            .Concat(overdue.Select(o => new
            {
                key = "overdue:" + o.Key, Label = $"Review overdue: {o.Label}", detail = $"Curated knowledge last confirmed before {o.ReviewDueAt:dd MMM yyyy}. Stale knowledge is shown, not hidden.", kind = "overdue", priority = 2, status = "open",
                owner = o.OwnerLabel, ownerUserId = o.OwnerUserId, unowned = o.OwnerLabel == null, on = o.Key, onLabel = o.Label, onType = o.Type, o.Provenance, o.Rationale, data = (string?)null, o.UpdatedAt
            }))
            .OrderByDescending(g => g.priority).ThenBy(g => g.unowned ? 0 : 1).ThenBy(g => g.Label).Cast<object>().ToList();
            return list;
        }

        // ── Overview: the four scores, one definition each ─────────────────────────

        /// <summary>Cortex is for admins and directors.</summary>
        private bool CanSeeCortex() => User.IsAdmin() || User.IsInRole(AppRoles.Director);

        /// <summary>
        /// The Overview page in one call. Every score uses the definitions shown in its "?" popover, and the same number
        /// 30 days ago for the trend. Coverage counts only flows that have actually run (cancelled runs don't count).
        /// </summary>
        [Authorize(Roles = AdminOnly)]
        [HttpGet("overview")]
        public async Task<IActionResult> Overview()
        {
            if (!CanSeeCortex()) return Forbid();
            if (!await _db.CortexNodes.AnyAsync()) await _builder.RebuildAsync();
            var now = DateTime.UtcNow; var then = now.AddDays(-30);
            static string Nm(string? s) => (s ?? "").Trim().ToLowerInvariant().Replace(" department", "");

            // flows and when each first ran
            var flows = await _db.FlowDefinitions.AsNoTracking().Where(f => !f.IsTemplate)
                .Select(f => new { f.Id, f.Name, f.DepartmentName, f.GraphJson, f.OwnerUserId, f.IsEnabled }).ToListAsync();
            var firstRun = await _db.FlowRuns.AsNoTracking().Where(r => r.Status != Models.Flows.FlowRunStatus.Cancelled)
                .GroupBy(r => r.FlowDefinitionId).Select(g => new { Id = g.Key, First = g.Min(r => r.StartedAt) }).ToDictionaryAsync(x => x.Id, x => x.First);
            bool Ran(int flowId, DateTime at) => firstRun.TryGetValue(flowId, out var f) && f <= at;

            // 1. departments with a flow that has run
            var users = await _db.Users.AsNoTracking().Where(u => u.IsActive).Select(u => new { u.UserId, u.DepartmentId }).ToListAsync();
            var depts = (await _db.Departments.AsNoTracking().Where(d => d.IsActive).Select(d => new { d.DepartmentId, d.Name }).ToListAsync())
                .Where(d => users.Any(u => u.DepartmentId == d.DepartmentId)).ToList();
            var flowDepts = flows.ToDictionary(f => f.Id, f =>
            {
                var set = new HashSet<string>();
                if (!string.IsNullOrWhiteSpace(f.DepartmentName)) set.Add(Nm(f.DepartmentName));
                foreach (var (id, name) in CortexGraphBuilder.AssignedDepartments(f.GraphJson))
                {
                    if (id != null && depts.FirstOrDefault(d => d.DepartmentId == id) is { } dd) set.Add(Nm(dd.Name));
                    else if (!string.IsNullOrWhiteSpace(name)) set.Add(Nm(name));
                }
                return set;
            });
            int DeptsCovered(DateTime at) => depts.Count(d => flows.Any(f => Ran(f.Id, at) && flowDepts[f.Id].Contains(Nm(d.Name))));

            // 2. people who took part in a flow that has run: owner, or assigned / completed one of its tasks
            var taskPeople = await _db.FlowTasks.AsNoTracking().Where(t => t.Run.Status != Models.Flows.FlowRunStatus.Cancelled)
                .Select(t => new { t.AssignedToUserId, t.CompletedByUserId, t.CreatedAt }).ToListAsync();
            var active = users.Select(u => u.UserId).ToHashSet();
            int PeopleCovered(DateTime at)
            {
                var set = new HashSet<int>();
                foreach (var t in taskPeople.Where(t => t.CreatedAt <= at)) { if (t.AssignedToUserId is int a) set.Add(a); if (t.CompletedByUserId is int c) set.Add(c); }
                foreach (var f in flows.Where(f => f.OwnerUserId != null && Ran(f.Id, at))) set.Add(f.OwnerUserId!.Value);
                set.IntersectWith(active);
                return set.Count;
            }

            // 3. hand-offs between modules that pass work on by themselves (read-only links don't pass work, so they're left out)
            // only module/source hand-offs (keys without ":"); steps inside a flow are not hand-offs between modules
            var hand = await _db.CortexEdges.AsNoTracking().Where(e => e.Relation.StartsWith("handoff") && e.IsActive && !e.FromKey.Contains(":") && !e.ToKey.Contains(":"))
                .Select(e => new { Key = e.FromKey + ">" + e.ToKey + ":" + e.Relation, e.Handoff, e.CreatedAt }).ToListAsync();
            var handChanges = await _db.CortexChanges.AsNoTracking().Where(c => c.Target == "edge" && c.Field == "Handoff" && c.OccurredAt > then)
                .OrderBy(c => c.OccurredAt).Select(c => new { c.TargetKey, c.OldValue }).ToListAsync();
            (int auto, int total) Hand(bool past)
            {
                var rows = hand.Where(h => !past || h.CreatedAt <= then).Select(h =>
                {
                    var how = h.Handoff;
                    if (past) { var first = handChanges.FirstOrDefault(c => c.TargetKey == h.Key); if (first != null) how = first.OldValue; }
                    return how;
                }).Where(h => h != CortexHandoff.ReadOnly && h != null).ToList();
                return (rows.Count(h => h == CortexHandoff.Automatic), rows.Count);
            }

            // 4. gaps closed: every gap ever found, minus ones a person said aren't gaps
            var gapNodes = await _db.CortexNodes.AsNoTracking().Where(n => n.Type == "gap" && n.Status != "rejected")
                .Select(n => new { n.Key, n.IsActive, n.Status, n.CreatedAt, n.UpdatedAt }).ToListAsync();
            bool Closed(string status, bool isActive) => !isActive || status is "closed" or "applied";
            (int closed, int total) GapScore(DateTime at)
            {
                var rows = gapNodes.Where(g => g.CreatedAt <= at).ToList();
                return (rows.Count(g => Closed(g.Status, g.IsActive) && (g.UpdatedAt ?? g.CreatedAt) <= at), rows.Count);
            }

            static int Pct(int a, int b) => b == 0 ? 0 : (int)Math.Round(100.0 * a / b);
            object Score(string key, string label, int a, int b, int a0, int b0, string unit, string definition) => new
            {
                key, label, value = Pct(a, b), count = a, of = b, unit, previous = b0 == 0 ? (int?)null : Pct(a0, b0), definition
            };
            var dNow = DeptsCovered(now); var dThen = DeptsCovered(then);
            var pNow = PeopleCovered(now); var pThen = PeopleCovered(then);
            var hNow = Hand(false); var hThen = Hand(true);
            var gNow = GapScore(now); var gThen = GapScore(then);
            var scores = new[]
            {
                Score("departments", "Departments with a flow", dNow, depts.Count, dThen, depts.Count, "departments",
                    "Teams with at least one person on the intranet that have a flow which has actually run (cancelled runs don't count). A flow counts for a team when it belongs to that team or one of its steps is assigned to it. The old Cortex tab also counted flows that were only designed, which is why it showed more."),
                Score("people", "People with a flow", pNow, active.Count, pThen, active.Count, "people",
                    "Intranet users (people who can sign in, not everyone on the employee register) who took part in a flow that has run: they own it, or a task in it was given to them or done by them."),
                Score("handoffs", "Hand-offs automatic", hNow.auto, hNow.total, hThen.auto, hThen.total, "hand-offs",
                    "Hand-offs between two modules, or from an outside source into a module (such as POD → Finance), that the system passes on by itself. Steps inside a flow aren't counted, and links where a module only reads another's data are left out. The old Cortex tab counted steps inside flows too."),
                Score("gaps", "Gaps closed", gNow.closed, gNow.total, gThen.closed, gThen.total, "gaps",
                    "Of every gap Cortex has ever found, the share now closed: fixed, or no longer true in the data. Gaps someone marked as 'not a gap' are left out. The old Cortex tab only checked a fixed list of nine."),
            };

            // live runs strip
            var runs = await _db.FlowRuns.AsNoTracking().Where(r => r.Status == Models.Flows.FlowRunStatus.Running || r.Status == Models.Flows.FlowRunStatus.Waiting || r.StartedAt > then || (r.CompletedAt != null && r.CompletedAt > then))
                .Select(r => new { r.Status, r.CompletedAt }).ToListAsync();
            var gaps = await GapRowsAsync("open");
            var owners = await _db.CortexNodes.AsNoTracking().Where(n => n.Type == "module" && n.IsActive).Select(n => new { n.Key, n.OwnerLabel }).ToListAsync();

            return Ok(new
            {
                generatedAt = now,
                scores,
                runs = new
                {
                    live = runs.Count(r => r.Status is Models.Flows.FlowRunStatus.Running or Models.Flows.FlowRunStatus.Waiting),
                    done30 = runs.Count(r => r.Status == Models.Flows.FlowRunStatus.Completed && r.CompletedAt > then),
                    failed30 = runs.Count(r => r.Status == Models.Flows.FlowRunStatus.Failed && (r.CompletedAt ?? now) > then)
                },
                openGaps = gaps.Count,
                topGaps = gaps.Take(5),
                moduleOwners = owners.ToDictionary(o => o.Key, o => o.OwnerLabel)
            });
        }

        [Authorize(Roles = AdminOnly)]
        [HttpGet("changes")]
        public async Task<IActionResult> Changes([FromQuery] DateTime? since, [FromQuery] DateTime? until, [FromQuery] string? key, [FromQuery] int take = 200)
        {
            var q = _db.CortexChanges.AsNoTracking().AsQueryable();
            if (since != null) q = q.Where(c => c.OccurredAt >= since);
            if (until != null) q = q.Where(c => c.OccurredAt <= until);
            if (!string.IsNullOrWhiteSpace(key)) q = q.Where(c => c.TargetKey == key);
            var rows = await q.OrderByDescending(c => c.OccurredAt).Take(Math.Clamp(take, 1, 2000)).ToListAsync();
            return Ok(rows.Select(c => new { c.Id, c.Target, c.TargetKey, c.Kind, c.Field, c.OldValue, c.NewValue, c.ChangedBy, c.UserName, c.OccurredAt }));
        }

        [Authorize(Roles = AdminOnly)]
        [HttpGet("search")]
        public async Task<IActionResult> Search([FromQuery] string q, [FromQuery] int take = 20)
        {
            if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2) return Ok(Array.Empty<object>());
            var term = q.Trim();
            var allowed = await AllowedModulesAsync();
            var rows = await _db.CortexNodes.AsNoTracking().Where(n => n.IsActive && n.Type != "type" && (n.Label.Contains(term) || (n.Summary != null && n.Summary.Contains(term)) || n.Key.Contains(term)))
                .OrderBy(n => n.Label.StartsWith(term) ? 0 : 1).ThenBy(n => n.Label).Take(take * 2).ToListAsync();
            rows = rows.Where(n => n.Permission == null || allowed.Contains("all") || allowed.Contains(n.Permission)).Take(take).ToList();
            return Ok(rows.Select(n => new { n.Key, n.Type, n.Label, n.ParentKey, n.Provenance }));
        }

        // ── Write ─────────────────────────────────────────────────────────────────

        /// <summary>Rebuild the derived graph from live data. Designers/admins only; cheap enough to run on demand.</summary>
        [Authorize(Roles = AdminOnly)]
        [HttpPost("rebuild")]
        public async Task<IActionResult> Rebuild()
        {
            if (!await IsDesignerAsync()) return Forbid();
            var r = await _builder.RebuildAsync();
            return Ok(new { r.Nodes, r.Edges, r.Created, r.Updated, r.Deactivated, r.Reactivated, tookMs = (int)r.Took.TotalMilliseconds });
        }

        public class CurateRequest
        {
            public string? Summary { get; set; }
            public string? DataJson { get; set; }
            public int? OwnerUserId { get; set; }
            public string? OwnerLabel { get; set; }
            public DateTime? ReviewDueAt { get; set; }
        }

        /// <summary>
        /// Write curated knowledge onto a node (knowledge / responsibilities / workflow nodes, or a decision). The owner of
        /// the node, the head of its department, or a designer may do so. Sets a review date (default +6 months).
        /// </summary>
        [Authorize(Roles = AdminOnly)]
        [HttpPut("nodes/{key}/curate")]
        public async Task<IActionResult> Curate(string key, [FromBody] CurateRequest req)
        {
            var n = await _db.CortexNodes.FirstOrDefaultAsync(x => x.Key == key);
            if (n == null) return NotFound();
            if (!await CanCurateAsync(n)) return Forbid();
            var me = await _db.Users.AsNoTracking().Where(u => u.UserId == Uid).Select(u => u.Name + " " + u.Surname).FirstOrDefaultAsync();
            var now = DateTime.UtcNow;
            void Log(string field, string? o, string? v) => _db.CortexChanges.Add(new CortexChange { Target = "node", TargetKey = key, Kind = "curated", Field = field, OldValue = o, NewValue = v, ChangedBy = "user", UserId = Uid, UserName = me, OccurredAt = now });
            if (req.Summary != null && req.Summary != n.Summary) { Log("Summary", n.Summary, req.Summary); n.Summary = req.Summary; }
            if (req.DataJson != null && req.DataJson != n.DataJson) { Log("DataJson", n.DataJson, req.DataJson); n.DataJson = req.DataJson; }
            if (req.OwnerUserId != null && req.OwnerUserId != n.OwnerUserId) { Log("OwnerUserId", n.OwnerUserId?.ToString(), req.OwnerUserId.ToString()); n.OwnerUserId = req.OwnerUserId; n.OwnerLabel = req.OwnerLabel ?? n.OwnerLabel; }
            if (n.Provenance == CortexProvenance.Derived && (req.Summary != null || req.DataJson != null))
            {
                // a person has confirmed/overwritten derived content: it is now curated and expires like any curated item
                Log("Provenance", n.Provenance, CortexProvenance.Curated); n.Provenance = CortexProvenance.Curated;
            }
            n.ReviewDueAt = req.ReviewDueAt ?? now.AddMonths(6);
            n.UpdatedAt = now; n.UpdatedByUserId = Uid;
            if (n.OwnerUserId == null) { n.OwnerUserId = Uid; n.OwnerLabel = me; }
            await _db.SaveChangesAsync();
            return Ok(new { n.Key, n.Provenance, n.ReviewDueAt, n.OwnerLabel });
        }

        public class ReviewRequest { public string? Reason { get; set; } }

        /// <summary>Confirm an inferred node or edge: it becomes curated fact. Logged with who confirmed.</summary>
        [Authorize(Roles = AdminOnly)]
        [HttpPost("nodes/{key}/accept")]
        public Task<IActionResult> Accept(string key, [FromBody] ReviewRequest? req) => Review(key, true, req?.Reason);
        /// <summary>Reject an inferred item. Kept with the reason so Welly does not propose it again.</summary>
        [Authorize(Roles = AdminOnly)]
        [HttpPost("nodes/{key}/reject")]
        public Task<IActionResult> Reject(string key, [FromBody] ReviewRequest? req) => Review(key, false, req?.Reason);

        private async Task<IActionResult> Review(string key, bool accept, string? reason)
        {
            var n = await _db.CortexNodes.FirstOrDefaultAsync(x => x.Key == key);
            if (n == null) return NotFound();
            if (n.Provenance != CortexProvenance.Inferred && n.Type != "gap") return BadRequest(new { message = "Only inferred items and gaps can be accepted or rejected." });
            if (!await CanCurateAsync(n)) return Forbid();
            var me = await _db.Users.AsNoTracking().Where(u => u.UserId == Uid).Select(u => u.Name + " " + u.Surname).FirstOrDefaultAsync();
            var now = DateTime.UtcNow;
            var old = n.Status;
            if (n.Type == "gap") n.Status = accept ? "closed" : "accepted_asis";   // a gap is "accepted" = closed, "rejected" = live with it, with a reason
            else { n.Status = accept ? "accepted" : "rejected"; if (accept) n.Provenance = CortexProvenance.Curated; }
            if (!accept && string.IsNullOrWhiteSpace(reason)) return BadRequest(new { message = "A reason is required so Welly learns from it." });
            n.Rationale = string.IsNullOrWhiteSpace(reason) ? n.Rationale : $"{(accept ? "Accepted" : "Rejected")} by {me}: {reason}";
            n.UpdatedAt = now; n.UpdatedByUserId = Uid; n.ReviewDueAt = accept && n.Type != "gap" ? now.AddMonths(6) : n.ReviewDueAt;
            _db.CortexChanges.Add(new CortexChange { Target = "node", TargetKey = key, Kind = accept ? "accepted" : "rejected", Field = "Status", OldValue = old, NewValue = n.Status, ChangedBy = "user", UserId = Uid, UserName = me, OccurredAt = now });
            // the to-do the scheduler raised for this item is done once a decision is made
            var todoIds = await _db.CortexChanges.Where(c => c.Kind == "tasked" && c.TargetKey == key && c.NewValue != null).Select(c => c.NewValue!).ToListAsync();
            foreach (var tid in todoIds.Select(t => int.TryParse(t, out var i) ? i : 0).Where(i => i > 0))
            {
                var todo = await _db.TodoTasks.FindAsync(tid);
                if (todo != null && !todo.IsCompleted) { todo.IsCompleted = true; todo.Status = "Completed"; todo.CompletedAt = now; todo.UpdatedAt = now; }
            }
            await _db.SaveChangesAsync();
            return Ok(new { n.Key, n.Status, n.Provenance, n.Rationale });
        }

        public class HandoffRequest { public string Handoff { get; set; } = ""; public string? Reason { get; set; } }

        public class ApplyRequest { public int? OwnerUserId { get; set; } }

        /// <summary>
        /// Welly Fix: carry out a suggestion (update a step's escalation/assignment, set a process owner). The caller is
        /// recorded as the person who applied it. Snapshots the step's wait first; the maintenance service measures again
        /// after 14 days and writes the result next to it. Designers, or whoever may curate the finding.
        /// </summary>
        [Authorize(Roles = AdminOnly)]
        [HttpPost("nodes/{key}/apply")]
        public async Task<IActionResult> Apply(string key, [FromBody] ApplyRequest? req)
        {
            var n = await _db.CortexNodes.FirstOrDefaultAsync(x => x.Key == key);
            if (n == null) return NotFound();
            if (!await CanCurateAsync(n)) return Forbid();
            var me = await _db.Users.AsNoTracking().Where(u => u.UserId == Uid).Select(u => u.Name + " " + u.Surname).FirstOrDefaultAsync() ?? "user";
            var r = await _fix.ApplyAsync(n, Uid, me, req?.OwnerUserId);
            if (!r.Ok) return BadRequest(new { message = r.Message });
            // the to-do raised for the parent finding is done
            var todoIds = await _db.CortexChanges.Where(c => c.Kind == "tasked" && (c.TargetKey == key || c.TargetKey == n.ParentKey) && c.NewValue != null).Select(c => c.NewValue!).ToListAsync();
            var now = DateTime.UtcNow;
            foreach (var tid in todoIds.Select(t => int.TryParse(t, out var i) ? i : 0).Where(i => i > 0))
            {
                var todo = await _db.TodoTasks.FindAsync(tid);
                if (todo != null && !todo.IsCompleted) { todo.IsCompleted = true; todo.Status = "Completed"; todo.CompletedAt = now; todo.UpdatedAt = now; }
            }
            await _db.SaveChangesAsync();
            return Ok(new { n.Key, n.Status, r.Message, before = r.Before, change = r.Change, data = n.DataJson });
        }

        /// <summary>Set a hand-off class by hand. Allowed, but flagged as curated and logged; a rebuild will not overwrite it.</summary>
        [Authorize(Roles = AdminOnly)]
        [HttpPut("edges/{id:int}/handoff")]
        public async Task<IActionResult> SetHandoff(int id, [FromBody] HandoffRequest req)
        {
            if (!await IsDesignerAsync()) return Forbid();
            var e = await _db.CortexEdges.FirstOrDefaultAsync(x => x.Id == id);
            if (e == null) return NotFound();
            var valid = new[] { CortexHandoff.Automatic, CortexHandoff.NeedsSomeone, CortexHandoff.ReadOnly, CortexHandoff.NotBuilt };
            if (!valid.Contains(req.Handoff)) return BadRequest(new { message = "Handoff must be automatic, manual, read or gap." });
            var me = await _db.Users.AsNoTracking().Where(u => u.UserId == Uid).Select(u => u.Name + " " + u.Surname).FirstOrDefaultAsync();
            _db.CortexChanges.Add(new CortexChange { Target = "edge", TargetKey = $"{e.FromKey}>{e.ToKey}:{e.Relation}", Kind = "curated", Field = "Handoff", OldValue = e.Handoff, NewValue = req.Handoff, ChangedBy = "user", UserId = Uid, UserName = me });
            e.Handoff = req.Handoff; e.HandoffCurated = true; e.Relation = "handoff"; e.Rationale = req.Reason; e.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return Ok(new { e.Id, e.Handoff, e.HandoffCurated });
        }

        // ── Helpers ───────────────────────────────────────────────────────────────

        private static object Dto(CortexNode n, Dictionary<string, CortexNodeType> types, DateTime now)
        {
            types.TryGetValue(n.Type, out var t);
            return new
            {
                n.Key, n.Type, layer = t?.Layer ?? "other", icon = t?.Icon, color = t?.Color, zoom = t?.ZoomLevel ?? 3,
                n.Label, n.Short, n.Summary, parent = n.ParentKey, n.Provenance, n.Source, n.SourceId,
                n.OwnerUserId, n.OwnerLabel, n.Permission, n.ReviewDueAt, overdue = n.ReviewDueAt != null && n.ReviewDueAt < now,
                n.Route, data = n.DataJson, n.Rationale, n.Status, n.IsActive, n.UpdatedAt,
                empty = n.Provenance == CortexProvenance.Curated && string.IsNullOrWhiteSpace(n.DataJson) && string.IsNullOrWhiteSpace(n.Summary)
            };
        }

        private async Task<HashSet<string>> AllowedModulesAsync()
        {
            if (User.IsAdmin()) return new HashSet<string> { "all" };
            var u = await _db.Users.AsNoTracking().Where(x => x.UserId == Uid).Select(x => new { x.Permissions, x.Role }).FirstOrDefaultAsync();
            return CortexGraphBuilder.ModulesOf(u?.Permissions, u?.Role).ToHashSet();
        }

        private async Task<bool> IsDesignerAsync()
        {
            if (User.IsAdmin()) return true;
            var a = await AllowedModulesAsync();
            return a.Contains("all") || a.Contains("flows");
        }

        /// <summary>Owner of the node, owner/head of its parent chain, or a designer.</summary>
        private async Task<bool> CanCurateAsync(CortexNode n)
        {
            if (await IsDesignerAsync()) return true;
            if (n.OwnerUserId == Uid) return true;
            var pk = n.ParentKey; var hops = 0;
            while (pk != null && hops++ < 5)
            {
                var p = await _db.CortexNodes.AsNoTracking().Where(x => x.Key == pk).Select(x => new { x.OwnerUserId, x.ParentKey }).FirstOrDefaultAsync();
                if (p == null) break;
                if (p.OwnerUserId == Uid) return true;
                pk = p.ParentKey;
            }
            return false;
        }
    }
}
