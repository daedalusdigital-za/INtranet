using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;

namespace ProjectTracker.API.Services.SystemHealth
{
    /// <summary>One check on the Data integrity page.</summary>
    public record IntegrityItem(string Module, string Title, string Status, int Count, string Detail, string Why, List<string> Samples, string? Link);

    /// <summary>
    /// Admin settings › Data integrity. Read-only SQL checks that answer "is the data synced, consistent and true?":
    ///  • Feeds — is every source (clock-in device, CarTrack, TFN, Sage imports, agings, remittance mailbox) current?
    ///  • Consistency — do numbers agree across modules, are there impossible or orphaned records?
    /// Each check gives a status (ok | warn | fail), how many records are affected, a few examples, why it
    /// matters and where to fix it. Nothing is changed. Times: SA time = UTC+2 (no daylight saving).
    /// </summary>
    public class DataIntegrityChecks
    {
        private readonly ApplicationDbContext _db;
        public DataIntegrityChecks(ApplicationDbContext db) { _db = db; }

        private static DateTime NowSa => DateTime.UtcNow.AddHours(2);
        private static bool WorkingHours => NowSa.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && NowSa.Hour is >= 7 and < 18;

        public async Task<List<IntegrityItem>> RunAsync()
        {
            var checks = new List<Func<Task<IntegrityItem>>>
            {
                // ── Feeds: is the data current? ───────────────────────────────────
                ClockInFeed, CarTrackPositions, CarTrackTrips, VehiclesNotReporting, TfnSync, SageImports,
                DebtorsAging, CreditorsAging, RemittanceMailbox, FuelFeed,
                // ── Logistics ─────────────────────────────────────────────────────
                LoadStatuses, BulkDeliveryStamps, DeliveredWithoutDate, OverdueLoads, LoadsWithoutStops,
                OrphanStops, AssignedWithoutVehicle, DeliveredWithoutPod, InvoiceLoadMismatch,
                // ── Stock ─────────────────────────────────────────────────────────
                NegativeStock, InventoryWithoutCommodity,
                // ── Finance ───────────────────────────────────────────────────────
                PackTotals, PaidPacksOpen, ComplianceExpired,
                // ── Tenders, People, Support, Customers ───────────────────────────
                TendersExpired, HrWithoutDepartment, BiometricUnlinked, UsersData, SupportTickets, DuplicateCustomers,
            };
            var list = new List<IntegrityItem>();
            foreach (var c in checks)
            {
                try { list.Add(await c()); }
                catch (Exception ex)
                {
                    var name = c.Method.Name;
                    list.Add(new IntegrityItem("Checks", name, "fail", 0, "The check itself failed: " + (ex.InnerException ?? ex).Message, "", new(), null));
                }
            }
            return list;
        }

        // ═══ Feeds ═════════════════════════════════════════════════════════════════

        private async Task<IntegrityItem> ClockInFeed()
        {
            var r = await Rows("SELECT TOP 1 CONVERT(varchar(10),[Date],120), CONVERT(varchar(5), COALESCE(timeout,timein),108) FROM attendance WHERE [Date] IS NOT NULL ORDER BY [Date] DESC, COALESCE(timeout,timein) DESC");
            if (r.Count == 0) return Item("Feeds", "Biometric clock-ins", "fail", 0, "No clock-ins have ever arrived.", ClockWhy, new(), "/people");
            var last = DateTime.Parse(r[0][0]);
            var days = (NowSa.Date - last.Date).Days;
            var status = days == 0 ? "ok" : (WorkingHours && NowSa.Hour >= 9 && days >= 1) || days > 3 ? "fail" : "warn";
            if (days == 1 && NowSa.DayOfWeek == DayOfWeek.Monday) status = "warn";
            return Item("Feeds", "Biometric clock-ins", status, days,
                days == 0 ? $"Clock-ins received today (last {r[0][1]})." : $"Nothing received since {last:d MMM} {r[0][1]} ({days} day(s)). People shows “last sync” instead of marking everyone absent.",
                ClockWhy, new(), "/people");
        }
        private const string ClockWhy = "Attendance on People and Home comes only from this feed. AzureSync is off, so the device must push clock-ins (POST /api/device/clock-in).";

