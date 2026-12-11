using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.CallCentre;
using ProjectTracker.API.Services.CallCentre;

namespace ProjectTracker.API.Controllers.CallCentre
{
    /// <summary>
    /// The Call Centre catalogue: items in stock (the stock-on-hand upload, per warehouse building; the company comes from the
    /// building's name), with pictures, a selling note, quantity available and a typical selling price (median of invoiced
    /// unit prices over 12 months, private customers first). "Push these" = slow movers (government not buying, or many months
    /// of cover). Agents never get cost prices; supervisors also see stock value at cost.
    /// </summary>
    [ApiController]
    [Route("api/call-centre/catalogue")]
    [Authorize]
    [RequireModule("call_centre")]
    public class CallCentreCatalogueController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly CallCentreAccess _access;
        private readonly CallCentreSalesService _sales;
        private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _cache;

        public CallCentreCatalogueController(ApplicationDbContext db, CallCentreAccess access, CallCentreSalesService sales, Microsoft.Extensions.Caching.Memory.IMemoryCache cache)
        { _db = db; _access = access; _sales = sales; _cache = cache; }

        private record Item(string Company, string ItemCode, string Description, string Uom, decimal Qty, decimal CostValue, DateTime UpdatedAt);

        /// <summary>One stock item with its sales picture; the slow part of building the catalogue, cached briefly.</summary>
        private record Computed(string Company, string ItemCode, string Description, string Uom, decimal Qty, decimal CostValue, DateTime UpdatedAt,
                                decimal? TypicalPrice, bool IsSlow, decimal? CoverMonths, decimal SoldWindow, decimal GovSoldWindow, decimal PrivateSoldWindow, DateTime? LastSold);

        private async Task<List<Computed>> BuildAsync(CallCentreSettingsDto settings)
        {
            var stockAsAt = await _db.BuildingInventory.AsNoTracking().MaxAsync(b => (DateTime?)b.UpdatedAt);
            var key = $"cc-catalogue:{settings.SlowWindowDays}:{settings.SlowCoverMonths}:{stockAsAt?.Ticks}";
            if (_cache.TryGetValue(key, out List<Computed>? hit) && hit != null) return hit;

            var stock = await _db.BuildingInventory.AsNoTracking().Where(b => b.QuantityOnHand > 0)
                .Select(b => new { b.ItemCode, b.ItemDescription, b.Uom, b.QuantityOnHand, b.QuantityReserved, b.UnitCost, b.UpdatedAt, BuildingName = b.Building!.Name, BuildingCode = b.Building.Code })
                .ToListAsync();

            var since = CallCentreAccess.NowSast.Date.AddDays(-settings.SlowWindowDays);
            var year = CallCentreAccess.NowSast.Date.AddMonths(-12);
            var codes = stock.Select(s => s.ItemCode).Distinct().ToList();
            var sold = new List<(string Company, string Code, string Cust, string Name, DateTime Date, decimal Qty, decimal Amount)>();
            foreach (var chunk in codes.Chunk(1000))
            {
                var part = await _db.ImportedInvoices.AsNoTracking()
                    .Where(i => i.TransactionDate >= year && chunk.Contains(i.ProductCode))
                    .Select(i => new { i.SourceCompany, i.ProductCode, i.CustomerNumber, i.CustomerName, i.TransactionDate, i.Quantity, i.SalesAmount }).ToListAsync();
                sold.AddRange(part.Select(p => (CallCentreRules.CanonicalCompany(p.SourceCompany), p.ProductCode, p.CustomerNumber, p.CustomerName, p.TransactionDate, p.Quantity, p.SalesAmount)));
            }
            var kinds = new Dictionary<string, CustomerKind>();
            foreach (var s in sold.Select(s => (s.Company, s.Cust, s.Name)).Distinct())
                kinds[CallCentreRules.LinkKey(s.Company, s.Cust)] = await _sales.ClassifyAsync(s.Company, s.Cust, s.Name);
            CustomerKind KindOf((string Company, string Code, string Cust, string Name, DateTime Date, decimal Qty, decimal Amount) s) =>
                kinds.GetValueOrDefault(CallCentreRules.LinkKey(s.Company, s.Cust));
            var soldByCode = sold.GroupBy(s => s.Code).ToDictionary(g => g.Key, g => g.ToList());

            // Each stock line belongs to one company: the building's company (or, for shared buildings, the one that sold most of it).
            var items = new List<Item>();
            foreach (var s in stock)
            {
                var cands = CallCentreRules.CompaniesInName(s.BuildingName);
                if (cands.Count == 0) continue;
                var pick = cands.Count == 1 ? cands[0]
                    : cands.OrderByDescending(c => soldByCode.GetValueOrDefault(s.ItemCode)?.Where(x => x.Company == c).Sum(x => x.Qty) ?? 0).First();
                items.Add(new Item(pick, s.ItemCode, s.ItemDescription ?? s.ItemCode, s.Uom, Math.Max(0, s.QuantityOnHand - s.QuantityReserved),
                                   s.QuantityOnHand * (s.UnitCost ?? 0), s.UpdatedAt));
            }
            var result = items.GroupBy(i => (i.Company, i.ItemCode))
                .Select(g => new Item(g.Key.Company, g.Key.ItemCode, g.First().Description, g.First().Uom, g.Sum(i => i.Qty), g.Sum(i => i.CostValue), g.Max(i => i.UpdatedAt)))
                .Where(i => i.Qty > 0)
                .Select(i =>
                {
                    var lines = soldByCode.GetValueOrDefault(i.ItemCode)?.Where(x => x.Company == i.Company).ToList() ?? new();
                    var window = lines.Where(x => x.Date >= since).ToList();
                    var gov = window.Where(x => KindOf(x) == CustomerKind.Government).Sum(x => x.Qty);
                    var slow = CallCentreRules.ClassifySlowMover(i.Qty, window.Sum(x => x.Qty), gov, settings.SlowWindowDays, settings.SlowCoverMonths);
                    var priced = lines.Where(x => x.Qty > 0 && x.Amount > 0).ToList();
                    var privatePrices = priced.Where(x => KindOf(x) == CustomerKind.Private).Select(x => x.Amount / x.Qty).ToList();
                    var price = CallCentreRules.Median(privatePrices.Count >= 3 ? privatePrices : priced.Select(x => x.Amount / x.Qty));
                    return new Computed(i.Company, i.ItemCode, i.Description, i.Uom, i.Qty, i.CostValue, i.UpdatedAt,
                        price.HasValue ? Math.Round(price.Value, 2) : null, slow.IsSlow, slow.CoverMonths, window.Sum(x => x.Qty), gov,
                        window.Where(x => KindOf(x) == CustomerKind.Private).Sum(x => x.Qty), lines.Count == 0 ? null : lines.Max(x => x.Date));
                }).ToList();
            _cache.Set(key, result, TimeSpan.FromMinutes(10));
            return result;
        }

