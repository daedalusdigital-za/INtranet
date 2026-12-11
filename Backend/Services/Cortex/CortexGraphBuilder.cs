using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using System.Text.Json.Nodes;
using ProjectTracker.API.Models.Cortex;
using ProjectTracker.API.Services.Welly;

namespace ProjectTracker.API.Services.Cortex
{
    /// <summary>
    /// Rebuilds the derived part of the company graph from live data. Rule one of Cortex: anything that can be read
    /// from code, module data or configuration is, so the map never drifts. Each rebuild upserts nodes and edges by
    /// key, deactivates derived items that have disappeared (never deletes), leaves curated/inferred items alone and
    /// writes every difference to CortexChanges so the graph can be replayed for any past date.
    /// </summary>
    public class CortexGraphBuilder
    {
        private readonly ApplicationDbContext _db;
        private readonly ILogger<CortexGraphBuilder> _log;
        private readonly ISystemMapService _map;
        private readonly IWellySkillRegistry _skills;
        private static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);

        public CortexGraphBuilder(ApplicationDbContext db, ILogger<CortexGraphBuilder> log, ISystemMapService map, IWellySkillRegistry skills) { _db = db; _log = log; _map = map; _skills = skills; }

        public record RebuildResult(int Nodes, int Edges, int Created, int Updated, int Deactivated, int Reactivated, TimeSpan Took);

        // ── Node type configuration ───────────────────────────────────────────────
        public static readonly CortexNodeType[] NodeTypes =
        {
            new() { Key = "company", Label = "Company / group entity", Layer = "core", Icon = "apartment", Color = "#f8fafc", AttachedType = "knowledge", ZoomLevel = 1, SortOrder = 1, DefaultSource = "OperatingCompanies" },
            new() { Key = "welly", Label = "Welly (AI core)", Layer = "core", Icon = "smart_toy", Color = "#e879f9", AttachedType = "agent_registry", ZoomLevel = 1, SortOrder = 2, DefaultSource = "Welly config" },
            new() { Key = "department", Label = "Department", Layer = "organisation", Icon = "groups", Color = "#38bdf8", AttachedType = "knowledge", ZoomLevel = 1, SortOrder = 10, DefaultSource = "Departments" },
            new() { Key = "employee", Label = "Employee", Layer = "organisation", Icon = "person", Color = "#7dd3fc", AttachedType = "responsibilities", ZoomLevel = 4, SortOrder = 11, DefaultSource = "EmpRegistrations + Users" },
            new() { Key = "role", Label = "Role", Layer = "organisation", Icon = "verified_user", Color = "#93c5fd", AttachedType = "authority", ZoomLevel = 2, SortOrder = 12, DefaultSource = "Users.Role" },
            new() { Key = "process", Label = "Process", Layer = "work", Icon = "account_tree", Color = "#a78bfa", AttachedType = "workflow", ZoomLevel = 2, SortOrder = 20, DefaultSource = "FlowDefinitions" },
            new() { Key = "step", Label = "Workflow step", Layer = "work", Icon = "radio_button_checked", Color = "#c4b5fd", ZoomLevel = 3, SortOrder = 21, DefaultSource = "FlowDefinitions.GraphJson" },
            new() { Key = "approval", Label = "Approval", Layer = "work", Icon = "fact_check", Color = "#fbbf24", ZoomLevel = 3, SortOrder = 22, DefaultSource = "FlowDefinitions.GraphJson" },
            new() { Key = "document", Label = "Document / procedure", Layer = "knowledge", Icon = "description", Color = "#fda4af", ZoomLevel = 5, SortOrder = 30, DefaultSource = "KnowledgeBaseDocuments" },
            new() { Key = "decision", Label = "Decision", Layer = "knowledge", Icon = "gavel", Color = "#f9a8d4", ZoomLevel = 5, SortOrder = 31, DefaultSource = "Decision log" },
            new() { Key = "customer", Label = "Customer", Layer = "commercial", Icon = "storefront", Color = "#34d399", AttachedType = "account", ZoomLevel = 5, SortOrder = 40, DefaultSource = "Customers" },
            new() { Key = "supplier", Label = "Supplier", Layer = "commercial", Icon = "local_shipping", Color = "#6ee7b7", AttachedType = "supplier_knowledge", ZoomLevel = 5, SortOrder = 41, DefaultSource = "Books" },
            new() { Key = "tender", Label = "Tender", Layer = "commercial", Icon = "gavel", Color = "#c084fc", ZoomLevel = 5, SortOrder = 42, DefaultSource = "Tenders" },
            new() { Key = "product", Label = "Product / service", Layer = "commercial", Icon = "inventory_2", Color = "#86efac", AttachedType = "pricing", ZoomLevel = 5, SortOrder = 43, DefaultSource = "Commodities" },
            new() { Key = "source", Label = "External source", Layer = "technology", Icon = "input", Color = "#94a3b8", ZoomLevel = 1, SortOrder = 50, DefaultSource = "code:cortex-model" },
            new() { Key = "module", Label = "System / module", Layer = "technology", Icon = "widgets", Color = "#22d3ee", ZoomLevel = 1, SortOrder = 51, DefaultSource = "code:cortex-model" },
            new() { Key = "api", Label = "API", Layer = "technology", Icon = "api", Color = "#67e8f9", ZoomLevel = 4, SortOrder = 52, DefaultSource = "Controllers" },
            new() { Key = "infrastructure", Label = "Infrastructure", Layer = "technology", Icon = "dns", Color = "#a5f3fc", ZoomLevel = 4, SortOrder = 53, DefaultSource = "docker-compose" },
            new() { Key = "agent", Label = "AI agent", Layer = "ai", Icon = "psychology", Color = "#f0abfc", AttachedType = "context_scope", ZoomLevel = 2, SortOrder = 60, DefaultSource = "Welly agent registry" },
            new() { Key = "finding", Label = "Welly finding", Layer = "ai", Icon = "search_insights", Color = "#f472b6", ZoomLevel = 3, SortOrder = 61, DefaultSource = "Welly Analyse" },
            new() { Key = "suggestion", Label = "Welly suggestion", Layer = "ai", Icon = "lightbulb", Color = "#fbcfe8", ZoomLevel = 3, SortOrder = 62, DefaultSource = "Welly Suggest" },
            new() { Key = "inference", Label = "Welly inference (to confirm)", Layer = "ai", Icon = "auto_awesome", Color = "#c4b5fd", ZoomLevel = 3, SortOrder = 64, DefaultSource = "FlowTasks history" },
            new() { Key = "ai_workflow", Label = "AI workflow", Layer = "ai", Icon = "bolt", Color = "#e879f9", ZoomLevel = 3, SortOrder = 63, DefaultSource = "Welly Fix" },
            new() { Key = "report", Label = "Report / dashboard", Layer = "data", Icon = "insights", Color = "#f5b942", ZoomLevel = 3, SortOrder = 70, DefaultSource = "Management" },
            new() { Key = "gap", Label = "Gap", Layer = "gaps", Icon = "report_problem", Color = "#f87171", ZoomLevel = 2, SortOrder = 80, DefaultSource = "derived" },
            // attached knowledge nodes
            new() { Key = "knowledge", Label = "Knowledge node", Layer = "knowledge", Icon = "menu_book", Color = "#fde68a", ZoomLevel = 2, SortOrder = 90 },
            new() { Key = "responsibilities", Label = "Responsibilities node", Layer = "knowledge", Icon = "assignment_ind", Color = "#fde68a", ZoomLevel = 4, SortOrder = 91 },
            new() { Key = "workflow", Label = "Workflow node", Layer = "knowledge", Icon = "schema", Color = "#fde68a", ZoomLevel = 3, SortOrder = 92 },
            new() { Key = "context_scope", Label = "Context scope", Layer = "ai", Icon = "shield", Color = "#f0abfc", ZoomLevel = 2, SortOrder = 93 },
            new() { Key = "authority", Label = "Authority limits", Layer = "organisation", Icon = "rule", Color = "#fde68a", ZoomLevel = 3, SortOrder = 94 },
            // the intranet itself, from the generated system map (kept out of the 3D view; shown as a drill-down list)
            new() { Key = "page", Label = "Page", Layer = "interface", Icon = "web", Color = "#5eead4", ZoomLevel = 4, SortOrder = 55, DefaultSource = "system-map.json (routes)" },
            new() { Key = "control", Label = "Button / field / dialog", Layer = "interface", Icon = "ads_click", Color = "#99f6e4", ZoomLevel = 5, SortOrder = 56, DefaultSource = "system-map.json (templates)" },
            new() { Key = "action", Label = "Welly chat action", Layer = "ai", Icon = "bolt", Color = "#f5d0fe", ZoomLevel = 3, SortOrder = 65, DefaultSource = "ai-data/prompts/system.txt" },
            new() { Key = "skill", Label = "Welly skill", Layer = "ai", Icon = "auto_fix_high", Color = "#f0abfc", ZoomLevel = 3, SortOrder = 66, DefaultSource = "WellySkills" },
            new() { Key = "recording", Label = "Recorded task", Layer = "ai", Icon = "videocam", Color = "#fbcfe8", ZoomLevel = 4, SortOrder = 67, DefaultSource = "RecordedTasks" },
            new() { Key = "type", Label = "Node type", Layer = "config", Icon = "category", Color = "#64748b", ZoomLevel = 5, SortOrder = 99 },
        };