        private async Task<IntegrityItem> CarTrackPositions()
        {
            var r = await Rows("SELECT CONVERT(varchar(19), MAX(RecordedAt), 120), DATEDIFF(minute, MAX(RecordedAt), GETUTCDATE()) FROM VehiclePositionLogs");
            var mins = Int(r, 0, 1);
            var status = mins < 0 ? "fail" : mins <= 30 ? "ok" : (WorkingHours && mins > 120) || mins > 1440 ? "fail" : "warn";
            return Item("Feeds", "CarTrack live positions", status, Math.Max(mins, 0),
                mins < 0 ? "No positions recorded." : $"Last position {Ago(mins)} ago.",
                "Live map, Track on loads and the actual-route comparison read these breadcrumbs.", new(), "/logistics/fleet");
        }

        private async Task<IntegrityItem> CarTrackTrips()
        {
            var r = await Rows("SELECT CONVERT(varchar(10), MAX(MovementDate), 120) FROM VehicleMovementHistory");
            var last = r.Count > 0 && r[0][0] != "" ? DateTime.Parse(r[0][0]) : DateTime.MinValue;
            var days = last == DateTime.MinValue ? 999 : (NowSa.Date - last).Days;
            return Item("Feeds", "CarTrack trip history", days <= 1 ? "ok" : days <= 3 ? "warn" : "fail", days,
                days == 999 ? "No trips recorded." : $"Latest trip day {last:d MMM} ({days} day(s) ago).",
                "Fleet movements, mileage and stop verification use the trip history.", new(), "/logistics/movement");
        }

        private async Task<IntegrityItem> VehiclesNotReporting()
        {
            var r = await Rows("SELECT RegistrationNumber, CONVERT(varchar(10), LastLocationUpdate, 120) FROM Vehicles WHERE CarTrackId IS NOT NULL AND Status <> 'Inactive' AND (LastLocationUpdate IS NULL OR LastLocationUpdate < DATEADD(day,-7,GETUTCDATE())) ORDER BY LastLocationUpdate");
            return Item("Feeds", "Tracked vehicles silent for 7+ days", r.Count == 0 ? "ok" : "warn", r.Count,
                r.Count == 0 ? "Every CarTrack-linked vehicle reported in the last week." : $"{r.Count} CarTrack-linked vehicle(s) have not reported a position for a week or more.",
                "A silent unit means the vehicle is parked long-term, unplugged, or linked to the wrong CarTrack ID — the live map shows it in its old place.",
                r.Take(8).Select(x => $"{x[0]} · last {(x[1] == "" ? "never" : x[1])}").ToList(), "/logistics/fleet");
        }

        private async Task<IntegrityItem> TfnSync()
        {
            var r = await Rows("SELECT DATEDIFF(minute, MAX(LastSyncedAt), GETUTCDATE()) FROM TfnOrders");
            var mins = Int(r, 0, 0);
            return Item("Feeds", "TFN fuel sync", mins < 0 ? "fail" : mins <= 180 ? "ok" : mins <= 1440 ? "warn" : "fail", Math.Max(mins, 0),
                mins < 0 ? "Never synced." : $"Last TFN sync {Ago(mins)} ago.",
                "Fuel orders, allocations and card balances come from TFN.", new(), "/logistics");
        }

        private async Task<IntegrityItem> SageImports()
        {
            var r = await Rows("SELECT SourceCompany, CONVERT(varchar(10), MAX(TransactionDate), 120), DATEDIFF(day, MAX(TransactionDate), DATEADD(hour,2,GETUTCDATE())) FROM ImportedInvoices WHERE SourceCompany IS NOT NULL GROUP BY SourceCompany ORDER BY 3 DESC");
            var stale = r.Where(x => int.TryParse(x[2], out var d) && d > 3).ToList();
            var worst = r.Count == 0 ? 999 : r.Max(x => int.TryParse(x[2], out var d) ? d : 0);
            return Item("Feeds", "Sage sales imports per company", r.Count == 0 ? "fail" : worst <= 3 ? "ok" : worst <= 7 ? "warn" : "fail", stale.Count,
                stale.Count == 0 ? $"All {r.Count} companies have sales from the last 3 days." : $"{stale.Count} company(ies) have no invoices for more than 3 days.",
                "Sales, Home sales graph, sales vs stock and delivery planning all read the imported invoices.",
                r.Select(x => $"{x[0]} · latest invoice {x[1]} ({x[2]} day(s) ago)").ToList(), "/sales");
        }

