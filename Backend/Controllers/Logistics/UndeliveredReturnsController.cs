using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Logistics;
using ProjectTracker.API.Services.Logistics;

namespace ProjectTracker.API.Controllers.Logistics
{
    /// <summary>
    /// Stock › Return stock. Goods went out on a truck against an invoice, couldn't be delivered and came back.
    /// The stock controller looks the invoice up (its lines pre-fill), enters what came back and why, picks the
    /// warehouse, and each line is received back as a "Return" movement in the stock ledger.
    /// Rules: never more than the invoice carried per item, and one return per invoice.
    /// </summary>
    [Authorize]
    [ApiController]
    [Route("api/logistics/undelivered-returns")]
    public class UndeliveredReturnsController : ControllerBase
    {
        public static readonly string[] Reasons = { "Traffic / ran out of time", "Customer closed", "Customer refused", "Wrong address", "Vehicle breakdown", "Other" };

        private readonly ApplicationDbContext _db;
        private readonly ILogger<UndeliveredReturnsController> _logger;
        public UndeliveredReturnsController(ApplicationDbContext db, ILogger<UndeliveredReturnsController> logger) { _db = db; _logger = logger; }

        private int UserId => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;
        private string UserName => User.FindFirstValue(ClaimTypes.Name) ?? User.FindFirstValue("name") ?? User.FindFirstValue(ClaimTypes.Email) ?? "Unknown";

        private static string NormalizeInvoice(string? s) =>
            new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

        // ───────────── Invoice lookup ─────────────

        public record LookupLine(string Key, int? CommodityId, string? CommodityCode, string? CommodityName, string? ProductCode, string? Description,
            decimal InvoicedQuantity, bool Deducted, string? DeductedOn, string? WarehouseName);
        public record LoadRef(int LoadId, string LoadNumber, string Status, int? WarehouseId, string? WarehouseName, bool Deducted, DateTime? Date);
        public record Lookup(string InvoiceNumber, string Company, string? CustomerName, DateTime? InvoiceDate, string Source,
            List<LookupLine> Lines, List<LoadRef> Loads, int? SuggestedWarehouseId, object? AlreadyReturned);

