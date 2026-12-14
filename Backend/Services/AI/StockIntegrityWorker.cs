using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.AI;
using ProjectTracker.API.Services.Flows;
using ProjectTracker.API.Services.Logistics;

namespace ProjectTracker.API.Services.AI
{
    // ─── Stock data integrity check (nightly, 00:20–01:00, every day, after the trip sheet check) ──────────────────
    /// <summary>
    /// Every night the rules below go over what carries from trip sheets into the stock ledger and the ledger itself,
    /// and Claude (Gemma when Claude is off) writes the findings up for the stock controllers. Safe fixes are done by
    /// Welly (a line pointing at the wrong stock item on a load whose stock has not come off yet is re-pointed to the
    /// item its product code names); anything that moves a quantity is prepared for a person.
    ///
    /// Checks: (1) line linked to a stock item other than the one its product code names (the sibling bug behind
    /// RF-001260/1271/1294/1298/1322/1334/1346); (2) deducted more than the load carries, or items deducted that are not
    /// on the load; (3) delivered after the stock count, linked, but never deducted; (4) trip sheets deduct more of an
    /// invoice + item than Sales invoiced; (5) cached on-hand differs from the last ledger balance; (6) negative on-hand;
    /// (7) lines linked to placeholder (DESC-/DE-) items or merged multi-product lines linked to a single item;
    /// (8) the same stock code on more than one item without a company to tell them apart.
    /// </summary>
    public sealed class StockIntegrityWorker : IAiWorker
    {
        public const string Key = "logistics.stock_integrity";
        private const int LookbackDays = 90;

        public AiWorkerInfo Info { get; } = new(Key, "stock-integrity", "Stock data integrity check: trip sheets vs dispatch vs ledger", "Logistics", "stock",
            "Stock controller (reconciling trip sheets, dispatches and the ledger by hand)",
            "Dec 2026: an edit rebuild carried stock links by invoice + quantity and sent 16 lines to sibling items; 7 dispatches deducted the wrong product and nobody saw it until a stock query. 24 invoice + item pairs had more on trip sheets than in Sales.",
            "Every night between 00:20 and 01:00, after the trip sheet check, runs eight rule checks over the last 90 days of trip sheets, dispatches and the stock ledger (wrong-item links, over-deductions, delivered-not-deducted, sheet > Sales, cached on-hand vs ledger, negative stock, placeholder/merged links, duplicate codes). Lines on loads not yet deducted that point at the wrong item are re-pointed by Welly to the item their code names. Claude writes the night's findings for the stock controllers; anything that moves a quantity is prepared for approval.",
            "Does it + prepares", "Daily 00:20–01:00", M.Claude, M.Gemma);

        public bool IsDue(DateTime now, DateTime? last) =>
            now.Hour == 0 && now.Minute >= 20 && (last == null || last.Value.Date < now.Date);

        private sealed record Issue(string Check, string Severity, string Text, int? LoadId = null, string? LoadNumber = null, int? CommodityId = null);

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var ct = run.Ct;
            var since = DateTime.UtcNow.AddDays(-LookbackDays);
            var issues = new List<Issue>();
            var fixedLines = new List<string>();

            // ── Load the working set once ────────────────────────────────────────────────────────────────────────
            var loads = await db.Loads.AsNoTracking()
                .Where(l => l.CreatedAt >= since && l.Status != "Cancelled" && l.LoadType != Controllers.Logistics.InternalMovementsController.LoadTypeInternal)
                .Select(l => new { l.Id, l.LoadNumber, l.Status, l.WarehouseId, l.ActualPickupDate, l.ScheduledPickupDate, l.ActualDeliveryDate, l.ScheduledDeliveryDate, l.CreatedAt })
                .ToListAsync(ct);
            var loadIds = loads.Select(l => l.Id).ToList();
            var loadById = loads.ToDictionary(l => l.Id);
            run.Items = loads.Count;

            var lines = await db.StopCommodities.AsNoTracking()
                .Where(c => loadIds.Contains(c.LoadStop.LoadId))
                .Select(c => new { c.Id, LoadId = c.LoadStop.LoadId, c.CommodityId, c.ProductCode, c.Comment, c.InvoiceNumber, c.Quantity })
                .ToListAsync(ct);