        private Task<IntegrityItem> DebtorsAging() => AgingCheck("Debtors aging uploads",
            "SELECT Company, CONVERT(varchar(10), MAX(AsOfDate), 120), DATEDIFF(day, MAX(AsOfDate), DATEADD(hour,2,GETUTCDATE())) FROM ArAgingSnapshots GROUP BY Company ORDER BY 3 DESC",
            "Finance › Debtors balances and the Home finance figures are only as current as the last Sage aging upload.", "/finance?side=debtors&tab=aging");

        private Task<IntegrityItem> CreditorsAging() => AgingCheck("Creditors aging uploads",
            "SELECT CompanyCode, CONVERT(varchar(10), MAX(AsOfDate), 120), DATEDIFF(day, MAX(AsOfDate), DATEADD(hour,2,GETUTCDATE())) FROM ApAgingSnapshots GROUP BY CompanyCode ORDER BY 3 DESC",
            "Creditors aging, what each company owes and the vendor suggestions in payment packs come from these uploads.", "/finance?side=creditors&tab=creditors-aging");

        private async Task<IntegrityItem> AgingCheck(string title, string sql, string why, string link)
        {
            var r = await Rows(sql);
            var stale = r.Where(x => int.TryParse(x[2], out var d) && d > 14).ToList();
            return Item("Feeds", title, r.Count == 0 ? "warn" : stale.Count == 0 ? "ok" : stale.Count == r.Count ? "fail" : "warn", stale.Count,
                r.Count == 0 ? "Nothing uploaded yet." : stale.Count == 0 ? $"All {r.Count} companies uploaded within 2 weeks." : $"{stale.Count} of {r.Count} companies are more than 2 weeks old.",
                why, r.Select(x => $"{x[0]} · as at {x[1]} ({x[2]} day(s) old)").ToList(), link);
        }

        private async Task<IntegrityItem> RemittanceMailbox()
        {
            var r = await Rows("SELECT TOP 1 CONVERT(varchar(16), StartedAt, 120), DATEDIFF(minute, StartedAt, GETUTCDATE()), ISNULL(Error,'') FROM RemittanceScans ORDER BY StartedAt DESC");
            if (r.Count == 0) return Item("Feeds", "Remittance mailbox scan", "warn", 0, "Never scanned.", RemWhy, new(), "/finance?side=debtors&tab=remittances");
            var mins = int.Parse(r[0][1]); var err = r[0][2];
            var status = err != "" ? "fail" : mins <= 1500 ? "ok" : mins <= 4320 ? "warn" : "fail";
            return Item("Feeds", "Remittance mailbox scan", status, err != "" ? 1 : 0,
                err != "" ? $"Last scan {r[0][0]} failed: {err}" : $"Last scan {r[0][0]} ({Ago(mins)} ago).", RemWhy, new(), "/finance?side=debtors&tab=remittances");
        }
        private const string RemWhy = "Customer remittance advices are picked up from the mailbox; a stalled scan means payments look unpaid.";

        private async Task<IntegrityItem> FuelFeed()
        {
            var r = await Rows("SELECT DATEDIFF(day, MAX(TransactionDate), DATEADD(hour,2,GETUTCDATE())) FROM FuelTransactions");
            var d = Int(r, 0, 0);
            return Item("Feeds", "Fuel transactions", d < 0 ? "warn" : d <= 3 ? "ok" : d <= 7 ? "warn" : "fail", Math.Max(d, 0),
                d < 0 ? "None recorded." : $"Latest fuel transaction {d} day(s) ago.", "Fuel reports and vehicle consumption use these.", new(), "/logistics");
        }

        // ═══ Logistics ═════════════════════════════════════════════════════════════

