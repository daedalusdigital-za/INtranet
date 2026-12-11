using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Logistics.Shipments;

namespace ProjectTracker.API.Services.Flows
{
    public sealed record FlowSourceItem(string? EntityType, string? EntityKey, JsonObject Data);

    public sealed record FlowDataSourceInfo(string Key, string Name, string Description, string EntityType, string[] Params, string[] Fields);

    /// <summary>
    /// Named queries over existing systems that a scheduled flow can poll ("every 30 minutes, for each shipment
    /// delivered > 24h ago without a POD, start a run"). Each item becomes <c>entity.*</c> in the run context.
    /// </summary>
    public interface IFlowDataSources
    {
        IReadOnlyList<FlowDataSourceInfo> Catalog { get; }
        Task<List<FlowSourceItem>> QueryAsync(string key, Dictionary<string, string>? parameters, CancellationToken ct);
        /// <summary>Build the <c>entity</c> object for a shipment (shared by event publishing and data sources).</summary>
        Task<JsonObject?> ShipmentEntityAsync(int shipmentId, CancellationToken ct);
    }

    public class FlowDataSources : IFlowDataSources
    {
        private readonly ApplicationDbContext _db;
        private readonly IConfiguration _cfg;
        public FlowDataSources(ApplicationDbContext db, IConfiguration cfg) { _db = db; _cfg = cfg; }

        /// <summary>Address staff open the intranet on, for links in emails (Intranet:PublicUrl, else the office LAN address).</summary>
        private string IntranetUrl() => (_cfg["Intranet:PublicUrl"] ?? _cfg["App:PublicUrl"] ?? "http://192.168.10.151:4200").TrimEnd('/');

        private static readonly string[] ShipmentFields =
        {
            "id", "waybillNo", "bookingNo", "clientReference", "status", "customerName", "customerCode",
            "collectionDate", "requestedDeliveryDate", "deliveredAt", "hoursSinceDelivered", "hoursOverdue",
            "hasPod", "loadNumber", "driverName", "vehicleReg", "deliveryCity", "deliveryContact", "deliveryPhone",
            "pickupCity", "totalWeightKg", "totalParcels", "openExceptions", "lastException.type", "lastException.reasonCode", "lastException.note"
        };

        public IReadOnlyList<FlowDataSourceInfo> Catalog { get; } = new List<FlowDataSourceInfo>
        {
            new("shipments_missing_pod", "Shipments delivered without POD",
                "Shipments marked DELIVERED more than N hours ago that have no proof of delivery captured.",
                "shipment", new[] { "hours (default 24)" }, ShipmentFields),
            new("shipments_overdue", "Shipments past requested delivery date",
                "Active shipments whose requested delivery date is more than N hours in the past and are not delivered.",
                "shipment", new[] { "hours (default 0)" }, ShipmentFields),
            new("open_shipment_exceptions", "Unresolved shipment exceptions",
                "Shipments with a COLLECTION_FAILED / DELIVERY_FAILED exception that has not been resolved for N hours.",
                "shipment", new[] { "hours (default 2)" }, ShipmentFields),
            new("shipments_unplanned", "Confirmed shipments not yet planned",
                "Shipments CONFIRMED but not assigned to a load, collecting within N hours.",
                "shipment", new[] { "hours (default 24)" }, ShipmentFields),
            new("overdue_flow_tasks", "Overdue flow tasks",
                "Flow tasks/approvals still open after their due date (for escalation digests).",
                "flowtask", Array.Empty<string>(), new[] { "id", "title", "assignee", "runNumber", "dueAt", "hoursOverdue" }),
            new("stock_not_updated", "Warehouses with stock not updated",
                "Active warehouses whose stock has not been updated on the intranet for N weekdays (weekends don't count). Yields one item listing every warehouse when at least one is overdue.",
                "stockcheck", new[] { "days (default 3, weekdays)" },
                new[] { "overdueCount", "warehouseCount", "days", "overdueNames", "lastUpdatedList", "checkedOn", "intranetUrl", "stockUrl", "html.table" }),
            new("ai_insight", "AI insight digest",
                "One item a day for an AI insight (feature = ai.flow.dispatch_nudge | ai.flow.pod_chase | ai.flow.pod_typos | ai.flow.shadow_proposals) when it has something to report: counts and a text list for the model to read. Optional weekday=Monday.",
                "ai_insight", new[] { "feature", "weekday (optional)" }, new[] { "count", "summary", "list", "checkedOn" }),
        };