        /// <summary>
        /// What the invoice carried, per stock item. Sage's imported invoice is the source of truth for quantities;
        /// when the invoice hasn't been imported yet the tripsheet lines stand in. Null when nothing is found;
        /// a list of companies when the number exists under more than one and none was chosen.
        /// </summary>
        private async Task<(Lookup? lookup, List<string>? companies)> BuildLookupAsync(string invoice, string? company)
        {
            company = string.IsNullOrWhiteSpace(company) ? null : company.Trim().ToUpperInvariant();

            var sage = await _db.ImportedInvoices.AsNoTracking()
                .Where(i => i.TransactionNumber == invoice && i.TransactionType == "IN")
                .Select(i => new { Company = i.SourceCompany ?? "", i.ProductCode, i.ProductDescription, i.Quantity, i.CustomerName, i.TransactionDate })
                .ToListAsync();
            var sageCompanies = sage.Select(s => s.Company).Distinct().ToList();
            if (company == null && sageCompanies.Count > 1) return (null, sageCompanies);
            if (company != null) sage = sage.Where(s => s.Company == company).ToList();
            var co = company ?? sageCompanies.FirstOrDefault() ?? "";

            // Tripsheet lines carrying the invoice (a line can list several invoices: "IN1, IN2")
            var tripRaw = await _db.StopCommodities.AsNoTracking()
                .Where(sc => sc.InvoiceNumber != null && sc.InvoiceNumber.Contains(invoice) && sc.LoadStop.Load.Status != "Cancelled")
                .Select(sc => new
                {
                    sc.Id, sc.LoadStop.LoadId, sc.LoadStop.Load.LoadNumber, sc.LoadStop.Load.Status, sc.LoadStop.Load.WarehouseId,
                    WarehouseName = sc.LoadStop.Load.Warehouse != null ? sc.LoadStop.Load.Warehouse.Name : null,
                    Date = sc.LoadStop.Load.ActualPickupDate ?? sc.LoadStop.Load.ScheduledPickupDate ?? sc.LoadStop.Load.CreatedAt,
                    sc.CommodityId, sc.ProductCode, sc.InvoiceNumber, sc.Quantity, sc.Comment,
                    CommodityName = sc.CommodityId != null ? sc.Commodity.Name : null,
                    CommodityCode = sc.CommodityId != null ? sc.Commodity.Code : null,
                    Category = sc.CommodityId != null ? sc.Commodity.Category : null
                })
                .ToListAsync();
            var trip = tripRaw.Where(t => LoadStockGuard.InvoiceTokens(t.InvoiceNumber).Contains(invoice)).ToList();
            // Same number under another company: keep tripsheet lines whose item belongs to the chosen company
            if (co != "" && trip.Any(t => t.Category != null))
            {
                var coName = CommodityCodeMatcher.NormalizeCompany(co);
                var mine = trip.Where(t => t.Category == null || CommodityCodeMatcher.NormalizeCompany(t.Category) == coName).ToList();
                if (mine.Count > 0) trip = mine;
            }

            if (sage.Count == 0 && trip.Count == 0) return (null, null);

            // Loads that took this invoice, and whether their stock came off (live Dispatch rows)
            var loadIds = trip.Select(t => t.LoadId).Distinct().ToList();
            var dispatched = await _db.WarehouseStockMovements.AsNoTracking()
                .Where(m => m.LoadId != null && loadIds.Contains(m.LoadId.Value) && m.MovementType == "Dispatch"
                         && m.Status == "Approved" && m.ReversedByMovementId == null)
                .Select(m => new { LoadId = m.LoadId!.Value, m.CommodityId, m.WarehouseId })
                .ToListAsync();
            var loads = trip.GroupBy(t => t.LoadId)
                .Select(g => new LoadRef(g.Key, g.First().LoadNumber, g.First().Status, g.First().WarehouseId, g.First().WarehouseName,
                    dispatched.Any(d => d.LoadId == g.Key), g.First().Date))
                .OrderByDescending(l => l.Date).ToList();

            string? DeductedOn(int? commodityId) => commodityId == null ? null :
                loads.FirstOrDefault(l => dispatched.Any(d => d.LoadId == l.LoadId && d.CommodityId == commodityId))?.LoadNumber;

            var lines = new List<LookupLine>();
            string source;
            if (sage.Count > 0)
            {
                source = "invoice";
                var grouped = sage.Where(s => !string.IsNullOrWhiteSpace(s.ProductCode))
                    .GroupBy(s => s.ProductCode.Trim())
                    .Select(g => new { Code = g.Key, Desc = g.First().ProductDescription, Qty = g.Sum(x => x.Quantity) })
                    .Where(g => g.Qty > 0).ToList();
                var map = await CommodityCodeMatcher.BuildAsync(_db, grouped.Select(g => g.Code));
                foreach (var g in grouped)
                {
                    // The tripsheet's own link wins (it is what dispatch deducted); else match the code for the company
                    var tl = trip.FirstOrDefault(t => t.CommodityId != null && CommodityCodeMatcher.Normalize(t.ProductCode) == CommodityCodeMatcher.Normalize(g.Code))
                          ?? trip.FirstOrDefault(t => t.CommodityId != null && CommodityCodeMatcher.Normalize(t.CommodityCode) == CommodityCodeMatcher.Normalize(g.Code));
                    var cid = tl?.CommodityId ?? CommodityCodeMatcher.Match(map, g.Code, co);
                    if (cid == null && grouped.Count == 1)
                    {
                        var only = trip.Where(t => t.CommodityId != null).Select(t => t.CommodityId).Distinct().ToList();
                        if (only.Count == 1) cid = only[0];
                    }
                    lines.Add(new LookupLine(g.Code, cid, null, null, g.Code, g.Desc, g.Qty, DeductedOn(cid) != null, DeductedOn(cid), null));
                }
            }
            else
            {
                source = "tripsheet";
                // Not imported from Sage yet: the latest tripsheet that carried it stands in for the invoice
                var latest = loads.FirstOrDefault(l => l.Deducted) ?? loads.First();
                foreach (var g in trip.Where(t => t.LoadId == latest.LoadId && t.Quantity > 0)
                                      .GroupBy(t => t.CommodityId?.ToString() ?? "line-" + t.Id))
                {
                    var f = g.First();
                    lines.Add(new LookupLine(g.Key, f.CommodityId, null, null, f.ProductCode, f.CommodityName ?? f.Comment, g.Sum(x => x.Quantity),
                        DeductedOn(f.CommodityId) != null, DeductedOn(f.CommodityId), null));
                }
            }

            // Fill in the stock item names for display
            var ids = lines.Where(l => l.CommodityId != null).Select(l => l.CommodityId!.Value).Distinct().ToList();
            var names = await _db.Commodities.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => new { c.Code, c.Name });
            lines = lines.Select(l => l.CommodityId != null && names.TryGetValue(l.CommodityId.Value, out var n)
                ? l with { CommodityCode = n.Code, CommodityName = n.Name } : l).ToList();

            var suggested = loads.FirstOrDefault(l => l.Deducted)?.WarehouseId
                ?? dispatched.Select(d => (int?)d.WarehouseId).FirstOrDefault()
                ?? loads.FirstOrDefault()?.WarehouseId;

