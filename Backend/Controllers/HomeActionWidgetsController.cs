using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Controllers.Logistics;
using ProjectTracker.API.Data;

namespace ProjectTracker.API.Controllers
{
    /// <summary>
    /// "Action" widgets for Home. Every widget answers one question and returns the same shape:
    /// one number, the oldest item and how long it has waited, up to five of the most urgent rows,
    /// and which scopes ("mine", "all") the caller may switch between. The button and the
    /// "see all" link live in the frontend registry; the data lives here.
    ///
    /// Each endpoint carries the same module permission as the page it summarises, so a widget can
    /// never show data from a module the person cannot open.
    /// </summary>
    [Authorize]
    [ApiController]
    [Route("api/home/widgets/act")]
    public class HomeActionWidgetsController : ControllerBase
    {
        private const int Take = 5;
        private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(2);

        private readonly ApplicationDbContext _db;
        private readonly IMemoryCache _cache;

        public HomeActionWidgetsController(ApplicationDbContext db, IMemoryCache cache)
        {
            _db = db; _cache = cache;
        }

        // ── Shape ───────────────────────────────────────────────────────────────────────────

        public sealed class ActionRow
        {
            public string Title { get; set; } = "";
            public string? Detail { get; set; }
            /// <summary>When the item started waiting; the UI turns it into "3d" / "5h".</summary>
            public DateTime? Since { get; set; }
            /// <summary>For things that fall due (closing dates, expiries): negative = overdue.</summary>
            public int? DaysLeft { get; set; }
            public decimal? Amount { get; set; }
            /// <summary>ok | info | warn | danger</summary>
            public string Tone { get; set; } = "info";
            /// <summary>Optional deep link for the row (path?query).</summary>
            public string? Route { get; set; }
        }

        public sealed class ActionCard
        {
            public int Count { get; set; }
            public decimal? Value { get; set; }
            /// <summary>One line under the number: "R1.2m unbillable · 41 over 30 days".</summary>
            public string? Summary { get; set; }
            public DateTime? OldestSince { get; set; }
            public string? OldestLabel { get; set; }
            public List<ActionRow> Rows { get; set; } = new();
            public string Scope { get; set; } = "all";
            public List<string> Scopes { get; set; } = new() { "all" };
            /// <summary>When showing "mine": how many there are for everyone (so an empty "mine" can offer "show all").</summary>
            public int? CountAll { get; set; }
        }

        private int Me => User.GetUserId() ?? 0;
        private bool IsAdmin => User.IsAdmin();