        public async Task<List<FlowSourceItem>> QueryAsync(string key, Dictionary<string, string>? p, CancellationToken ct)
        {
            double Hours(string name, double dflt) => p != null && p.TryGetValue(name, out var v) && double.TryParse(v, out var d) ? d : dflt;
            var now = DateTime.UtcNow;

            switch ((key ?? "").ToLowerInvariant())
            {
                case "shipments_missing_pod":
                    {
                        var cutoff = now.AddHours(-Hours("hours", 24));
                        var ids = await _db.Shipments.AsNoTracking()
                            .Where(s => s.Status == ShipmentStatus.Delivered && s.Pod == null && (s.DeliveredAt ?? s.UpdatedAt ?? s.CreatedAt) <= cutoff)
                            .OrderBy(s => s.DeliveredAt).Select(s => s.Id).Take(100).ToListAsync(ct);
                        return await ShipmentsAsync(ids, ct);
                    }
                case "shipments_overdue":
                    {
                        var cutoff = now.AddHours(-Hours("hours", 0));
                        var ids = await _db.Shipments.AsNoTracking()
                            .Where(s => ShipmentStatus.Active.Contains(s.Status) && s.RequestedDeliveryDate <= cutoff)
                            .OrderBy(s => s.RequestedDeliveryDate).Select(s => s.Id).Take(100).ToListAsync(ct);
                        return await ShipmentsAsync(ids, ct);
                    }
                case "open_shipment_exceptions":
                    {
                        var cutoff = now.AddHours(-Hours("hours", 2));
                        var ids = await _db.ShipmentExceptions.AsNoTracking()
                            .Where(e => e.ResolvedAt == null && e.CreatedAt <= cutoff)
                            .Select(e => e.ShipmentId).Distinct().Take(100).ToListAsync(ct);
                        return await ShipmentsAsync(ids, ct);
                    }
                case "shipments_unplanned":
                    {
                        var horizon = now.AddHours(Hours("hours", 24));
                        var ids = await _db.Shipments.AsNoTracking()
                            .Where(s => s.Status == ShipmentStatus.Confirmed && s.LoadId == null && s.CollectionDate <= horizon)
                            .OrderBy(s => s.CollectionDate).Select(s => s.Id).Take(100).ToListAsync(ct);
                        return await ShipmentsAsync(ids, ct);
                    }
                case "overdue_flow_tasks":
                    {
                        var tasks = await _db.FlowTasks.AsNoTracking().Include(t => t.Run)
                            .Where(t => (t.Status == "open" || t.Status == "escalated") && t.DueAt != null && t.DueAt < now)
                            .Take(200).ToListAsync(ct);
                        return tasks.Select(t => new FlowSourceItem("flowtask", t.Id.ToString(), new JsonObject
                        {
                            ["id"] = t.Id, ["title"] = t.Title, ["assignee"] = t.AssigneeLabel, ["runNumber"] = t.Run.RunNumber,
                            ["runTitle"] = t.Run.Title, ["dueAt"] = t.DueAt?.ToString("yyyy-MM-dd HH:mm"),
                            ["hoursOverdue"] = Math.Round((now - t.DueAt!.Value).TotalHours, 1)
                        })).ToList();
                    }
                case "stock_not_updated":
                    return await StockNotUpdatedAsync((int)Math.Max(1, Hours("days", 3)), ct);
                case "ai_insight":
                    return await Services.AI.AiInsightData.FlowItemsAsync(_db, p, ct);
                case "none":
                case "":
                    return new List<FlowSourceItem>();
                default:
                    throw new InvalidOperationException($"Unknown data source '{key}'");
            }
        }

        private sealed record StockCheckRow(string Name, DateTime? LastSast, string? By, int Idle, bool Overdue);

        /// <summary>Weekdays that passed in full after <paramref name="from"/>'s date and before <paramref name="to"/>'s date.</summary>
        internal static int WeekdaysBetween(DateTime from, DateTime to)
        {
            var n = 0;
            for (var d = from.Date.AddDays(1); d < to.Date; d = d.AddDays(1))
                if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) n++;
            return n;
        }