        [HttpGet]
        public async Task<ActionResult> List([FromQuery] string? company, [FromQuery] string? q, [FromQuery] bool slowOnly = false,
                                             [FromQuery] int page = 1, [FromQuery] int pageSize = 60)
        {
            var v = await _access.ForAsync(User);
            var settings = await _access.SettingsAsync();
            var co = string.IsNullOrWhiteSpace(company) ? null : CallCentreRules.CanonicalCompany(company);

            var merged = (await BuildAsync(settings)).Where(i => v.Scope.Allows(i.Company) && (co == null || i.Company == co));
            if (!string.IsNullOrWhiteSpace(q))
            {
                var t = q.Trim();
                merged = merged.Where(i => i.ItemCode.Contains(t, StringComparison.OrdinalIgnoreCase) || i.Description.Contains(t, StringComparison.OrdinalIgnoreCase));
            }

            var images = (await _db.CatalogueItemImages.AsNoTracking().Select(x => new { x.Id, x.ItemCode, x.Company, x.IsMain }).ToListAsync())
                .GroupBy(x => x.ItemCode.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.ToList());
            var notes = (await _db.CatalogueItemNotes.AsNoTracking().ToListAsync()).GroupBy(n => n.ItemCode.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First().Note);

            var rows = merged.Select(i =>
            {
                var imgs = images.GetValueOrDefault(i.ItemCode.ToUpperInvariant())?.Where(x => x.Company == null || x.Company == i.Company).ToList();
                var main = imgs?.OrderByDescending(x => x.IsMain).ThenBy(x => x.Id).FirstOrDefault();
                return new
                {
                    i.Company, i.ItemCode, i.Description, i.Uom, qtyAvailable = i.Qty,
                    typicalPrice = i.TypicalPrice, isSlow = i.IsSlow, coverMonths = i.CoverMonths,
                    soldWindow = i.SoldWindow, govSoldWindow = i.GovSoldWindow, privateSoldWindow = i.PrivateSoldWindow, lastSold = i.LastSold,
                    imageId = main?.Id, imageCount = imgs?.Count ?? 0,
                    note = notes.GetValueOrDefault(i.ItemCode.ToUpperInvariant()),
                    stockValueAtCost = v.IsSupervisor ? Math.Round(i.CostValue, 2) : (decimal?)null,
                    stockAsAt = i.UpdatedAt,
                    sortValue = i.CostValue,
                };
            });
            if (slowOnly) rows = rows.Where(r => r.isSlow);
            var all = rows.OrderByDescending(r => r.isSlow).ThenByDescending(r => r.sortValue).ToList();
            pageSize = Math.Clamp(pageSize, 1, 200); page = Math.Max(1, page);
            return Ok(new
            {
                total = all.Count, slowCount = all.Count(r => r.isSlow), page, pageSize,
                windowDays = settings.SlowWindowDays, coverMonths = settings.SlowCoverMonths,
                stockAsAt = all.Count == 0 ? (DateTime?)null : all.Max(r => r.stockAsAt),
                items = all.Skip((page - 1) * pageSize).Take(pageSize).Select(r => new
                {
                    r.Company, r.ItemCode, r.Description, r.Uom, r.qtyAvailable, r.typicalPrice, r.isSlow, r.coverMonths, r.soldWindow, r.govSoldWindow,
                    r.privateSoldWindow, r.lastSold, r.imageId, r.imageCount, r.note, r.stockValueAtCost,
                }),
            });
        }