        private static DateTime SaNow()
        {
            try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("South Africa Standard Time")); }
            catch { return DateTime.UtcNow.AddHours(2); }
        }

        private static string Rand(decimal v)
        {
            var a = Math.Abs(v);
            if (a >= 1_000_000) return "R" + (v / 1_000_000m).ToString("0.0", CultureInfo.InvariantCulture) + "m";
            if (a >= 1_000) return "R" + Math.Round(v / 1_000m).ToString("0", CultureInfo.InvariantCulture) + "k";
            return "R" + Math.Round(v).ToString("0", CultureInfo.InvariantCulture);
        }

        private static string Plural(int n, string one, string many) => n == 1 ? one : many;

        /// <summary>Normalises ?scope= against what the caller may use; the first allowed scope is the default.</summary>
        private static string PickScope(string? asked, List<string> allowed) =>
            asked != null && allowed.Contains(asked) ? asked : allowed[0];

        private Task<ActionCard> Cached(string key, Func<Task<ActionCard>> build) =>
            _cache.GetOrCreateAsync($"home-act:{key}", e => { e.AbsoluteExpirationRelativeToNow = CacheFor; return build(); })!;

        // ── Logistics: delivered without POD ────────────────────────────────────────────────

        /// <summary>
        /// Loads marked Delivered with no proof of delivery (on the load, or on every invoice it carried).
        /// Same rule as Logistics → PODs. "Mine" = loads I created.
        /// </summary>
        [HttpGet("pod-missing")]
        [RequireModule("logistics")]
        public async Task<ActionResult<ActionCard>> PodMissing([FromQuery] string? scope)
        {
            var all = await _cache.GetOrCreateAsync("home-act:pod-missing", async e =>
            {
                e.AbsoluteExpirationRelativeToNow = CacheFor;
                var loads = await _db.Loads.AsNoTracking()
                    .Include(l => l.Customer).Include(l => l.Stops).ThenInclude(s => s.Commodities)
                    .Where(l => l.Status == "Delivered")
                    .ToListAsync();
                var direct = (await _db.PodDocuments.AsNoTracking().Where(p => p.LoadId != null).Select(p => p.LoadId!.Value).Distinct().ToListAsync()).ToHashSet();
                direct.UnionWith(await _db.ProofOfDeliveries.AsNoTracking().Select(p => p.LoadId).Distinct().ToListAsync());
                var links = await _db.PodDocumentInvoiceLinks.AsNoTracking()
                    .Select(l => new { l.InvoiceNumber, Tx = l.Invoice != null ? l.Invoice.TransactionNumber : null }).ToListAsync();
                var linked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var l in links)
                {
                    if (!string.IsNullOrWhiteSpace(l.InvoiceNumber)) linked.Add(LoadsController.NormalizeInvoiceNumber(l.InvoiceNumber));
                    if (!string.IsNullOrWhiteSpace(l.Tx)) linked.Add(LoadsController.NormalizeInvoiceNumber(l.Tx));
                }

                var rows = new List<PodRow>();
                foreach (var l in loads)
                {
                    if (direct.Contains(l.Id)) continue;
                    var inv = LoadsController.CollectInvoiceNumbers(l);
                    var missing = inv.Count(n => !linked.Contains(n));
                    if (inv.Count > 0 && missing == 0) continue;
                    var at = l.ActualDeliveryDate ?? l.ScheduledDeliveryDate ?? l.UpdatedAt ?? l.CreatedAt;
                    var customer = l.Customer?.Name ?? l.Stops.Select(s => s.CompanyName ?? s.LocationName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                    rows.Add(new PodRow(l.LoadNumber, l.CreatedByUserId, customer, at, l.Stops.SelectMany(s => s.Commodities).Sum(c => c.TotalPrice ?? 0m), missing));
                }
                return rows.OrderBy(r => r.At).ToList();
            }) ?? new List<PodRow>();

            var mineRows = all.Where(r => r.CreatedBy == Me).ToList();
            var scopes = mineRows.Count > 0 ? new List<string> { "mine", "all" } : new List<string> { "all" };
            var s = PickScope(scope, scopes);
            var list = s == "mine" ? mineRows : all;
            var now = DateTime.Now;
            var over30 = list.Count(r => (now - r.At).TotalDays >= 30);
            var value = list.Sum(r => r.Value);
            var first = list.FirstOrDefault();
            return new ActionCard
            {
                Count = list.Count, Value = value,
                Summary = list.Count == 0 ? "Every delivered load has a POD" : $"{Rand(value)} can't be billed · {over30} over 30 days",
                OldestSince = first?.At, OldestLabel = first?.Number,
                Rows = list.Take(Take).Select(r => new ActionRow
                {
                    Title = $"{r.Number} · {r.Customer ?? "Unknown customer"}",
                    Detail = r.Missing > 0 ? $"{r.Missing} {Plural(r.Missing, "invoice", "invoices")} without POD" : "No POD on the load",
                    Since = r.At, Amount = r.Value,
                    Route = $"/logistics/loads/{Uri.EscapeDataString(r.Number)}",
                    Tone = (now - r.At).TotalDays >= 30 ? "danger" : (now - r.At).TotalDays >= 7 ? "warn" : "info"
                }).ToList(),
                Scope = s, Scopes = scopes, CountAll = s == "mine" ? all.Count : null
            };
        }

        private sealed record PodRow(string Number, int? CreatedBy, string? Customer, DateTime At, decimal Value, int Missing);

        // ── Logistics: fleet attention ──────────────────────────────────────────────────────

        /// <summary>Maintenance past its scheduled date and tracked vehicles that have gone quiet for a day.</summary>
        [HttpGet("fleet-attention")]
        [RequireModule("logistics")]
        public async Task<ActionResult<ActionCard>> FleetAttention()
        {
            return await Cached("fleet-attention", async () =>
            {
                var now = SaNow();
                var today = now.Date;
                var overdue = await _db.VehicleMaintenance.AsNoTracking()
                    .Where(m => m.Status != "Completed" && m.Status != "Cancelled" && m.ScheduledDate < today)
                    .Select(m => new { m.Id, m.MaintenanceType, m.ScheduledDate, m.Description, Reg = _db.Vehicles.Where(v => v.Id == m.VehicleId).Select(v => v.RegistrationNumber).FirstOrDefault() })
                    .ToListAsync();
                var quietSince = DateTime.UtcNow.AddHours(-24);
                var offline = await _db.Vehicles.AsNoTracking()
                    .Where(v => v.Status == "Active" && v.CarTrackId != null && v.CarTrackId != "" && (v.LastLocationUpdate == null || v.LastLocationUpdate < quietSince))
                    .Select(v => new { v.RegistrationNumber, v.LastLocationUpdate, v.LastKnownAddress })
                    .ToListAsync();

                var rows = overdue.Select(m => new ActionRow
                {
                    Title = $"{m.Reg ?? "Vehicle"} · {m.MaintenanceType}",
                    Detail = string.IsNullOrWhiteSpace(m.Description) ? "Maintenance overdue" : m.Description,
                    Since = m.ScheduledDate, Tone = (today - m.ScheduledDate.Date).TotalDays >= 14 ? "danger" : "warn",
                    Route = "/logistics/maintenance"
                }).Concat(offline.Select(v => new ActionRow
                {
                    Title = $"{v.RegistrationNumber} · no signal",
                    Detail = string.IsNullOrWhiteSpace(v.LastKnownAddress) ? "Tracker has not reported" : $"Last seen {v.LastKnownAddress}",
                    Since = v.LastLocationUpdate?.ToLocalTime(), Tone = "warn", Route = "/logistics/fleet"
                })).OrderBy(r => r.Since ?? DateTime.MinValue).ToList();

                return new ActionCard
                {
                    Count = rows.Count,
                    Summary = rows.Count == 0 ? "Fleet is up to date" : $"{overdue.Count} maintenance overdue · {offline.Count} {Plural(offline.Count, "vehicle", "vehicles")} offline",
                    OldestSince = rows.FirstOrDefault()?.Since, OldestLabel = rows.FirstOrDefault()?.Title,
                    Rows = rows.Take(Take).ToList()
                };
            });
        }

        // ── Sales: invoices not on a trip sheet ─────────────────────────────────────────────

        /// <summary>Imported invoices still Pending with no load: sold, but nobody has planned the delivery.</summary>
        [HttpGet("invoices-unplanned")]
        [RequireModule("sales", "logistics")]
        public async Task<ActionResult<ActionCard>> InvoicesUnplanned()
        {
            return await Cached("invoices-unplanned", async () =>
            {
                var since = DateTime.UtcNow.Date.AddDays(-120);   // older than that is history, not a queue
                var invoices = await _db.ImportedInvoices.AsNoTracking()
                    .Where(i => i.Status == "Pending" && i.LoadId == null && i.TransactionDate >= since && !i.TransactionNumber.StartsWith("CN"))
                    .GroupBy(i => new { i.TransactionNumber, i.CustomerName, i.SourceCompany })
                    .Select(g => new { g.Key.TransactionNumber, g.Key.CustomerName, g.Key.SourceCompany, Date = g.Min(x => x.TransactionDate), Value = g.Sum(x => x.SalesAmount) })
                    .ToListAsync();
                var ordered = invoices.OrderBy(i => i.Date).ToList();
                var today = DateTime.Today;
                var byCompany = invoices.GroupBy(i => string.IsNullOrWhiteSpace(i.SourceCompany) ? "Other" : i.SourceCompany!)
                    .OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}");
                return new ActionCard
                {
                    Count = invoices.Count, Value = invoices.Sum(i => i.Value),
                    Summary = invoices.Count == 0 ? "Every invoice is on a trip sheet" : string.Join(" · ", byCompany.Take(4)),
                    OldestSince = ordered.FirstOrDefault()?.Date, OldestLabel = ordered.FirstOrDefault()?.TransactionNumber,
                    Rows = ordered.Take(Take).Select(i => new ActionRow
                    {
                        Title = $"{i.TransactionNumber} · {i.CustomerName}", Detail = i.SourceCompany, Since = i.Date, Amount = i.Value,
                        Tone = (today - i.Date.Date).TotalDays >= 14 ? "danger" : (today - i.Date.Date).TotalDays >= 5 ? "warn" : "info"
                    }).ToList()
                };
            });
        }

        // ── Stock: transfers in transit ─────────────────────────────────────────────────────

        /// <summary>Internal stock transfers requested or on the road and not yet received.</summary>
        [HttpGet("transfers-open")]
        [RequireModule("stock_management", "logistics")]
        public async Task<ActionResult<ActionCard>> TransfersOpen()
        {
            return await Cached("transfers-open", async () =>
            {
                var open = await _db.StockTransfers.AsNoTracking()
                    .Where(t => t.Status == "Pending" || t.Status == "In Transit" || t.Status == "InTransit")
                    .Select(t => new
                    {
                        t.TransferNumber, t.Status, t.Quantity, t.RequestedDate, t.ShippedDate,
                        From = _db.Warehouses.Where(w => w.Id == t.FromWarehouseId).Select(w => w.Code ?? w.Name).FirstOrDefault(),
                        To = _db.Warehouses.Where(w => w.Id == t.ToWarehouseId).Select(w => w.Code ?? w.Name).FirstOrDefault(),
                        Item = _db.Commodities.Where(c => c.Id == t.CommodityId).Select(c => c.Name).FirstOrDefault()
                    })
                    .ToListAsync();
                var rows = open.Select(t => new { t, Since = t.ShippedDate ?? t.RequestedDate, Moving = t.Status != "Pending" })
                    .OrderBy(x => x.Since).ToList();
                var moving = rows.Count(r => r.Moving);
                return new ActionCard
                {
                    Count = rows.Count,
                    Summary = rows.Count == 0 ? "No stock between warehouses" : $"{moving} on the road · {rows.Count - moving} waiting to leave",
                    OldestSince = rows.FirstOrDefault()?.Since, OldestLabel = rows.FirstOrDefault()?.t.TransferNumber,
                    Rows = rows.Take(Take).Select(x => new ActionRow
                    {
                        Title = $"{x.t.From} → {x.t.To} · {x.t.Item ?? "Stock"}",
                        Detail = $"{x.t.TransferNumber} · {x.t.Quantity.ToString("0.##", CultureInfo.InvariantCulture)} units · {(x.Moving ? "on the road" : "not left yet")}",
                        Since = x.Since, Tone = (DateTime.Now - x.Since).TotalDays >= 5 ? "danger" : x.Moving ? "info" : "warn"
                    }).ToList()
                };
            });
        }

        // ── Finance: debtors at risk ────────────────────────────────────────────────────────

        /// <summary>Invoices 60+ days on the latest aging per company, split by whether a POD exists to chase with.</summary>
        [HttpGet("debtors-at-risk")]
        [RequireModule("finance", AlsoAllowRoles = "Finance")]
        public async Task<ActionResult<ActionCard>> DebtorsAtRisk()
        {
            return await Cached("debtors-at-risk", async () =>
            {
                var latest = await _db.ArAgingSnapshots.AsNoTracking()
                    .GroupBy(s => s.Company).Select(g => g.OrderByDescending(s => s.AsOfDate).ThenByDescending(s => s.Id).First())
                    .ToListAsync();
                var ids = latest.Select(s => s.Id).ToList();
                var company = latest.ToDictionary(s => s.Id, s => s.Company);
                var items = await _db.ArAgingItems.AsNoTracking()
                    .Where(i => ids.Contains(i.SnapshotId) && i.DocumentType == "IN" && i.Balance > 0 && i.AgeDays >= 60)
                    .Select(i => new { i.SnapshotId, i.CustomerName, i.DocumentNumber, i.DocumentDate, i.Balance, i.AgeDays })
                    .ToListAsync();

                // Every invoice number with a POD, matched in memory: a few thousand rows is far cheaper
                // than a SQL IN list of hundreds of aging numbers OR'd across two columns.
                var withPod = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (items.Count > 0)
                {
                    foreach (var l in await _db.PodDocumentInvoiceLinks.AsNoTracking()
                        .Select(l => new { l.InvoiceNumber, Tx = l.Invoice != null ? l.Invoice.TransactionNumber : null }).ToListAsync())
                    {
                        if (!string.IsNullOrWhiteSpace(l.InvoiceNumber)) withPod.Add(l.InvoiceNumber.Trim());
                        if (!string.IsNullOrWhiteSpace(l.Tx)) withPod.Add(l.Tx.Trim());
                    }
                    var podLoads = await _db.ProofOfDeliveries.AsNoTracking().Select(p => p.LoadId).Distinct().ToListAsync();
                    foreach (var n in await _db.ImportedInvoices.AsNoTracking()
                        .Where(i => i.LoadId != null && podLoads.Contains(i.LoadId.Value))
                        .Select(i => i.TransactionNumber).Distinct().ToListAsync()) withPod.Add(n.Trim());
                }

                // One row per customer: that's who gets the call.
                var customers = items.GroupBy(i => i.CustomerName)
                    .Select(g => new
                    {
                        Name = g.Key, Balance = g.Sum(x => x.Balance), Oldest = g.Max(x => x.AgeDays), Docs = g.Count(),
                        NoPod = g.Count(x => !withPod.Contains(x.DocumentNumber)), Company = company.GetValueOrDefault(g.First().SnapshotId)
                    })
                    .OrderByDescending(c => c.Balance).ToList();
                var podValue = items.Where(i => withPod.Contains(i.DocumentNumber)).Sum(i => i.Balance);
                var noPodValue = items.Sum(i => i.Balance) - podValue;
                var oldest = items.OrderByDescending(i => i.AgeDays).FirstOrDefault();
                return new ActionCard
                {
                    Count = customers.Count, Value = items.Sum(i => i.Balance),
                    Summary = items.Count == 0 ? "Nothing over 60 days" : $"{Rand(podValue)} has a POD to chase with · {Rand(noPodValue)} needs a POD first",
                    OldestSince = oldest == null ? null : DateTime.Today.AddDays(-oldest.AgeDays), OldestLabel = oldest?.CustomerName,
                    Rows = customers.Take(Take).Select(c => new ActionRow
                    {
                        Title = c.Name, Amount = c.Balance, Since = DateTime.Today.AddDays(-c.Oldest),
                        Detail = $"{c.Company} · {c.Docs} {Plural(c.Docs, "invoice", "invoices")}" + (c.NoPod > 0 ? $" · {c.NoPod} without POD" : " · PODs on file"),
                        Tone = c.Oldest >= 120 ? "danger" : "warn",
                        Route = "/finance?tab=aging"
                    }).ToList()
                };
            });
        }

        // ── Finance: remittances to allocate ────────────────────────────────────────────────

        [HttpGet("remittances-new")]
        [RequireModule("finance", AlsoAllowRoles = "Finance")]
        public async Task<ActionResult<ActionCard>> RemittancesNew()
        {
            return await Cached("remittances-new", async () =>
            {
                var rows = await _db.RemittanceEmails.AsNoTracking()
                    .Where(r => r.Status == "New" || r.Status == "Reviewed")
                    .OrderBy(r => r.ReceivedAt)
                    .Select(r => new { r.Id, r.Status, r.ReceivedAt, r.CustomerName, r.FromName, r.FromEmail, r.TotalAmount, r.MatchedBalance, r.InvoiceCount, r.MatchedCount })
                    .ToListAsync();
                var short_ = rows.Count(r => r.TotalAmount.HasValue && r.MatchedBalance > 0 && r.TotalAmount.Value < r.MatchedBalance - 1);
                return new ActionCard
                {
                    Count = rows.Count, Value = rows.Sum(r => r.TotalAmount ?? 0m),
                    Summary = rows.Count == 0 ? "Every remittance is allocated" : $"{rows.Count(r => r.Status == "New")} not opened yet · {short_} short-paid",
                    OldestSince = rows.FirstOrDefault()?.ReceivedAt.ToLocalTime(), OldestLabel = rows.FirstOrDefault() is { } o ? new[] { o.CustomerName, o.FromName, o.FromEmail }.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "Unknown sender" : null,
                    Rows = rows.Take(Take).Select(r => new ActionRow
                    {
                        Title = new[] { r.CustomerName, r.FromName, r.FromEmail }.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "Unknown sender",
                        Detail = (r.InvoiceCount > 0 ? $"{r.MatchedCount}/{r.InvoiceCount} invoices matched" : "No invoices read yet")
                                 + (r.TotalAmount.HasValue && r.MatchedBalance > 0 && r.TotalAmount.Value < r.MatchedBalance - 1 ? $" · short {Rand(r.MatchedBalance - r.TotalAmount.Value)}" : ""),
                        Since = r.ReceivedAt.ToLocalTime(), Amount = r.TotalAmount,
                        Tone = (DateTime.UtcNow - r.ReceivedAt).TotalDays >= 3 ? "danger" : r.Status == "New" ? "warn" : "info",
                        Route = "/finance?tab=remittances"
                    }).ToList()
                };
            });
        }

        // ── Tenders: closing soon ───────────────────────────────────────────────────────────

        private static readonly string[] TenderDone = { "Submitted", "Awarded", "Lost", "Cancelled", "Closed", "Evaluation" };

        /// <summary>Open tenders closing in the next 14 days. "Mine" = tenders I created or am on the team of.</summary>
        [HttpGet("tenders-closing")]
        [RequireModule("tenders")]
        public async Task<ActionResult<ActionCard>> TendersClosing([FromQuery] string? scope)
        {
            var now = SaNow();
            var until = now.Date.AddDays(15);
            var me = Me;
            var mineIds = await _db.TenderTeamMembers.AsNoTracking().Where(t => t.UserId == me).Select(t => t.TenderId).ToListAsync();
            var q = _db.Tenders.AsNoTracking().Where(t => !TenderDone.Contains(t.Status) && t.ClosingDate >= now.Date && t.ClosingDate < until);
            var all = await q.CountAsync();
            var mineQ = q.Where(t => t.CreatedByUserId == me || mineIds.Contains(t.Id));
            var mine = await mineQ.CountAsync();
            var scopes = mine > 0 ? new List<string> { "mine", "all" } : new List<string> { "all" };
            var s = PickScope(scope, scopes);
            var list = await (s == "mine" ? mineQ : q).OrderBy(t => t.ClosingDate)
                .Select(t => new { t.Id, t.TenderNumber, t.Title, t.ClosingDate, t.WorkflowStatus, t.Status, t.CompanyCode, t.EstimatedValue, t.CompulsoryBriefingDate })
                .ToListAsync();
            var thisWeek = list.Count(t => t.ClosingDate < now.Date.AddDays(7));
            return new ActionCard
            {
                Count = list.Count, Value = list.Sum(t => t.EstimatedValue ?? 0m),
                Summary = list.Count == 0 ? "Nothing closing in the next two weeks" : $"{thisWeek} closing this week",
                OldestSince = null, OldestLabel = list.FirstOrDefault()?.TenderNumber,
                Rows = list.Take(Take).Select(t =>
                {
                    var days = (int)Math.Floor((t.ClosingDate - now).TotalDays);
                    return new ActionRow
                    {
                        Title = $"{t.TenderNumber} · {t.Title}",
                        Detail = $"{t.CompanyCode} · {(string.IsNullOrWhiteSpace(t.WorkflowStatus) ? t.Status : t.WorkflowStatus)} · closes {t.ClosingDate:ddd d MMM HH:mm}",
                        DaysLeft = days, Amount = t.EstimatedValue,
                        Tone = days <= 2 ? "danger" : days <= 6 ? "warn" : "info",
                        Route = "/tenders"
                    };
                }).ToList(),
                Scope = s, Scopes = scopes, CountAll = s == "mine" ? all : null
            };
        }

        // ── Tenders: compliance expiring ────────────────────────────────────────────────────

        /// <summary>The current copy of each compliance document (per company and type) that expires within 60 days or already has.</summary>
        [HttpGet("compliance-expiring")]
        [RequireModule("tenders")]
        public async Task<ActionResult<ActionCard>> ComplianceExpiring()
        {
            return await Cached("compliance-expiring", async () =>
            {
                var docs = await _db.ComplianceDocuments.AsNoTracking()
                    .Select(d => new { d.Id, d.CompanyCode, d.DocumentType, d.ExpiryDate })
                    .ToListAsync();
                var current = docs.GroupBy(d => (d.CompanyCode, d.DocumentType)).Select(g => g.OrderByDescending(d => d.ExpiryDate).First());
                var today = DateTime.Today;
                var due = current.Where(d => d.ExpiryDate.Date <= today.AddDays(60)).OrderBy(d => d.ExpiryDate).ToList();
                var expired = due.Count(d => d.ExpiryDate.Date < today);
                return new ActionCard
                {
                    Count = due.Count,
                    Summary = due.Count == 0 ? "Everything valid for 60+ days" : expired > 0 ? $"{expired} already expired" : $"{due.Count(d => d.ExpiryDate.Date <= today.AddDays(14))} within two weeks",
                    OldestLabel = due.FirstOrDefault() is { } f ? $"{f.CompanyCode} {f.DocumentType}" : null,
                    Rows = due.Take(Take).Select(d =>
                    {
                        var days = (int)(d.ExpiryDate.Date - today).TotalDays;
                        return new ActionRow
                        {
                            Title = $"{d.DocumentType} · {d.CompanyCode}", Detail = $"Expires {d.ExpiryDate:d MMM yyyy}", DaysLeft = days,
                            Tone = days < 0 ? "danger" : days <= 14 ? "warn" : "info", Route = "/tenders/compliance"
                        };
                    }).ToList()
                };
            });
        }

        // ── People: contracts ending ────────────────────────────────────────────────────────

        [HttpGet("contracts-ending")]
        [RequireModule("human_resource", AlsoAllowRoles = "HR")]
        public async Task<ActionResult<ActionCard>> ContractsEnding()
        {
            return await Cached("contracts-ending", async () =>
            {
                var today = DateTime.Today;
                var until = today.AddDays(60);
                var rows = await _db.HrEmployees.AsNoTracking()
                    .Where(e => e.Status != "Terminated" && e.ContractEndDate != null && e.ContractEndDate <= until && e.ContractEndDate >= today.AddDays(-30))
                    .OrderBy(e => e.ContractEndDate)
                    .Select(e => new { e.Id, e.FirstName, e.LastName, e.Site, e.Department, e.JobTitle, e.EmploymentType, End = e.ContractEndDate!.Value })
                    .ToListAsync();
                var lapsed = rows.Count(r => r.End.Date < today);
                return new ActionCard
                {
                    Count = rows.Count,
                    Summary = rows.Count == 0 ? "No contracts end in the next 60 days" : lapsed > 0 ? $"{lapsed} already ended and still active" : $"{rows.Count(r => r.End.Date <= today.AddDays(14))} within two weeks",
                    OldestLabel = rows.FirstOrDefault() is { } f ? $"{f.FirstName} {f.LastName}" : null,
                    Rows = rows.Take(Take).Select(r =>
                    {
                        var days = (int)(r.End.Date - today).TotalDays;
                        return new ActionRow
                        {
                            Title = $"{r.FirstName} {r.LastName}",
                            Detail = string.Join(" · ", new[] { r.JobTitle ?? r.Department, r.Site, r.EmploymentType }.Where(x => !string.IsNullOrWhiteSpace(x))),
                            DaysLeft = days, Tone = days < 0 ? "danger" : days <= 14 ? "warn" : "info",
                            Route = "/people"
                        };
                    }).ToList()
                };
            });
        }

        // ── People: open disciplinary cases ─────────────────────────────────────────────────

        [HttpGet("cases-open")]
        [RequireModule("human_resource", AlsoAllowRoles = "HR")]
        public async Task<ActionResult<ActionCard>> CasesOpen()
        {
            return await Cached("cases-open", async () =>
            {
                var today = DateTime.Today;
                var rows = await _db.HrDisciplinaryCases.AsNoTracking()
                    .Where(c => c.Status == "Active" || c.Status == "Open")
                    .Join(_db.HrEmployees, c => c.EmployeeId, e => e.Id, (c, e) => new { c.Id, c.Type, c.Title, c.IssuedDate, c.ExpiryDate, e.FirstName, e.LastName, EmployeeId = e.Id })
                    .ToListAsync();
                // Next review first; cases with no review date follow, oldest first.
                var ordered = rows.OrderBy(r => r.ExpiryDate ?? DateTime.MaxValue).ThenBy(r => r.IssuedDate).ToList();
                var suspensions = rows.Count(r => r.Type.Contains("Suspen", StringComparison.OrdinalIgnoreCase));
                var oldest = rows.OrderBy(r => r.IssuedDate).FirstOrDefault();
                return new ActionCard
                {
                    Count = rows.Count,
                    Summary = rows.Count == 0 ? "No open warnings or suspensions" : $"{rows.Count - suspensions} {Plural(rows.Count - suspensions, "warning", "warnings")} · {suspensions} {Plural(suspensions, "suspension", "suspensions")}",
                    OldestSince = oldest?.IssuedDate, OldestLabel = oldest == null ? null : $"{oldest.FirstName} {oldest.LastName}",
                    Rows = ordered.Take(Take).Select(r => new ActionRow
                    {
                        Title = $"{r.FirstName} {r.LastName} · {r.Type}", Detail = r.Title,
                        Since = r.IssuedDate,
                        DaysLeft = r.ExpiryDate.HasValue ? (int)(r.ExpiryDate.Value.Date - today).TotalDays : null,
                        Tone = r.ExpiryDate.HasValue && r.ExpiryDate.Value.Date <= today ? "danger" : r.Type.Contains("Suspen", StringComparison.OrdinalIgnoreCase) ? "warn" : "info",
                        Route = "/people"
                    }).ToList()
                };
            });
        }

        // ── IT: open tickets ────────────────────────────────────────────────────────────────

        private static int PriorityRank(string p) => p switch { "Critical" => 0, "High" => 1, "Medium" => 2, _ => 3 };

        /// <summary>Open support tickets. "Mine" = assigned to me or logged by me; admins can switch to everyone's.</summary>
        [HttpGet("tickets-open")]
        public async Task<ActionResult<ActionCard>> TicketsOpen([FromQuery] string? scope)
        {
            var me = Me;
            var scopes = IsAdmin ? new List<string> { "mine", "all" } : new List<string> { "mine" };
            var s = PickScope(scope, scopes);
            var open = _db.SupportTickets.AsNoTracking().Where(t => t.Status != "Resolved" && t.Status != "Closed");
            var q = s == "mine" ? open.Where(t => t.AssignedToUserId == me || t.SubmittedByUserId == me) : open;
            var list = (await q.Select(t => new { t.TicketId, t.Title, t.Priority, t.Status, t.SubmittedBy, t.SubmittedDate, t.AssignedTo, t.AssignedToUserId })
                .ToListAsync())
                .OrderBy(t => PriorityRank(t.Priority)).ThenBy(t => t.SubmittedDate).ToList();
            var urgent = list.Count(t => PriorityRank(t.Priority) <= 1);
            var oldest = list.OrderBy(t => t.SubmittedDate).FirstOrDefault();
            return new ActionCard
            {
                Count = list.Count,
                Summary = list.Count == 0 ? "No open tickets" : $"{urgent} high or critical · {list.Count(t => t.AssignedToUserId == me)} assigned to you",
                OldestSince = oldest?.SubmittedDate, OldestLabel = oldest?.Title,
                Rows = list.Take(Take).Select(t => new ActionRow
                {
                    Title = $"#{t.TicketId} · {t.Title}",
                    Detail = $"{t.Priority} · {t.Status} · {(t.AssignedToUserId == me ? "assigned to you" : string.IsNullOrWhiteSpace(t.AssignedTo) ? "not assigned" : t.AssignedTo)} · from {t.SubmittedBy}",
                    Since = t.SubmittedDate, Tone = PriorityRank(t.Priority) == 0 ? "danger" : PriorityRank(t.Priority) == 1 ? "warn" : "info",
                    Route = "/support-ticket"
                }).ToList(),
                Scope = s, Scopes = scopes, CountAll = s == "mine" && IsAdmin ? await open.CountAsync() : null
            };
        }

        // ── Welly: runs a person had to finish ──────────────────────────────────────────────

        /// <summary>Recorded-task runs in the last 14 days where Welly stopped or handed steps back to a person.</summary>
        [HttpGet("welly-handbacks")]
        public async Task<ActionResult<ActionCard>> WellyHandbacks([FromQuery] string? scope)
        {
            var me = Me;
            var scopes = IsAdmin ? new List<string> { "mine", "all" } : new List<string> { "mine" };
            var s = PickScope(scope, scopes);
            var since = DateTime.UtcNow.AddDays(-14);
            var runs = _db.RecordedTaskRuns.AsNoTracking().Where(r => r.StartedAt >= since && (r.Outcome == "stopped" || r.StepsByPerson > 0));
            var q = s == "mine" ? runs.Where(r => r.UserId == me) : runs;
            var list = await q.OrderByDescending(r => r.StartedAt)
                .Select(r => new
                {
                    r.Id, r.RecordedTaskId, r.StartedAt, r.Outcome, r.StopReason, r.StoppedAtStep, r.StepsTotal, r.StepsByPerson, r.UserName,
                    Name = _db.RecordedTasks.Where(t => t.Id == r.RecordedTaskId).Select(t => t.Name).FirstOrDefault()
                })
                .ToListAsync();
            var stopped = list.Count(r => r.Outcome == "stopped");
            var oldest = list.LastOrDefault();
            return new ActionCard
            {
                Count = list.Count,
                Summary = list.Count == 0 ? "Welly finished every run on its own" : $"{stopped} stopped part-way · {list.Count - stopped} finished with help",
                OldestSince = oldest?.StartedAt.ToLocalTime(), OldestLabel = oldest?.Name,
                Rows = list.Take(Take).Select(r => new ActionRow
                {
                    Title = r.Name ?? $"Recording #{r.RecordedTaskId}",
                    Detail = (r.Outcome == "stopped"
                        ? $"Stopped at step {r.StoppedAtStep ?? 0} of {r.StepsTotal}" + (string.IsNullOrWhiteSpace(r.StopReason) ? "" : $": {r.StopReason}")
                        : $"{r.StepsByPerson} of {r.StepsTotal} steps done by a person")
                        + (s == "all" && !string.IsNullOrWhiteSpace(r.UserName) ? $" · {r.UserName}" : ""),
                    Since = r.StartedAt.ToLocalTime(), Tone = r.Outcome == "stopped" ? "warn" : "info"
                }).ToList(),
                Scope = s, Scopes = scopes, CountAll = s == "mine" && IsAdmin ? await runs.CountAsync() : null
            };
        }
    }
}