        /// <summary>
        /// Last time stock moved or was counted for each active warehouse (ledger movements, warehouse inventory,
        /// building stock-on-hand imports). One item when any warehouse has gone <paramref name="days"/> weekdays without an update.
        /// </summary>
        private async Task<List<FlowSourceItem>> StockNotUpdatedAsync(int days, CancellationToken ct)
        {
            var sastNow = DateTime.UtcNow.AddHours(2);
            var warehouses = await _db.Warehouses.AsNoTracking()
                .Where(w => w.Status == "Active")
                .Select(w => new
                {
                    w.Name,
                    Moved = _db.WarehouseStockMovements.Where(m => m.WarehouseId == w.Id).Max(m => (DateTime?)m.CreatedAt),
                    Inventory = _db.WarehouseInventory.Where(i => i.WarehouseId == w.Id).Max(i => (DateTime?)i.UpdatedAt),
                    Building = _db.BuildingInventory.Where(b => b.Building!.WarehouseId == w.Id).Max(b => (DateTime?)b.UpdatedAt),
                    By = _db.WarehouseStockMovements.Where(m => m.WarehouseId == w.Id).OrderByDescending(m => m.CreatedAt).Select(m => m.CreatedBy).FirstOrDefault()
                })
                .ToListAsync(ct);

            var rows = warehouses.Select(w =>
            {
                var last = new[] { w.Moved, w.Inventory, w.Building }.Where(d => d.HasValue).Select(d => d!.Value).DefaultIfEmpty().Max();
                var hasLast = last != default;
                var lastSast = hasLast ? last.AddHours(2) : (DateTime?)null;
                var idle = lastSast.HasValue ? WeekdaysBetween(lastSast.Value, sastNow) : int.MaxValue;
                return new StockCheckRow(w.Name, lastSast, w.By, idle, idle >= days);
            }).OrderByDescending(r => r.Idle).ThenBy(r => r.Name).ToList();

            var overdue = rows.Where(r => r.Overdue).ToList();
            if (overdue.Count == 0) return new List<FlowSourceItem>();

            static string Line(StockCheckRow r) =>
                $"{(r.Overdue ? "⚠ " : "✓ ")}{r.Name}: " +
                (r.LastSast is not { } at ? "no stock on the intranet yet"
                    : $"last updated {at:ddd dd MMM yyyy HH:mm}{(string.IsNullOrWhiteSpace(r.By) ? "" : $" by {r.By}")} · {r.Idle} weekday{(r.Idle == 1 ? "" : "s")} without an update");

            var data = new JsonObject
            {
                ["overdueCount"] = overdue.Count,
                ["warehouseCount"] = rows.Count,
                ["days"] = days,
                ["overdueNames"] = string.Join(", ", overdue.Select(r => r.Name)),
                ["lastUpdatedList"] = string.Join("\n", rows.Select(r => Line(r))),
                ["checkedOn"] = sastNow.ToString("dddd dd MMMM yyyy"),
                ["intranetUrl"] = IntranetUrl(),
                ["stockUrl"] = IntranetUrl() + "/stock-management",
                ["html"] = new JsonObject { ["table"] = StockTableHtml(rows) },
            };
            // Keyed by day so a manual re-run the same day doesn't double up while a run is still open
            return new List<FlowSourceItem> { new("stockcheck", sastNow.ToString("yyyy-MM-dd"), data) };
        }

