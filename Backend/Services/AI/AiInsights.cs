using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;
using ProjectTracker.API.Models.AI;
using ProjectTracker.API.Models.Flows;
using ProjectTracker.API.Services.Flows;

namespace ProjectTracker.API.Services.AI
{
    /// <summary>
    /// AI insights: a small set of AI flows and Home widgets built on what the intranet already knows about itself
    /// (Shadow recordings, Cortex hand-off counts). Every one is its own AI task key, so Admin settings › AI models &amp; tasks
    /// decides which model runs it. All of them ship switched off; an admin turns each on in AI models &amp; tasks › AI insights.
    /// Gap list behind the choices: side-session notes "ai-insights-gap-list.md".
    /// </summary>
    public sealed record AiInsightFeature(
        string Key, string Kind, string Slug, string Title, string Question, string Description, string Gap,
        string DefaultModel, string? FallbackModel, string? FlowName = null, string? Schedule = null);

    public static class AiInsightCatalog
    {
        public const string FlowKind = "flow";
        public const string WidgetKind = "widget";

        public const string DispatchNudge = "ai.flow.dispatch_nudge";
        public const string PodChase = "ai.flow.pod_chase";
        public const string PodTypos = "ai.flow.pod_typos";
        public const string ShadowProposals = "ai.flow.shadow_proposals";
        public const string HandoffBrief = "ai.widget.handoff_brief";
        public const string OverduePlan = "ai.widget.overdue_plan";
        public const string ShadowRepeats = "ai.widget.shadow_repeats";

        // Default models by name (as registered under AI models). Spread so no single box carries everything:
        // the server model takes the daytime work, the two overnight PCs take the 04:00–05:00 runs inside their window,
        // Overseer takes the "is this the same thing?" matching it already does for email archives. Claude is fallback only.
        public const string Gemma = "Server model (Gemma)";
        public const string Claude = "Claude (Anthropic)";
        public const string Overseer = "Overseer";
        public const string NightWorker = "Qwen Night Worker";
        public const string Debs = "Debs";

        public static readonly AiInsightFeature[] All =
        {
            new(DispatchNudge, FlowKind, "dispatch-nudge", "AI: stuck dispatch nudge", "Which loads are stuck waiting for dispatch?",
                "07:00 on weekdays. Finds loads on a trip sheet for 2+ days with no approved dispatch, groups them by warehouse, and the model writes a short nudge with the likely hold-up. Stock gets one task with the list.",
                "Cortex: invoices on a load 2+ days without dispatch. Shadow: Stock opens the same picking slip repeatedly without approving.",
                Gemma, Overseer, "AI: stuck dispatch nudge", "Weekdays 07:00"),
            new(PodChase, FlowKind, "pod-chase", "AI: missing POD chase list", "Which deliveries still need a POD, and who should we chase?",
                "05:00 on weekdays (inside the night window). Invoices delivered in the last 30 days with no POD, grouped by customer and driver; the model ranks who to chase first and drafts a WhatsApp-style message for drivers. Logistics gets one task.",
                "Cortex: delivered invoices with no POD. Shadow: Finance repeats the upload → confirm → save POD cycle by hand.",
                NightWorker, Gemma, "AI: missing POD chase list", "Weekdays 05:00"),
            new(PodTypos, FlowKind, "pod-typos", "AI: POD numbers not found in Sage", "Are the POD invoice numbers we can't find typos?",
                "05:30 on weekdays. POD invoice numbers that never matched an imported invoice; rules find near matches (a digit off, swapped, different prefix) and the model says which are typos and which are a late Sage import. Finance gets one task.",
                "Cortex: POD invoice numbers not imported from Sage — nobody checks whether they are typos.",
                Overseer, Debs, "AI: POD numbers not found in Sage", "Weekdays 05:30"),
            new(ShadowProposals, FlowKind, "shadow-proposals", "AI: Shadow automation proposals", "What should we automate next?",
                "Mondays 04:00. Reads the tasks Shadow saw people repeat by hand and drafts which one to automate first, with a flow outline. Admins get one task to review.",
                "Shadow: repeated manual sequences (bulk POD upload, creditor batches, stock receive/adjust, trip sheets) are found but never turned into automations.",
                Debs, Gemma, "AI: Shadow automation proposals", "Mondays 04:00"),
            new(HandoffBrief, WidgetKind, "handoff-brief", "Home widget: What is stuck between departments?", "What is stuck between departments?",
                "The Cortex hand-off counts (dispatch, POD, Sage import, overdue deliveries) and overdue flow tasks, with a two-sentence brief from the model on where to look first. Admins.",
                "Hand-off problems are only visible on the Cortex map; nobody gets a morning view.",
                Gemma, Claude),
            new(OverduePlan, WidgetKind, "overdue-plan", "Home widget: Which overdue invoices should go out first?", "Which overdue invoices should go out first?",
                "Invoices past the 14-day deadline and not on a load, ranked per customer by age and value, with a one-line plan from the model. Sales and Logistics.",
                "Cortex: invoices past the deadline, not on a load. Shadow: trip sheets are built by hand.",
                Overseer, Gemma),
            new(ShadowRepeats, WidgetKind, "shadow-repeats", "Home widget: What do people keep doing by hand?", "What do people keep doing by hand?",
                "Tasks Shadow saw people repeat, with how often and by how many people, and the model's pick of the one to automate first. Admins.",
                "Shadow results live only on Welly › Shadow.",
                NightWorker, Gemma),
        };

        public static AiInsightFeature? Find(string keyOrSlug) =>
            All.FirstOrDefault(f => f.Key.Equals(keyOrSlug, StringComparison.OrdinalIgnoreCase) || f.Slug.Equals(keyOrSlug, StringComparison.OrdinalIgnoreCase));