        private static readonly string KnownLoadStatuses = "'Pending','Scheduled','Assigned','In Transit','Delivered','Completed','Cancelled'";

        private async Task<IntegrityItem> LoadStatuses()
        {
            var r = await Rows($"SELECT ISNULL(Status,'(blank)'), COUNT(*) FROM Loads WHERE Status IS NULL OR Status NOT IN ({KnownLoadStatuses}) GROUP BY Status");
            var n = r.Sum(x => int.Parse(x[1]));
            return Item("Logistics", "Load status values", n == 0 ? "ok" : "fail", n,
                n == 0 ? "Every load has a known status." : $"{n} load(s) have a status the screens don't recognise, so they are miscounted.",
                "Tiles and widgets count loads by status; an unexpected spelling (e.g. “InTransit” vs “In Transit”) silently drops them from the totals.",
                r.Select(x => $"“{x[0]}” × {x[1]}").ToList(), "/logistics");
        }

        private async Task<IntegrityItem> BulkDeliveryStamps()
        {
            // 10+ loads stamped Delivered within the same 5 minutes = closed off in bulk, not real delivery times.
            var r = await Rows(@"SELECT CONVERT(varchar(16), w, 120) m, COUNT(*) n, MIN(due) FROM (
                    SELECT DATEADD(minute, DATEDIFF(minute, 0, ActualDeliveryDate) / 5 * 5, 0) w, CONVERT(varchar(10), COALESCE(ScheduledDeliveryDate, ScheduledPickupDate), 120) due
                    FROM Loads WHERE Status IN ('Delivered','Completed') AND ActualDeliveryDate >= DATEADD(day,-14,GETUTCDATE())) x
                GROUP BY w HAVING COUNT(*) >= 10 ORDER BY w DESC");
            var n = r.Sum(x => int.Parse(x[1]));
            return Item("Logistics", "Loads closed off in bulk", n == 0 ? "ok" : "warn", n,
                n == 0 ? "No bulk close-offs in the last 2 weeks." : $"{n} load(s) in the last 2 weeks were marked Delivered in batches of 10+ within 5 minutes.",
                "The “delivered” time is when someone closed the loads, not when they were delivered — so “Deliveries today” and delivery-time reports show the wrong day. Capture delivery as it happens (driver scan / POD date).",
                r.Take(8).Select(x => $"{x[1]} loads at {x[0]} UTC (due from {x[2]})").ToList(), "/logistics/loads");
        }

        private async Task<IntegrityItem> DeliveredWithoutDate()
        {
            var r = await Rows("SELECT TOP 10 LoadNumber FROM Loads WHERE Status IN ('Delivered','Completed') AND ActualDeliveryDate IS NULL ORDER BY Id DESC");
            var n = Int(await Rows("SELECT COUNT(*) FROM Loads WHERE Status IN ('Delivered','Completed') AND ActualDeliveryDate IS NULL"), 0, 0);
            return Item("Logistics", "Delivered loads without a delivery date", n == 0 ? "ok" : "warn", n,
                n == 0 ? "Every delivered load has a delivery date." : $"{n} delivered load(s) have no delivery date.",
                "Without the date they are missing from delivery-day reports and POD aging.", r.Select(x => x[0]).ToList(), "/logistics/loads");
        }

        private async Task<IntegrityItem> OverdueLoads()
        {
            var r = await Rows("SELECT LoadNumber, Status, CONVERT(varchar(10), COALESCE(ScheduledDeliveryDate, ScheduledPickupDate), 120) FROM Loads WHERE Status NOT IN ('Delivered','Completed','Cancelled') AND COALESCE(ScheduledDeliveryDate, ScheduledPickupDate) < DATEADD(day,-1,CAST(DATEADD(hour,2,GETUTCDATE()) AS date)) ORDER BY 3");
            return Item("Logistics", "Loads past their date, not delivered", r.Count == 0 ? "ok" : "warn", r.Count,
                r.Count == 0 ? "No loads are more than a day past their date." : $"{r.Count} load(s) are more than a day past their date and still open.",
                "Either the load was delivered and nobody closed it, or it really is late — both make the active-load numbers wrong.",
                r.Take(8).Select(x => $"{x[0]} · {x[1]} · due {x[2]}").ToList(), "/logistics/loads");
        }