        /// <summary>Email-safe table (inline styles) of every warehouse; overdue rows in red. All values are escaped here.</summary>
        private static string StockTableHtml(List<StockCheckRow> rows)
        {
            static string E(string? v) => System.Net.WebUtility.HtmlEncode(v ?? "");
            const string th = "padding:10px 12px;font-size:11px;letter-spacing:.06em;text-transform:uppercase;color:#6b7280;text-align:left;border-bottom:2px solid #dc2626;";
            var sb = new System.Text.StringBuilder();
            sb.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"border-collapse:collapse;font-family:Segoe UI,Arial,sans-serif;font-size:14px;\">");
            sb.Append($"<tr><th style=\"{th}\">Warehouse</th><th style=\"{th}\">Last updated</th><th style=\"{th}\">By</th><th style=\"{th}text-align:center;\">Weekdays</th><th style=\"{th}\">Status</th></tr>");
            foreach (var r in rows)
            {
                var bg = r.Overdue ? "#fef2f2" : "#ffffff";
                var edge = r.Overdue ? "border-left:4px solid #dc2626;" : "border-left:4px solid #16a34a;";
                var td = $"padding:11px 12px;border-bottom:1px solid #fecaca;background:{bg};";
                var when = r.LastSast is { } at ? $"{at:ddd dd MMM yyyy}<br><span style=\"color:#6b7280;font-size:12px;\">{at:HH:mm}</span>" : "<span style=\"color:#6b7280;\">Never</span>";
                var idle = r.LastSast == null ? "–" : r.Idle.ToString();
                var pill = r.Overdue
                    ? "<span style=\"display:inline-block;padding:3px 10px;border-radius:999px;background:#dc2626;color:#ffffff;font-size:11px;font-weight:700;letter-spacing:.04em;\">OVERDUE</span>"
                    : "<span style=\"display:inline-block;padding:3px 10px;border-radius:999px;background:#dcfce7;color:#166534;font-size:11px;font-weight:700;letter-spacing:.04em;\">UP TO DATE</span>";
                sb.Append("<tr>")
                  .Append($"<td style=\"{td}{edge}font-weight:600;color:{(r.Overdue ? "#991b1b" : "#111827")};\">{E(r.Name)}</td>")
                  .Append($"<td style=\"{td}color:#111827;\">{when}</td>")
                  .Append($"<td style=\"{td}color:#374151;\">{E(string.IsNullOrWhiteSpace(r.By) ? "–" : r.By)}</td>")
                  .Append($"<td style=\"{td}text-align:center;font-size:18px;font-weight:700;color:{(r.Overdue ? "#dc2626" : "#16a34a")};\">{idle}</td>")
                  .Append($"<td style=\"{td}\">{pill}</td>")
                  .Append("</tr>");
            }
            sb.Append("</table>");
            return sb.ToString();
        }

        private async Task<List<FlowSourceItem>> ShipmentsAsync(List<int> ids, CancellationToken ct)
        {
            var list = new List<FlowSourceItem>();
            foreach (var id in ids)
            {
                var e = await ShipmentEntityAsync(id, ct);
                if (e != null) list.Add(new FlowSourceItem("shipment", id.ToString(), e));
            }
            return list;
        }

        public async Task<JsonObject?> ShipmentEntityAsync(int shipmentId, CancellationToken ct)
        {
            var s = await _db.Shipments.AsNoTracking()
                .Include(x => x.Booking).ThenInclude(b => b.Customer)
                .Include(x => x.Waybill).Include(x => x.Pod)
                .Include(x => x.PickupAddress).Include(x => x.DeliveryAddress)
                .Include(x => x.Load).ThenInclude(l => l!.Driver)
                .Include(x => x.Load).ThenInclude(l => l!.Vehicle)
                .Include(x => x.Exceptions)
                .FirstOrDefaultAsync(x => x.Id == shipmentId, ct);
            if (s == null) return null;

            var now = DateTime.UtcNow;
            var lastEx = s.Exceptions.OrderByDescending(e => e.CreatedAt).FirstOrDefault();
            var obj = new JsonObject
            {
                ["type"] = "shipment",
                ["id"] = s.Id,
                ["waybillNo"] = s.Waybill?.WaybillNo,
                ["bookingNo"] = s.Booking?.BookingNo,
                ["clientReference"] = s.Booking?.ClientReference,
                ["status"] = s.Status,
                ["customerId"] = s.Booking?.CustomerId,
                ["customerName"] = s.Booking?.Customer?.Name,
                ["customerCode"] = s.Booking?.Customer?.CustomerCode,
                ["requestedByEmail"] = s.Booking?.RequestedByEmail,
                ["collectionDate"] = s.CollectionDate.ToString("yyyy-MM-dd"),
                ["requestedDeliveryDate"] = s.RequestedDeliveryDate.ToString("yyyy-MM-dd"),
                ["collectedAt"] = s.CollectedAt?.ToString("yyyy-MM-dd HH:mm"),
                ["deliveredAt"] = s.DeliveredAt?.ToString("yyyy-MM-dd HH:mm"),
                ["hoursSinceDelivered"] = s.DeliveredAt.HasValue ? Math.Round((now - s.DeliveredAt.Value).TotalHours, 1) : null,
                ["hoursOverdue"] = Math.Round((now - s.RequestedDeliveryDate).TotalHours, 1),
                ["hasPod"] = s.Pod != null,
                ["podReceiver"] = s.Pod?.ReceiverName,
                ["loadId"] = s.LoadId,
                ["loadNumber"] = s.Load?.LoadNumber,
                ["driverName"] = s.Load?.Driver == null ? null : $"{s.Load.Driver.FirstName} {s.Load.Driver.LastName}".Trim(),
                ["vehicleReg"] = s.Load?.Vehicle?.RegistrationNumber,
                ["pickupCity"] = s.PickupAddress?.City,
                ["pickupAddress"] = s.PickupAddress?.OneLine,
                ["deliveryCity"] = s.DeliveryAddress?.City,
                ["deliveryAddress"] = s.DeliveryAddress?.OneLine,
                ["deliveryContact"] = s.DeliveryAddress?.ContactName,
                ["deliveryPhone"] = s.DeliveryAddress?.ContactPhone,
                ["deliveryEmail"] = s.DeliveryAddress?.ContactEmail,
                ["totalWeightKg"] = s.TotalWeightKg,
                ["totalParcels"] = s.TotalParcels,
                ["totalPallets"] = s.TotalPallets,
                ["fragile"] = s.Fragile,
                ["hazardous"] = s.Hazardous,
                ["specialInstructions"] = s.SpecialInstructions,
                ["openExceptions"] = s.Exceptions.Count(e => e.ResolvedAt == null),
                ["lastException"] = lastEx == null ? null : new JsonObject
                {
                    ["id"] = lastEx.Id, ["type"] = lastEx.Type, ["reasonCode"] = lastEx.ReasonCode, ["note"] = lastEx.Note,
                    ["createdAt"] = lastEx.CreatedAt.ToString("yyyy-MM-dd HH:mm"), ["resolved"] = lastEx.ResolvedAt != null
                },
                ["url"] = $"/logistics/shipments/{s.Id}"
            };
            return obj;
        }
    }
}