        public static string SettingKey(AiInsightFeature f) => $"AiInsights.{f.Slug}.Enabled";

        /// <summary>Rows for the AI models &amp; tasks catalog.</summary>
        public static IEnumerable<AiTaskInfo> TaskInfos() => All.Select(f => new AiTaskInfo(
            f.Key, f.Title, f.Description + (f.Kind == FlowKind ? " Off until switched on under AI insights." : " Hidden on Home until switched on under AI insights."),
            "AI insights", "worker", Overnightable: f.Kind == FlowKind));
    }

    /// <summary>Real numbers behind each insight. Everything here is rules over the database; the model only words it.</summary>
    public static class AiInsightData
    {
        public sealed record Row(string Title, string? Detail, DateTime? Since, decimal? Amount, string Tone, string? Route, int? DaysLeft = null);
        public sealed record Snapshot(int Count, decimal? Value, string? Summary, List<Row> Rows, JsonObject Facts);

        private static string Clip(string? s, int n) => string.IsNullOrEmpty(s) ? "" : s.Length <= n ? s : s[..n] + "…";

        // ── 1. Loads waiting for dispatch ───────────────────────────────────────────────
        public static async Task<Snapshot> UndispatchedAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var approved = db.WarehouseStockMovements.Where(m => m.MovementType == "Dispatch" && m.Status == "Approved" && m.ReversedByMovementId == null && m.LoadId != null).Select(m => m.LoadId);
            var loads = await db.Loads.AsNoTracking()
                .Where(l => l.CreatedAt < now.AddDays(-2) && l.CreatedAt > now.AddDays(-60) && l.Status != "Cancelled" && l.Status != "Delivered")
                .Where(l => !approved.Contains((int?)l.Id))
                .Where(l => db.ImportedInvoices.Any(i => i.LoadId == l.Id && i.TransactionType == "IN" && i.Status != "Delivered" && i.Status != "Cancelled"))
                .OrderBy(l => l.CreatedAt).Take(80)
                .Select(l => new
                {
                    l.LoadNumber, l.CreatedAt, l.Status,
                    Warehouse = l.Warehouse != null ? l.Warehouse.Name : null,
                    Driver = l.Driver != null ? (l.Driver.FirstName + " " + l.Driver.LastName) : null,
                    Invoices = db.ImportedInvoices.Where(i => i.LoadId == l.Id && i.TransactionType == "IN").Select(i => i.TransactionNumber).Distinct().Count(),
                    Customer = db.ImportedInvoices.Where(i => i.LoadId == l.Id).Select(i => i.CustomerName).FirstOrDefault()
                }).ToListAsync(ct);

            var byWh = loads.GroupBy(l => l.Warehouse ?? "No warehouse").Select(g => new { Warehouse = g.Key, Loads = g.Count(), Oldest = g.Min(x => x.CreatedAt) }).OrderByDescending(x => x.Loads).ToList();
            var facts = new JsonObject
            {
                ["loads"] = loads.Count,
                ["invoices"] = loads.Sum(l => l.Invoices),
                ["byWarehouse"] = new JsonArray(byWh.Select(w => (JsonNode)new JsonObject { ["warehouse"] = w.Warehouse, ["loads"] = w.Loads, ["oldestDays"] = (int)(now - w.Oldest).TotalDays }).ToArray()),
                ["list"] = string.Join("\n", loads.Take(40).Select(l => $"{l.LoadNumber} · {l.Warehouse ?? "no warehouse"} · {(int)(now - l.CreatedAt).TotalDays} days on the trip sheet · status {l.Status} · {l.Invoices} invoice(s) · {Clip(l.Customer, 40)} · driver {l.Driver ?? "none"}"))
            };
            var rows = loads.Take(5).Select(l => new Row(l.LoadNumber, $"{l.Warehouse ?? "No warehouse"} · {l.Invoices} invoice{(l.Invoices == 1 ? "" : "s")} · {Clip(l.Customer, 30)}", l.CreatedAt, null,
                (now - l.CreatedAt).TotalDays >= 7 ? "danger" : "warn", "/stock-management")).ToList();
            return new Snapshot(loads.Count, null, byWh.Count == 0 ? null : string.Join(" · ", byWh.Take(3).Select(w => $"{w.Warehouse}: {w.Loads}")), rows, facts);
        }