        // ── What the code is: sources, modules and the hand-offs between them ─────
        // Keys match Frontend/src/app/components/flows/cortex-model.ts, which holds the map positions and blurbs.
        private static readonly (string Key, string Label, string? Perm, string? Route)[] Modules =
        {
            ("tenders", "Tenders", "tenders", "/tenders"), ("sales", "Sales", "sales", "/sales"), ("logistics", "Logistics", "logistics", "/logistics"),
            ("stock", "Stock", "stock_management", "/stock-management"), ("finance", "Finance", "finance", "/finance"), ("books", "Books", "finance", "/books"),
            ("hr", "HR", "human_resource", "/people"), ("projects", "Projects", "company_projects", "/company-projects"), ("assets", "Asset register", null, "/asset-register"),
            ("paperless", "Paperless", null, null), ("tickets", "Support tickets", "support_tickets", "/support-ticket"), ("flows", "Flows", "flows", "/flows"),
            ("welly", "Welly", "ai", null), ("mgmt", "Management", "management", "/management"),
        };
        private static readonly (string Key, string Label)[] Sources =
        {
            ("src-sage", "Sage files"), ("src-portal", "RF client portal"), ("src-mail", "Sales mailbox"), ("src-cartrack", "CarTrack"),
            ("src-fuel", "TFN & Puma"), ("src-clock", "Clocking devices"), ("src-apis", "Project APIs"),
        };
        private static readonly (string From, string To, string Label, string How, string Ref)[] Handoffs =
        {
            ("src-sage", "sales", "Sales report import → imported invoices + sales history", CortexHandoff.NeedsSomeone, "SalesImportController.cs:148"),
            ("src-sage", "stock", "SOH import → stock-take adjustments", CortexHandoff.NeedsSomeone, "StockOnHandImportService.cs:569"),
            ("src-portal", "logistics", "Client booking → shipments (BOOKED)", CortexHandoff.Automatic, "PortalController.cs:252"),
            ("src-mail", "sales", "Order emails cached for search (no records created)", CortexHandoff.ReadOnly, "SalesMailboxMonitorService.cs:11"),
            ("src-cartrack", "logistics", "Live positions + incident monitor", CortexHandoff.Automatic, "IncidentMonitoringService.cs:9"),
            ("src-fuel", "logistics", "Fuel transactions & garage orders", CortexHandoff.Automatic, "TfnSyncService.cs:47"),
            ("src-clock", "hr", "Clock-ins → attendance", CortexHandoff.Automatic, "ClockingDeviceController.cs:120"),
            ("src-apis", "projects", "HbA1c and school-delivery data", CortexHandoff.Automatic, "HBA1CApiService.cs:39"),
            ("sales", "logistics", "Invoices → trip sheet (RF- load); invoices Assigned", CortexHandoff.NeedsSomeone, "ImportedInvoicesController.cs:1149"),
            ("logistics", "stock", "Approve dispatch → ledger deducts every linked line", CortexHandoff.NeedsSomeone, "StockMovementsController.cs:237"),
            ("logistics", "sales", "POD → load + invoices Delivered", CortexHandoff.Automatic, "LoadsController.cs:1416"),
            ("sales", "finance", "Imported invoices → debtors (net of collections)", CortexHandoff.ReadOnly, "FinanceOverviewController.cs:275"),
            ("logistics", "finance", "Requisition → Finance requested / paid", CortexHandoff.NeedsSomeone, "FinanceOverviewController.cs:192"),
            ("books", "finance", "Supplier invoice → creditors / payment request", CortexHandoff.NeedsSomeone, "BooksController.cs:600"),
            ("books", "assets", "Invoice matched to the asset it bought", CortexHandoff.Automatic, "AssetInvoiceMatchingService.cs:412"),
            ("logistics", "projects", "Trip sheet marks condom delivery requests Delivered", CortexHandoff.Automatic, "TripSheetController.cs:382"),
            ("logistics", "hr", "Drivers imported into HR employee files", CortexHandoff.NeedsSomeone, "HrEmployeesController.cs:305"),
            ("logistics", "flows", "Shipment events start flows", CortexHandoff.Automatic, "FlowEvents.cs:29"),
            ("welly", "logistics", "Creates trip sheets on request", CortexHandoff.Automatic, "AIActionService.cs:838"),
            ("welly", "tickets", "Raises support tickets", CortexHandoff.Automatic, "AIActionService.cs:224"),
            ("flows", "hr", "Tasks → people's to-do lists", CortexHandoff.Automatic, "FlowEngine.cs:590"),
            ("tenders", "sales", "Awarded tender → Sales · Enquiry to order started pre-filled (customer, contact, value, BOQ), pinned to the tender, tender.awarded event", CortexHandoff.Automatic, "TenderHandoffService.cs"),
            ("logistics", "finance", "POD arrives → debtors' POD-wait tasks told / closed, pod.received event", CortexHandoff.Automatic, "PodHandoffService.cs"),
            ("hr", "finance", "Approved leave / starter / leaver → payroll to-do due at the cut-off, hr.payroll_input event", CortexHandoff.Automatic, "PayrollHandoffService.cs"),
        };
        private static readonly (string Key, string Label, string Purpose, string[] Reads, string[] Actions)[] Agents =
        {
            ("analyse", "Welly Analyse", "Spots slow hand-offs, missing connections, stale procedures and unusual patterns.", new[] { "process", "step", "department", "module", "document", "report" }, new[] { "raise_finding" }),
            ("suggest", "Welly Suggest", "Proposes a change: automate a hand-off, add an approver, update a procedure, fill a gap.", new[] { "finding", "process", "department", "module" }, new[] { "attach_suggestion" }),
            ("fix", "Welly Fix", "Carries out an approved change or builds the AI workflow that does it. Nothing runs without a named human owner.", new[] { "suggestion", "process", "module" }, new[] { "create_flow", "update_handoff" }),
            ("assistant", "Welly Assistant", "Answers questions and acts on request: trip sheets, tickets, to-dos, meetings, customer and employee edits.", new[] { "module", "customer", "employee", "process", "document" }, new[] { "CREATE_TICKET", "CREATE_TODO", "CREATE_TRIPSHEET", "SEND_MESSAGE" }),
        };

        // ── Rebuild ────────────────────────────────────────────────────────────────
        public async Task<RebuildResult> RebuildAsync(CancellationToken ct = default)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var now = DateTime.UtcNow;

            // node types are configuration: upsert
            var existingTypes = await _db.CortexNodeTypes.ToDictionaryAsync(t => t.Key, ct);
            foreach (var t in NodeTypes)
            {
                if (existingTypes.TryGetValue(t.Key, out var e))
                { e.Label = t.Label; e.Layer = t.Layer; e.Icon = t.Icon; e.Color = t.Color; e.AttachedType = t.AttachedType; e.ZoomLevel = t.ZoomLevel; e.SortOrder = t.SortOrder; e.DefaultSource = t.DefaultSource; }
                else _db.CortexNodeTypes.Add(new CortexNodeType { Key = t.Key, Label = t.Label, Layer = t.Layer, Icon = t.Icon, Color = t.Color, AttachedType = t.AttachedType, ZoomLevel = t.ZoomLevel, SortOrder = t.SortOrder, DefaultSource = t.DefaultSource });
            }