            var prior = await _db.UndeliveredReturns.AsNoTracking()
                .Where(r => r.InvoiceNumber == invoice && (co == "" || r.Company == co || r.Company == ""))
                .Select(r => new { r.Id, r.CreatedAt, r.CreatedByName, r.Reason, Warehouse = _db.Warehouses.Where(w => w.Id == r.WarehouseId).Select(w => w.Name).FirstOrDefault() })
                .FirstOrDefaultAsync();

            var first = sage.FirstOrDefault();
            return (new Lookup(invoice, co, first?.CustomerName, first?.TransactionDate, source, lines, loads, suggested, prior), null);
        }

        // GET api/logistics/undelivered-returns/lookup?invoice=IN148594&company=ACM
        [HttpGet("lookup")]
        public async Task<IActionResult> LookupInvoice([FromQuery] string invoice, [FromQuery] string? company = null)
        {
            var inv = NormalizeInvoice(invoice);
            if (inv.Length < 4) return BadRequest(new { message = "Enter the invoice number, e.g. IN148594" });
            var (lookup, companies) = await BuildLookupAsync(inv, company);
            if (companies != null)
                return Ok(new { needsCompany = true, invoiceNumber = inv, companies });
            if (lookup == null)
                return NotFound(new { message = $"No invoice {inv} found in the imported sales or on any tripsheet." });
            return Ok(lookup);
        }

        // ───────────── Book the return ─────────────