        // ── 2. Delivered without a POD ─────────────────────────────────────────────────
        public static async Task<Snapshot> DeliveredNoPodAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var podNumbers = db.PodDocumentInvoiceLinks.Where(l => l.InvoiceNumber != null).Select(l => l.InvoiceNumber);
            var podLoads = db.PodDocuments.Where(p => p.LoadId != null).Select(p => p.LoadId);
            var lines = await db.ImportedInvoices.AsNoTracking()
                .Where(i => i.TransactionType == "IN" && i.Status == "Delivered" && (i.LastDeliveryDate ?? i.UpdatedAt) > now.AddDays(-30))
                .Where(i => !podNumbers.Contains(i.TransactionNumber) && (i.LoadId == null || !podLoads.Contains(i.LoadId)))
                .Select(i => new
                {
                    i.TransactionNumber, i.CustomerName, i.SalesAmount, Delivered = i.LastDeliveryDate ?? i.UpdatedAt,
                    Load = i.Load != null ? i.Load.LoadNumber : null,
                    Driver = i.Load != null && i.Load.Driver != null ? (i.Load.Driver.FirstName + " " + i.Load.Driver.LastName) : null
                }).Take(5000).ToListAsync(ct);
            var invoices = lines.GroupBy(l => l.TransactionNumber).Select(g => new
            {
                Number = g.Key, Customer = g.First().CustomerName, Value = g.Sum(x => x.SalesAmount), Delivered = g.Max(x => x.Delivered), g.First().Load, g.First().Driver
            }).ToList();
            var byCustomer = invoices.GroupBy(i => i.Customer).Select(g => new { Customer = g.Key, Count = g.Count(), Value = g.Sum(x => x.Value), Oldest = g.Min(x => x.Delivered) })
                .OrderByDescending(x => x.Value).ToList();
            var byDriver = invoices.GroupBy(i => i.Driver ?? "No driver on record").Select(g => new { Driver = g.Key, Count = g.Count() }).OrderByDescending(x => x.Count).ToList();
            var facts = new JsonObject
            {
                ["invoices"] = invoices.Count,
                ["value"] = Math.Round(invoices.Sum(i => i.Value)),
                ["byDriver"] = string.Join("\n", byDriver.Take(15).Select(d => $"{d.Driver}: {d.Count}")),
                ["list"] = string.Join("\n", byCustomer.Take(30).Select(c => $"{Clip(c.Customer, 45)} · {c.Count} invoice(s) · R{c.Value:0} · oldest delivered {(int)(now - (c.Oldest ?? now)).TotalDays} days ago"))
            };
            var rows = byCustomer.Take(5).Select(c => new Row(Clip(c.Customer, 60), $"{c.Count} invoice{(c.Count == 1 ? "" : "s")} without a POD", c.Oldest, c.Value,
                (now - (c.Oldest ?? now)).TotalDays >= 14 ? "danger" : "warn", "/logistics/pods")).ToList();
            return new Snapshot(invoices.Count, invoices.Sum(i => i.Value), $"{byCustomer.Count} customers · {byDriver.Count} drivers", rows, facts);
        }

        // ── 3. POD invoice numbers that never matched an import ───────────────────────────
        public static async Task<Snapshot> PodNumbersNotImportedAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var waiting = await db.PodDocumentInvoiceLinks.AsNoTracking().Where(l => l.InvoiceId == null && l.InvoiceNumber != null)
                .OrderByDescending(l => l.LinkedAt)
                .Select(l => new { Number = l.InvoiceNumber!, l.LinkedAt, Pod = l.PodDocument != null ? l.PodDocument.PodNumber : null, Driver = l.PodDocument != null ? l.PodDocument.DriverName : null })
                .Take(3000).ToListAsync(ct);
            var distinct = waiting.GroupBy(w => w.Number.Trim(), StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

            // Index of imported invoice numbers by digits and by every one-digit-deleted variant (symmetric delete:
            // finds one digit wrong, one missing, one extra, and most swaps) — no model needed to find candidates.
            var imported = await db.ImportedInvoices.AsNoTracking().Where(i => i.TransactionType == "IN" && i.ImportedAt > now.AddDays(-400))
                .Select(i => i.TransactionNumber).Distinct().ToListAsync(ct);
            static string Digits(string s) => new(s.Where(char.IsDigit).ToArray());
            var exact = new Dictionary<string, string>();
            var deletes = new Dictionary<string, List<string>>();
            foreach (var n in imported)
            {
                var d = Digits(n); if (d.Length < 4) continue;
                exact.TryAdd(d, n);
                for (var i = 0; i < d.Length; i++)
                {
                    var k = d.Remove(i, 1);
                    if (!deletes.TryGetValue(k, out var l)) deletes[k] = l = new List<string>();
                    if (l.Count < 6 && !l.Contains(n)) l.Add(n);
                }
            }
            var withCandidates = new List<(string Number, string? Pod, string? Driver, DateTime At, List<string> Candidates)>();
            foreach (var w in distinct)
            {
                var d = Digits(w.Number); var c = new List<string>();
                if (d.Length >= 4)
                {
                    if (exact.TryGetValue(d, out var same)) c.Add(same);
                    if (deletes.TryGetValue(d, out var shorter)) c.AddRange(shorter);                      // POD has one digit extra / one wrong
                    for (var i = 0; i < d.Length; i++)
                    {
                        var k = d.Remove(i, 1);
                        if (exact.TryGetValue(k, out var e)) c.Add(e);                                       // POD is missing a digit
                        if (deletes.TryGetValue(k, out var l)) c.AddRange(l);                                // one digit different / swapped
                    }
                }
                withCandidates.Add((w.Number, w.Pod, w.Driver, w.LinkedAt, c.Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList()));
            }
            var near = withCandidates.Where(x => x.Candidates.Count > 0).ToList();
            var facts = new JsonObject
            {
                ["numbers"] = distinct.Count,
                ["withNearMatch"] = near.Count,
                ["newestImport"] = imported.Count == 0 ? null : (await db.ImportedInvoices.AsNoTracking().MaxAsync(i => (DateTime?)i.ImportedAt, ct))?.ToString("yyyy-MM-dd"),
                ["list"] = string.Join("\n", near.Take(40).Select(x => $"POD {x.Pod ?? "?"} (driver {x.Driver ?? "?"}) says invoice {x.Number}; imported invoices that look close: {string.Join(", ", x.Candidates)}")),
                ["noMatchExamples"] = string.Join(", ", withCandidates.Where(x => x.Candidates.Count == 0).Take(20).Select(x => x.Number))
            };
            var rows = near.Take(5).Select(x => new Row(x.Number, $"Close to {string.Join(", ", x.Candidates.Take(2))} · POD {x.Pod}", x.At, null, "info", "/logistics/pods")).ToList();
            return new Snapshot(distinct.Count, null, $"{near.Count} have a near match among imported invoices", rows, facts);
        }

        // ── 4. Overdue, not on a load ─────────────────────────────────────────────────
        public static async Task<Snapshot> OverdueNotPlannedAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var lines = await db.ImportedInvoices.AsNoTracking()
                .Where(i => i.TransactionType == "IN" && i.LoadId == null && i.Status == "Pending" && i.DeliveryDeadline != null && i.DeliveryDeadline < now && i.ImportedAt > now.AddDays(-90))
                .Select(i => new { i.TransactionNumber, i.CustomerName, i.SalesAmount, i.DeliveryDeadline, i.DeliveryCity, i.SourceCompany })
                .Take(8000).ToListAsync(ct);
            var invoices = lines.GroupBy(l => l.TransactionNumber).Select(g => new
            {
                Number = g.Key, Customer = g.First().CustomerName, Value = g.Sum(x => x.SalesAmount), Deadline = g.Min(x => x.DeliveryDeadline!.Value), City = g.First().DeliveryCity, Company = g.First().SourceCompany
            }).ToList();
            // Rank per customer: days late weighs as much as value (both scaled 0..1).
            var byCustomer = invoices.GroupBy(i => i.Customer).Select(g => new
            {
                Customer = g.Key, Count = g.Count(), Value = g.Sum(x => x.Value), Oldest = g.Min(x => x.Deadline),
                City = g.GroupBy(x => x.City).OrderByDescending(x => x.Count()).First().Key, Company = g.First().Company
            }).ToList();
            var maxV = Math.Max(1m, byCustomer.Select(c => c.Value).DefaultIfEmpty(1).Max());
            var maxD = Math.Max(1.0, byCustomer.Select(c => (now - c.Oldest).TotalDays).DefaultIfEmpty(1).Max());
            var ranked = byCustomer.OrderByDescending(c => (double)(c.Value / maxV) + (now - c.Oldest).TotalDays / maxD).ToList();
            var facts = new JsonObject
            {
                ["invoices"] = invoices.Count, ["customers"] = byCustomer.Count, ["value"] = Math.Round(invoices.Sum(i => i.Value)),
                ["list"] = string.Join("\n", ranked.Take(25).Select(c => $"{Clip(c.Customer, 45)} ({c.Company}) · {c.City ?? "city unknown"} · {c.Count} invoice(s) · R{c.Value:0} · {(int)(now - c.Oldest).TotalDays} days past deadline"))
            };
            var rows = ranked.Take(5).Select(c => new Row(Clip(c.Customer, 60), $"{c.Count} invoice{(c.Count == 1 ? "" : "s")} · {c.City ?? "city unknown"}", c.Oldest, c.Value,
                (now - c.Oldest).TotalDays >= 14 ? "danger" : "warn", "/logistics/trip-sheets")).ToList();
            return new Snapshot(invoices.Count, invoices.Sum(i => i.Value), $"{byCustomer.Count} customers waiting", rows, facts);
        }

        // ── 5. What Shadow saw people repeat ──────────────────────────────────────────────
        public static async Task<Snapshot> ShadowRepeatsAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var segs = await db.ShadowSegments.AsNoTracking().Where(s => s.WellyJson != null && (s.Status == "suggested" || s.Status == "merged" || s.Status == "done"))
                .Select(s => new { s.UserName, s.Module, s.WellyJson, s.StepCount, s.EndedAt, s.RecordedTaskId }).Take(2000).ToListAsync(ct);
            var notAnalysed = await db.ShadowSegments.CountAsync(s => s.Status == "new", ct);
            var items = segs.Select(s =>
            {
                string? task = null, module = s.Module, workflow = null; int seen = 1;
                try
                {
                    var j = JsonNode.Parse(s.WellyJson!) as JsonObject;
                    task = j?["taskName"]?.GetValue<string>(); module = j?["module"]?.GetValue<string>() ?? module; workflow = j?["workflow"]?.ToString();
                    if (j?["seen"] is JsonValue v && v.TryGetValue<int>(out var n)) seen = Math.Max(1, n);
                }
                catch { }
                return new { Task = task ?? "Unnamed task", Module = module ?? "Other", Workflow = workflow, Seen = seen, s.UserName, s.StepCount, s.EndedAt, Saved = s.RecordedTaskId != null };
            }).ToList();
            // Group near-identical names ("Upload PODs in bulk" / "Upload PODs from the Finance PODs tab") by their first three words.
            static string Stem(string t) => string.Join(' ', t.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3));
            var groups = items.GroupBy(i => (i.Module, Stem(i.Task))).Select(g => new
            {
                Task = g.OrderByDescending(x => x.Seen).First().Task, g.Key.Module, Times = g.Sum(x => x.Seen), People = g.Select(x => x.UserName).Distinct().Count(),
                Steps = (int)g.Average(x => x.StepCount), Last = g.Max(x => x.EndedAt), Saved = g.Any(x => x.Saved), Workflow = g.Select(x => x.Workflow).FirstOrDefault(w => !string.IsNullOrWhiteSpace(w))
            }).OrderByDescending(g => g.Times).ThenByDescending(g => g.People).ToList();
            var facts = new JsonObject
            {
                ["repeatedTasks"] = groups.Count, ["sightings"] = items.Sum(i => i.Seen), ["notAnalysedYet"] = notAnalysed,
                ["list"] = string.Join("\n", groups.Take(25).Select(g => $"{g.Task} · module {g.Module} · seen {g.Times}× by {g.People} person(s) · ~{g.Steps} steps each{(g.Saved ? " · already saved as a recorded task" : "")}{(g.Workflow != null ? $" · matches flow '{g.Workflow}'" : "")}"))
            };
            var rows = groups.Take(5).Select(g => new Row(Clip(g.Task, 70), $"{g.Module} · {g.Times}× by {g.People} {(g.People == 1 ? "person" : "people")} · ~{g.Steps} steps", g.Last, null,
                g.Times >= 3 ? "warn" : "info", "/cortex/shadow")).ToList();
            return new Snapshot(groups.Count, null, notAnalysed > 0 ? $"{notAnalysed} recordings not analysed yet" : null, rows, facts);
        }

        // ── 6. Hand-off snapshot (Cortex counts + overdue flow tasks) ──────────────────────
        public static async Task<Snapshot> HandoffAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var rows = new List<Row>();
            var facts = new JsonObject();
            async Task Add(string key, string title, string route, string tone, Func<Task<Snapshot>> f)
            {
                try
                {
                    var s = await f();
                    facts[key] = new JsonObject { ["count"] = s.Count, ["detail"] = s.Summary, ["top"] = s.Rows.FirstOrDefault()?.Title };
                    if (s.Count > 0) rows.Add(new Row($"{s.Count:N0} {title}", s.Summary, s.Rows.Select(r => r.Since).Where(d => d != null).DefaultIfEmpty().Min(), s.Value, tone, route));
                }
                catch (Exception ex) { facts[key] = new JsonObject { ["error"] = ex.Message }; }
            }
            await Add("dispatch", "loads waiting for dispatch (Logistics → Stock)", "/stock-management", "warn", () => UndispatchedAsync(db, ct));
            await Add("pod", "delivered invoices with no POD (Logistics → Finance)", "/logistics/pods", "danger", () => DeliveredNoPodAsync(db, ct));
            await Add("overdue", "overdue invoices not on a load (Sales → Logistics)", "/logistics/trip-sheets", "warn", () => OverdueNotPlannedAsync(db, ct));
            try
            {
                var podWaiting = await db.PodDocumentInvoiceLinks.AsNoTracking().Where(l => l.InvoiceId == null && l.InvoiceNumber != null).Select(l => l.InvoiceNumber).Distinct().CountAsync(ct);
                facts["sage"] = new JsonObject { ["count"] = podWaiting };
                if (podWaiting > 0) rows.Add(new Row($"{podWaiting:N0} POD invoice numbers not in Sage (Sage → Sales)", "Typos or a late import", null, null, "info", "/logistics/pods"));
            }
            catch (Exception ex) { facts["sage"] = new JsonObject { ["error"] = ex.Message }; }
            try
            {
                var tasks = await db.FlowTasks.AsNoTracking().Where(t => (t.Status == "open" || t.Status == "escalated") && t.DueAt != null && t.DueAt < now)
                    .Select(t => new { t.Title, t.AssigneeLabel, t.DueAt }).ToListAsync(ct);
                facts["flowTasks"] = new JsonObject { ["count"] = tasks.Count, ["byAssignee"] = string.Join(", ", tasks.GroupBy(t => t.AssigneeLabel ?? "unassigned").OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Key}: {g.Count()}")) };
                if (tasks.Count > 0) rows.Add(new Row($"{tasks.Count:N0} overdue flow tasks", string.Join(", ", tasks.GroupBy(t => t.AssigneeLabel ?? "unassigned").OrderByDescending(g => g.Count()).Take(2).Select(g => $"{g.Key}: {g.Count()}")), tasks.Min(t => t.DueAt), null, "warn", "/flows"));
            }
            catch (Exception ex) { facts["flowTasks"] = new JsonObject { ["error"] = ex.Message }; }
            return new Snapshot(rows.Count, null, rows.Count == 0 ? null : $"{rows.Count} hand-off{(rows.Count == 1 ? "" : "s")} need attention", rows, facts);
        }

        public static Task<Snapshot> ForAsync(AiInsightFeature f, ApplicationDbContext db, CancellationToken ct) => f.Key switch
        {
            AiInsightCatalog.DispatchNudge => UndispatchedAsync(db, ct),
            AiInsightCatalog.PodChase => DeliveredNoPodAsync(db, ct),
            AiInsightCatalog.PodTypos => PodNumbersNotImportedAsync(db, ct),
            AiInsightCatalog.ShadowProposals => ShadowRepeatsAsync(db, ct),
            AiInsightCatalog.HandoffBrief => HandoffAsync(db, ct),
            AiInsightCatalog.OverduePlan => OverdueNotPlannedAsync(db, ct),
            AiInsightCatalog.ShadowRepeats => ShadowRepeatsAsync(db, ct),
            _ => throw new InvalidOperationException($"Unknown AI insight {f.Key}")
        };

        /// <summary>
        /// Flow data source "ai_insight": one digest item per day (keyed by feature + date, so a re-run the same day does
        /// not double up), or nothing when there is nothing to report. Param weekday=Monday limits it to one day a week.
        /// </summary>
        public static async Task<List<FlowSourceItem>> FlowItemsAsync(ApplicationDbContext db, Dictionary<string, string>? p, CancellationToken ct)
        {
            var key = p != null && p.TryGetValue("feature", out var k) ? k : null;
            var f = key == null ? null : AiInsightCatalog.Find(key);
            if (f == null) throw new InvalidOperationException($"ai_insight: unknown feature '{key}'");
            var sast = DateTime.UtcNow.AddHours(2);
            if (p!.TryGetValue("weekday", out var wd) && Enum.TryParse<DayOfWeek>(wd, true, out var day) && sast.DayOfWeek != day) return new();
            var s = await ForAsync(f, db, ct);
            if (s.Count == 0) return new();
            var data = (JsonObject)s.Facts.DeepClone();
            data["count"] = s.Count;
            data["summary"] = s.Summary;
            data["checkedOn"] = sast.ToString("dddd dd MMMM yyyy");
            data["feature"] = f.Key;
            return new() { new FlowSourceItem("ai_insight", $"{f.Slug}:{sast:yyyy-MM-dd}", data) };
        }
    }

    /// <summary>Seeds task assignments and the (disabled) AI flows, answers on/off, and words the widgets through the router.</summary>
    public interface IAiInsightsService
    {
        Task EnsureSetupAsync(CancellationToken ct = default);
        Task<bool> IsWidgetEnabledAsync(AiInsightFeature f, CancellationToken ct = default);
        /// <summary>The model's words for a widget: cached; when stale, refreshed in the background (never blocks the page).</summary>
        AiInsightsService.AiText? WidgetText(AiInsightFeature f, AiInsightData.Snapshot data, bool force = false);
    }

    public sealed class AiInsightsService : IAiInsightsService
    {
        public sealed record AiText(string? Text, string? Model, DateTime? At, bool Pending, string? Error);

        private static readonly TimeSpan Fresh = TimeSpan.FromHours(4);
        private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(20);
        private readonly ConcurrentDictionary<string, AiText> _texts = new();
        private readonly ConcurrentDictionary<string, byte> _running = new();
        private readonly IServiceScopeFactory _scopes;
        private readonly IAiModelRouter _router;
        private readonly ILogger<AiInsightsService> _log;
        private volatile bool _setupDone;

        public AiInsightsService(IServiceScopeFactory scopes, IAiModelRouter router, ILogger<AiInsightsService> log)
        { _scopes = scopes; _router = router; _log = log; }

        private static string J(object o) => JsonSerializer.Serialize(o, FlowExpressions.JsonOpts);

        public async Task EnsureSetupAsync(CancellationToken ct = default)
        {
            if (_setupDone) return;
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await _router.EnsureBuiltInsAsync(ct);

            // 1. Default model per task (only when the admin has not set one): resolved by name, else the server model.
            var models = await db.AiModels.AsNoTracking().ToListAsync(ct);
            int? ByName(string? n) => n == null ? null : models.FirstOrDefault(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase))?.Id;
            var server = models.Where(m => m.IsBuiltIn && m.Provider != AiProviders.Claude).Select(m => (int?)m.Id).FirstOrDefault();
            var have = await db.AiTaskAssignments.Select(a => a.TaskKey).ToListAsync(ct);
            foreach (var f in AiInsightCatalog.All.Where(f => !have.Contains(f.Key)))
            {
                var primary = ByName(f.DefaultModel) ?? server;
                if (primary == null) continue;
                var fallback = ByName(f.FallbackModel);
                db.AiTaskAssignments.Add(new AiTaskAssignment
                {
                    TaskKey = f.Key, ModelId = primary, FallbackModelId = fallback == primary ? null : fallback,
                    RunOvernight = f.Kind == AiInsightCatalog.FlowKind && (f.DefaultModel == AiInsightCatalog.NightWorker || f.DefaultModel == AiInsightCatalog.Debs),
                    IsEnabled = true, UpdatedAt = DateTime.UtcNow, UpdatedBy = "system"
                });
            }

            // 2. The AI flows: created once, disabled, never overwritten afterwards (admins may edit them on the Flows page).
            var names = await db.FlowDefinitions.Where(d => !d.IsTemplate).Select(d => d.Name).ToListAsync(ct);
            foreach (var def in Flows())
                if (!names.Contains(def.Name)) db.FlowDefinitions.Add(def);
            await db.SaveChangesAsync(ct);
            _setupDone = true;
        }

        public async Task<bool> IsWidgetEnabledAsync(AiInsightFeature f, CancellationToken ct = default)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var v = await db.SystemSettings.AsNoTracking().Where(s => s.Key == AiInsightCatalog.SettingKey(f)).Select(s => s.Value).FirstOrDefaultAsync(ct);
            return string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
        }

        public AiText? WidgetText(AiInsightFeature f, AiInsightData.Snapshot data, bool force = false)
        {
            _texts.TryGetValue(f.Key, out var cur);
            var stale = cur == null || cur.At == null || DateTime.UtcNow - cur.At > (cur.Error != null ? RetryAfterFailure : Fresh);
            if (data.Count == 0) return cur;
            if ((stale || force) && _running.TryAdd(f.Key, 0))
            {
                var snapshot = data;
                _ = Task.Run(async () =>
                {
                    try { _texts[f.Key] = await WordAsync(f, snapshot); }
                    finally { _running.TryRemove(f.Key, out _); }
                });
            }
            var pending = _running.ContainsKey(f.Key);
            return cur == null ? new AiText(null, null, null, pending, null) : cur with { Pending = pending };
        }

        private async Task<AiText> WordAsync(AiInsightFeature f, AiInsightData.Snapshot data)
        {
            var started = DateTime.UtcNow;
            var (system, prompt) = WidgetPrompt(f, data);
            AiText result; int? promptTokens = null, completionTokens = null;
            try
            {
                // Daytime: a night-window model (its PC may be off) is skipped in favour of the task's fallback, which is in its window.
                // If that attempt fails or hangs past 90 s, the whole fallback chain gets another 3 minutes.
                AiCompletion c;
                var nowModel = await _router.ResolveAsync(f.Key, requireAvailableNow: true);
                try
                {
                    if (nowModel == null) throw new InvalidOperationException("No model in its window");
                    using var first = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                    c = await _router.CompleteAsync(nowModel, system, prompt, 400, 0.3f, first.Token);
                }
                catch (Exception ex)
                {
                    _log.LogInformation("AI insight {Key}: {Model} did not answer ({Msg}); trying the fallback chain", f.Key, nowModel?.Name, ex.Message);
                    using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                    c = await _router.CompleteWithFallbackAsync(f.Key, system, prompt, cts.Token);
                }
                var text = c.Text.Trim().Trim('"');
                if (text.Length > 600) text = text[..600] + "…";
                promptTokens = c.PromptTokens; completionTokens = c.CompletionTokens;
                result = new AiText(text, c.Model.Name, DateTime.UtcNow, false, null);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "AI insight {Key}: no model could word it", f.Key);
                result = new AiText(null, null, DateTime.UtcNow, false, "The AI model is not reachable right now; the numbers are still current.");
            }
            await RecordJobAsync(f, started, prompt, result, promptTokens, completionTokens);
            return result;
        }

        private static (string system, string prompt) WidgetPrompt(AiInsightFeature f, AiInsightData.Snapshot d)
        {
            var system = "You are Welly, the operations assistant on a South African logistics and medical-supplies company's intranet. " +
                         "Reply in plain text only: no markdown, no lists, no headings. At most 3 short sentences (under 70 words). " +
                         "Only use the numbers given; never invent names, numbers or causes. Use British spelling.";
            var ask = f.Key switch
            {
                AiInsightCatalog.HandoffBrief => "These are today's hand-off problems between departments; each item says which department hands work to which (A → B). Say which one a manager should look at first and why, then the next one, naming the department that must act. Mention every item.",
                AiInsightCatalog.OverduePlan => "These customers have invoices past the 14-day delivery deadline that are on no trip sheet, ranked by value and age. Suggest which to put on the next trip sheets first, grouping customers in the same city where it helps.",
                AiInsightCatalog.ShadowRepeats => "These are tasks people were recorded repeating by hand. Pick the one most worth automating first and say in one sentence what the automation would do. Prefer tasks seen often, by several people, with many steps.",
                _ => "Summarise this for a manager."
            };
            // Plain labelled lines, not JSON keys: small local models otherwise invent things like "the pod department".
            var sb = new StringBuilder().AppendLine(ask).AppendLine().AppendLine($"Headline: {d.Count} — {d.Summary}").AppendLine("Items:");
            foreach (var r in d.Rows) sb.AppendLine($"- {r.Title}{(string.IsNullOrWhiteSpace(r.Detail) ? "" : $" ({r.Detail})")}{(r.Since is { } s ? $", oldest {(int)(DateTime.UtcNow - s).TotalDays} days" : "")}{(r.Amount is { } a && a > 0 ? $", R{a:0}" : "")}");
            if (d.Facts["list"] is JsonNode list) sb.AppendLine().AppendLine("Detail:").AppendLine(list.ToString());
            var prompt = sb.ToString();
            return (system, prompt.Length > 6000 ? prompt[..6000] : prompt);
        }

        /// <summary>Recorded as a finished AI job (never "running": the AI job runner pauses its whole queue while one is running).</summary>
        private async Task RecordJobAsync(AiInsightFeature f, DateTime started, string prompt, AiText r, int? pt, int? ctk)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db.AiJobs.Add(new AiJob
                {
                    TaskKey = f.Key, Title = f.Question, Status = r.Error == null ? AiJobStatus.Done : AiJobStatus.Failed, When = "now",
                    Prompt = prompt.Length > 4000 ? prompt[..4000] : prompt, ResultText = r.Text, Summary = r.Text is { } t ? (t.Length > 300 ? t[..300] : t) : null,
                    Error = r.Error, Source = "widget", RanOnModelName = r.Model, Attempts = 1, PromptTokens = pt, CompletionTokens = ctk,
                    CreatedAt = started, StartedAt = started, FinishedAt = DateTime.UtcNow, DurationMs = (int)Math.Min(int.MaxValue, (DateTime.UtcNow - started).TotalMilliseconds),
                    EntityType = "ai_insight", EntityKey = f.Slug, Acknowledged = true
                });
                await db.SaveChangesAsync();
            }
            catch (Exception ex) { _log.LogWarning(ex, "Could not record AI insight {Key} in AI jobs", f.Key); }
        }

        // ── The four AI flows (disabled until an admin switches them on) ──────────────────────

        private static FlowDefinition Flow(AiInsightFeature f, string dailyAt, string? weekday, string titleTemplate, string prompt, object[] fields, object task) => new()
        {
            Name = f.FlowName!, Description = f.Description + " Model: Admin settings › AI models & tasks › " + f.Title + ".",
            Category = "AI", Level = 2, TriggerType = FlowTriggerType.Schedule, IsTemplate = false, IsEnabled = false,
            StartPermissions = "role:Admin,role:Super Admin",
            LastScheduledRunAt = DateTime.UtcNow,
            TriggerJson = J(new
            {
                dataSource = "ai_insight",
                @params = weekday == null ? new Dictionary<string, string> { ["feature"] = f.Key } : new Dictionary<string, string> { ["feature"] = f.Key, ["weekday"] = weekday },
                dailyAt, weekdaysOnly = weekday == null, dedupeByEntity = true, titleTemplate
            }),
            InputsJson = "[]",
            GraphJson = J(new
            {
                startStepId = "ai",
                steps = new object[]
                {
                    new { id = "ai", type = "ai_analyze", name = "Welly reads the numbers", nextStepId = "task", x = 80, y = 60,
                          config = new { outputKey = "ai", taskKey = f.Key, prompt, fields } },
                    new { id = "task", type = "task", name = "Someone acts on it", nextStepId = "done", x = 80, y = 200, config = task },
                    new { id = "done", type = "end", name = "Handled", x = 80, y = 340, config = new { outcome = "handled" } }
                }
            })
        };

        private static readonly object[] OutcomeForm = { new { key = "outcome", label = "Outcome", type = "select", options = new[] { "done", "partly_done", "not_useful" }, required = true } };

        public static List<FlowDefinition> Flows()
        {
            var c = AiInsightCatalog.All.ToDictionary(f => f.Key);
            return new()
            {
                Flow(c[AiInsightCatalog.DispatchNudge], "07:00", null, "Stuck dispatch · {{entity.loads}} loads · {{entity.checkedOn}}",
                    "These loads have been on a trip sheet for 2 or more days without an approved dispatch, so their stock has not left the warehouse. Group them by warehouse, say which warehouse to start with and the most likely hold-up from the data (status, age, missing driver). Only use the data given.",
                    new object[]
                    {
                        new { key = "summary", description = "two sentences for the Stock team: how many loads, which warehouse first" },
                        new { key = "byWarehouse", description = "one line per warehouse: warehouse, number of loads, oldest load number" },
                        new { key = "priority", description = "Low, Normal, High or Urgent (Urgent if any load is over 7 days)" }
                    },
                    new
                    {
                        title = "Approve or clear {{entity.loads}} stuck dispatches",
                        description = "{{ai.summary}}\n\n{{ai.byWarehouse}}\n\nAll loads:\n{{entity.list}}\n\nApprove the dispatch in Stock management, or take the invoice off the load if it is not going.",
                        assignTo = new { departmentName = "Stock" }, priority = "{{ai.priority}}", dueInHours = 8, form = OutcomeForm
                    }),
                Flow(c[AiInsightCatalog.PodChase], "05:00", null, "POD chase list · {{entity.invoices}} invoices · {{entity.checkedOn}}",
                    "These invoices were delivered in the last 30 days but no POD is on file, so Debtors cannot prove delivery. Rank the customers to chase first (value and age), say which drivers to ask, and write one short, friendly WhatsApp-style message a controller can send each driver. Only use the data given.",
                    new object[]
                    {
                        new { key = "summary", description = "two sentences: how many invoices, value, who to chase first" },
                        new { key = "chaseList", description = "up to 8 lines: customer, invoices, value, why first" },
                        new { key = "driverMessage", description = "a short message to a driver asking for the missing PODs (use {driver} where the name goes)" },
                        new { key = "priority", description = "Low, Normal, High or Urgent" }
                    },
                    new
                    {
                        title = "Chase {{entity.invoices}} missing PODs",
                        description = "{{ai.summary}}\n\nChase first:\n{{ai.chaseList}}\n\nMessage for drivers:\n{{ai.driverMessage}}\n\nBy driver:\n{{entity.byDriver}}\n\nBy customer:\n{{entity.list}}",
                        assignTo = new { departmentName = "Logistics" }, priority = "{{ai.priority}}", dueInHours = 24, form = OutcomeForm
                    }),
                Flow(c[AiInsightCatalog.PodTypos], "05:30", null, "POD numbers not in Sage · {{entity.numbers}} · {{entity.checkedOn}}",
                    "PODs were tagged with invoice numbers that no imported Sage invoice has. For each line, rules found imported invoices that look close. Decide for each whether the POD number is most likely a typo for one of the close numbers (say which) or genuinely not imported yet. Also say whether the Sage import looks behind (newestImport date).",
                    new object[]
                    {
                        new { key = "summary", description = "two sentences: how many look like typos, whether the import looks behind" },
                        new { key = "likelyTypos", description = "one line each: POD number -> probable invoice number, and why" },
                        new { key = "notImported", description = "numbers that look genuine but not imported yet" }
                    },
                    new
                    {
                        title = "Check {{entity.withNearMatch}} POD invoice numbers that look like typos",
                        description = "{{ai.summary}}\n\nLikely typos:\n{{ai.likelyTypos}}\n\nProbably not imported yet:\n{{ai.notImported}}\n\nRules found (POD number → close imported invoices):\n{{entity.list}}\n\nFix the number on the POD in Logistics › PODs; it links to the invoice straight away.",
                        assignTo = new { departmentName = "Finance" }, priority = "Normal", dueInHours = 48, form = OutcomeForm
                    }),
                Flow(c[AiInsightCatalog.ShadowProposals], "04:00", "Monday", "Automation proposals · {{entity.checkedOn}}",
                    "Shadow recorded people repeating these tasks by hand on the intranet. Pick the three most worth automating (seen often, by several people, many steps, not already a flow). For each, outline the automation as a flow: trigger, 3-5 steps, who approves, and what it saves. Only use the data given.",
                    new object[]
                    {
                        new { key = "summary", description = "two sentences: the one to automate first and why" },
                        new { key = "proposals", description = "three proposals, each: task, trigger, steps, who approves, what it saves" }
                    },
                    new
                    {
                        title = "Review this week's automation proposals from Shadow",
                        description = "{{ai.summary}}\n\n{{ai.proposals}}\n\nWhat Shadow saw:\n{{entity.list}}\n\nBuild the useful ones on the Flows page; mark not useful otherwise.",
                        assignTo = new { role = "Admin" }, priority = "Normal", dueInHours = 72, form = OutcomeForm
                    }),
            };
        }
    }

    /// <summary>Seeds the AI insights once at start-up (after the database is up). Failures only log.</summary>
    public sealed class AiInsightsSeeder : BackgroundService
    {
        private readonly IAiInsightsService _svc;
        private readonly ILogger<AiInsightsSeeder> _log;
        public AiInsightsSeeder(IAiInsightsService svc, ILogger<AiInsightsSeeder> log) { _svc = svc; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            for (var attempt = 0; attempt < 5 && !stoppingToken.IsCancellationRequested; attempt++)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(attempt == 0 ? 40 : 120), stoppingToken); await _svc.EnsureSetupAsync(stoppingToken); return; }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { _log.LogWarning(ex, "AI insights setup failed (attempt {N})", attempt + 1); }
            }
        }
    }
}