            var nodes = new List<CortexNode>();
            var edges = new List<CortexEdge>();
            void N(string key, string type, string label, string? parent = null, string? summary = null, string? source = null, string? sourceId = null,
                   string? route = null, string? perm = null, object? data = null, int? ownerUserId = null, string? ownerLabel = null, string? shortLabel = null)
                => nodes.Add(new CortexNode { Key = key, Type = type, Label = Trunc(label, 200), Short = shortLabel, ParentKey = parent, Summary = Trunc(summary, 1000), Source = source, SourceId = sourceId,
                    Route = route, Permission = perm, DataJson = data == null ? null : JsonSerializer.Serialize(data, J), OwnerUserId = ownerUserId, OwnerLabel = ownerLabel, Provenance = CortexProvenance.Derived });
            void E(string from, string to, string rel, string? label = null, string? handoff = null, string? codeRef = null, string? source = null, int? weight = null, object? data = null, StepMetrics? m = null)
                => edges.Add(new CortexEdge { FromKey = from, ToKey = to, Relation = rel, Label = Trunc(label, 200), Handoff = handoff, CodeRef = codeRef, Source = source, Weight = weight,
                    DataJson = data == null ? null : JsonSerializer.Serialize(data, J), Provenance = CortexProvenance.Derived,
                    DwellAvgHours = m?.Avg, DwellMedianHours = m?.Median, DwellP90Hours = m?.P90, QueueSize = m?.Queue, MetricsAt = m == null ? null : now });

            // Core: group entities and Welly
            var companies = await _db.OperatingCompanies.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync(ct);
            N("group", "company", "Promed Group", null, "The operating companies and Rocket Freight, run on one intranet.", "OperatingCompanies");
            N("group:knowledge", "knowledge", "Group knowledge", "group", null, "curated");
            foreach (var c in companies)
            {
                N($"company:{c.Code}", "company", c.Name, "group", c.Description, "OperatingCompanies", c.OperatingCompanyId.ToString(), shortLabel: c.Code, data: new { c.Code, c.PrimaryColor });
                E($"company:{c.Code}", "group", "belongs_to", "Operating company", source: "OperatingCompanies");
                N($"company:{c.Code}:knowledge", "knowledge", $"{c.Name} knowledge", $"company:{c.Code}", null, "curated");
            }
            N("welly", "welly", "Welly", "group", "The AI core. Every other node is context Welly can read within its permissions, or something Welly can help improve.", "Welly config", perm: "ai");
            foreach (var a in Agents)
            {
                N($"agent:{a.Key}", "agent", a.Label, "welly", a.Purpose, "Welly agent registry", data: new { reads = a.Reads, actions = a.Actions });
                E($"agent:{a.Key}", "welly", "belongs_to", "Welly agent", source: "Welly agent registry");
                N($"agent:{a.Key}:scope", "context_scope", $"{a.Label} · context scope", $"agent:{a.Key}", $"May read: {string.Join(", ", a.Reads)}. May do: {string.Join(", ", a.Actions)}.", "Welly agent registry", data: new { reads = a.Reads, actions = a.Actions });
                foreach (var t in a.Reads) E($"agent:{a.Key}", $"type:{t}", "can_access", $"Reads every {t}", source: "Welly agent registry");
            }
            foreach (var t in NodeTypes.Where(t => t.Layer != "gaps" && t.Layer != "config")) N($"type:{t.Key}", "type", t.Label, null, null, "config");

            // Technology: sources and modules (positions/blurbs live in cortex-model.ts)
            foreach (var s in Sources) N(s.Key, "source", s.Label, "group", null, "code:cortex-model.ts");
            // modules are added after users are loaded, so each one can carry its day-to-day owner (see below)
            // several hand-offs may run between the same two modules (e.g. logistics → finance: requisitions by hand, PODs automatic); keep each one
            foreach (var g in Handoffs.GroupBy(h => (h.From, h.To)))
            {
                var i = 0;
                foreach (var h in g) E(h.From, h.To, i++ == 0 ? "handoff" : $"handoff#{i}", h.Label, h.How, h.Ref, "code");
            }
            foreach (var k in new[] { "sales", "tenders", "logistics", "stock", "finance", "paperless", "hr" }) E(k, "mgmt", "handoff", "Rolled up on the Management dashboard", CortexHandoff.ReadOnly, "ManagementController.cs:184", "code");

            // Organisation: departments, roles, people
            var depts = await _db.Departments.AsNoTracking().Where(d => d.IsActive).OrderBy(d => d.Name).ToListAsync(ct);
            var users = await _db.Users.AsNoTracking().Where(u => u.IsActive).Select(u => new { u.UserId, Name = u.Name + " " + u.Surname, u.Email, u.Role, u.Title, u.DepartmentId, u.Permissions, u.LinkedEmpId }).ToListAsync(ct);
            var emps = await _db.EmpRegistrations.AsNoTracking().Select(e => new { e.EmpId, Name = ((e.Name ?? "") + " " + (e.LastName ?? "")).Trim(), e.Department, e.JobTitle }).ToListAsync(ct);
            var flows = await _db.FlowDefinitions.AsNoTracking().Where(f => !f.IsTemplate).ToListAsync(ct);
            // cancelled runs are not evidence that a process is in use
            var runStats = await _db.FlowRuns.AsNoTracking().Where(r => r.Status != Models.Flows.FlowRunStatus.Cancelled).GroupBy(r => r.FlowDefinitionId)
                .Select(g => new { Id = g.Key, Total = g.Count(), Active = g.Count(r => r.Status == Models.Flows.FlowRunStatus.Running || r.Status == Models.Flows.FlowRunStatus.Waiting), Last = (DateTime?)g.Max(r => r.StartedAt) }).ToDictionaryAsync(x => x.Id, ct);

            // Modules, each with a day-to-day owner derived from who holds its permission: a single non-admin holder owns
            // it outright; several holders -> the department most of them sit in (team-level, never a guess at one name).
            foreach (var m in Modules)
            {
                var holders = m.Perm == null ? new() : users.Where(u => !IsAdmin(u.Role) && ModulesOf(u.Permissions, u.Role).Contains(m.Perm)).ToList();
                int? ownerId = null; string? ownerLabel = null;
                if (holders.Count == 1) { ownerId = holders[0].UserId; ownerLabel = holders[0].Name; }
                else if (holders.Count > 1)
                {
                    var top = holders.Where(h => h.DepartmentId != null).GroupBy(h => h.DepartmentId).OrderByDescending(g => g.Count()).FirstOrDefault();
                    var td = top == null ? null : depts.FirstOrDefault(d => d.DepartmentId == top.Key);
                    ownerLabel = td != null ? $"{td.Name} ({top!.Count()} of {holders.Count} holders)" : $"{holders.Count} people";
                }
                N(m.Key, "module", m.Label, "group", null, "code:cortex-model.ts", route: m.Route, perm: m.Perm, ownerUserId: ownerId, ownerLabel: ownerLabel,
                  data: new { perm = m.Perm, holders = holders.Count, admins = users.Count(u => IsAdmin(u.Role)) });
            }

            // Hand-off metrics: how long a task sits at a step (created → completed) and how many are open there now. Last 180 days.
            var since = now.AddDays(-180);
            var taskRows = await _db.FlowTasks.AsNoTracking().Where(t => t.CreatedAt >= since)
                .Select(t => new { t.Run.FlowDefinitionId, t.StepId, t.CreatedAt, t.CompletedAt, t.Status, t.CompletedByUserId, t.AssignedToUserId }).ToListAsync(ct);
            var metrics = taskRows.GroupBy(t => (t.FlowDefinitionId, t.StepId)).ToDictionary(g => g.Key, g =>
            {
                var hrs = g.Where(t => t.CompletedAt != null).Select(t => (t.CompletedAt!.Value - t.CreatedAt).TotalHours).Where(h => h >= 0).OrderBy(h => h).ToList();
                var open = g.Count(t => t.CompletedAt == null && t.Status != Models.Flows.FlowTaskStatus.Cancelled);
                return new StepMetrics(hrs.Count == 0 ? null : Math.Round(hrs.Average(), 1), Pct(hrs, .5), Pct(hrs, .9), open, hrs.Count);
            });
            // who actually completes work at each process (for inference)
            var doers = taskRows.Where(t => t.CompletedByUserId != null).GroupBy(t => (t.FlowDefinitionId, Uid: t.CompletedByUserId!.Value))
                .ToDictionary(g => g.Key, g => (Count: g.Count(), Last: g.Max(t => t.CompletedAt!.Value)));