            var dispatches = await db.WarehouseStockMovements.AsNoTracking()
                .Where(m => m.LoadId != null && loadIds.Contains(m.LoadId.Value) && m.MovementType == "Dispatch" && m.Status == "Approved" && m.ReversedByMovementId == null && m.Quantity != 0)
                .Select(m => new { LoadId = m.LoadId!.Value, m.CommodityId, m.WarehouseId, m.Quantity })
                .ToListAsync(ct);
            var deductedLoads = dispatches.Select(d => d.LoadId).ToHashSet();
            // Zero-quantity approved Dispatch rows are the 30 Nov baseline markers: the load counts as "in the count".
            var markerLoads = (await db.WarehouseStockMovements.AsNoTracking()
                .Where(m => m.LoadId != null && loadIds.Contains(m.LoadId.Value) && m.MovementType == "Dispatch" && m.Status == "Approved" && m.ReversedByMovementId == null && m.Quantity == 0)
                .Select(m => m.LoadId!.Value).Distinct().ToListAsync(ct)).ToHashSet();

            var commodities = await db.Commodities.AsNoTracking().Select(c => new { c.Id, c.Code, c.Name, c.Category }).ToListAsync(ct);
            var comById = commodities.ToDictionary(c => c.Id);
            string ItemName(int? id) => id != null && comById.TryGetValue(id.Value, out var c) ? $"{c.Code} {c.Name}".Trim() : $"item #{id}";

