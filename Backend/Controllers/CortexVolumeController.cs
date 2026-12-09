using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;

namespace ProjectTracker.API.Controllers
{
    /// <summary>
    /// Cortex Live, Phase 3: how much work passes through each module-level hand-off, counted from the records the
    /// hand-off itself writes (an imported invoice, a POD, a stock movement…). Each count names its table and unit, so
    /// the map never shows a figure it cannot explain. Hand-offs that leave no record of their own are left out and
    /// show as "not measured". Counts are cached for 45 seconds; the page polls about once a minute.
    /// </summary>
    [ApiController]
    [Route("api/cortex/volume")]
    [Authorize(Roles = "Super Admin,Admin")]
    public class CortexVolumeController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static (DateTime At, object Body)? _cache;
        private const int LiveMinutes = 15;

        public CortexVolumeController(ApplicationDbContext db) { _db = db; }

        /// <summary>One measured hand-off: which hand-off (from, to and a phrase of its label), what is counted, and how.</summary>
        private sealed record Measure(string From, string To, string Match, string Unit, string Source, Func<ApplicationDbContext, IQueryable<DateTime>> Times, bool DateOnly = false);

        // Keep in step with CortexGraphBuilder.Handoffs (from, to and label).
        private static readonly Measure[] Measures =
        {
            new("src-sage", "sales", "Sales report import", "invoices imported", "ImportedInvoices.ImportedAt", db => db.ImportedInvoices.Select(x => x.ImportedAt)),
            new("src-sage", "stock", "SOH import", "stock lines adjusted", "WarehouseStockMovements (stock-on-hand import)", db => db.WarehouseStockMovements.Where(x => x.Reason == "Stock-on-hand import").Select(x => x.CreatedAt)),
            new("src-portal", "logistics", "Client booking", "bookings", "ClientBookings.CreatedAt", db => db.ClientBookings.Select(x => x.CreatedAt)),
            new("src-cartrack", "logistics", "incident monitor", "incidents logged", "LogisticsIncidents.IncidentDate", db => db.LogisticsIncidents.Select(x => x.IncidentDate)),
            new("src-fuel", "logistics", "Fuel transactions", "fuel transactions synced", "TfnTransactions.CreatedAt", db => db.TfnTransactions.Select(x => x.CreatedAt)),
            new("src-clock", "hr", "Clock-ins", "attendance days recorded", "AttendanceRecords.Date", db => db.AttendanceRecords.Where(x => x.Date != null).Select(x => x.Date!.Value), DateOnly: true),
            new("sales", "logistics", "trip sheet", "loads created", "Loads.CreatedAt", db => db.Loads.Select(x => x.CreatedAt)),
            new("logistics", "stock", "Approve dispatch", "dispatch lines posted", "WarehouseStockMovements (Dispatch)", db => db.WarehouseStockMovements.Where(x => x.MovementType == "Dispatch" && x.Status == "Approved").Select(x => x.CreatedAt)),
            new("logistics", "sales", "POD", "PODs captured", "PodDocuments.CreatedAt", db => db.PodDocuments.Select(x => x.CreatedAt)),
            new("logistics", "finance", "Requisition", "requisitions raised", "Requisitions.CreatedAt", db => db.Requisitions.Select(x => x.CreatedAt)),
            new("logistics", "finance", "POD arrives", "PODs captured", "PodDocuments.CreatedAt", db => db.PodDocuments.Select(x => x.CreatedAt)),
            new("books", "finance", "Supplier invoice", "supplier invoices captured", "BookInvoices.CreatedAt", db => db.BookInvoices.Select(x => x.CreatedAt)),
            new("logistics", "projects", "condom delivery", "delivery requests delivered", "CondomDeliveryRequests.DeliveredDate", db => db.CondomDeliveryRequests.Where(x => x.DeliveredDate != null).Select(x => x.DeliveredDate!.Value)),
            new("logistics", "flows", "Shipment events", "flows started by an event", "FlowRuns (shipment event trigger)", db => db.FlowRuns.Where(x => x.TriggerSource.StartsWith("event:shipment")).Select(x => x.StartedAt)),
            new("flows", "hr", "to-do", "flow tasks created", "FlowTasks.CreatedAt", db => db.FlowTasks.Select(x => x.CreatedAt)),
            new("tenders", "sales", "Awarded tender", "tenders awarded", "Tenders.AwardDate", db => db.Tenders.Where(x => x.AwardDate != null).Select(x => x.AwardDate!.Value)),
        };

        [HttpGet]
        public async Task<IActionResult> Get(CancellationToken ct)
        {
            if (_cache is { } c && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(45)) return Ok(c.Body);
            await Gate.WaitAsync(ct);
            try
            {
                if (_cache is { } c2 && DateTime.UtcNow - c2.At < TimeSpan.FromSeconds(45)) return Ok(c2.Body);
                var now = DateTime.UtcNow;
                // South Africa has no daylight saving: the working day starts at 00:00 SAST (22:00 UTC)
                var localToday = now.AddHours(2).Date;
                var todayUtc = localToday.AddHours(-2);
                var d30Utc = todayUtc.AddDays(-29);
                var liveUtc = now.AddMinutes(-LiveMinutes);
                var rows = new List<object>();
                foreach (var m in Measures)
                {
                    try
                    {
                        var q = m.Times(_db);
                        // date-only columns hold the local date; compare them to local dates
                        var t0 = m.DateOnly ? localToday : todayUtc;
                        var d0 = m.DateOnly ? localToday.AddDays(-29) : d30Utc;
                        var d30 = await q.Where(t => t >= d0).CountAsync(ct);
                        var today = d30 == 0 ? 0 : await q.Where(t => t >= t0).CountAsync(ct);
                        double? live = m.DateOnly ? null : today == 0 ? 0 : Math.Round(await q.Where(t => t >= liveUtc).CountAsync(ct) / (double)LiveMinutes, 3);
                        rows.Add(new { from = m.From, to = m.To, match = m.Match, unit = m.Unit, source = m.Source, live, today, d30 });
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // a table that is missing or unreadable leaves its hand-off unmeasured rather than failing the map
                        rows.Add(new { from = m.From, to = m.To, match = m.Match, unit = m.Unit, source = m.Source, live = (double?)null, today = (int?)null, d30 = (int?)null, error = "Could not be counted" });
                    }
                }
                var body = new { generatedAt = now, liveMinutes = LiveMinutes, todayStartsAt = todayUtc, d30StartsAt = d30Utc, handoffs = rows };
                _cache = (now, body);
                return Ok(body);
            }
            finally { Gate.Release(); }
        }
    }
}