            string DeptKey(int id) => $"dept:{id}";
            var deptByName = depts.ToDictionary(d => Norm(d.Name), d => d);
            Models.Department? FindDept(string? name)
            {
                var n = Norm(name); if (n.Length == 0 || n == "other") return null;
                if (deptByName.TryGetValue(n, out var d)) return d;
                return depts.FirstOrDefault(x => Norm(x.Name).StartsWith(n) || n.StartsWith(Norm(x.Name)));
            }
            foreach (var d in depts)
            {
                var head = users.FirstOrDefault(u => d.ManagerName != null && Norm(u.Name) == Norm(d.ManagerName));
                N(DeptKey(d.DepartmentId), "department", d.Name, "group", d.ManagerName != null ? $"Head: {d.ManagerName}" : null, "Departments", d.DepartmentId.ToString(),
                  ownerUserId: head?.UserId, ownerLabel: d.ManagerName, shortLabel: d.Name.Replace(" Department", ""));
                E(DeptKey(d.DepartmentId), "group", "belongs_to", "Department of the group", source: "Departments");
                N($"{DeptKey(d.DepartmentId)}:knowledge", "knowledge", $"{d.Name} knowledge", DeptKey(d.DepartmentId), null, "curated", ownerUserId: head?.UserId, ownerLabel: d.ManagerName);
            }
            foreach (var r in users.Select(u => u.Role).Where(r => !string.IsNullOrWhiteSpace(r)).Distinct())
            {
                N($"role:{Slug(r)}", "role", r, "group", null, "Users.Role", data: new { people = users.Count(u => u.Role == r) });
                N($"role:{Slug(r)}:authority", "authority", $"{r} · authority limits", $"role:{Slug(r)}", null, "curated");
            }

            // people: register first (they may never log in), then users not on the register
            var userByName = users.GroupBy(u => NameKey(u.Name)).ToDictionary(g => g.Key, g => g.First());
            var userByEmp = users.Where(u => u.LinkedEmpId != null).GroupBy(u => u.LinkedEmpId!).ToDictionary(g => g.Key, g => g.First());
            var placedUsers = new HashSet<int>();
            var personKeyByUser = new Dictionary<int, string>();
            var personKeyByEmp = new Dictionary<string, string>();
            foreach (var e in emps.Where(e => e.Name.Length > 0))
            {
                var u = userByEmp.TryGetValue(e.EmpId, out var ux) ? ux : (userByName.TryGetValue(NameKey(e.Name), out var uy) ? uy : null);
                if (u != null) placedUsers.Add(u.UserId);
                var d = FindDept(e.Department) ?? (u?.DepartmentId != null ? depts.FirstOrDefault(x => x.DepartmentId == u.DepartmentId) : null);
                var key = $"emp:{e.EmpId}";
                personKeyByEmp[e.EmpId] = key; if (u != null) personKeyByUser[u.UserId] = key;
                N(key, "employee", e.Name, d != null ? DeptKey(d.DepartmentId) : "group", e.JobTitle, "EmpRegistrations", e.EmpId, ownerUserId: u?.UserId, ownerLabel: e.Name,
                  data: new { title = e.JobTitle, userId = u?.UserId, email = u?.Email, role = u?.Role, modules = u != null ? ModulesOf(u.Permissions, u.Role) : Array.Empty<string>() });
                if (d != null) E(key, DeptKey(d.DepartmentId), "belongs_to", "On the employee register", source: "EmpRegistrations");
                if (u?.Role != null) E(key, $"role:{Slug(u.Role)}", "has_role", u.Role, source: "Users.Role");
                N($"{key}:responsibilities", "responsibilities", $"{e.Name} · responsibilities", key, null, "curated", ownerUserId: u?.UserId, ownerLabel: e.Name);
                if (u != null) foreach (var m in ModulesOf(u.Permissions, u.Role)) if (Modules.Any(x => x.Perm == m)) foreach (var mod in Modules.Where(x => x.Perm == m)) E(key, mod.Key, "uses", "Has module permission", source: "Users.Permissions");
            }
            foreach (var u in users.Where(u => !placedUsers.Contains(u.UserId)))
            {
                var key = $"user:{u.UserId}"; personKeyByUser[u.UserId] = key;
                var parent = u.DepartmentId != null ? DeptKey(u.DepartmentId.Value) : "group";
                N(key, "employee", u.Name, parent, u.Title ?? u.Role, "Users", u.UserId.ToString(), ownerUserId: u.UserId, ownerLabel: u.Name,
                  data: new { title = u.Title, userId = u.UserId, email = u.Email, role = u.Role, modules = ModulesOf(u.Permissions, u.Role), notOnRegister = true });
                if (u.DepartmentId != null) E(key, parent, "belongs_to", "Intranet account", source: "Users");
                if (u.Role != null) E(key, $"role:{Slug(u.Role)}", "has_role", u.Role, source: "Users.Role");
                N($"{key}:responsibilities", "responsibilities", $"{u.Name} · responsibilities", key, null, "curated", ownerUserId: u.UserId, ownerLabel: u.Name);
                foreach (var m in ModulesOf(u.Permissions, u.Role)) foreach (var mod in Modules.Where(x => x.Perm == m)) E(key, mod.Key, "uses", "Has module permission", source: "Users.Permissions");
            }
            // department → module: how many people work there
            foreach (var d in depts)
            {
                var people = users.Where(u => u.DepartmentId == d.DepartmentId).ToList();
                foreach (var mod in Modules.Where(m => m.Perm != null))
                {
                    var c = people.Count(u => ModulesOf(u.Permissions, u.Role).Contains(mod.Perm!) && !IsAdmin(u.Role));
                    if (c > 0) E(DeptKey(d.DepartmentId), mod.Key, "uses", $"{c} {(c == 1 ? "person works" : "people work")} here", source: "Users.Permissions", weight: c);
                }
            }