        public class CreateLine { public int CommodityId { get; set; } public decimal Quantity { get; set; } }
        public class CreateReq
        {
            public string InvoiceNumber { get; set; } = "";
            public string? Company { get; set; }
            public int WarehouseId { get; set; }
            public string Reason { get; set; } = "";
            public string? Notes { get; set; }
            public List<CreateLine> Lines { get; set; } = new();
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CreateReq req)
        {
            if (!await StockAccess.IsStockControllerAsync(_db, User))
                return StatusCode(403, new { message = StockAccess.NotStockController });

            var inv = NormalizeInvoice(req.InvoiceNumber);
            var reason = (req.Reason ?? "").Trim();
            if (inv.Length < 4) return BadRequest(new { message = "Enter the invoice number" });
            if (reason.Length == 0) return BadRequest(new { message = "Give the reason the stock came back" });
            if (reason.Length > 100) return BadRequest(new { message = "Keep the reason under 100 characters; use the notes for detail" });
            var notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim();
            if (notes != null && notes.Length > 1000) return BadRequest(new { message = "Notes are limited to 1000 characters" });
            var warehouse = await _db.Warehouses.AsNoTracking().FirstOrDefaultAsync(w => w.Id == req.WarehouseId);
            if (warehouse == null) return BadRequest(new { message = "Choose the warehouse the stock came back to" });

            var (lookup, companies) = await BuildLookupAsync(inv, req.Company);
            if (companies != null) return BadRequest(new { message = $"{inv} exists under {string.Join(", ", companies)}. Choose the company." });
            if (lookup == null) return NotFound(new { message = $"No invoice {inv} found in the imported sales or on any tripsheet." });
            if (lookup.AlreadyReturned != null)
                return Conflict(new { message = $"{inv} has already been returned. Each invoice can be returned once.", alreadyReturned = lookup.AlreadyReturned });

            var wanted = (req.Lines ?? new()).Where(l => l.Quantity != 0).GroupBy(l => l.CommodityId)
                .Select(g => new { CommodityId = g.Key, Qty = g.Sum(x => x.Quantity) }).ToList();
            if (wanted.Count == 0) return BadRequest(new { message = "Enter the quantity that came back on at least one line" });
            if (wanted.Any(w => w.Qty < 0)) return BadRequest(new { message = "Quantities can't be negative" });

            var invoiced = lookup.Lines.Where(l => l.CommodityId != null).GroupBy(l => l.CommodityId!.Value)
                .ToDictionary(g => g.Key, g => new { Qty = g.Sum(x => x.InvoicedQuantity), Line = g.First() });
            var notOnInvoice = wanted.Where(w => !invoiced.ContainsKey(w.CommodityId)).ToList();
            if (notOnInvoice.Count > 0) return BadRequest(new { message = $"{notOnInvoice.Count} line(s) aren't on invoice {inv}. Only the invoice's own items can come back." });
            var over = wanted.Where(w => w.Qty > invoiced[w.CommodityId].Qty).ToList();
            if (over.Count > 0)
            {
                var o = over[0]; var line = invoiced[o.CommodityId].Line;
                return BadRequest(new { message = $"{line.CommodityCode ?? line.ProductCode}: {o.Qty:0.##} is more than the {invoiced[o.CommodityId].Qty:0.##} on invoice {inv}." });
            }

            var load = lookup.Loads.FirstOrDefault(l => l.Deducted) ?? lookup.Loads.FirstOrDefault();
            var ret = new UndeliveredReturn
            {
                InvoiceNumber = inv, Company = lookup.Company, CustomerName = lookup.CustomerName, WarehouseId = warehouse.Id,
                LoadId = load?.LoadId, LoadNumber = load?.LoadNumber, Reason = reason, Notes = notes,
                CreatedBy = UserId, CreatedByName = UserName, CreatedAt = DateTime.UtcNow
            };

            await using var tx = await _db.Database.BeginTransactionAsync();
            try
            {
                _db.UndeliveredReturns.Add(ret);
                await _db.SaveChangesAsync(); // claims the invoice (unique index) before any stock moves

                var reference = lookup.Company == "" ? inv : $"{inv} ({lookup.Company})";
                var why = $"Undelivered — {reason}. Invoice {inv}{(load != null ? " on " + load.LoadNumber : "")}{(lookup.CustomerName != null ? ", " + lookup.CustomerName : "")}"
                          + (notes != null ? ". " + notes : "");
                if (why.Length > 500) why = why[..500];
                foreach (var w in wanted.Where(w => w.Qty > 0))
                {
                    var src = invoiced[w.CommodityId].Line;
                    var m = await StockLedger.ApplyAsync(_db, warehouse.Id, w.CommodityId, "Return", w.Qty, null, null, reference, why, UserName);
                    await _db.SaveChangesAsync();
                    ret.Lines.Add(new UndeliveredReturnLine
                    {
                        CommodityId = w.CommodityId, ProductCode = src.ProductCode ?? src.CommodityCode, ProductDescription = src.Description ?? src.CommodityName,
                        InvoicedQuantity = invoiced[w.CommodityId].Qty, ReturnedQuantity = w.Qty, MovementId = m.Id
                    });
                }
                _db.AuditLogs.Add(new Models.AuditLog
                {
                    UserId = UserId == 0 ? null : UserId, UserName = UserName, UserEmail = User.FindFirstValue(ClaimTypes.Email),
                    Action = "Created", Category = "stock", EntityType = "UndeliveredReturn",
                    Description = $"Undelivered stock on {inv} returned to {warehouse.Name}: {reason}",
                    Details = JsonSerializer.Serialize(new { invoice = inv, lookup.Company, warehouse = warehouse.Name, reason, notes, lines = wanted }),
                    CreatedAt = DateTime.UtcNow
                });
                await _db.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
            {
                await tx.RollbackAsync();
                return Conflict(new { message = $"{inv} has just been returned by someone else. Each invoice can be returned once." });
            }
            catch (InvalidOperationException ex)
            {
                await tx.RollbackAsync();
                return BadRequest(new { message = ex.Message });
            }
            catch (Exception ex) when (StockLedger.IsStockConflict(ex))
            {
                await tx.RollbackAsync();
                return Conflict(new { message = StockLedger.ConflictMessage });
            }

            _logger.LogInformation("Undelivered return {Id}: {Invoice} → {Warehouse} ({Lines} line(s)) by {User}", ret.Id, inv, warehouse.Name, ret.Lines.Count, UserName);
            return Ok(Dto(ret, warehouse.Name));
        }

        // GET api/logistics/undelivered-returns?take=100
        [HttpGet]
        public async Task<IActionResult> List([FromQuery] int take = 100)
        {
            var rows = await _db.UndeliveredReturns.AsNoTracking().Include(r => r.Lines)
                .OrderByDescending(r => r.CreatedAt).Take(Math.Clamp(take, 1, 500)).ToListAsync();
            var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
            var whs = await _db.Warehouses.AsNoTracking().Where(w => whIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Name);
            return Ok(rows.Select(r => Dto(r, whs.TryGetValue(r.WarehouseId, out var n) ? n : null)));
        }

        [HttpGet("reasons")]
        public IActionResult GetReasons() => Ok(Reasons);

        private static object Dto(UndeliveredReturn r, string? warehouse) => new
        {
            r.Id, r.InvoiceNumber, r.Company, r.CustomerName, r.WarehouseId, warehouse, r.LoadId, r.LoadNumber, r.Reason, r.Notes,
            r.CreatedBy, r.CreatedByName, r.CreatedAt,
            lines = r.Lines.Select(l => new { l.Id, l.CommodityId, l.ProductCode, l.ProductDescription, l.InvoicedQuantity, l.ReturnedQuantity, l.MovementId }),
            totalQty = r.Lines.Sum(l => l.ReturnedQuantity)
        };
    }
}