        private async Task<IntegrityItem> LoadsWithoutStops()
        {
            var r = await Rows("SELECT l.LoadNumber, l.Status FROM Loads l WHERE l.Status <> 'Cancelled' AND NOT EXISTS (SELECT 1 FROM LoadStops s WHERE s.LoadId = l.Id) ORDER BY l.Id DESC");
            return Item("Logistics", "Loads without any stops", r.Count == 0 ? "ok" : "warn", r.Count,
                r.Count == 0 ? "Every load has its stops." : $"{r.Count} load(s) have no stops (no customer, no address).",
                "Customer names, routes and POD matching come from the stops.", r.Take(8).Select(x => $"{x[0]} · {x[1]}").ToList(), "/logistics/loads");
        }

        private async Task<IntegrityItem> OrphanStops()
        {
            var n = Int(await Rows("SELECT COUNT(*) FROM LoadStops s WHERE NOT EXISTS (SELECT 1 FROM Loads l WHERE l.Id = s.LoadId)"), 0, 0);
            return Item("Logistics", "Stops whose load no longer exists", n == 0 ? "ok" : "warn", n,
                n == 0 ? "No orphaned stops." : $"{n} stop(s) point at a load that was deleted.", "Orphaned stops inflate stop and customer-visit counts.", new(), null);
        }

        private async Task<IntegrityItem> AssignedWithoutVehicle()
        {
            var r = await Rows("SELECT LoadNumber, CASE WHEN VehicleId IS NULL THEN 'no vehicle' ELSE '' END + CASE WHEN DriverId IS NULL THEN ' no driver' ELSE '' END FROM Loads WHERE Status IN ('Assigned','In Transit') AND (VehicleId IS NULL OR DriverId IS NULL)");
            return Item("Logistics", "Active loads missing a vehicle or driver", r.Count == 0 ? "ok" : "warn", r.Count,
                r.Count == 0 ? "Every active load has a vehicle and a driver." : $"{r.Count} active load(s) have no vehicle or driver.",
                "Live tracking and the driver's trip sheet need both.", r.Take(8).Select(x => $"{x[0]} · {x[1].Trim()}").ToList(), "/logistics/loads");
        }