            // Work: processes and their steps, from Flows
            foreach (var f in flows)
            {
                var key = $"flow:{f.Id}";
                var dept = FindDept(f.DepartmentName);
                runStats.TryGetValue(f.Id, out var rs);
                var ownerKey = f.OwnerEmployeeId != null && personKeyByEmp.TryGetValue(f.OwnerEmployeeId, out var pk) ? pk : (f.OwnerUserId != null && personKeyByUser.TryGetValue(f.OwnerUserId.Value, out var uk) ? uk : null);
                N(key, "process", f.Name, dept != null ? DeptKey(dept.DepartmentId) : "flows", f.Description, "FlowDefinitions", f.Id.ToString(), route: $"/flows?flow={f.Id}", perm: "flows",
                  ownerUserId: f.OwnerUserId, ownerLabel: f.OwnerName,
                  data: new { f.Category, f.TriggerType, f.IsEnabled, f.Level, runs = rs?.Total ?? 0, activeRuns = rs?.Active ?? 0, lastRun = rs?.Last, human = f.DepartmentName != null, hasBlueprint = f.BlueprintJson != null });
                if (dept != null) E(key, DeptKey(dept.DepartmentId), "belongs_to", "Department process", source: "FlowDefinitions");
                if (ownerKey != null) E(ownerKey, key, "responsible_for", "Process owner", source: "FlowDefinitions");
                E(key, "flows", "uses", "Runs in Flows", source: "FlowDefinitions");
                N($"{key}:workflow", "workflow", $"{f.Name} · workflow", key, f.Description, "FlowDefinitions", f.Id.ToString(), data: new { f.TriggerType, trigger = f.TriggerJson, blueprint = f.BlueprintJson != null });

                // steps, linked the way the engine really walks them (nextStepId / branches), not in list order
                var (startId, steps) = ParseGraph(f.GraphJson);
                var stepById = steps.ToDictionary(s => s.Id);
                var first = startId != null && stepById.ContainsKey(startId) ? startId : steps.FirstOrDefault()?.Id;
                foreach (var s in steps)
                {
                    var sk = $"{key}:step:{s.Id}";
                    var type = s.Type == "approval" ? "approval" : "step";
                    metrics.TryGetValue((f.Id, s.Id), out var sm);
                    N(sk, type, s.Name ?? s.Type, key, null, "FlowDefinitions.GraphJson", s.Id, data: new { s.Type, assign = s.Assign, system = s.System, dwellAvgHours = sm?.Avg, dwellMedianHours = sm?.Median, dwellP90Hours = sm?.P90, queue = sm?.Queue, samples = sm?.Samples, isStart = s.Id == first });
                    if (s.Assign?.DepartmentId is int did) E(sk, DeptKey(did), "assigned_to", "Step assigned to department", source: "FlowDefinitions.GraphJson");
                    else if (s.Assign?.DepartmentName != null && FindDept(s.Assign.DepartmentName) is { } ad) E(sk, DeptKey(ad.DepartmentId), "assigned_to", "Step assigned to department", source: "FlowDefinitions.GraphJson");
                    if (s.Assign?.UserId is int uid && personKeyByUser.TryGetValue(uid, out var upk)) E(sk, upk, "assigned_to", "Step assigned to person", source: "FlowDefinitions.GraphJson");
                    if (s.Assign?.Role != null) E(sk, $"role:{Slug(s.Assign.Role)}", "assigned_to", "Step assigned to role", source: "FlowDefinitions.GraphJson");
                    // the hand-off *into* a step carries that step's measured wait
                    if (s.Id == first) E($"{key}:workflow", sk, "handoff", "Starts here", StepHandoff(s.Type), "FlowEngine.cs", "FlowDefinitions.GraphJson", m: sm);
                    foreach (var (to, lbl) in s.Next.Where(x => stepById.ContainsKey(x.To)).DistinctBy(x => x.To))
                    {
                        var target = stepById[to]; metrics.TryGetValue((f.Id, to), out var tm);
                        E(sk, $"{key}:step:{to}", "handoff", lbl, StepHandoff(target.Type), "FlowEngine.cs", "FlowDefinitions.GraphJson", m: tm);
                    }
                }
                // Welly inference: people who complete this process's tasks but are not its owner and not on its department
                foreach (var d in doers.Where(x => x.Key.FlowDefinitionId == f.Id && x.Value.Count >= 3))
                {
                    if (!personKeyByUser.TryGetValue(d.Key.Uid, out var pk2) || pk2 == ownerKey) continue;
                    var u = users.FirstOrDefault(x => x.UserId == d.Key.Uid); if (u == null) continue;
                    if (dept != null && u.DepartmentId == dept.DepartmentId) continue;
                    N($"inf:works:{pk2}:{f.Id}", "inference", $"{u.Name} works on {f.Name}", pk2, $"Completed {d.Value.Count} tasks in this process in the last 180 days (last {d.Value.Last:dd MMM}), yet is not its owner and sits in a different department.",
                      "inferred", f.Id.ToString(), ownerUserId: f.OwnerUserId, ownerLabel: f.OwnerName, data: new { kind = "works_on", process = key, person = pk2, count = d.Value.Count, last = d.Value.Last, confidence = Math.Min(0.95, 0.5 + d.Value.Count * 0.05) });
                }
            }

            // Knowledge: documents in the knowledge base
            var docs = await _db.KnowledgeBaseDocuments.AsNoTracking().Where(d => d.IsActive).Select(d => new { d.Id, d.Title, d.Category, d.UpdatedAt, d.FileType }).ToListAsync(ct);
            foreach (var d in docs)
            {
                N($"doc:{d.Id}", "document", string.IsNullOrWhiteSpace(d.Title) ? $"Document {d.Id}" : d.Title, "welly", d.Category, "KnowledgeBaseDocuments", d.Id.ToString(), perm: "ai", data: new { d.Category, d.UpdatedAt, d.FileType });
                E("agent:assistant", $"doc:{d.Id}", "can_access", "In the knowledge base", source: "KnowledgeBaseDocuments");
            }

            // Data: management dashboards
            foreach (var (k, l) in new[] { ("sales", "Sales dashboard"), ("logistics", "Logistics dashboard"), ("stock", "Stock dashboard"), ("finance", "Finance overview"), ("hr", "People dashboard") })
            {
                N($"report:{k}", "report", l, "mgmt", null, "ManagementController", route: "/management", perm: "management");
                E(k, $"report:{k}", "produces", "Feeds the dashboard", source: "ManagementController.cs");
            }

            // Interface: the system map (pages and their controls), and what Welly does on them
            await AddSystemMapAsync(N, E, ct);

            // Gaps derived from the graph itself
            foreach (var h in Handoffs.Where(h => h.How == CortexHandoff.NotBuilt))
                N($"gap:handoff:{h.From}>{h.To}", "gap", $"Not built: {h.From} → {h.To}", h.To, h.Label, "derived", data: new { kind = "not_built", from = h.From, to = h.To, codeRef = h.Ref, cost = "unknown", priority = 2 });
            foreach (var f in flows.Where(f => f.IsEnabled && (!runStats.TryGetValue(f.Id, out var rs) || rs.Total == 0)))
                N($"gap:noevents:flow:{f.Id}", "gap", $"No runs yet: {f.Name}", $"flow:{f.Id}", "A process with no runs does not count towards coverage until the owner confirms it or work passes through it.", "derived", ownerUserId: f.OwnerUserId, ownerLabel: f.OwnerName, data: new { kind = "no_events", priority = 1 });
            foreach (var d in depts.Where(d => !flows.Any(f => f.IsEnabled && Norm(f.DepartmentName) == Norm(d.Name)) && users.Any(u => u.DepartmentId == d.DepartmentId)))
                N($"gap:uncaptured:dept:{d.DepartmentId}", "gap", $"Work not captured yet: {d.Name}", DeptKey(d.DepartmentId), $"{d.Name} has people but no process on the map. Shown at team level, never against a person.", "derived", ownerLabel: d.ManagerName, data: new { kind = "uncaptured", people = users.Count(u => u.DepartmentId == d.DepartmentId), priority = 3 });
            foreach (var m in Modules.Where(m => m.Perm != null))
                if (!users.Any(u => !IsAdmin(u.Role) && ModulesOf(u.Permissions, u.Role).Contains(m.Perm!)))
                    N($"gap:noowner:module:{m.Key}", "gap", $"No one works in {m.Label}", m.Key, "No non-admin user holds this module's permission, so it has no day-to-day owner.", "derived", data: new { kind = "no_owner", priority = 1 });
            // slow hand-offs: a step whose median wait is over two working days, or with five or more tasks queued
            foreach (var f in flows)
                foreach (var s in ParseSteps(f.GraphJson))
                    if (metrics.TryGetValue((f.Id, s.Id), out var sm) && ((sm.Median is double md && md > 16) || sm.Queue >= 5))
                        N($"gap:slow:{f.Id}:{s.Id}", "gap", $"Slow hand-off: {f.Name} → {s.Name ?? s.Type}", $"flow:{f.Id}:step:{s.Id}",
                          $"Median wait {sm.Median:0.#} h (p90 {sm.P90:0.#} h) over {sm.Samples} tasks; {sm.Queue} open now. Measured at the step, not the person.", "derived",
                          ownerUserId: f.OwnerUserId, ownerLabel: f.OwnerName, data: new { kind = "slow_handoff", priority = sm.Queue >= 5 ? 3 : 2, sm.Median, sm.P90, sm.Queue, sm.Samples });
            // data quality: a permissions string that was saved character-by-character, or departments that are one team under two names
            foreach (var u in users.Where(u => u.Permissions != null && System.Text.RegularExpressions.Regex.IsMatch(u.Permissions, @"(^|,)[a-z](,[a-z_]){4,}")))
                N($"gap:perms:{u.UserId}", "gap", "Permissions saved wrongly", personKeyByUser.TryGetValue(u.UserId, out var pk3) ? pk3 : "hr",
                  "The permission list for this account was stored a second time split into single letters. Re-save it from Users so access checks stay reliable.", "derived", data: new { kind = "data_quality", priority = 2, field = "Users.Permissions", userId = u.UserId });
            foreach (var g in depts.GroupBy(d => Norm(d.Name).Replace(" department", "")).Where(g => g.Count() > 1))
                N($"gap:deptdup:{Slug(g.Key)}", "gap", $"{string.Join(" / ", g.Select(d => d.Name))} look like one team", DeptKey(g.OrderBy(d => d.DepartmentId).First().DepartmentId),
                  "Two department records split the same people and processes. Merge them so the map, permissions and flows agree.", "derived", data: new { kind = "data_quality", priority = 2, departments = g.Select(d => d.DepartmentId).ToArray() });