        [HttpGet("{itemCode}/images")]
        public async Task<ActionResult> Images(string itemCode) =>
            Ok(await _db.CatalogueItemImages.AsNoTracking().Where(x => x.ItemCode == itemCode)
                .OrderByDescending(x => x.IsMain).ThenBy(x => x.Id).Select(x => new { x.Id, x.Company, x.IsMain, x.UploadedAt }).ToListAsync());

        /// <summary>The picture itself. Anonymous so &lt;img&gt; tags work (product photos only).</summary>
        [HttpGet("images/{id:int}")]
        [AllowAnonymous]
        [ResponseCache(Duration = 86400)]
        public async Task<ActionResult> Image(int id)
        {
            var img = await _db.CatalogueItemImages.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.Data, x.ContentType }).FirstOrDefaultAsync();
            return img == null ? NotFound() : File(img.Data, img.ContentType);
        }

        private static readonly string[] Allowed = { "image/jpeg", "image/png", "image/webp" };

        [HttpPost("{itemCode}/images")]
        [RequestSizeLimit(6_000_000)]
        public async Task<ActionResult> Upload(string itemCode, IFormFile file, [FromForm] string? company)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            if (file == null || file.Length == 0) return BadRequest(new { message = "Choose a picture." });
            if (file.Length > 5_000_000) return BadRequest(new { message = "Pictures must be under 5 MB." });
            if (!Allowed.Contains(file.ContentType)) return BadRequest(new { message = "Use a JPG, PNG or WebP picture." });
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            var code = itemCode.Trim();
            var hasMain = await _db.CatalogueItemImages.AnyAsync(x => x.ItemCode == code && x.IsMain);
            var co = string.IsNullOrWhiteSpace(company) ? null : CallCentreRules.CanonicalCompany(company);
            var img = new CatalogueItemImage
            {
                ItemCode = code, Company = co != null && CallCentreAccess.Companies.Contains(co) ? co : null,
                Data = ms.ToArray(), ContentType = file.ContentType, IsMain = !hasMain, UploadedByUserId = v.UserId, UploadedAt = CallCentreAccess.NowSast,
            };
            _db.CatalogueItemImages.Add(img);
            await _db.SaveChangesAsync();
            return Ok(new { img.Id });
        }

        [HttpPost("images/{id:int}/main")]
        public async Task<ActionResult> MakeMain(int id)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            var img = await _db.CatalogueItemImages.FirstOrDefaultAsync(x => x.Id == id);
            if (img == null) return NotFound();
            await _db.CatalogueItemImages.Where(x => x.ItemCode == img.ItemCode && x.IsMain).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsMain, false));
            img.IsMain = true;
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }

        [HttpDelete("images/{id:int}")]
        public async Task<ActionResult> DeleteImage(int id)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            var img = await _db.CatalogueItemImages.FirstOrDefaultAsync(x => x.Id == id);
            if (img == null) return NotFound();
            _db.CatalogueItemImages.Remove(img);
            await _db.SaveChangesAsync();
            if (img.IsMain)
            {
                var next = await _db.CatalogueItemImages.Where(x => x.ItemCode == img.ItemCode).OrderBy(x => x.Id).FirstOrDefaultAsync();
                if (next != null) { next.IsMain = true; await _db.SaveChangesAsync(); }
            }
            return Ok(new { ok = true });
        }

        public class NoteIn { public string? Note { get; set; } }

        [HttpPut("{itemCode}/note")]
        public async Task<ActionResult> SaveNote(string itemCode, [FromBody] NoteIn body)
        {
            var v = await _access.ForAsync(User);
            if (!v.IsSupervisor) return Forbid();
            var code = itemCode.Trim();
            var row = await _db.CatalogueItemNotes.FirstOrDefaultAsync(x => x.ItemCode == code);
            var text = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
            if (text != null && text.Length > 2000) text = text[..2000];
            if (row == null) _db.CatalogueItemNotes.Add(new CatalogueItemNote { ItemCode = code, Note = text, UpdatedByUserId = v.UserId, UpdatedAt = CallCentreAccess.NowSast });
            else { row.Note = text; row.UpdatedByUserId = v.UserId; row.UpdatedAt = CallCentreAccess.NowSast; }
            await _db.SaveChangesAsync();
            return Ok(new { ok = true });
        }
    }
}