        private async Task<IntegrityItem> DeliveredWithoutPod()
        {
            var r = await Rows(@"SELECT l.LoadNumber, CONVERT(varchar(10), l.ActualDeliveryDate, 120) FROM Loads l
                WHERE l.Status IN ('Delivered','Completed') AND l.ActualDeliveryDate < DATEADD(day,-7,GETUTCDATE()) AND l.ActualDeliveryDate >= DATEADD(day,-90,GETUTCDATE())
                  AND NOT EXISTS (SELECT 1 FROM PodDocuments p WHERE p.LoadId = l.Id)
                  AND NOT EXISTS (SELECT 1 FROM ImportedInvoices i JOIN PodDocumentInvoiceLinks k ON k.InvoiceId = i.Id WHERE i.LoadId = l.Id)
                ORDER BY l.ActualDeliveryDate");
            return Item("Logistics", "Delivered 7–90 days ago, no POD", r.Count == 0 ? "ok" : r.Count > 50 ? "fail" : "warn", r.Count,
                r.Count == 0 ? "Every load delivered more than a week ago has a POD." : $"{r.Count} load(s) delivered over a week ago have no proof of delivery (on the load or its invoices).",
                "No POD = the invoice can be disputed and debtors can't be collected.", r.Take(8).Select(x => $"{x[0]} · delivered {x[1]}").ToList(), "/finance?side=debtors&tab=pods");
        }

        private async Task<IntegrityItem> InvoiceLoadMismatch()
        {
            var orphan = Int(await Rows("SELECT COUNT(*) FROM ImportedInvoices i WHERE i.LoadId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM Loads l WHERE l.Id = i.LoadId)"), 0, 0);
            var r = await Rows(@"SELECT TOP 8 i.TransactionNumber, l.LoadNumber FROM ImportedInvoices i JOIN Loads l ON l.Id = i.LoadId
                WHERE l.Status IN ('Delivered','Completed') AND i.Status <> 'Delivered'");
            var notDelivered = Int(await Rows(@"SELECT COUNT(*) FROM ImportedInvoices i JOIN Loads l ON l.Id = i.LoadId WHERE l.Status IN ('Delivered','Completed') AND i.Status <> 'Delivered'"), 0, 0);
            var n = orphan + notDelivered;
            return Item("Logistics", "Invoices vs their load", n == 0 ? "ok" : "warn", n,
                n == 0 ? "Invoice delivery status matches its load." :
                $"{notDelivered} invoice(s) on a delivered load are not marked delivered; {orphan} invoice(s) point at a load that no longer exists.",
                "Sales shows undelivered invoices that were actually delivered (and the reverse), so delivery planning re-plans them.",
                r.Select(x => $"Invoice {x[0]} on {x[1]}").ToList(), "/sales");
        }

        // ═══ Stock ═════════════════════════════════════════════════════════════════

        private async Task<IntegrityItem> NegativeStock()
        {
            var r = await Rows("SELECT TOP 8 c.Code, w.Name, CAST(i.QuantityOnHand AS varchar(20)) FROM WarehouseInventory i LEFT JOIN Commodities c ON c.Id = i.CommodityId LEFT JOIN Warehouses w ON w.Id = i.WarehouseId WHERE i.QuantityOnHand < 0 ORDER BY i.QuantityOnHand");
            var n = Int(await Rows("SELECT COUNT(*) FROM WarehouseInventory WHERE QuantityOnHand < 0"), 0, 0);
            return Item("Stock", "Negative stock on hand", n == 0 ? "ok" : "fail", n,
                n == 0 ? "No stock line is below zero." : $"{n} stock line(s) show less than zero on hand.",
                "Negative stock is impossible: an issue or delivery was booked twice or a receipt was never captured.",
                r.Select(x => $"{x[0]} @ {x[1]}: {x[2]}").ToList(), "/stock-management");
        }

        private async Task<IntegrityItem> InventoryWithoutCommodity()
        {
            var n = Int(await Rows("SELECT COUNT(*) FROM WarehouseInventory i WHERE NOT EXISTS (SELECT 1 FROM Commodities c WHERE c.Id = i.CommodityId)"), 0, 0);
            return Item("Stock", "Stock lines for unknown items", n == 0 ? "ok" : "warn", n,
                n == 0 ? "Every stock line belongs to a known item." : $"{n} stock line(s) point at an item that doesn't exist.",
                "They are counted in totals but can't be named or priced.", new(), "/stock-management");
        }

        // ═══ Finance ═══════════════════════════════════════════════════════════════

        private async Task<IntegrityItem> PackTotals()
        {
            var r = await Rows(@"SELECT b.BatchNumber, CAST(b.TotalAmount AS decimal(18,2)), CAST(ISNULL(SUM(i.Amount),0) AS decimal(18,2))
                FROM PaymentBatches b LEFT JOIN PaymentBatchItems i ON i.BatchId = b.Id
                GROUP BY b.Id, b.BatchNumber, b.TotalAmount HAVING ABS(b.TotalAmount - ISNULL(SUM(i.Amount),0)) > 0.01");
            return Item("Finance", "Payment pack totals vs their payments", r.Count == 0 ? "ok" : "fail", r.Count,
                r.Count == 0 ? "Every pack's total equals the sum of its payments." : $"{r.Count} pack(s) show a total that differs from the payments inside them.",
                "The schedule, cashflow and treasury use the pack total — a mismatch pays or reports the wrong amount.",
                r.Take(8).Select(x => $"{x[0]}: total R {x[1]} vs payments R {x[2]}").ToList(), "/finance?side=creditors&tab=creditors");
        }

        private async Task<IntegrityItem> PaidPacksOpen()
        {
            var r = await Rows("SELECT BatchNumber, CONVERT(varchar(10), PaidAt, 120) FROM PaymentBatches WHERE Status = 'Paid' AND PaidAt < DATEADD(day,-14,GETUTCDATE()) ORDER BY PaidAt");
            return Item("Finance", "Paid packs still open after 2 weeks", r.Count == 0 ? "ok" : "warn", r.Count,
                r.Count == 0 ? "No paid pack has been waiting more than 2 weeks for its POPs." : $"{r.Count} pack(s) were paid over 2 weeks ago and are still not closed (proofs of payment missing).",
                "Auditors need the POP on every payment; open packs also stay in the treasury to-do lists.", r.Take(8).Select(x => $"{x[0]} · paid {x[1]}").ToList(), "/treasury");
        }

        private async Task<IntegrityItem> ComplianceExpired()
        {
            var r = await Rows("SELECT CompanyCode, DocumentType, CONVERT(varchar(10), ExpiryDate, 120) FROM ComplianceDocuments WHERE ExpiryDate < CAST(DATEADD(hour,2,GETUTCDATE()) AS date) ORDER BY ExpiryDate");
            return Item("Finance", "Expired compliance documents", r.Count == 0 ? "ok" : "fail", r.Count,
                r.Count == 0 ? "Nothing in the vault has expired." : $"{r.Count} compliance document(s) in the vault have expired.",
                "Tenders and supplier onboarding read the vault: an expired tax clearance or B-BBEE certificate can disqualify a bid.",
                r.Take(8).Select(x => $"{x[0]} · {x[1]} · expired {x[2]}").ToList(), "/finance?side=creditors&tab=vault");
        }

        // ═══ Tenders, People, Support, Customers ══════════════════════════════════

        private async Task<IntegrityItem> TendersExpired()
        {
            var r = await Rows("SELECT TenderNumber, Status, CONVERT(varchar(10), ClosingDate, 120) FROM Tenders WHERE Status IN ('Draft','Review','Director Signoff','Submission Ready') AND ClosingDate < CAST(DATEADD(hour,2,GETUTCDATE()) AS date) ORDER BY ClosingDate");
            return Item("Tenders", "Tenders past closing, never submitted", r.Count == 0 ? "ok" : "warn", r.Count,
                r.Count == 0 ? "No tender is still being prepared past its closing date." : $"{r.Count} tender(s) passed their closing date while still being prepared.",
                "They show as Expired on Tenders; close them off (Lost/Cancelled) so the pipeline is true.", r.Take(8).Select(x => $"{x[0]} · {x[1]} · closed {x[2]}").ToList(), "/tenders");
        }

        private async Task<IntegrityItem> HrWithoutDepartment()
        {
            var n = Int(await Rows("SELECT COUNT(*) FROM HrEmployees WHERE Status <> 'Terminated' AND (Department IS NULL OR LTRIM(RTRIM(Department)) = '')"), 0, 0);
            var total = Int(await Rows("SELECT COUNT(*) FROM HrEmployees WHERE Status <> 'Terminated'"), 0, 0);
            return Item("People", "Employees without a department", n == 0 ? "ok" : "warn", n,
                n == 0 ? "Every active employee has a department." : $"{n} of {total} active employees have no department.",
                "Department head-counts, attendance by department and approvals routing skip them.", new(), "/people");
        }

        private async Task<IntegrityItem> BiometricUnlinked()
        {
            var r = await Rows(@"SELECT TOP 8 CAST(e.empid AS varchar(20)) FROM empregistration e
                WHERE NOT EXISTS (SELECT 1 FROM HrEmployees h WHERE CAST(h.BiometricEmpId AS varchar(50)) = CAST(e.empid AS varchar(50)))");
            var n = Int(await Rows(@"SELECT COUNT(*) FROM empregistration e WHERE NOT EXISTS (SELECT 1 FROM HrEmployees h WHERE CAST(h.BiometricEmpId AS varchar(50)) = CAST(e.empid AS varchar(50)))"), 0, 0);
            return Item("People", "Clock-in staff not linked to an HR record", n == 0 ? "ok" : "warn", n,
                n == 0 ? "Every person on the clock-in device is linked to an employee." : $"{n} person(s) enrolled on the clock-in device have no linked HR employee.",
                "Their clock-ins can't be matched to a department, leave or discipline record.", r.Select(x => "Device ID " + x[0]).ToList(), "/people");
        }

        private async Task<IntegrityItem> UsersData()
        {
            var noDept = Int(await Rows("SELECT COUNT(*) FROM Users WHERE IsActive = 1 AND DepartmentId IS NULL"), 0, 0);
            var names = await Rows(@"SELECT Name + ' ' + ISNULL(Surname,'') FROM Users WHERE IsActive = 1 AND (
                (Name COLLATE Latin1_General_CS_AS = LOWER(Name) COLLATE Latin1_General_CS_AS AND Name <> '') OR
                (Surname COLLATE Latin1_General_CS_AS = LOWER(Surname) COLLATE Latin1_General_CS_AS AND Surname <> '') OR
                Name LIKE '%  %' OR Surname LIKE '%  %')");
            var n = noDept + names.Count;
            return Item("People", "User accounts: department and names", n == 0 ? "ok" : "warn", n,
                $"{noDept} active user(s) have no department (shown as N/A); {names.Count} name(s) are lowercase or have double spaces.",
                "Reports and approval lists group by department; names appear on signatures and approval sheets.",
                names.Select(x => "“" + x[0].Trim() + "”").ToList(), "/settings/users");
        }

        private async Task<IntegrityItem> SupportTickets()
        {
            var noDate = Int(await Rows("SELECT COUNT(*) FROM SupportTickets WHERE Status = 'Closed' AND ClosedDate IS NULL"), 0, 0);
            var old = await Rows("SELECT TicketId, Title FROM SupportTickets WHERE Status IN ('Open','InProgress') AND SubmittedDate < DATEADD(day,-30,GETUTCDATE())");
            var n = noDate + old.Count;
            return Item("Support", "Support tickets", n == 0 ? "ok" : "warn", n,
                n == 0 ? "Ticket dates and statuses are consistent." : $"{noDate} closed ticket(s) without a closed date; {old.Count} open for more than 30 days.",
                "Resolution rate and response times are worked out from these dates.", old.Take(8).Select(x => $"#{x[0]} {x[1]}").ToList(), "/support-ticket");
        }

        private async Task<IntegrityItem> DuplicateCustomers()
        {
            var r = await Rows("SELECT TOP 8 NormalizedName, COUNT(*) FROM CustomerMasters WHERE NormalizedName IS NOT NULL AND NormalizedName <> '' GROUP BY NormalizedName HAVING COUNT(*) > 1 ORDER BY COUNT(*) DESC");
            var n = Int(await Rows("SELECT COUNT(*) FROM (SELECT NormalizedName FROM CustomerMasters WHERE NormalizedName IS NOT NULL AND NormalizedName <> '' GROUP BY NormalizedName HAVING COUNT(*) > 1) x"), 0, 0);
            return Item("Customers", "Duplicate customers", n == 0 ? "ok" : "warn", n,
                n == 0 ? "No customer appears twice." : $"{n} customer name(s) appear more than once in the customer list.",
                "Sales, debtors and delivery history get split across the duplicates.", r.Select(x => $"{x[0]} × {x[1]}").ToList(), "/customers");
        }

        // ═══ Helpers ═══════════════════════════════════════════════════════════════

        private static IntegrityItem Item(string module, string title, string status, int count, string detail, string why, List<string> samples, string? link)
            => new(module, title, status, count, detail, why, samples, link);

        private static int Int(List<string[]> r, int row, int col)
            => r.Count > row && r[row].Length > col && int.TryParse(r[row][col], out var v) ? v : -1;

        private static string Ago(int minutes) => minutes < 90 ? $"{minutes} min" : minutes < 2880 ? $"{minutes / 60} h" : $"{minutes / 1440} days";

        private async Task<List<string[]>> Rows(string sql)
        {
            var conn = _db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
            await using DbCommand cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = 30;
            var list = new List<string[]>();
            await using var rd = await cmd.ExecuteReaderAsync();
            while (await rd.ReadAsync())
            {
                var row = new string[rd.FieldCount];
                for (var i = 0; i < rd.FieldCount; i++) row[i] = rd.IsDBNull(i) ? "" : Convert.ToString(rd.GetValue(i), System.Globalization.CultureInfo.InvariantCulture) ?? "";
                list.Add(row);
            }
            return list;
        }
    }
}