            // ── Welly Analyse: findings with a proposed fix. Inferred, so a person must accept before anything changes. ──
            void Finding(string key, string parent, string title, string evidence, string fix, string fixKind, object fixPayload, double confidence)
            {
                N($"finding:{key}", "finding", title, parent, evidence, "inferred", null, data: new { kind = "finding", confidence, agent = "analyse" });
                N($"suggestion:{key}", "suggestion", fix, $"finding:{key}", null, "inferred", null, data: new { kind = fixKind, payload = fixPayload, confidence, agent = "suggest" });
                E("agent:analyse", $"finding:{key}", "produces", "Raised by Welly Analyse", source: "Welly Analyse");
                E("agent:suggest", $"suggestion:{key}", "produces", "Proposed by Welly Suggest", source: "Welly Suggest");
            }
            foreach (var f in flows)
            {
                var (_, fsteps) = ParseGraph(f.GraphJson);
                foreach (var s in fsteps.Where(s => s.Type is "task" or "approval"))
                {
                    if (!metrics.TryGetValue((f.Id, s.Id), out var sm) || sm.Samples < 3) continue;
                    var sk = $"flow:{f.Id}:step:{s.Id}";
                    // slow approval/task: propose an escalation or a pool assignment
                    if (sm.Median is double md && md > 16)
                    {
                        var toOnePerson = s.Assign?.UserId != null;
                        Finding($"slow:{f.Id}:{s.Id}", sk, $"{s.Name ?? s.Type} waits {md:0.#} h on median",
                            $"{sm.Samples} tasks in 180 days; p90 {sm.P90:0.#} h; {sm.Queue} open now. {(toOnePerson ? "Assigned to one named person, so it stalls when they are away." : "Assigned to a pool/role.")}",
                            toOnePerson ? "Assign this step to the department pool and escalate to the manager after 24 h" : "Add an escalation to the department head after 24 h",
                            "update_step", new { flowId = f.Id, stepId = s.Id, escalateAfterHours = 24, assignToDepartment = toOnePerson }, Math.Min(0.9, 0.5 + sm.Samples * 0.02));
                    }
                    // one person does everything here: single point of failure (team-level framing)
                    var completers = taskRows.Where(t => t.FlowDefinitionId == f.Id && t.StepId == s.Id && t.CompletedByUserId != null).GroupBy(t => t.CompletedByUserId).ToList();
                    if (completers.Count == 1 && completers[0].Count() >= 5 && s.Assign?.UserId == null)
                        Finding($"spof:{f.Id}:{s.Id}", sk, $"One person clears every {s.Name ?? s.Type}",
                            $"All {completers[0].Count()} completions in 180 days were by the same account although the step is assigned to a pool. Knowledge sits with one person.",
                            "Write the procedure for this step and name a backup in the department", "curate_step", new { flowId = f.Id, stepId = s.Id, needs = new[] { "procedure", "backup" } }, 0.7);
                }
                // enabled process with runs but no owner
                if (f.IsEnabled && f.OwnerUserId == null && f.OwnerEmployeeId == null && runStats.TryGetValue(f.Id, out var rs2) && rs2.Total > 0)
                    Finding($"noowner:{f.Id}", $"flow:{f.Id}", $"{f.Name} runs without an owner", $"{rs2.Total} runs, {rs2.Active} live, nobody accountable for the process itself.",
                        $"Name an owner for {f.Name}" + (FindDept(f.DepartmentName)?.ManagerName is string mn ? $" (suggest: {mn}, department head)" : ""), "set_owner", new { flowId = f.Id, suggestedOwner = FindDept(f.DepartmentName)?.ManagerName }, 0.8);
            }