            var invoiceNos = lines.Select(l => (l.InvoiceNumber ?? "").Trim()).Where(s => s.Length > 0).Distinct().ToList();
            var sales = await db.ImportedInvoices.AsNoTracking()
                .Where(i => invoiceNos.Contains(i.TransactionNumber) && i.ProductCode != "IMP" && i.Status != "Cancelled"
                            && (i.SourceSystem == null || !i.SourceSystem.StartsWith("TripSheet")))
                .Select(i => new { i.TransactionNumber, i.ProductCode, i.Quantity, i.SourceCompany })
                .ToListAsync(ct);
            var companyByInvoice = sales.GroupBy(s => s.TransactionNumber.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(s => s.SourceCompany).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)), StringComparer.OrdinalIgnoreCase);

            var codeMap = await CommodityCodeMatcher.BuildAsync(db, lines.Select(l => l.ProductCode).Concat(sales.Select(s => s.ProductCode)));

            // ── 1. Line linked to a different item than its product code names ────────────────────────────────────
            var wrongLinks = new List<(int LineId, int LoadId, int From, int To, string Code)>();
            foreach (var l in lines.Where(l => l.CommodityId != null && !string.IsNullOrWhiteSpace(l.ProductCode)))
            {
                companyByInvoice.TryGetValue((l.InvoiceNumber ?? "").Trim(), out var company);
                var byCode = CommodityCodeMatcher.Match(codeMap, l.ProductCode, company);
                if (byCode == null || byCode == l.CommodityId) continue;
                wrongLinks.Add((l.Id, l.LoadId, l.CommodityId!.Value, byCode.Value, l.ProductCode!));
            }
            if (wrongLinks.Count > 0)
            {
                var fixIds = wrongLinks.Where(w => !deductedLoads.Contains(w.LoadId)).Select(w => w.LineId).ToList();
                var toFix = fixIds.Count == 0 ? new() : await db.StopCommodities.Where(c => fixIds.Contains(c.Id)).ToListAsync(ct);
                foreach (var w in wrongLinks)
                {
                    var load = loadById[w.LoadId];
                    var desc = $"{load.LoadNumber} {w.Code}: linked to {ItemName(w.From)}, code names {ItemName(w.To)}";
                    var row = toFix.FirstOrDefault(c => c.Id == w.LineId);
                    if (row != null)
                    {
                        row.CommodityId = w.To;
                        fixedLines.Add(desc);
                        db.AuditLogs.Add(new Models.AuditLog
                        {
                            UserName = "Welly", Action = "StockLinkCorrected", Category = "stock", EntityType = "StopCommodity", EntityId = w.LineId,
                            Description = $"Nightly stock integrity check re-pointed a trip sheet line to the item its code names: {desc}", Severity = "info", CreatedAt = DateTime.UtcNow
                        });
                    }
                    else issues.Add(new Issue("wrong-item link", "mismatch", desc + " — stock already deducted against the wrong item; needs a reversal + re-dispatch", w.LoadId, load.LoadNumber, w.From));
                }
                if (toFix.Count > 0) await db.SaveChangesAsync(ct);
            }

            // ── 2. Deducted ≠ what the load carries ──────────────────────────────────────────────────────────────
            var linesByLoad = lines.GroupBy(l => l.LoadId).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var grp in dispatches.GroupBy(d => d.LoadId))
            {
                var load = loadById[grp.Key];
                var carried = (linesByLoad.GetValueOrDefault(grp.Key) ?? new()).Where(l => l.CommodityId != null && l.Quantity > 0)
                    .GroupBy(l => l.CommodityId!.Value).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
                foreach (var d in grp.GroupBy(x => x.CommodityId).Select(g => new { CommodityId = g.Key, Qty = -g.Sum(x => x.Quantity) }))
                {
                    if (!carried.TryGetValue(d.CommodityId, out var planned))
                        issues.Add(new Issue("deducted not on load", "mismatch", $"{load.LoadNumber}: {d.Qty:0.##} × {ItemName(d.CommodityId)} deducted but no line on the sheet carries that item", load.Id, load.LoadNumber, d.CommodityId));
                    else if (d.Qty > planned + 0.001m)
                        issues.Add(new Issue("over-deducted", "mismatch", $"{load.LoadNumber}: {d.Qty:0.##} × {ItemName(d.CommodityId)} deducted, sheet carries {planned:0.##}", load.Id, load.LoadNumber, d.CommodityId));
                }
            }

            // ── 3. Delivered after the count, linked, never deducted ─────────────────────────────────────────────
            var inventory = await db.WarehouseInventory.AsNoTracking()
                .Select(i => new { i.WarehouseId, i.CommodityId, i.QuantityOnHand, i.LastCountDate }).ToListAsync(ct);
            var countDate = inventory.Where(i => i.LastCountDate != null).ToDictionary(i => (i.WarehouseId, i.CommodityId), i => i.LastCountDate!.Value);
            var notDeducted = new List<string>();
            foreach (var load in loads.Where(l => l.Status == "Delivered" && l.WarehouseId != null && !deductedLoads.Contains(l.Id) && !markerLoads.Contains(l.Id)))
            {
                var ls = linesByLoad.GetValueOrDefault(load.Id);
                if (ls == null || ls.All(l => l.CommodityId == null || l.Quantity <= 0)) continue;
                var left = load.ActualPickupDate ?? load.ScheduledPickupDate ?? load.ActualDeliveryDate ?? load.ScheduledDeliveryDate ?? load.CreatedAt;
                var afterCount = ls.Where(l => l.CommodityId != null && l.Quantity > 0)
                    .Any(l => !countDate.TryGetValue((load.WarehouseId!.Value, l.CommodityId!.Value), out var cd) || left >= cd);
                if (afterCount) notDeducted.Add(load.LoadNumber);
            }
            if (notDeducted.Count > 0)
                issues.Add(new Issue("delivered, not deducted", "warning", $"{notDeducted.Count} delivered load(s) after the stock count with linked lines but no dispatch approved: {string.Join(", ", notDeducted.Take(12))}{(notDeducted.Count > 12 ? "…" : "")}"));

            // ── 4. Trip sheets carry more of an invoice + item than Sales invoiced ───────────────────────────────
            var salesByKey = new Dictionary<(string Inv, int Item), decimal>();
            foreach (var s in sales)
            {
                var id = CommodityCodeMatcher.Match(codeMap, s.ProductCode, s.SourceCompany);
                if (id == null) continue;
                var k = (s.TransactionNumber.Trim().ToUpperInvariant(), id.Value);
                salesByKey[k] = salesByKey.GetValueOrDefault(k) + s.Quantity;
            }
            var sheetByKey = lines.Where(l => l.CommodityId != null && !string.IsNullOrWhiteSpace(l.InvoiceNumber))
                .GroupBy(l => (l.InvoiceNumber!.Trim().ToUpperInvariant(), l.CommodityId!.Value))
                .ToDictionary(g => g.Key, g => new { Qty = g.Sum(l => l.Quantity), Loads = g.Select(l => l.LoadId).Distinct().ToList() });
            foreach (var kv in sheetByKey)
            {
                if (!salesByKey.TryGetValue(kv.Key, out var salesQty)) continue;   // item not on that invoice at all is check 1's job
                if (kv.Value.Qty > salesQty + 0.001m)
                    issues.Add(new Issue("sheet > Sales", kv.Value.Loads.Count > 1 ? "mismatch" : "warning",
                        $"{kv.Key.Item1} {ItemName(kv.Key.Item2)}: trip sheets carry {kv.Value.Qty:0.##}, Sales invoiced {salesQty:0.##} (on {string.Join(", ", kv.Value.Loads.Select(id => loadById[id].LoadNumber))})",
                        kv.Value.Loads[0], loadById[kv.Value.Loads[0]].LoadNumber, kv.Key.Item2));
            }

            // ── 5 + 6. Cached on-hand vs ledger, negative stock ──────────────────────────────────────────────────
            var warehouses = await db.Warehouses.AsNoTracking().Select(w => new { w.Id, w.Name }).ToDictionaryAsync(w => w.Id, w => w.Name, ct);
            var lastBalances = await db.WarehouseStockMovements.AsNoTracking()
                .Where(m => m.Status == "Approved" && m.BalanceAfter != null)
                .GroupBy(m => new { m.WarehouseId, m.CommodityId })
                .Select(g => new { g.Key.WarehouseId, g.Key.CommodityId, LastId = g.Max(m => m.Id) })
                .ToListAsync(ct);
            var lastIds = lastBalances.Select(b => b.LastId).ToList();
            var lastRows = await db.WarehouseStockMovements.AsNoTracking().Where(m => lastIds.Contains(m.Id))
                .ToDictionaryAsync(m => (m.WarehouseId, m.CommodityId), m => m.BalanceAfter!.Value, ct);
            foreach (var i in inventory)
            {
                if (lastRows.TryGetValue((i.WarehouseId, i.CommodityId), out var bal) && Math.Abs(bal - i.QuantityOnHand) > 0.001m)
                    issues.Add(new Issue("on-hand ≠ ledger", "mismatch", $"{warehouses.GetValueOrDefault(i.WarehouseId)} {ItemName(i.CommodityId)}: on hand {i.QuantityOnHand:0.##}, last ledger balance {bal:0.##}", CommodityId: i.CommodityId));
                if (i.QuantityOnHand < 0)
                    issues.Add(new Issue("negative stock", "warning", $"{warehouses.GetValueOrDefault(i.WarehouseId)} {ItemName(i.CommodityId)}: {i.QuantityOnHand:0.##} on hand — receive the stock or correct the count", CommodityId: i.CommodityId));
            }

            // ── 7. Placeholder / merged lines ────────────────────────────────────────────────────────────────────
            foreach (var l in lines.Where(l => l.CommodityId != null))
            {
                var c = comById.GetValueOrDefault(l.CommodityId!.Value);
                var load = loadById[l.LoadId];
                if (c != null && StopLineLinker.IsPlaceholder(c.Code, c.Name))
                    issues.Add(new Issue("placeholder item", "warning", $"{load.LoadNumber}: line \"{AiWorkerRun.Clip(l.Comment, 60)}\" is linked to placeholder item {ItemName(c.Id)}", load.Id, load.LoadNumber, c.Id));
                else if (StopLineLinker.SplitMerged(l.Comment) is { Count: > 1 } parts)
                    issues.Add(new Issue("merged line", "warning", $"{load.LoadNumber}: \"{AiWorkerRun.Clip(l.Comment, 60)}\" holds {parts.Count} products but deducts as one item ({ItemName(c?.Id)})", load.Id, load.LoadNumber, c?.Id));
            }

            // ── 8. Duplicate codes without a company ─────────────────────────────────────────────────────────────
            foreach (var g in commodities.Where(c => !string.IsNullOrWhiteSpace(c.Code)).GroupBy(c => CommodityCodeMatcher.Normalize(c.Code)).Where(g => g.Count() > 1))
            {
                var blank = g.Where(c => string.IsNullOrWhiteSpace(c.Category)).ToList();
                var dupCo = g.GroupBy(c => CommodityCodeMatcher.NormalizeCompany(c.Category)).Any(x => x.Count() > 1);
                if (blank.Count > 0 || dupCo)
                    issues.Add(new Issue("duplicate code", "warning", $"{g.Key}: {g.Count()} stock items share this code ({string.Join(" / ", g.Select(c => $"{c.Name} [{c.Category ?? "no company"}]"))}) — lines with this code cannot be matched safely"));
            }

            // ── Write-up ─────────────────────────────────────────────────────────────────────────────────────────
            var mismatches = issues.Count(i => i.Severity == "mismatch");
            var warnings = issues.Count - mismatches;
            var status = mismatches > 0 ? "mismatch" : warnings > 0 ? "warning" : "clean";
            run.Note = $"{loads.Count} loads checked · {fixedLines.Count} link(s) fixed · {mismatches} mismatch · {warnings} warning";

            var sb = new StringBuilder();
            sb.AppendLine($"Stock integrity check {AiSchedule.SastNow():yyyy-MM-dd}. {loads.Count} loads in the last {LookbackDays} days.");
            if (fixedLines.Count > 0) { sb.AppendLine($"Fixed by Welly ({fixedLines.Count} line(s) re-pointed, no stock had come off yet):"); foreach (var f in fixedLines) sb.AppendLine("- " + f); }
            foreach (var g in issues.GroupBy(i => i.Check)) { sb.AppendLine($"{g.Key} ({g.Count()}):"); foreach (var i in g.Take(25)) sb.AppendLine($"- [{i.Severity}] {i.Text}"); if (g.Count() > 25) sb.AppendLine($"- … and {g.Count() - 25} more"); }

            var evidence = new List<(string, string?, string?)>
            {
                ("Loads checked", loads.Count.ToString(), "/logistics"),
                ("Findings", $"{mismatches} mismatch · {warnings} warning · {fixedLines.Count} fixed", "/stock"),
            };
            var flows = run.Services.GetService<IFlowEventPublisher>();
            flows?.Publish("stock.integrity." + status, new JsonObject
            {
                ["date"] = AiSchedule.SastNow().ToString("yyyy-MM-dd"), ["loads"] = loads.Count, ["fixed"] = fixedLines.Count,
                ["mismatches"] = mismatches, ["warnings"] = warnings, ["summary"] = AiWorkerRun.Clip(sb.ToString(), 4000)
            }, "StockIntegrity", AiSchedule.SastNow().ToString("yyyyMMdd"));

            if (issues.Count == 0 && fixedLines.Count == 0) return;

            var text = await run.AskAsync(
                "You are reporting a nightly stock data-integrity check to the stock controllers. Write a short numbered list, worst first: what is wrong, which trip sheet or item, and the one action to take (reverse and re-dispatch, approve the dispatch, receive stock, re-link the line, split the line, give the duplicate item a company). Lines already fixed by Welly need one sentence only. Plain words, no made-up facts, under 220 words.",
                sb.ToString(), 600);

            var title = status == "clean" ? $"Stock check: {fixedLines.Count} link(s) fixed, nothing else found"
                : $"Stock check: {mismatches} mismatch, {warnings} to look at" + (fixedLines.Count > 0 ? $", {fixedLines.Count} fixed" : "");
            var summary = string.Join("; ", issues.OrderBy(i => i.Severity == "mismatch" ? 0 : 1).Take(3).Select(i => i.Text));
            var controllers = await db.Users.AsNoTracking()
                .Where(u => u.IsActive && (u.Role == "Admin" || u.Role == "Super Admin" || (u.Permissions != null && (u.Permissions.Contains(StockAccess.StockControllerPermission) || u.Permissions.Contains(StockAccess.DispatchApproverPermission)))))
                .Select(u => u.UserId).ToListAsync(ct);

            await run.ProposeAsync("stock:" + AiSchedule.SastNow().ToString("yyyyMMdd"), title, summary, text ?? sb.ToString(),
                "none", new { status, mismatches, warnings, fixedLines, issues = issues.Select(i => new { i.Check, i.Severity, i.Text, i.LoadId, i.CommodityId }) },
                status == "mismatch" ? 0.9 : 0.6, status == "clean" ? AiProposalStatus.Done : AiProposalStatus.Pending, evidence, "/stock", null, quietDays: 1);

            var notifier = run.Services.GetService<INotificationBroadcaster>();
            if (notifier != null && controllers.Count > 0 && status != "clean")
                await notifier.NotifyUsersAsync(controllers, new NotificationPayload
                {
                    Type = status == "mismatch" ? "warning" : "info",
                    Title = $"Stock integrity: {title}",
                    Body = AiWorkerRun.Clip(summary, 200) ?? "",
                    Url = "/stock"
                });
        }
    }
}
