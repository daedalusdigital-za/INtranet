using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;

namespace ProjectTracker.API.Controllers
{
    /// <summary>
    /// Cortex Live, Phase 4 "Follow a record": one real Sage invoice traced across the map, step by step, from the
    /// records each hand-off leaves (import → load → dispatch → POD → delivered → Finance). Steps that have not happened
    /// yet come back as "waiting", so the map shows where the invoice is stuck rather than inventing the rest.
    /// Each step names the hand-off it travels (from, to and a phrase of its label, as in CortexGraphBuilder.Handoffs).
    /// </summary>
    [ApiController]
    [Route("api/cortex/trace")]
    [Authorize(Roles = "Super Admin,Admin")]
    public class CortexTraceController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly ILogger<CortexTraceController> _log;
        public CortexTraceController(ApplicationDbContext db, ILogger<CortexTraceController> log) { _db = db; _log = log; }

        /// <summary>Invoices to follow: the most recent ones on a load (or matching <paramref name="q"/>), newest first.</summary>
        [HttpGet("invoices")]
        public async Task<IActionResult> Invoices([FromQuery] string? q, CancellationToken ct)
        {
            var rows = _db.ImportedInvoices.AsNoTracking().Where(i => i.TransactionType == "IN");
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                rows = rows.Where(i => i.TransactionNumber.Contains(term) || i.CustomerName.Contains(term));
            }
            else rows = rows.Where(i => i.LoadId != null);
            var list = await rows
                .GroupBy(i => i.TransactionNumber)
                .Select(g => new { number = g.Key, customer = g.Max(x => x.CustomerName), importedAt = g.Min(x => x.ImportedAt), status = g.Max(x => x.Status), onLoad = g.Max(x => x.LoadId) != null, company = g.Max(x => x.SourceCompany) })
                .OrderByDescending(x => x.importedAt).Take(12).ToListAsync(ct);
            return Ok(list);
        }

        /// <summary>The trail of one invoice (Sage transaction number).</summary>
        [HttpGet("invoice/{number}")]
        public async Task<IActionResult> Invoice(string number, CancellationToken ct)
        {
            var lines = await _db.ImportedInvoices.AsNoTracking().Where(i => i.TransactionNumber == number).ToListAsync(ct);
            if (lines.Count == 0) return NotFound(new { message = $"No imported invoice {number}." });
            var first = lines.OrderBy(l => l.ImportedAt).First();
            var loadId = lines.Select(l => l.LoadId).FirstOrDefault(x => x != null);
            var userIds = lines.Select(l => l.ImportedByUserId).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
            var users = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.UserId)).Select(u => new { u.UserId, Name = u.Name + " " + u.Surname }).ToListAsync(ct);
            var steps = new List<object>();
            void Step(string from, string to, string match, string title, string detail, DateTime? at, string? who, string state)
                => steps.Add(new { from, to, match, title, detail, at = at == null ? (DateTime?)null : DateTime.SpecifyKind(at.Value, DateTimeKind.Utc), who, state }); // stored as UTC

            var importer = users.FirstOrDefault(u => u.UserId == first.ImportedByUserId)?.Name;
            Step("src-sage", "sales", "Sales report import", "Imported from the Sage sales report",
                $"{lines.Count} line{(lines.Count == 1 ? "" : "s")} for {first.CustomerName}{(lines.Sum(l => l.SalesAmount) is var amt && amt > 0 ? $", R {amt:N2}" : "")}{(first.SourceCompany != null ? $" ({first.SourceCompany})" : "")}.",
                first.ImportedAt, importer, "done");

            var load = loadId == null ? null : await _db.Loads.AsNoTracking().Where(l => l.Id == loadId).Select(l => new { l.Id, l.LoadNumber, l.CreatedAt, l.Status, l.ActualDeliveryDate, l.RequestedBy }).FirstOrDefaultAsync(ct);
            if (load == null)
            {
                Step("sales", "logistics", "trip sheet", "Waiting to be put on a trip sheet", "No load yet: someone in Logistics (or Welly) must pick it into a trip sheet.", null, null, "waiting");
            }
            else
            {
                Step("sales", "logistics", "trip sheet", $"Put on load {load.LoadNumber}", $"The invoice was picked into a trip sheet; the load is now {load.Status}.", load.CreatedAt, load.RequestedBy, "done");

                var dispatch = await _db.WarehouseStockMovements.AsNoTracking()
                    .Where(m => m.LoadId == load.Id && m.MovementType == "Dispatch" && m.Status == "Approved" && m.ReversedByMovementId == null)
                    .GroupBy(m => m.LoadId).Select(g => new { At = g.Min(m => m.CreatedAt), Lines = g.Count(), By = g.Max(m => m.CreatedBy) }).FirstOrDefaultAsync(ct);
                if (dispatch == null) Step("logistics", "stock", "Approve dispatch", "Waiting for dispatch approval", "Stock has not left the warehouse for this load yet.", null, null, "waiting");
                else Step("logistics", "stock", "Approve dispatch", "Dispatch approved", $"The stock ledger deducted {dispatch.Lines} line{(dispatch.Lines == 1 ? "" : "s")} for the load.", dispatch.At, dispatch.By, "done");
            }

            var pod = await _db.PodDocumentInvoiceLinks.AsNoTracking().Where(l => l.InvoiceNumber == number)
                .Select(l => new { l.PodDocument!.PodNumber, l.PodDocument.CreatedAt, l.PodDocument.DriverName, l.PodDocument.DeliveryDate })
                .OrderBy(p => p.CreatedAt).FirstOrDefaultAsync(ct);
            if (pod == null && load != null)
                pod = await _db.PodDocuments.AsNoTracking().Where(p => p.LoadId == load.Id)
                    .Select(p => new { p.PodNumber, p.CreatedAt, p.DriverName, p.DeliveryDate }).OrderBy(p => p.CreatedAt).FirstOrDefaultAsync(ct);
            var delivered = lines.Any(l => l.Status == "Delivered");
            if (pod == null)
            {
                Step("logistics", "sales", "POD", delivered ? "Delivered, but no POD on file" : "Waiting for proof of delivery",
                    delivered ? "The invoice is marked Delivered without a POD linked to it." : "No POD is linked to this invoice yet.", null, null, delivered ? "missing" : "waiting");
            }
            else
            {
                Step("logistics", "sales", "POD", delivered ? "POD captured; invoice marked Delivered" : "POD captured",
                    $"POD {pod.PodNumber ?? "(no number)"}, delivered {pod.DeliveryDate:d MMM yyyy}{(string.IsNullOrWhiteSpace(pod.DriverName) ? "" : $" by {pod.DriverName}")}.", pod.CreatedAt, null, "done");
                Step("logistics", "finance", "POD arrives", "POD reaches Finance", "Debtors' POD-wait tasks are told the POD has arrived (pod.received).", pod.CreatedAt, null, "done");
            }

            return Ok(new
            {
                number, customer = first.CustomerName, company = first.SourceCompany, status = string.Join(", ", lines.Select(l => l.Status).Distinct()),
                amount = lines.Sum(l => l.SalesAmount), steps
            });
        }

        /// <summary>
        /// Welly insights (Phase 5): problems the map can point at, each counted from real records. No scores or
        /// confidence figures, only counts and examples. Each names the hand-off it sits on, and a question for Welly.
        /// </summary>
        [HttpGet("~/api/cortex/insights")]
        public async Task<IActionResult> Insights(CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var list = new List<object>();
            // one failing count must not hide the rest
            async Task Try(Func<Task> f) { try { await f(); } catch (Exception ex) { _log.LogWarning(ex, "Cortex insight count failed"); } }

            // 1. On a load for 2+ days, stock not dispatched yet.
            await Try(async () =>
            {
                var approvedLoads = _db.WarehouseStockMovements.Where(m => m.MovementType == "Dispatch" && m.Status == "Approved" && m.ReversedByMovementId == null && m.LoadId != null).Select(m => m.LoadId);
                var q = _db.ImportedInvoices.AsNoTracking()
                    .Where(i => i.TransactionType == "IN" && i.LoadId != null && i.Status != "Delivered" && i.Status != "Cancelled")
                    .Where(i => _db.Loads.Any(l => l.Id == i.LoadId && l.CreatedAt < now.AddDays(-2) && l.CreatedAt > now.AddDays(-60) && l.Status != "Cancelled" && l.Status != "Delivered"))
                    .Where(i => !approvedLoads.Contains(i.LoadId))
                    .Select(i => i.TransactionNumber).Distinct();
                var n = await q.CountAsync(ct);
                if (n > 0) list.Add(new
                {
                    id = "undispatched", tone = "warn", from = "logistics", to = "stock", match = "Approve dispatch", count = n,
                    title = $"{n:N0} invoice{(n == 1 ? "" : "s")} on a load for 2+ days without dispatch",
                    detail = "Loads from the last 60 days that are not delivered and have no approved dispatch, so stock has not left.",
                    examples = await q.OrderByDescending(x => x).Take(5).ToListAsync(ct),
                    question = $"{n} invoices have been on a trip sheet for more than 2 days without an approved dispatch. Which loads are they on and what is holding them up?"
                });
            });

            // 2. Delivered in the last 30 days, but no POD linked.
            await Try(async () =>
            {
                var podNumbers = _db.PodDocumentInvoiceLinks.Where(l => l.InvoiceNumber != null).Select(l => l.InvoiceNumber);
                var podLoads = _db.PodDocuments.Where(p => p.LoadId != null).Select(p => p.LoadId);
                var q = _db.ImportedInvoices.AsNoTracking()
                    .Where(i => i.TransactionType == "IN" && i.Status == "Delivered" && (i.LastDeliveryDate ?? i.UpdatedAt) > now.AddDays(-30))
                    .Where(i => !podNumbers.Contains(i.TransactionNumber) && (i.LoadId == null || !podLoads.Contains(i.LoadId)))
                    .Select(i => i.TransactionNumber).Distinct();
                var n = await q.CountAsync(ct);
                if (n > 0) list.Add(new
                {
                    id = "nopod", tone = "warn", from = "logistics", to = "sales", match = "POD", count = n,
                    title = $"{n:N0} delivered invoice{(n == 1 ? "" : "s")} with no POD on file",
                    detail = "Marked Delivered in the last 30 days, with no POD linked by invoice number or load. Debtors cannot prove delivery.",
                    examples = await q.OrderByDescending(x => x).Take(5).ToListAsync(ct),
                    question = $"{n} invoices were marked delivered in the last 30 days with no POD on file. Which customers and drivers are they for?"
                });
            });

            // 3. PODs tagged with invoice numbers that have not been imported.
            await Try(async () =>
            {
                var q = _db.PodDocumentInvoiceLinks.AsNoTracking().Where(l => l.InvoiceId == null && l.InvoiceNumber != null).Select(l => l.InvoiceNumber!).Distinct();
                var n = await q.CountAsync(ct);
                if (n > 0) list.Add(new
                {
                    id = "podwaiting", tone = "info", from = "src-sage", to = "sales", match = "Sales report import", count = n,
                    title = $"{n:N0} POD invoice number{(n == 1 ? "" : "s")} not imported from Sage yet",
                    detail = "PODs were tagged with these numbers, but the Sage sales report has not brought the invoices in. They link once imported.",
                    examples = await q.OrderByDescending(x => x).Take(5).ToListAsync(ct),
                    question = $"{n} invoice numbers on PODs have not been imported from Sage yet. Are these typos, or is the Sage import behind?"
                });
            });

            // 4. Past the 14-day delivery deadline and still not on a load.
            await Try(async () =>
            {
                var q = _db.ImportedInvoices.AsNoTracking()
                    .Where(i => i.TransactionType == "IN" && i.LoadId == null && i.Status == "Pending" && i.DeliveryDeadline != null && i.DeliveryDeadline < now && i.ImportedAt > now.AddDays(-90))
                    .Select(i => i.TransactionNumber).Distinct();
                var n = await q.CountAsync(ct);
                if (n > 0) list.Add(new
                {
                    id = "overdue", tone = "warn", from = "sales", to = "logistics", match = "trip sheet", count = n,
                    title = $"{n:N0} invoice{(n == 1 ? "" : "s")} past the 14-day deadline, not on a load",
                    detail = "Imported in the last 90 days, still Pending, and past their delivery deadline with no trip sheet.",
                    examples = await q.OrderBy(x => x).Take(5).ToListAsync(ct),
                    question = $"{n} invoices are past their 14-day delivery deadline and not on any load. Which customers are waiting longest?"
                });
            });

            return Ok(new { generatedAt = now, insights = list });
        }
    }
}