            var result = await UpsertAsync(nodes, edges, now, ct);
            sw.Stop();
            _log.LogInformation("Cortex rebuilt: {Nodes} nodes, {Edges} edges (+{Created} / ~{Updated} / -{Deactivated}) in {Ms} ms", result.Nodes, result.Edges, result.Created, result.Updated, result.Deactivated, sw.ElapsedMilliseconds);
            return result with { Took = sw.Elapsed };
        }

        // ── System map: pages, controls, Welly's actions, skills and recorded tasks ─────
        /// <summary>Welly chat actions and the page each one does its work on (actions in ai-data/prompts/system.txt).</summary>
        private static readonly (string Key, string Label, string Route, bool Changes)[] ChatActions =
        {
            ("CREATE_TICKET", "Log a support ticket", "/support-ticket", true), ("CREATE_MEETING", "Book a meeting", "/calendar", true),
            ("SEND_EMAIL", "Send an email", "/emails", true), ("ASSIGN_TODO", "Assign a to-do", "/dashboard", true),
            ("CREATE_ANNOUNCEMENT", "Post an announcement", "/settings/announcements", true), ("UPDATE_CUSTOMER", "Edit a customer", "/customers", true),
            ("EDIT_EMPLOYEE", "Edit an employee", "/settings/users", true), ("RESET_PASSWORD", "Reset a password", "/settings/users", true),
            ("BACKUP_DATABASE", "Back up the database", "/settings/database", true), ("TRIPSHEET_CREATE", "Create a trip sheet", "/logistics/trip-sheets", true),
            ("TRIPSHEET_GET_INVOICES", "Trip sheet lookups (warehouses, invoices, route, drivers, vehicles)", "/logistics/trip-sheets", false),
            ("TRACK_VEHICLE", "Track a vehicle", "/logistics/fleet", false), ("FLEET_STATUS", "Fleet status", "/logistics/fleet", false),
            ("CONTROLLER_NIGHT_WATCH", "Night watch", "/logistics/controller", false), ("CONTROLLER_MOVEMENT_HISTORY", "Movement history", "/logistics/controller", false),
            ("CONTROLLER_GEOFENCES", "Geofences", "/logistics/controller", false), ("LOOKUP_ADDRESS", "Look up an address", "/settings/client-locations", false),
            ("SYSTEM_OVERVIEW", "System overview", "/dashboard", false), ("SEARCH_WEB", "Search the web", "", false),
        };
        /// <summary>Pages each flow skill reads, so a change there shows which skills it touches.</summary>
        private static readonly Dictionary<string, string[]> SkillPages = new(StringComparer.OrdinalIgnoreCase)
        {
            ["invoice.check_pod"] = new[] { "/logistics/pods", "/sales/pods", "/sales/invoices" },
            ["invoice.check_payment"] = new[] { "/finance/debtors", "/sales/invoices" },
            ["invoice.draft_send"] = new[] { "/sales/invoices", "/emails" },
        };

        private async Task AddSystemMapAsync(
            Action<string, string, string, string?, string?, string?, string?, string?, string?, object?, int?, string?, string?> N,
            Action<string, string, string, string?, string?, string?, string?, int?, object?, StepMetrics?> E, CancellationToken ct)
        {
            var map = _map.Map;
            if (map == null) { _log.LogWarning("Cortex: no system map, skipping the Page and Control layers"); return; }
            string ModuleKey(MapPage p)
            {
                var byPerm = Modules.Where(x => x.Perm != null && x.Perm == p.Permission).Select(x => x.Key);
                var byRoute = Modules.Where(x => x.Route != null && (p.Route == x.Route || p.Route.StartsWith(x.Route + "/"))).OrderByDescending(x => x.Route!.Length).Select(x => x.Key);
                return byPerm.Concat(byRoute).FirstOrDefault() ?? "group";
            }
            foreach (var p in map.Pages.Where(p => p.Route != "/**" && p.Route != "/404"))
            {
                var parent = p.Parent ?? ModuleKey(p);
                var count = map.ControlsByPage[p.Key].Count();
                N(p.Key, "page", p.Label, parent, p.Summary, "system-map.json", null, p.Route, p.Permission,
                  new { route = p.Route, component = p.Component, file = p.File, controls = count, adminOnly = p.AdminOnly, dynamic = p.Dynamic, generatedAt = map.GeneratedAt }, null, null, null);
                if (p.Parent == null && parent != "group") E(parent, p.Key, "has_page", null, null, null, "system-map.json", null, null, null);
            }
            foreach (var c in map.Controls)
            {
                if (!map.PageByKey.TryGetValue(c.Page, out var pg)) continue;
                var summary = c.Guard != null ? $"Only shown when: {c.Guard}" : null;
                N(c.Key, "control", c.Label, c.Dialog ?? c.Page, summary, "system-map.json", c.Welly, pg.Route, pg.Permission,
                  new { kind = c.Kind, fixedName = c.Welly, icon = c.Icon, guard = c.Guard, component = c.Component, file = c.File, line = c.Line }, null, null, SystemMapService.KindWord(c.Kind));
            }

            // Welly chat actions → the page each one works on
            foreach (var a in ChatActions)
            {
                N($"action:{a.Key}", "action", a.Label, "agent:assistant", a.Changes ? "Asks the person to confirm first." : "A lookup: runs straight away.", "ai-data/prompts/system.txt", a.Key, null, null,
                  new { action = a.Key, changesData = a.Changes }, null, null, null);
                var page = map.Pages.FirstOrDefault(p => p.Route == a.Route);
                if (page != null) E($"action:{a.Key}", page.Key, "acts_on", a.Changes ? "Does this for the person" : "Reads what this page shows", null, "AIActionService.cs", "system.txt", null, null, null);
            }
            // flow skills → the pages they read
            foreach (var sk in _skills.All)
            {
                N($"skill:{sk.Key}", "skill", sk.Title, "agent:assistant", sk.Description, "WellySkills", sk.Key, null, sk.Module,
                  new { key = sk.Key, kind = sk.Kind.ToString(), module = sk.Module }, null, null, null);
                if (SkillPages.TryGetValue(sk.Key, out var routes))
                    foreach (var r in routes) { var page = map.Pages.FirstOrDefault(p => p.Route == r); if (page != null) E($"skill:{sk.Key}", page.Key, "reads", "Reads what this page shows", null, "WellySkills.cs", "WellySkills", null, null, null); }
            }
            // recorded tasks → the pages and controls they use, plus a health check for each
            var recs = await _db.RecordedTasks.AsNoTracking().Where(t => !t.IsDeleted).Select(t => new { t.Id, t.Name, t.Description, t.StepsJson, t.Visibility, t.CreatedByUserId, t.CreatedByName, t.RunCount }).ToListAsync(ct);
            foreach (var t in recs)
            {
                JsonArray? steps = null;
                try { steps = JsonNode.Parse(t.StepsJson ?? "[]") as JsonArray; } catch { }
                var issues = _map.CheckRecording(steps);
                var key = $"recording:{t.Id}";
                // private recordings are only visible to admins in Cortex; shared ones to anyone with Welly
                var perm = t.Visibility == "shared" ? "ai" : "recording_private";
                N(key, "recording", t.Name, "agent:assistant", t.Description, "RecordedTasks", t.Id.ToString(), null, perm,
                  new { steps = steps?.Count ?? 0, visibility = t.Visibility, runs = t.RunCount, issues = issues.Count }, t.CreatedByUserId, t.CreatedByName, null);
                string? page = null; var linked = new HashSet<string>();
                foreach (var s in steps ?? new JsonArray())
                {
                    if (s == null) continue;
                    if (s["kind"]?.GetValue<string>() == "navigate") { page = _map.MatchPage(s["url"]?.GetValue<string>())?.Key; if (page != null && linked.Add(page)) E(key, page, "visits", null, null, null, "RecordedTasks", null, null, null); continue; }
                    var c = _map.MatchControl(page, s["target"]);
                    if (c != null && linked.Add(c.Key)) E(key, c.Key, "uses", s["label"]?.GetValue<string>(), null, null, "RecordedTasks", null, null, null);
                }
                if (issues.Count > 0)
                    N($"gap:recording:{t.Id}", "gap", $"Recorded task may break: {t.Name}", key,
                      $"{issues.Count} step{(issues.Count == 1 ? "" : "s")} point at something that isn't in the system map any more. Run it once with Welly and fix or re-record the step.",
                      "derived", null, null, perm, new { kind = "recording_health", priority = 2, issues = issues.Select(i => new { i.Step, i.StepLabel, i.Problem }) }, t.CreatedByUserId, t.CreatedByName, null);
            }
        }

        // ── Upsert with change log ────────────────────────────────────────────────
        private async Task<RebuildResult> UpsertAsync(List<CortexNode> nodes, List<CortexEdge> edges, DateTime now, CancellationToken ct)
        {
            int created = 0, updated = 0, deactivated = 0, reactivated = 0;
            var changes = new List<CortexChange>();
            void Log(string target, string key, string kind, string? field = null, string? oldV = null, string? newV = null)
                => changes.Add(new CortexChange { Target = target, TargetKey = key, Kind = kind, Field = field, OldValue = oldV, NewValue = newV, ChangedBy = "rebuild", OccurredAt = now });

            // nodes
            var wanted = nodes.GroupBy(n => n.Key).Select(g => g.First()).ToDictionary(n => n.Key);
            var existing = await _db.CortexNodes.Where(n => n.Provenance == CortexProvenance.Derived || (n.Provenance == CortexProvenance.Inferred && n.Status == "pending") || wanted.Keys.Contains(n.Key)).ToDictionaryAsync(n => n.Key, ct);
            foreach (var n in wanted.Values)
            {
                if (!existing.TryGetValue(n.Key, out var e))
                {
                    // attached knowledge nodes start as curated shells (empty until someone fills them in); inferences wait for a person
                    if (n.Source == "curated") { n.Provenance = CortexProvenance.Curated; n.Source = null; }
                    else if (n.Source == "inferred") { n.Provenance = CortexProvenance.Inferred; n.Status = "pending"; n.Source = "FlowTasks"; }
                    n.LastSeenAt = now; n.CreatedAt = now;
                    _db.CortexNodes.Add(n); created++; Log("node", n.Key, "created", newV: n.Label);
                    continue;
                }
                e.LastSeenAt = now;
                if (!e.IsActive) { e.IsActive = true; reactivated++; Log("node", e.Key, "reactivated"); }
                if (e.Provenance == CortexProvenance.Inferred && e.Status == "pending") { e.Summary = n.Summary; e.DataJson = n.DataJson; continue; } // evidence refreshes until someone decides
                if (e.Provenance != CortexProvenance.Derived) continue; // never overwrite what a person wrote
                var dirty = false;
                dirty |= Set(e, "Label", e.Label, n.Label, v => e.Label = v, Log);
                dirty |= Set(e, "Summary", e.Summary, n.Summary, v => e.Summary = v, Log);
                dirty |= Set(e, "ParentKey", e.ParentKey, n.ParentKey, v => e.ParentKey = v, Log);
                dirty |= Set(e, "Type", e.Type, n.Type, v => e.Type = v, Log);
                dirty |= Set(e, "Route", e.Route, n.Route, v => e.Route = v, Log);
                dirty |= Set(e, "Permission", e.Permission, n.Permission, v => e.Permission = v, Log);
                dirty |= Set(e, "OwnerLabel", e.OwnerLabel, n.OwnerLabel, v => e.OwnerLabel = v, Log);
                dirty |= Set(e, "DataJson", e.DataJson, n.DataJson, v => e.DataJson = v, Log, logValues: false);
                if (e.OwnerUserId != n.OwnerUserId) { e.OwnerUserId = n.OwnerUserId; dirty = true; }
                if (e.Short != n.Short) { e.Short = n.Short; dirty = true; }
                if (e.Source != n.Source && n.Source != "curated") { e.Source = n.Source; e.SourceId = n.SourceId; dirty = true; }
                if (dirty) { e.UpdatedAt = now; updated++; }
            }
            // derived facts that vanished, and pending Welly items whose evidence vanished, are retired (decided items stay as history)
            foreach (var e in existing.Values.Where(x => x.IsActive && (x.Provenance == CortexProvenance.Derived || (x.Provenance == CortexProvenance.Inferred && x.Status == "pending")) && !wanted.ContainsKey(x.Key)))
            { e.IsActive = false; e.UpdatedAt = now; deactivated++; Log("node", e.Key, "deactivated"); }

            // edges
            var wantedE = edges.GroupBy(x => (x.FromKey, x.ToKey, x.Relation)).Select(g => g.First()).ToDictionary(x => (x.FromKey, x.ToKey, x.Relation));
            var existingE = (await _db.CortexEdges.ToListAsync(ct)).ToDictionary(x => (x.FromKey, x.ToKey, x.Relation));
            foreach (var x in wantedE.Values)
            {
                var ek = $"{x.FromKey}>{x.ToKey}:{x.Relation}";
                if (!existingE.TryGetValue((x.FromKey, x.ToKey, x.Relation), out var e))
                { x.LastSeenAt = now; x.CreatedAt = now; _db.CortexEdges.Add(x); created++; Log("edge", ek, "created", newV: x.Label); continue; }
                e.LastSeenAt = now;
                if (!e.IsActive) { e.IsActive = true; reactivated++; Log("edge", ek, "reactivated"); }
                if (e.Provenance != CortexProvenance.Derived) continue;
                var dirty = false;
                if (e.Label != x.Label) { Log("edge", ek, "updated", "Label", e.Label, x.Label); e.Label = x.Label; dirty = true; }
                if (!e.HandoffCurated && e.Handoff != x.Handoff) { Log("edge", ek, "updated", "Handoff", e.Handoff, x.Handoff); e.Handoff = x.Handoff; dirty = true; }
                if (e.CodeRef != x.CodeRef) { e.CodeRef = x.CodeRef; dirty = true; }
                if (e.Weight != x.Weight) { e.Weight = x.Weight; dirty = true; }
                if (e.DataJson != x.DataJson) { e.DataJson = x.DataJson; dirty = true; }
                if (e.Source != x.Source) { e.Source = x.Source; dirty = true; }
                if (x.MetricsAt != null) { e.DwellAvgHours = x.DwellAvgHours; e.DwellMedianHours = x.DwellMedianHours; e.DwellP90Hours = x.DwellP90Hours; e.QueueSize = x.QueueSize; e.MetricsAt = x.MetricsAt; }
                if (dirty) { e.UpdatedAt = now; updated++; }
            }
            foreach (var e in existingE.Values.Where(x => x.IsActive && x.Provenance == CortexProvenance.Derived && !wantedE.ContainsKey((x.FromKey, x.ToKey, x.Relation))))
            { e.IsActive = false; e.UpdatedAt = now; deactivated++; Log("edge", $"{e.FromKey}>{e.ToKey}:{e.Relation}", "deactivated"); }

            if (changes.Count > 0) _db.CortexChanges.AddRange(changes);
            await _db.SaveChangesAsync(ct);
            var nodeCount = await _db.CortexNodes.CountAsync(n => n.IsActive, ct);
            var edgeCount = await _db.CortexEdges.CountAsync(n => n.IsActive, ct);
            return new RebuildResult(nodeCount, edgeCount, created, updated, deactivated, reactivated, TimeSpan.Zero);
        }

        private static bool Set(CortexNode e, string field, string? oldV, string? newV, Action<string?> apply, Action<string, string, string, string?, string?, string?> log, bool logValues = true)
        {
            if (oldV == newV) return false;
            apply(newV);
            log("node", e.Key, "updated", field, logValues ? oldV : null, logValues ? newV : null);
            return true;
        }

        // ── Helpers ───────────────────────────────────────────────────────────────
        private record StepAssign(int? DepartmentId, string? DepartmentName, int? UserId, string? Role);
        private record StepInfo(string Id, string Type, string? Name, StepAssign? Assign, string? System, List<(string To, string Label)> Next);

        private static List<StepInfo> ParseSteps(string? graphJson) => ParseGraph(graphJson).Steps;

        private static (string? Start, List<StepInfo> Steps) ParseGraph(string? graphJson)
        {
            var list = new List<StepInfo>(); string? start = null;
            if (string.IsNullOrWhiteSpace(graphJson)) return (start, list);
            try
            {
                using var doc = JsonDocument.Parse(graphJson);
                if (doc.RootElement.TryGetProperty("startStepId", out var st)) start = st.GetString();
                if (!doc.RootElement.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array) return (start, list);
                foreach (var s in steps.EnumerateArray())
                {
                    var id = s.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
                    var type = s.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                    var name = s.TryGetProperty("name", out var n) ? n.GetString() : null;
                    StepAssign? assign = null; string? system = null;
                    var next = new List<(string, string)>();
                    if (s.TryGetProperty("nextStepId", out var nx) && nx.GetString() is { Length: > 0 } nxs) next.Add((nxs, "Next step"));
                    if (s.TryGetProperty("config", out var cfg) && cfg.ValueKind == JsonValueKind.Object)
                    {
                        if (cfg.TryGetProperty("assignTo", out var a) && a.ValueKind == JsonValueKind.Object)
                            assign = new StepAssign(
                                a.TryGetProperty("departmentId", out var di) && di.ValueKind == JsonValueKind.Number ? di.GetInt32() : null,
                                a.TryGetProperty("departmentName", out var dn) ? dn.GetString() : null,
                                a.TryGetProperty("userId", out var ui) && ui.ValueKind == JsonValueKind.Number ? ui.GetInt32() : null,
                                a.TryGetProperty("role", out var r) ? r.GetString() : null);
                        if (cfg.TryGetProperty("action", out var act)) system = act.GetString();
                        foreach (var (prop, label) in new[] { ("trueStepId", "If true"), ("falseStepId", "If false"), ("approvedStepId", "Approved"), ("rejectedStepId", "Rejected") })
                            if (cfg.TryGetProperty(prop, out var b) && b.ValueKind == JsonValueKind.String && b.GetString() is { Length: > 0 } bs) next.Add((bs, label));
                    }
                    if (id.Length > 0) list.Add(new StepInfo(id, type, name, assign, system, next));
                }
            }
            catch { /* malformed graph: no steps */ }
            return (start, list);
        }

        /// <summary>Automatic when the engine moves on by itself; someone must act for tasks and approvals.</summary>
        private static string StepHandoff(string type) => type is "task" or "approval" ? CortexHandoff.NeedsSomeone : CortexHandoff.Automatic;

        public static bool IsAdmin(string? role) => role is "Admin" or "Super Admin";
        public static string[] ModulesOf(string? perms, string? role)
        {
            if (IsAdmin(role)) return new[] { "all" };
            if (string.IsNullOrWhiteSpace(perms)) return Array.Empty<string>();
            IEnumerable<string> raw;
            try { raw = JsonSerializer.Deserialize<string[]>(perms) ?? Array.Empty<string>(); } catch { raw = perms.Split(','); }
            return raw.Select(p => p.Trim().ToLowerInvariant().Split('.')[0]).Where(p => p.Length > 0).Distinct().ToArray();
        }
        private static string Norm(string? s) => (s ?? "").Trim().ToLowerInvariant();

        /// <summary>Departments that a flow's steps are assigned to (by id or name), for coverage.</summary>
        public static IEnumerable<(int? Id, string? Name)> AssignedDepartments(string? graphJson) =>
            ParseSteps(graphJson).Where(s => s.Assign != null && (s.Assign.DepartmentId != null || !string.IsNullOrWhiteSpace(s.Assign.DepartmentName)))
                .Select(s => (s.Assign!.DepartmentId, s.Assign.DepartmentName));
        private static string NameKey(string s) { var w = Norm(s).Split(' ', StringSplitOptions.RemoveEmptyEntries); return w.Length > 1 ? $"{w[0]} {w[^1]}" : (w.Length == 1 ? w[0] : ""); }
        private static string Slug(string s) => System.Text.RegularExpressions.Regex.Replace(Norm(s), "[^a-z0-9]+", "-").Trim('-');
        private static string? Trunc(string? s, int n) => s == null ? null : (s.Length <= n ? s : s[..n]);
        /// <summary>Dwell at a step, in hours, from FlowTasks (created → completed), plus how many sit open there now.</summary>
        private sealed record StepMetrics(double? Avg, double? Median, double? P90, int Queue, int Samples);
        private static double? Pct(List<double> sorted, double p) => sorted.Count == 0 ? null : Math.Round(sorted[Math.Min(sorted.Count - 1, (int)Math.Floor(p * (sorted.Count - 1)))], 1);
    }
}
