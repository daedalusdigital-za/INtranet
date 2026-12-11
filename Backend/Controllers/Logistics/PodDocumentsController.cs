using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Logistics;
using ProjectTracker.API.Services;

namespace ProjectTracker.API.Controllers.Logistics
{
    [Authorize]
    [ApiController]
    [Route("api/[controller]")]
    public class PodDocumentsController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<PodDocumentsController> _logger;
        private readonly string _storagePath;
        private readonly ProjectTracker.API.Services.Flows.IPodHandoff? _podHandoff;

        public PodDocumentsController(
            ApplicationDbContext context,
            ILogger<PodDocumentsController> logger,
            IConfiguration configuration,
            ProjectTracker.API.Services.Flows.IPodHandoff? podHandoff = null)
        {
            _context = context;
            _logger = logger;
            _podHandoff = podHandoff;
            var basePath = configuration.GetValue<string>("DocumentsPath")
                ?? Path.Combine(Directory.GetCurrentDirectory(), "uploads");
            _storagePath = Path.Combine(basePath, "Logistics", "POD-Documents");
        }

        private int? CurrentUserId() => int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

        /// <summary>
        /// Get all POD documents with filtering
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetAll(
            [FromQuery] string? region,
            [FromQuery] string? driverName,
            [FromQuery] int? driverId,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            [FromQuery] int? month,
            [FromQuery] int? year,
            [FromQuery] string? linkStatus,
            [FromQuery] string? search,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50)
        {
            var query = _context.PodDocuments
                .Include(p => p.InvoiceLinks)
                    .ThenInclude(l => l.Invoice)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                query = query.Where(p =>
                    (p.PodNumber != null && p.PodNumber.Contains(s)) ||
                    (p.DriverName != null && p.DriverName.Contains(s)) ||
                    (p.FileName != null && p.FileName.Contains(s)) ||
                    (p.OriginalFileName != null && p.OriginalFileName.Contains(s)) ||
                    (p.Notes != null && p.Notes.Contains(s)) ||
                    (p.Region != null && p.Region.Contains(s)) ||
                    (p.Load != null && p.Load.LoadNumber.Contains(s)) ||
                    (p.Invoice != null && p.Invoice.TransactionNumber.Contains(s)) ||
                    p.InvoiceLinks.Any(l => (l.InvoiceNumber != null && l.InvoiceNumber.Contains(s)) || (l.Invoice != null && l.Invoice.TransactionNumber.Contains(s))));
            }
            if (!string.IsNullOrEmpty(region))
                query = query.Where(p => p.Region == region);

            if (!string.IsNullOrEmpty(driverName))
                query = query.Where(p => p.DriverName.Contains(driverName));

            if (driverId.HasValue)
                query = query.Where(p => p.DriverId == driverId.Value);

            if (fromDate.HasValue)
                query = query.Where(p => p.DeliveryDate >= fromDate.Value);

            if (toDate.HasValue)
                query = query.Where(p => p.DeliveryDate <= toDate.Value);

            if (month.HasValue)
                query = query.Where(p => p.DeliveryDate.Month == month.Value);

            if (year.HasValue)
                query = query.Where(p => p.DeliveryDate.Year == year.Value);

            if (!string.IsNullOrEmpty(linkStatus))
            {
                // A typed number still waiting for its invoice to be imported (link with no invoice) is not a link yet.
                if (linkStatus == "linked")
                    query = query.Where(p => p.LoadId != null || p.InvoiceId != null || p.InvoiceLinks.Any(l => l.InvoiceId != null));
                else if (linkStatus == "not-linked")
                    query = query.Where(p => p.LoadId == null && p.InvoiceId == null && !p.InvoiceLinks.Any(l => l.InvoiceId != null));
            }

            var total = await query.CountAsync();

            var pods = await query
                .OrderByDescending(p => p.DeliveryDate)
                .ThenBy(p => p.DriverName)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(p => new
                {
                    p.Id,
                    p.PodNumber,
                    p.DriverId,
                    p.DriverName,
                    p.DeliveryDate,
                    p.Region,
                    p.FileName,
                    p.OriginalFileName,
                    p.ContentType,
                    p.FileSize,
                    p.Notes,
                    p.UploadedAt,
                    p.CreatedAt,
                    p.LoadId,
                    LoadNumber = p.Load != null ? p.Load.LoadNumber : null,
                    p.InvoiceId,
                    InvoiceNumber = p.Invoice != null ? p.Invoice.TransactionNumber : null,
                    InvoiceLinks = p.InvoiceLinks
                        .OrderBy(l => l.Invoice != null ? l.Invoice.TransactionNumber : l.InvoiceNumber)
                        .Select(l => new
                        {
                            l.Id,
                            l.InvoiceId,
                            InvoiceNumber = l.Invoice != null ? l.Invoice.TransactionNumber : l.InvoiceNumber,
                            l.LinkedAt
                        })
                        .ToList()
                })
                .ToListAsync();

            return Ok(new { data = pods, total, page, pageSize });
        }

        /// <summary>
        /// Get POD summary/stats
        /// </summary>
        /// <summary>
        /// Re-derive the region of PODs filed under the legacy "POD"/"OTHER" bucket (or all, with ?all=true)
        /// from the delivery province/city of the invoices they cover. Safe to re-run; only rows that
        /// resolve to KZN/GP/CPT/EC change. Legacy "POD" rows that can't be resolved become "OTHER".
        /// </summary>
        [HttpPost("regions/backfill")]
        [Authorize(Roles = "Admin,Super Admin")]
        public async Task<IActionResult> BackfillRegions([FromQuery] bool all = false, [FromQuery] bool dryRun = false)
        {
            var known = Services.Logistics.PodRegions.All;
            var pods = await _context.PodDocuments
                .Where(p => all || !known.Contains(p.Region))
                .Select(p => new { p.Id, p.Region, p.InvoiceId, FileName = p.FileName ?? "", Links = p.InvoiceLinks.Where(l => l.InvoiceId != null).Select(l => l.InvoiceId!.Value).ToList() })
                .ToListAsync();
            var invIds = pods.SelectMany(p => p.Links.Concat(p.InvoiceId.HasValue ? new[] { p.InvoiceId.Value } : Array.Empty<int>())).Distinct().ToList();
            var invs = await _context.ImportedInvoices.Where(i => invIds.Contains(i.Id)).Select(i => new { i.Id, i.DeliveryProvince, i.DeliveryCity }).ToDictionaryAsync(i => i.Id);

            var changes = new Dictionary<int, string>();
            var tally = new Dictionary<string, int>();
            foreach (var p in pods)
            {
                var ids = p.Links.Concat(p.InvoiceId.HasValue ? new[] { p.InvoiceId.Value } : Array.Empty<int>()).Distinct();
                var region = ids.Select(id => invs.TryGetValue(id, out var i) ? (Services.Logistics.PodRegions.FromText(i.DeliveryProvince) ?? Services.Logistics.PodRegions.FromText(i.DeliveryCity)) : null)
                    .Where(r => r != null).GroupBy(r => r!).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
                // Fall back to a region token in the file name (e.g. "KZN PODS 02.03.26.pdf") for legacy uploads.
                if (region == null && !p.FileName.StartsWith("POD_", StringComparison.OrdinalIgnoreCase)) { var fp = Services.Logistics.PodRegions.FromPath(p.FileName); if (fp != Services.Logistics.PodRegions.Unknown) region = fp; }
                region ??= known.Contains(p.Region) ? p.Region : Services.Logistics.PodRegions.Unknown;
                if (region != p.Region) { changes[p.Id] = region; tally[region] = tally.GetValueOrDefault(region) + 1; }
            }

            if (!dryRun && changes.Count > 0)
            {
                var ids = changes.Keys.ToList();
                var rows = await _context.PodDocuments.Where(p => ids.Contains(p.Id)).ToListAsync();
                foreach (var r in rows) r.Region = changes[r.Id];
                await _context.SaveChangesAsync();
                _logger.LogInformation("POD region backfill: {Count} updated ({Tally}) by {User}", changes.Count, string.Join(", ", tally.Select(t => $"{t.Key}={t.Value}")), User.Identity?.Name);
            }
            return Ok(new { scanned = pods.Count, updated = dryRun ? 0 : changes.Count, wouldUpdate = changes.Count, byRegion = tally, dryRun });
        }

        [HttpGet("summary")]
        public async Task<IActionResult> GetSummary()
        {
            var total = await _context.PodDocuments.CountAsync();
            
            var linked = await _context.PodDocuments.CountAsync(p => p.LoadId != null || p.InvoiceId != null || p.InvoiceLinks.Any(l => l.InvoiceId != null));
            var unlinked = total - linked;
            var linkedToTripsheet = await _context.PodDocuments.CountAsync(p => p.LoadId != null);
            var linkedToInvoice = await _context.PodDocuments.CountAsync(p => p.InvoiceId != null || p.InvoiceLinks.Any(l => l.InvoiceId != null));
            // Unlinked PODs whose typed invoice numbers are waiting for the invoices to be imported.
            var waitingForImport = await _context.PodDocuments.CountAsync(p => p.LoadId == null && p.InvoiceId == null
                && !p.InvoiceLinks.Any(l => l.InvoiceId != null) && p.InvoiceLinks.Any(l => l.InvoiceId == null));

            var byRegion = await _context.PodDocuments
                .GroupBy(p => p.Region)
                .Select(g => new { Region = g.Key, Count = g.Count() })
                .ToListAsync();

            var byMonth = await _context.PodDocuments
                .GroupBy(p => new { p.DeliveryDate.Year, p.DeliveryDate.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
                .OrderByDescending(x => x.Year).ThenByDescending(x => x.Month)
                .ToListAsync();

            var drivers = await _context.PodDocuments
                .GroupBy(p => p.DriverName)
                .Select(g => new { DriverName = g.Key, Count = g.Count() })
                .OrderBy(x => x.DriverName)
                .ToListAsync();

            var dateRange = total > 0
                ? new
                {
                    earliest = await _context.PodDocuments.MinAsync(p => p.DeliveryDate),
                    latest = await _context.PodDocuments.MaxAsync(p => p.DeliveryDate)
                }
                : null;

            return Ok(new { total, linked, unlinked, waitingForImport, linkedToTripsheet, linkedToInvoice, byRegion, byMonth, drivers, dateRange });
        }

        /// <summary>
        /// Get unique drivers
        /// </summary>
        [HttpGet("drivers")]
        public async Task<IActionResult> GetDrivers()
        {
            var drivers = await _context.PodDocuments
                .Select(p => new { p.DriverId, p.DriverName })
                .Distinct()
                .OrderBy(d => d.DriverName)
                .ToListAsync();

            return Ok(drivers);
        }

        /// <summary>
        /// Get a tripsheet/load with all POD documents (attachments) linked to it.
        /// Used by the POD Documents side panel when clicking a tripsheet badge.
        /// </summary>
        [HttpGet("by-load/{loadId}")]
        public async Task<IActionResult> GetByLoad(int loadId)
        {
            var load = await _context.Loads
                .Where(l => l.Id == loadId)
                .Select(l => new
                {
                    l.Id,
                    l.LoadNumber,
                    l.Status,
                    l.DriverId,
                    l.ScheduledDeliveryDate,
                    l.ActualDeliveryDate,
                    l.DeliveryLocation,
                    l.PickupLocation
                })
                .FirstOrDefaultAsync();

            if (load == null)
                return NotFound("Tripsheet/load not found");

            var pods = await _context.PodDocuments
                .Include(p => p.InvoiceLinks)
                    .ThenInclude(l => l.Invoice)
                .Where(p => p.LoadId == loadId)
                .OrderByDescending(p => p.DeliveryDate)
                .Select(p => new
                {
                    p.Id,
                    p.PodNumber,
                    p.DriverId,
                    p.DriverName,
                    p.DeliveryDate,
                    p.Region,
                    p.FileName,
                    p.OriginalFileName,
                    p.ContentType,
                    p.FileSize,
                    p.Notes,
                    p.UploadedAt,
                    p.CreatedAt,
                    p.LoadId,
                    LoadNumber = p.Load != null ? p.Load.LoadNumber : null,
                    p.InvoiceId,
                    InvoiceNumber = p.Invoice != null ? p.Invoice.TransactionNumber : null,
                    InvoiceLinks = p.InvoiceLinks
                        .OrderBy(l => l.Invoice != null ? l.Invoice.TransactionNumber : l.InvoiceNumber)
                        .Select(l => new
                        {
                            l.Id,
                            l.InvoiceId,
                            InvoiceNumber = l.Invoice != null ? l.Invoice.TransactionNumber : l.InvoiceNumber,
                            l.LinkedAt
                        })
                        .ToList()
                })
                .ToListAsync();

            return Ok(new { load, pods });
        }

        /// <summary>
        /// View a POD file (inline)
        /// </summary>
        [HttpGet("{id}/view")]
        public async Task<IActionResult> ViewPod(int id)
        {
            var pod = await _context.PodDocuments.FindAsync(id);
            if (pod == null)
                return NotFound("POD document not found");

            if (!System.IO.File.Exists(pod.FilePath))
                return NotFound("POD file not found on server");

            var fileBytes = await System.IO.File.ReadAllBytesAsync(pod.FilePath);
            var contentType = pod.ContentType ?? GetContentType(pod.FilePath);

            return File(fileBytes, contentType);
        }

        /// <summary>
        /// Download a POD file
        /// </summary>
        [HttpGet("{id}/download")]
        public async Task<IActionResult> DownloadPod(int id)
        {
            var pod = await _context.PodDocuments.FindAsync(id);
            if (pod == null)
                return NotFound("POD document not found");

            if (!System.IO.File.Exists(pod.FilePath))
                return NotFound("POD file not found on server");

            var fileBytes = await System.IO.File.ReadAllBytesAsync(pod.FilePath);
            var contentType = pod.ContentType ?? GetContentType(pod.FilePath);
            var downloadName = pod.OriginalFileName ?? pod.FileName;

            return File(fileBytes, contentType, downloadName);
        }

        /// <summary>
        /// Upload a new POD document
        /// </summary>
        [HttpPost("upload")]
        public async Task<IActionResult> Upload(
            [FromForm] IFormFile file,
            [FromForm] string driverName,
            [FromForm] string region,
            [FromForm] DateTime deliveryDate,
            [FromForm] int? driverId,
            [FromForm] string? notes,
            [FromForm] int? loadId)
        {
            if (file == null || file.Length == 0)
                return BadRequest("No file uploaded");

            var allowedExtensions = new[] { ".pdf", ".jpg", ".jpeg", ".png", ".xlsx", ".xls", ".zip" };
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!allowedExtensions.Contains(extension))
                return BadRequest("Invalid file type");

            if (file.Length > 20 * 1024 * 1024) // 20MB max
                return BadRequest("File size exceeds 20MB limit");

            try
            {
                Directory.CreateDirectory(_storagePath);

                // Generate filename: {Region}_{DriverName}_{yyyyMMdd}{ext}
                var safeName = string.Join("_", driverName.Split(Path.GetInvalidFileNameChars()));
                var fileName = $"{region}_{safeName}_{deliveryDate:yyyyMMdd}_{DateTime.UtcNow:HHmmss}{extension}";
                var filePath = Path.Combine(_storagePath, fileName);

                using (var stream = new FileStream(filePath, FileMode.Create))
                {
                    await file.CopyToAsync(stream);
                }

                // Try to match driver
                int? matchedDriverId = driverId;
                if (!matchedDriverId.HasValue)
                {
                    var driver = await _context.Drivers
                        .FirstOrDefaultAsync(d => d.FirstName.ToLower() == driverName.ToLower().Trim());
                    matchedDriverId = driver?.Id;
                }

                var pod = new PodDocument
                {
                    DriverId = matchedDriverId,
                    DriverName = driverName.Trim(),
                    DeliveryDate = deliveryDate.Date,
                    Region = Services.Logistics.PodRegions.Normalize(region),
                    FilePath = filePath,
                    FileName = fileName,
                    OriginalFileName = file.FileName,
                    ContentType = GetContentType(filePath),
                    FileSize = file.Length,
                    Notes = notes,
                    LoadId = loadId.HasValue && await _context.Loads.AnyAsync(l => l.Id == loadId.Value) ? loadId : null,
                    UploadedAt = DateTime.UtcNow
                };

                _context.PodDocuments.Add(pod);
                await _context.SaveChangesAsync();
                await AssignPodNumberAsync(pod);

                return Ok(new
                {
                    message = "POD uploaded successfully",
                    pod.Id,
                    pod.PodNumber,
                    pod.FileName,
                    pod.DriverName,
                    pod.DeliveryDate,
                    pod.Region
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading POD document");
                return StatusCode(500, $"Error uploading POD: {ex.Message}");
            }
        }

        /// <summary>
        /// Upload a POD document and, in the same request, tag it with the invoice
        /// numbers it covers (typed in by the user — no driver required). Each invoice
        /// number is resolved against ImportedInvoices (with OCR-style tolerance) and
        /// linked via PodDocumentInvoiceLink. Designed for the Admin Center multi-POD
        /// uploader, which loops one call per file.
        /// </summary>
        [HttpPost("upload-with-invoices")]
        public async Task<IActionResult> UploadWithInvoices(
            [FromForm] IFormFile file,
            [FromForm] string invoiceNumbers,
            [FromForm] string? region,
            [FromForm] DateTime? deliveryDate,
            [FromForm] string? notes)
        {
            if (file == null || file.Length == 0)
                return BadRequest("No file uploaded");

            var allowedExtensions = new[] { ".pdf", ".jpg", ".jpeg", ".png", ".xlsx", ".xls", ".zip" };
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!allowedExtensions.Contains(extension))
                return BadRequest("Invalid file type");

            if (file.Length > 20 * 1024 * 1024) // 20MB max
                return BadRequest("File size exceeds 20MB limit");

            // Split the typed invoice numbers on comma / newline / semicolon / whitespace.
            var rawTokens = (invoiceNumbers ?? string.Empty)
                .Split(new[] { ',', ';', '\n', '\r', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            try
            {
                // Resolve invoice-number tokens → invoices (OCR-tolerant normalisation).
                var candidateMap = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in rawTokens)
                {
                    foreach (var normalized in NormalizeInvoiceCandidate(raw))
                    {
                        if (!candidateMap.TryGetValue(normalized, out var origs))
                        {
                            origs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            candidateMap[normalized] = origs;
                        }
                        origs.Add(raw);
                    }
                }

                var keys = candidateMap.Keys.ToList();
                var matchedInvoices = keys.Count > 0
                    ? await _context.ImportedInvoices.Where(i => keys.Contains(i.TransactionNumber)).ToListAsync()
                    : new List<Models.Logistics.ImportedInvoice>();

                var matchedKeys = new HashSet<string>(matchedInvoices.Select(i => i.TransactionNumber), StringComparer.OrdinalIgnoreCase);
                var unmatched = candidateMap
                    .Where(kv => !matchedKeys.Contains(kv.Key))
                    .SelectMany(kv => kv.Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                // Detect a possible re-upload: an existing POD with the same original
                // file name. We DON'T block it (staff legitimately re-upload/replace),
                // but we flag it so the UI can alert the user.
                var duplicateOf = await _context.PodDocuments
                    .Where(p => p.OriginalFileName == file.FileName)
                    .OrderByDescending(p => p.UploadedAt)
                    .Select(p => new { p.Id, p.PodNumber, p.OriginalFileName, p.UploadedAt, p.DeliveryDate })
                    .FirstOrDefaultAsync();

                // Save the file. Region: what the uploader chose, else where the matched invoices deliver
                // (province / warehouse), so Finance can find it under KZN / GP / CPT / EC rather than "OTHER".
                Directory.CreateDirectory(_storagePath);
                var effectiveRegion = string.IsNullOrWhiteSpace(region) ? null : Services.Logistics.PodRegions.FromText(region);
                effectiveRegion ??= RegionFromInvoices(matchedInvoices);
                effectiveRegion ??= Services.Logistics.PodRegions.Unknown;
                var effectiveDate = (deliveryDate ?? DateTime.UtcNow).Date;
                var fileName = $"{effectiveRegion}_INV_{effectiveDate:yyyyMMdd}_{DateTime.UtcNow:HHmmssfff}{extension}";
                var filePath = Path.Combine(_storagePath, fileName);
                using (var stream = new FileStream(filePath, FileMode.Create))
                {
                    await file.CopyToAsync(stream);
                }

                var pod = new PodDocument
                {
                    DriverId = null,
                    DriverName = string.Empty,
                    DeliveryDate = effectiveDate,
                    Region = effectiveRegion,
                    FilePath = filePath,
                    FileName = fileName,
                    OriginalFileName = file.FileName,
                    ContentType = GetContentType(filePath),
                    FileSize = file.Length,
                    Notes = notes,
                    UploadedAt = DateTime.UtcNow
                };
                _context.PodDocuments.Add(pod);
                await _context.SaveChangesAsync();
                await AssignPodNumberAsync(pod);

                // Link BOTH matched and unmatched invoice numbers. Unmatched numbers are
                // stored with a null InvoiceId so they can be reconciled once the invoice
                // importer catches up — the POD is never blocked on a missing invoice.
                string? loadNumber = null;

                var links = new List<PodDocumentInvoiceLink>();
                links.AddRange(matchedInvoices.Select(i => new PodDocumentInvoiceLink
                {
                    PodDocumentId = pod.Id,
                    InvoiceId = i.Id,
                    InvoiceNumber = i.TransactionNumber,
                    LinkedAt = DateTime.UtcNow
                }));
                links.AddRange(unmatched.Select(num => new PodDocumentInvoiceLink
                {
                    PodDocumentId = pod.Id,
                    InvoiceId = null,
                    InvoiceNumber = num,
                    LinkedAt = DateTime.UtcNow
                }));
                if (links.Count > 0)
                    _context.PodDocumentInvoiceLinks.AddRange(links);

                if (matchedInvoices.Count > 0)
                {
                    foreach (var invoice in matchedInvoices)
                    {
                        invoice.Status = "Delivered";
                        invoice.LastDeliveryDate = pod.DeliveryDate;
                    }

                    // Auto-link to a tripsheet if any invoice belongs to one.
                    var loadId = matchedInvoices.Select(i => i.LoadId).FirstOrDefault(x => x.HasValue);
                    if (!loadId.HasValue)
                    {
                        foreach (var num in matchedInvoices.Select(i => i.TransactionNumber).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
                        {
                            loadId = await FindLoadIdByInvoiceTextAsync(num);
                            if (loadId.HasValue) break;
                        }
                    }
                    if (loadId.HasValue)
                    {
                        pod.LoadId = loadId.Value;
                        var load = await _context.Loads.Include(l => l.Driver).FirstOrDefaultAsync(l => l.Id == loadId.Value);
                        loadNumber = load?.LoadNumber;
                        ApplyDriverFromLoad(pod, load);
                        foreach (var inv in matchedInvoices.Where(i => i.LoadId == null)) inv.LoadId = loadId.Value;
                    }

                    pod.InvoiceId = matchedInvoices.First().Id; // legacy compatibility
                }

                if (links.Count > 0 || matchedInvoices.Count > 0)
                    await _context.SaveChangesAsync();

                // Finance is waiting on this: tell the debtors' flows (fire-and-forget). Unmatched numbers go too - the clerk knows them.
                _podHandoff?.PodReceived("scan", matchedInvoices.Select(i => i.TransactionNumber).Concat(unmatched), matchedInvoices.Select(i => i.CustomerName).FirstOrDefault(), loadNumber, pod.PodNumber, CurrentUserId());

                return Ok(new
                {
                    message = $"POD uploaded and linked to {matchedInvoices.Count} invoice(s)"
                        + (unmatched.Count > 0 ? $", {unmatched.Count} pending (not yet imported)" : "")
                        + (loadNumber != null ? $" · tripsheet {loadNumber}" : "")
                        + (duplicateOf != null ? $" · ⚠ possible duplicate of {duplicateOf.PodNumber}" : ""),
                    pod.Id,
                    pod.PodNumber,
                    pod.FileName,
                    pod.OriginalFileName,
                    pod.DeliveryDate,
                    loadNumber,
                    matchedInvoiceNumbers = matchedInvoices.Select(i => i.TransactionNumber).OrderBy(n => n).ToList(),
                    unmatchedInvoiceNumbers = unmatched,
                    isDuplicate = duplicateOf != null,
                    duplicateOf
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading POD with invoices");
                return StatusCode(500, $"Error uploading POD: {ex.Message}");
            }
        }

        /// <summary>
        /// Check whether any of the supplied original file names have already been
        /// uploaded as a POD. Lets the uploader UI warn the user about a re-upload
        /// BEFORE they commit. Returns the matching existing POD(s) per file name.
        /// </summary>
        [HttpPost("check-duplicates")]
        public async Task<IActionResult> CheckDuplicates([FromBody] CheckDuplicatesRequest request)
        {
            if (request?.FileNames == null || request.FileNames.Count == 0)
                return Ok(new { duplicates = new List<object>() });

            var names = request.FileNames
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var existing = await _context.PodDocuments
                .Where(p => p.OriginalFileName != null && names.Contains(p.OriginalFileName))
                .OrderByDescending(p => p.UploadedAt)
                .Select(p => new { p.Id, p.PodNumber, p.OriginalFileName, p.UploadedAt, p.DeliveryDate })
                .ToListAsync();

            var duplicates = existing
                .GroupBy(p => p.OriginalFileName, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    fileName = g.Key,
                    count = g.Count(),
                    mostRecent = g.First()
                })
                .ToList();

            return Ok(new { duplicates });
        }

        /// <summary>

        [HttpPost("scan-storage")]
        public async Task<IActionResult> ScanStorage()
        {
            if (!Directory.Exists(_storagePath))
                return BadRequest($"POD storage folder not found: {_storagePath}");

            var drivers = await _context.Drivers.ToListAsync();

            // Existing registered file names (fast dedup)
            var existingFiles = new HashSet<string>(
                await _context.PodDocuments.Select(p => p.FileName).ToListAsync(),
                StringComparer.OrdinalIgnoreCase);

            var files = Directory.GetFiles(_storagePath, "*.*", SearchOption.AllDirectories)
                .Where(f => new[] { ".pdf", ".jpg", ".jpeg", ".png", ".xlsx", ".xls" }
                    .Contains(Path.GetExtension(f).ToLowerInvariant()))
                .ToList();

            var imported = 0;
            var skipped = 0;
            var errors = new List<string>();

            foreach (var file in files)
            {
                try
                {
                    var fileName = Path.GetFileName(file);

                    if (existingFiles.Contains(fileName))
                    {
                        skipped++;
                        continue;
                    }

                    var (region, driverName, deliveryDate) = ParseNormalizedPodName(fileName);

                    // Fallbacks for non-standard names
                    if (!deliveryDate.HasValue)
                        deliveryDate = ParseDate(fileName, fileName);
                    if (string.IsNullOrEmpty(driverName))
                        driverName = ParseDriverName(fileName);
                    if (string.IsNullOrEmpty(region))
                        region = ParseRegion(fileName);

                    if (!deliveryDate.HasValue)
                    {
                        errors.Add($"Could not parse date from: {fileName}");
                        skipped++;
                        continue;
                    }

                    if (string.IsNullOrEmpty(driverName))
                        driverName = "Unknown";

                    var fileInfo = new FileInfo(file);

                    var matchedDriver = drivers.FirstOrDefault(d =>
                        d.FirstName.Equals(driverName, StringComparison.OrdinalIgnoreCase) ||
                        d.LastName?.Equals(driverName, StringComparison.OrdinalIgnoreCase) == true ||
                        $"{d.FirstName} {d.LastName}".Trim().Equals(driverName, StringComparison.OrdinalIgnoreCase));

                    var pod = new PodDocument
                    {
                        DriverId = matchedDriver?.Id,
                        DriverName = driverName,
                        DeliveryDate = deliveryDate.Value.Date,
                        Region = region,
                        FilePath = file,
                        FileName = fileName,
                        OriginalFileName = fileName,
                        ContentType = GetContentType(file),
                        FileSize = fileInfo.Length,
                        UploadedAt = DateTime.UtcNow
                    };

                    _context.PodDocuments.Add(pod);
                    existingFiles.Add(fileName);
                    imported++;

                    if (imported % 100 == 0)
                        await _context.SaveChangesAsync();
                }
                catch (Exception ex)
                {
                    errors.Add($"Error processing {Path.GetFileName(file)}: {ex.Message}");
                    skipped++;
                }
            }

            await _context.SaveChangesAsync();
            await BackfillPodNumbersAsync();

            return Ok(new
            {
                message = "POD storage scan complete",
                folder = _storagePath,
                totalFiles = files.Count,
                imported,
                skipped,
                errors = errors.Take(50).ToList()
            });
        }

        /// <summary>
        /// Parse the normalized "{REGION}_{DRIVER}_{yyyyMMdd}.ext" POD filename.
        /// Region = first token, date = last token (8 digits yyyyMMdd), driver = the rest.
        /// </summary>
        private (string Region, string DriverName, DateTime? Date) ParseNormalizedPodName(string fileName)
        {
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var tokens = stem.Split('_', StringSplitOptions.RemoveEmptyEntries);

            if (tokens.Length < 3)
                return (string.Empty, string.Empty, null);

            var region = Services.Logistics.PodRegions.Normalize(tokens[0]);

            // Find the yyyyMMdd (8-digit) token - it may not be last because some
            // files have a trailing dedup counter, e.g. KZN_Unknown_20260203_1.pdf
            int dateIdx = -1;
            DateTime? date = null;
            for (int i = tokens.Length - 1; i >= 1; i--)
            {
                if (tokens[i].Length == 8 &&
                    DateTime.TryParseExact(tokens[i], "yyyyMMdd",
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var parsed))
                {
                    date = parsed;
                    dateIdx = i;
                    break;
                }
            }

            if (date == null || dateIdx < 2)
                return (region, string.Empty, null);

            // Everything between the first token and the date token is the driver name
            var driver = string.Join(" ", tokens[1..dateIdx]).Replace("-", " ").Trim();

            return (region, driver, date);
        }

        /// <summary>
        /// Bulk import POD files from a folder path on the server
        /// </summary>
        [HttpPost("bulk-import")]
        public async Task<IActionResult> BulkImport([FromBody] BulkImportRequest request)
        {
            if (string.IsNullOrEmpty(request.SourceFolder))
                return BadRequest("Source folder path is required");

            if (!Directory.Exists(request.SourceFolder))
                return BadRequest($"Source folder not found: {request.SourceFolder}");

            Directory.CreateDirectory(_storagePath);

            var imported = 0;
            var skipped = 0;
            var errors = new List<string>();

            // Get all driver names for matching
            var drivers = await _context.Drivers.ToListAsync();

            var files = Directory.GetFiles(request.SourceFolder, "*.*", SearchOption.AllDirectories)
                .Where(f => new[] { ".pdf", ".jpg", ".jpeg", ".png", ".xlsx", ".xls" }
                    .Contains(Path.GetExtension(f).ToLowerInvariant()))
                .ToList();

            foreach (var sourceFile in files)
            {
                try
                {
                    var fileInfo = new FileInfo(sourceFile);
                    var relativePath = Path.GetRelativePath(request.SourceFolder, sourceFile);
                    var originalName = Path.GetFileName(sourceFile);

                    // Parse region from folder path
                    var region = ParseRegion(relativePath);

                    // Parse date from folder or file name
                    var deliveryDate = ParseDate(relativePath, originalName);
                    if (!deliveryDate.HasValue)
                    {
                        errors.Add($"Could not parse date from: {relativePath}");
                        skipped++;
                        continue;
                    }

                    // Parse driver name from filename
                    var driverName = ParseDriverName(originalName);
                    if (string.IsNullOrEmpty(driverName))
                    {
                        driverName = "Unknown";
                    }

                    // Check for duplicate
                    var exists = await _context.PodDocuments.AnyAsync(p =>
                        p.DriverName == driverName &&
                        p.DeliveryDate == deliveryDate.Value.Date &&
                        p.Region == region);

                    if (exists)
                    {
                        skipped++;
                        continue;
                    }

                    // Copy file to storage
                    var extension = Path.GetExtension(sourceFile).ToLowerInvariant();
                    var safeName = string.Join("_", driverName.Split(Path.GetInvalidFileNameChars()));
                    var fileName = $"{region}_{safeName}_{deliveryDate.Value:yyyyMMdd}{extension}";
                    var destPath = Path.Combine(_storagePath, fileName);

                    // Handle duplicate filenames
                    var counter = 1;
                    while (System.IO.File.Exists(destPath))
                    {
                        fileName = $"{region}_{safeName}_{deliveryDate.Value:yyyyMMdd}_{counter}{extension}";
                        destPath = Path.Combine(_storagePath, fileName);
                        counter++;
                    }

                    System.IO.File.Copy(sourceFile, destPath, false);

                    // Match driver
                    var matchedDriver = drivers.FirstOrDefault(d =>
                        d.FirstName.Equals(driverName, StringComparison.OrdinalIgnoreCase) ||
                        d.LastName?.Equals(driverName, StringComparison.OrdinalIgnoreCase) == true);

                    var pod = new PodDocument
                    {
                        DriverId = matchedDriver?.Id,
                        DriverName = driverName,
                        DeliveryDate = deliveryDate.Value.Date,
                        Region = region,
                        FilePath = destPath,
                        FileName = fileName,
                        OriginalFileName = originalName,
                        ContentType = GetContentType(destPath),
                        FileSize = fileInfo.Length,
                        UploadedAt = DateTime.UtcNow
                    };

                    _context.PodDocuments.Add(pod);
                    imported++;

                    // Batch save every 50 records
                    if (imported % 50 == 0)
                    {
                        await _context.SaveChangesAsync();
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"Error processing {sourceFile}: {ex.Message}");
                    skipped++;
                }
            }

            await _context.SaveChangesAsync();
            await BackfillPodNumbersAsync();

            return Ok(new
            {
                message = $"Bulk import complete",
                totalFiles = files.Count,
                imported,
                skipped,
                errors = errors.Take(50).ToList() // Return first 50 errors
            });
        }

        /// <summary>
        /// Link a POD to a tripsheet (Load)
        /// </summary>
        [HttpPut("{id}/link")]
        public async Task<IActionResult> LinkToTripsheet(int id, [FromBody] LinkPodRequest request)
        {
            var pod = await _context.PodDocuments.FindAsync(id);
            if (pod == null)
                return NotFound("POD document not found");

            var load = await _context.Loads.Include(l => l.Driver).FirstOrDefaultAsync(l => l.Id == request.LoadId);
            if (load == null)
                return NotFound("Tripsheet/Load not found");

            pod.LoadId = request.LoadId;
            ApplyDriverFromLoad(pod, load);

            // Auto-link to all non-cancelled invoices on the tripsheet — by FK, and by the
            // invoice numbers typed on its stops/lines (spreadsheet-imported tripsheets).
            var stopTexts = await _context.LoadStops.Where(s => s.LoadId == request.LoadId)
                .Select(s => s.InvoiceNumber)
                .Concat(_context.StopCommodities.Where(c => c.LoadStop.LoadId == request.LoadId).Select(c => c.InvoiceNumber))
                .ToListAsync();
            var textNums = stopTexts.Where(t => !string.IsNullOrWhiteSpace(t))
                .SelectMany(t => t!.Split(new[] { ',', ';', '/', '\n', '\r', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var invoicesOnLoad = await _context.ImportedInvoices
                .Where(i => (i.LoadId == request.LoadId || textNums.Contains(i.TransactionNumber)) && i.Status != "Cancelled")
                .ToListAsync();
            foreach (var inv in invoicesOnLoad.Where(i => i.LoadId == null)) inv.LoadId = request.LoadId;

            var existingInvoiceIds = await _context.PodDocumentInvoiceLinks
                .Where(l => l.PodDocumentId == pod.Id)
                .Select(l => l.InvoiceId)
                .ToListAsync();

            var newLinks = invoicesOnLoad
                .Where(i => !existingInvoiceIds.Contains(i.Id))
                .Select(i => new PodDocumentInvoiceLink
                {
                    PodDocumentId = pod.Id,
                    InvoiceId = i.Id,
                    InvoiceNumber = i.TransactionNumber,
                    LinkedAt = DateTime.UtcNow
                })
                .ToList();

            if (newLinks.Count > 0)
            {
                _context.PodDocumentInvoiceLinks.AddRange(newLinks);
            }

            foreach (var invoice in invoicesOnLoad)
            {
                invoice.Status = "Delivered";
                invoice.LastDeliveryDate = pod.DeliveryDate;
            }

            // Keep legacy single-link field populated for compatibility
            var primaryInvoice = invoicesOnLoad.FirstOrDefault();
            if (primaryInvoice != null)
            {
                pod.InvoiceId = primaryInvoice.Id;
            }

            await _context.SaveChangesAsync();

            var invoiceNumbers = invoicesOnLoad.Select(i => i.TransactionNumber).Distinct().OrderBy(x => x).ToList();
            if (newLinks.Count > 0) _podHandoff?.PodReceived("scan", newLinks.Select(l => l.InvoiceNumber ?? ""), invoicesOnLoad.Select(i => i.CustomerName).FirstOrDefault(), load.LoadNumber, pod.PodNumber, CurrentUserId());
            return Ok(new
            {
                message = "POD linked to tripsheet" + (invoiceNumbers.Count > 0 ? $" and linked to {invoiceNumbers.Count} invoice(s)" : ""),
                pod.Id,
                pod.LoadId,
                pod.InvoiceId,
                loadNumber = load.LoadNumber,
                invoiceNumbers,
                linkedInvoiceCount = invoiceNumbers.Count
            });
        }

        /// <summary>
        /// Delink a POD from its tripsheet
        /// </summary>
        [HttpPut("{id}/delink")]
        public async Task<IActionResult> DelinkFromTripsheet(int id)
        {
            var pod = await _context.PodDocuments.FindAsync(id);
            if (pod == null)
                return NotFound("POD document not found");

            pod.LoadId = null;
            await _context.SaveChangesAsync();

            return Ok(new { message = "POD delinked from tripsheet", pod.Id });
        }

        /// <summary>
        /// Edit POD details (driver, date, region, notes)
        /// </summary>
        [HttpPut("{id}")]
        public async Task<IActionResult> EditDetails(int id, [FromBody] EditPodRequest request)
        {
            var pod = await _context.PodDocuments.FindAsync(id);
            if (pod == null)
                return NotFound("POD document not found");

            if (!string.IsNullOrEmpty(request.DriverName))
            {
                pod.DriverName = request.DriverName.Trim();
                // Re-match driver
                var driver = await _context.Drivers
                    .FirstOrDefaultAsync(d => d.FirstName.ToLower() == request.DriverName.ToLower().Trim());
                pod.DriverId = driver?.Id;
            }

            if (request.DeliveryDate.HasValue)
                pod.DeliveryDate = request.DeliveryDate.Value.Date;

            if (!string.IsNullOrEmpty(request.Region))
                pod.Region = Services.Logistics.PodRegions.Normalize(request.Region);

            if (request.Notes != null)
                pod.Notes = request.Notes;

            await _context.SaveChangesAsync();

            return Ok(new
            {
                message = "POD details updated",
                pod.Id,
                pod.DriverId,
                pod.DriverName,
                pod.DeliveryDate,
                pod.Region,
                pod.Notes,
                pod.LoadId
            });
        }

        /// <summary>
        /// Retroactively link existing PODs to tripsheets by the invoices they share.
        /// For every POD with no tripsheet link, if any of its tagged invoices now
        /// sits on a tripsheet (Invoice.LoadId), the POD is linked to that tripsheet.
        /// Safe to run repeatedly. Use this to back-fill the historical backlog.
        /// </summary>
        [HttpPost("reconcile-tripsheets")]
        public async Task<IActionResult> ReconcileTripsheets()
        {
            var result = await PodTripsheetLinker.ReconcileAllAsync(_context);
            _logger.LogInformation(
                "POD→tripsheet reconciliation: examined {Examined}, linked {Linked}",
                result.PodsExamined, result.PodsLinked);

            return Ok(new
            {
                message = $"Linked {result.PodsLinked} POD(s) to tripsheets (examined {result.PodsExamined}).",
                podsExamined = result.PodsExamined,
                podsLinked = result.PodsLinked,
                links = result.Links
            });
        }

        /// <summary>
        /// Find the (most recent, non-cancelled) tripsheet whose stops/lines mention this invoice number.
        /// Text is a comma-separated list, so verify the exact token after a LIKE pre-filter.
        /// </summary>
        private async Task<int?> FindLoadIdByInvoiceTextAsync(string invoiceNumber)
        {
            var num = invoiceNumber.Trim();
            var candidates = await _context.Loads.AsNoTracking()
                .Where(l => l.Status != "Cancelled" && l.Stops.Any(s =>
                    (s.InvoiceNumber != null && s.InvoiceNumber.Contains(num)) ||
                    s.Commodities.Any(c => c.InvoiceNumber != null && c.InvoiceNumber.Contains(num))))
                .OrderByDescending(l => l.CreatedAt)
                .Select(l => new
                {
                    l.Id,
                    StopTexts = l.Stops.Select(s => s.InvoiceNumber).ToList(),
                    LineTexts = l.Stops.SelectMany(s => s.Commodities.Select(c => c.InvoiceNumber)).ToList()
                })
                .Take(10)
                .ToListAsync();
            var seps = new[] { ',', ';', '/', '\n', '\r', '|' };
            foreach (var c in candidates)
                if (c.StopTexts.Concat(c.LineTexts).Any(t => t != null && t.Split(seps, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Any(tok => string.Equals(tok, num, StringComparison.OrdinalIgnoreCase))))
                    return c.Id;
            return null;
        }

        /// <summary>
        /// Search loads for linking
        /// </summary>
        [HttpGet("search-loads")]
        public async Task<IActionResult> SearchLoads([FromQuery] string? search, [FromQuery] int limit = 20)
        {
            var query = _context.Loads.AsQueryable();

            if (!string.IsNullOrEmpty(search))
            {
                query = query.Where(l => l.LoadNumber.Contains(search) ||
                    (l.Customer != null && l.Customer.Name != null && l.Customer.Name.Contains(search)) ||
                    l.Stops.Any(s => (s.InvoiceNumber != null && s.InvoiceNumber.Contains(search)) ||
                                     s.Commodities.Any(c => c.InvoiceNumber != null && c.InvoiceNumber.Contains(search))));
            }

            var loads = await query
                .OrderByDescending(l => l.CreatedAt)
                .Take(limit)
                .Select(l => new
                {
                    l.Id,
                    l.LoadNumber,
                    CustomerName = l.Customer != null ? l.Customer.Name : null,
                    DriverName = l.Driver != null ? l.Driver.FirstName : null,
                    l.Status,
                    l.ScheduledDeliveryDate
                })
                .ToListAsync();

            return Ok(loads);
        }

        /// <summary>
        /// Link a POD to a single invoice (legacy endpoint).
        /// Adds the invoice to the POD's invoice link set.
        /// </summary>
        [HttpPut("{id}/link-invoice")]
        public async Task<IActionResult> LinkToInvoice(int id, [FromBody] LinkPodInvoiceRequest request)
        {
            return await LinkToInvoices(id, new LinkPodInvoicesRequest { InvoiceIds = new List<int> { request.InvoiceId } });
        }

        /// <summary>
        /// Link a POD to multiple invoices.
        /// </summary>
        [HttpPut("{id}/link-invoices")]
        public async Task<IActionResult> LinkToInvoices(int id, [FromBody] LinkPodInvoicesRequest request)
        {
            var pod = await _context.PodDocuments.FindAsync(id);
            if (pod == null)
                return NotFound("POD document not found");

            // Numbers that are not in the imported sales data yet: kept as pending links and matched
            // automatically once the invoice is imported (PodPendingLinkResolver).
            var pendingAdded = new List<string>();
            var pendingKeys = (request.PendingNumbers ?? new())
                .Select(ProjectTracker.API.Services.Logistics.PodPendingLinkResolver.Key).Where(k => k != null).Select(k => k!)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (pendingKeys.Count > 0)
            {
                var known = (await _context.PodDocumentInvoiceLinks.Where(l => l.PodDocumentId == pod.Id)
                        .Select(l => l.Invoice != null ? l.Invoice.TransactionNumber : l.InvoiceNumber).ToListAsync())
                    .Where(n => n != null).Select(n => n!.ToUpperInvariant()).ToHashSet();
                foreach (var k in pendingKeys.Where(k => !known.Contains(k)))
                {
                    _context.PodDocumentInvoiceLinks.Add(new PodDocumentInvoiceLink { PodDocumentId = pod.Id, InvoiceId = null, InvoiceNumber = k, LinkedAt = DateTime.UtcNow });
                    pendingAdded.Add(k);
                }
            }

            if (request.InvoiceIds == null || request.InvoiceIds.Count == 0)
            {
                if (pendingKeys.Count == 0) return BadRequest("At least one invoice is required");
                await _context.SaveChangesAsync();
                return Ok(new { message = $"{pendingAdded.Count} invoice number(s) saved as waiting for the invoice import", pod.Id, pending = pendingAdded });
            }

            var invoiceIds = request.InvoiceIds.Distinct().ToList();
            var invoices = await _context.ImportedInvoices
                .Where(i => invoiceIds.Contains(i.Id))
                .ToListAsync();

            if (invoices.Count == 0)
                return NotFound("No valid invoices found");

            var existingInvoiceIds = await _context.PodDocumentInvoiceLinks
                .Where(l => l.PodDocumentId == pod.Id)
                .Select(l => l.InvoiceId)
                .ToListAsync();

            var newLinks = invoices
                .Where(i => !existingInvoiceIds.Contains(i.Id))
                .Select(i => new PodDocumentInvoiceLink
                {
                    PodDocumentId = pod.Id,
                    InvoiceId = i.Id,
                    InvoiceNumber = i.TransactionNumber,
                    LinkedAt = DateTime.UtcNow
                })
                .ToList();

            if (newLinks.Count > 0)
            {
                _context.PodDocumentInvoiceLinks.AddRange(newLinks);
            }

            foreach (var invoice in invoices)
            {
                invoice.Status = "Delivered";
                invoice.LastDeliveryDate = pod.DeliveryDate;
            }

            // Auto-link to tripsheet if POD has none and at least one invoice is assigned
            string? loadNumber = null;
            if (pod.LoadId == null)
            {
                var loadId = invoices.Select(i => i.LoadId).FirstOrDefault(x => x.HasValue);
                // Tripsheets imported from spreadsheets only hold invoice numbers as text on
                // stops/lines (ImportedInvoices.LoadId stays empty) — search that text too.
                if (!loadId.HasValue)
                {
                    foreach (var num in invoices.Select(i => i.TransactionNumber).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
                    {
                        loadId = await FindLoadIdByInvoiceTextAsync(num);
                        if (loadId.HasValue) break;
                    }
                }
                if (loadId.HasValue)
                {
                    pod.LoadId = loadId.Value;
                    var load = await _context.Loads.Include(l => l.Driver).FirstOrDefaultAsync(l => l.Id == loadId.Value);
                    loadNumber = load?.LoadNumber;
                    ApplyDriverFromLoad(pod, load);
                    foreach (var inv in invoices.Where(i => i.LoadId == null)) inv.LoadId = loadId.Value;
                }
            }

            // Keep legacy field set for compatibility (first linked invoice)
            var primaryInvoiceId = (pod.InvoiceId.HasValue ? pod.InvoiceId : invoices.FirstOrDefault()?.Id);
            pod.InvoiceId = primaryInvoiceId;

            await _context.SaveChangesAsync();

            if (newLinks.Count > 0) _podHandoff?.PodReceived("scan", newLinks.Select(l => l.InvoiceNumber ?? ""), invoices.Select(i => i.CustomerName).FirstOrDefault(), loadNumber, pod.PodNumber, CurrentUserId());

            var linkedInvoiceNumbers = await _context.PodDocumentInvoiceLinks
                .Where(l => l.PodDocumentId == pod.Id)
                .Select(l => l.Invoice != null ? l.Invoice.TransactionNumber : null)
                .Where(n => n != null)
                .Distinct()
                .OrderBy(n => n)
                .ToListAsync();

            return Ok(new
            {
                message = $"POD linked to {invoices.Count} invoice(s)" + (loadNumber != null ? $" and auto-linked to tripsheet {loadNumber}" : "")
                    + (pendingAdded.Count > 0 ? $" · {pendingAdded.Count} waiting for the invoice import" : ""),
                pod.Id,
                pod.LoadId,
                pod.InvoiceId,
                loadNumber,
                linkedInvoiceCount = linkedInvoiceNumbers.Count,
                invoiceNumbers = linkedInvoiceNumbers
            });
        }

        /// <summary>
        /// Delink a POD from all linked invoices.
        /// </summary>
        [HttpPut("{id}/delink-invoice")]
        public async Task<IActionResult> DelinkFromInvoice(int id)
        {
            var pod = await _context.PodDocuments.FirstOrDefaultAsync(p => p.Id == id);
            if (pod == null)
                return NotFound("POD document not found");

            var links = await _context.PodDocumentInvoiceLinks
                .Where(l => l.PodDocumentId == id)
                .ToListAsync();

            var invoiceIds = links.Select(l => l.InvoiceId).Distinct().ToList();
            if (links.Count > 0)
            {
                _context.PodDocumentInvoiceLinks.RemoveRange(links);
            }

            // Legacy single-link cleanup
            if (pod.InvoiceId.HasValue)
            {
                invoiceIds.Add(pod.InvoiceId.Value);
            }
            pod.InvoiceId = null;

            invoiceIds = invoiceIds.Distinct().ToList();
            if (invoiceIds.Count > 0)
            {
                var stillLinkedInvoiceIds = await _context.PodDocumentInvoiceLinks
                    .Where(l => invoiceIds.Contains(l.InvoiceId))
                    .Select(l => l.InvoiceId)
                    .Distinct()
                    .ToListAsync();

                var invoiceIdsToReset = invoiceIds.Except(stillLinkedInvoiceIds).ToList();
                if (invoiceIdsToReset.Count > 0)
                {
                    var invoicesToReset = await _context.ImportedInvoices
                        .Where(i => invoiceIdsToReset.Contains(i.Id))
                        .ToListAsync();

                    foreach (var invoice in invoicesToReset)
                    {
                        invoice.Status = "Pending";
                        invoice.LastDeliveryDate = null;
                    }
                }
            }

            await _context.SaveChangesAsync();

            return Ok(new { message = "POD delinked from all invoices", pod.Id });
        }

        /// <summary>Match pending invoice numbers on PODs to invoices imported since (also runs every 15 minutes).</summary>
        [HttpPost("resolve-pending")]
        public async Task<IActionResult> ResolvePending()
        {
            var r = await ProjectTracker.API.Services.Logistics.PodPendingLinkResolver.ResolveAsync(_context, _podHandoff, _logger);
            return Ok(new { r.Pending, r.Resolved, r.Pods, message = $"Matched {r.Resolved} of {r.Pending} waiting invoice number(s) on {r.Pods} POD(s)" });
        }

        /// <summary>
        /// Search invoices for linking
        /// </summary>
        [HttpGet("search-invoices")]
        public async Task<IActionResult> SearchInvoices([FromQuery] string? search, [FromQuery] int limit = 20)
        {
            var query = _context.ImportedInvoices.AsQueryable();

            if (!string.IsNullOrEmpty(search))
            {
                query = query.Where(i => i.TransactionNumber.Contains(search) ||
                    i.CustomerName.Contains(search) ||
                    i.ProductDescription.Contains(search));
            }

            var invoices = await query
                .OrderByDescending(i => i.TransactionDate)
                .Take(limit)
                .Select(i => new
                {
                    i.Id,
                    i.TransactionNumber,
                    i.CustomerName,
                    i.ProductDescription,
                    i.Quantity,
                    i.SalesAmount,
                    i.Status,
                    i.TransactionDate
                })
                .ToListAsync();

            return Ok(invoices);
        }

        /// <summary>
        /// Welly OCR support: take a list of raw invoice-number candidates extracted from a POD
        /// image via OCR and return the invoices that actually exist in the system.
        /// Handles common OCR digit mis-reads (O↔0, I/l↔1, S↔5, B↔8, Z↔2) and validates each
        /// corrected candidate against ImportedInvoices.TransactionNumber (format: IN######).
        /// </summary>
        [HttpPost("match-invoice-numbers")]
        public async Task<IActionResult> MatchInvoiceNumbers([FromBody] MatchInvoiceNumbersRequest request)
        {
            if (request?.Candidates == null || request.Candidates.Count == 0)
                return Ok(new { matches = new List<object>(), unmatched = new List<string>() });

            var (matches, unmatched) = await BuildInvoiceMatchesAsync(request.Candidates);
            return Ok(new { matches, unmatched });
        }

        /// <summary>
        /// Shared matching engine: normalises raw OCR candidates, corrects common mis-reads and
        /// validates them against ImportedInvoices. Returns matched invoice objects + unmatched raw tokens.
        /// </summary>
        private async Task<(List<object> matches, List<string> unmatched)> BuildInvoiceMatchesAsync(List<string> candidates)
        {
            // Build the set of normalized candidate keys → keep the original OCR text for display.
            var candidateMap = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in candidates)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                foreach (var normalized in NormalizeInvoiceCandidate(raw))
                {
                    if (!candidateMap.TryGetValue(normalized, out var originals))
                    {
                        originals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        candidateMap[normalized] = originals;
                    }
                    originals.Add(raw.Trim());
                }
            }

            if (candidateMap.Count == 0)
                return (new List<object>(), candidates.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToList());

            var keys = candidateMap.Keys.ToList();

            var found = await _context.ImportedInvoices
                .Where(i => keys.Contains(i.TransactionNumber))
                .Select(i => new
                {
                    i.Id,
                    i.TransactionNumber,
                    i.CustomerName,
                    i.ProductDescription,
                    i.Quantity,
                    i.SalesAmount,
                    i.Status,
                    i.TransactionDate
                })
                .ToListAsync();

            var foundIds = found.Select(f => f.Id).ToList();
            var linkedInvoiceIds = new HashSet<int>(await _context.PodDocumentInvoiceLinks
                .Where(l => l.InvoiceId != null && foundIds.Contains(l.InvoiceId.Value))
                .Select(l => l.InvoiceId!.Value)
                .ToListAsync());

            var matchedKeys = new HashSet<string>(found.Select(f => f.TransactionNumber), StringComparer.OrdinalIgnoreCase);

            var matches = found.Select(f => (object)new
            {
                f.Id,
                f.TransactionNumber,
                f.CustomerName,
                f.ProductDescription,
                f.Quantity,
                f.SalesAmount,
                f.Status,
                f.TransactionDate,
                AlreadyLinked = linkedInvoiceIds.Contains(f.Id),
                // Was the DB value read verbatim from the image, or did we auto-correct OCR errors?
                ReadExactly = candidateMap.TryGetValue(f.TransactionNumber, out var origs) &&
                              origs.Any(o => string.Equals(o.Replace(" ", "").Replace("-", ""),
                                                           f.TransactionNumber, StringComparison.OrdinalIgnoreCase)),
                OcrText = candidateMap.TryGetValue(f.TransactionNumber, out var o2) ? o2.First() : f.TransactionNumber
            }).ToList();

            var unmatched = candidateMap
                .Where(kv => !matchedKeys.Contains(kv.Key))
                .SelectMany(kv => kv.Value)
                .Distinct()
                .ToList();

            return (matches, unmatched);
        }

        /// <summary>
        /// SERVER-SIDE INTENSIVE OCR fallback. Runs Tesseract on the server against the POD file
        /// (rendering PDF pages via poppler), with orientation auto-detection (handles upside-down /
        /// sideways scans) and image preprocessing. Extracts invoice numbers and matches them.
        /// Use this when the in-browser OCR fails to read a difficult / rotated scan.
        /// </summary>
        [HttpPost("{id}/server-ocr")]
        public async Task<IActionResult> ServerOcr(int id, [FromServices] ServerOcrService ocr)
        {
            var pod = await _context.PodDocuments.FindAsync(id);
            if (pod == null)
                return NotFound("POD document not found");
            if (!System.IO.File.Exists(pod.FilePath))
                return NotFound("POD file not found on server");

            if (!ServerOcrService.IsAvailable)
                return StatusCode(503, new { error = "Server OCR engine (tesseract) is not installed in this environment." });

            OcrExtractionResult result;
            try
            {
                result = await ocr.ExtractInvoiceCandidatesAsync(pod.FilePath, pod.ContentType);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = "Server OCR failed", detail = ex.Message });
            }

            var (matches, unmatched) = await BuildInvoiceMatchesAsync(result.Candidates);

            return Ok(new
            {
                matches,
                unmatched,
                candidates = result.Candidates,
                rawText = result.RawText,
                pageCount = result.PageCount,
                engine = "tesseract-server"
            });
        }

        /// <summary>
        /// Claude — scan unlinked PODs on the server. For each POD that covers nothing yet, Claude (vision) reads
        /// the page images and returns the invoice numbers it can see; those that exist are linked. Numbers Claude
        /// flags as unsure, or that only matched after correction, are returned as suggestions, never linked.
        /// Falls back to server OCR (tesseract) when Claude is not configured or fails.
        /// Works in batches of <see cref="WellyScanUnlinkedRequest.Limit"/>; the response says how many are left.
        /// </summary>
        [HttpPost("claude-scan-unlinked")]
        [HttpPost("welly-scan-unlinked")]
        public async Task<IActionResult> WellyScanUnlinked([FromBody] WellyScanUnlinkedRequest? req, [FromServices] ServerOcrService ocr, [FromServices] IClaudeAIService claude)
        {
            req ??= new WellyScanUnlinkedRequest();
            var forceOcr = string.Equals(req.Engine, "tesseract", StringComparison.OrdinalIgnoreCase) || string.Equals(req.Engine, "welly", StringComparison.OrdinalIgnoreCase);
            var claudeOn = claude.IsConfigured && !forceOcr;
            if (!claudeOn && !ServerOcrService.IsAvailable)
                return StatusCode(503, new { error = "Claude API key is not configured and the server OCR engine (tesseract) is not installed." });
            // Stay well under the reverse-proxy timeout: once the budget is spent, return what we have and let the UI loop.
            var budget = TimeSpan.FromSeconds(45);

            var limit = Math.Clamp(req.Limit, 1, 50);

            var q = _context.PodDocuments
                .Where(p => p.LoadId == null && p.InvoiceId == null)
                .Where(p => !_context.PodDocumentInvoiceLinks.Any(l => l.PodDocumentId == p.Id));
            if (req.Ids != null && req.Ids.Count > 0) q = q.Where(p => req.Ids.Contains(p.Id));
            if (req.ExcludeIds != null && req.ExcludeIds.Count > 0) q = q.Where(p => !req.ExcludeIds.Contains(p.Id));
            if (!string.IsNullOrWhiteSpace(req.Region)) q = q.Where(p => p.Region == req.Region);
            if (!string.IsNullOrWhiteSpace(req.DriverName)) q = q.Where(p => p.DriverName == req.DriverName);

            var all = await q.OrderByDescending(p => p.DeliveryDate).ThenByDescending(p => p.Id).ToListAsync();
            bool Scannable(PodDocument p)
            {
                var ct = (p.ContentType ?? "").ToLowerInvariant();
                var fn = (p.FileName ?? "").ToLowerInvariant();
                return ct.Contains("pdf") || ct.StartsWith("image/") || fn.EndsWith(".pdf") || fn.EndsWith(".jpg") || fn.EndsWith(".jpeg") || fn.EndsWith(".png") || fn.EndsWith(".tif") || fn.EndsWith(".tiff");
            }
            var scannable = all.Where(Scannable).ToList();
            var batch = scannable.Take(limit).ToList();

            var results = new List<object>();
            int totalLinked = 0;
            var userId = CurrentUserId();
            var sw = System.Diagnostics.Stopwatch.StartNew();

            int processed = 0;
            foreach (var pod in batch)
            {
                if (processed > 0 && sw.Elapsed > budget) break;
                processed++;
                var label = pod.PodNumber ?? $"POD-{pod.Id}";
                if (!System.IO.File.Exists(pod.FilePath))
                {
                    results.Add(new { podId = pod.Id, podNumber = label, fileName = pod.OriginalFileName ?? pod.FileName, pod.DriverName, pod.DeliveryDate, found = 0, linked = 0, linkedNumbers = Array.Empty<string>(), suggested = Array.Empty<string>(), unmatched = Array.Empty<string>(), error = "File missing on server" });
                    continue;
                }

                try
                {
                    List<string> candidates;
                    HashSet<string> claudeUnsure = new(StringComparer.OrdinalIgnoreCase);
                    int pageCount;
                    string engine;
                    string? note = null;

                    var claudeRead = claudeOn ? await TryClaudeReadInvoicesAsync(claude, ocr, pod) : null;
                    if (claudeRead != null)
                    {
                        candidates = claudeRead.Value.Numbers;
                        claudeUnsure = claudeRead.Value.Unsure;
                        pageCount = claudeRead.Value.Pages;
                        engine = "claude";
                    }
                    else
                    {
                        if (!ServerOcrService.IsAvailable) throw new InvalidOperationException("Claude could not read this POD and server OCR is not installed.");
                        if (claudeOn) note = "Claude failed — Welly (server OCR) read this POD instead";
                        var ocrResult = await ocr.ExtractInvoiceCandidatesAsync(pod.FilePath, pod.ContentType);
                        candidates = ocrResult.Candidates;
                        pageCount = ocrResult.PageCount;
                        engine = "tesseract";
                    }

                    var (matches, unmatched) = await BuildInvoiceMatchesAsync(candidates);

                    var exactIds = new List<int>();
                    var exactNums = new List<string>();
                    var suggested = new List<string>();
                    foreach (var m in matches)
                    {
                        var t = m.GetType();
                        var id = (int)t.GetProperty("Id")!.GetValue(m)!;
                        var num = (string)t.GetProperty("TransactionNumber")!.GetValue(m)!;
                        var exact = (bool)t.GetProperty("ReadExactly")!.GetValue(m)!;
                        var already = (bool)t.GetProperty("AlreadyLinked")!.GetValue(m)!;
                        if (already) continue;
                        if (exact && !claudeUnsure.Contains(num)) { exactIds.Add(id); exactNums.Add(num); }
                        else suggested.Add(num);
                    }

                    int linked = 0;
                    string? linkMessage = null;
                    if (req.AutoLink && exactIds.Count > 0)
                    {
                        var linkRes = await LinkToInvoices(pod.Id, new LinkPodInvoicesRequest { InvoiceIds = exactIds });
                        if (linkRes is OkObjectResult ok)
                        {
                            linked = exactIds.Count;
                            totalLinked += linked;
                            linkMessage = ok.Value?.GetType().GetProperty("message")?.GetValue(ok.Value) as string;
                        }
                    }

                    results.Add(new
                    {
                        podId = pod.Id, podNumber = label, fileName = pod.OriginalFileName ?? pod.FileName, pod.DriverName, pod.DeliveryDate,
                        pages = pageCount,
                        found = candidates.Count,
                        engine,
                        linked, linkedNumbers = exactNums, suggested, unmatched = unmatched.Take(12).ToList(),
                        message = note == null ? linkMessage : (linkMessage == null ? note : $"{note}. {linkMessage}"),
                        error = (string?)null
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Claude batch scan failed for POD {Id}", pod.Id);
                    results.Add(new { podId = pod.Id, podNumber = label, fileName = pod.OriginalFileName ?? pod.FileName, pod.DriverName, pod.DeliveryDate, found = 0, linked = 0, linkedNumbers = Array.Empty<string>(), suggested = Array.Empty<string>(), unmatched = Array.Empty<string>(), error = ex.Message });
                }
            }

            _logger.LogInformation("Claude scanned {N} unlinked PODs in {Ms} ms, linked {L} invoices (user {U})", processed, sw.ElapsedMilliseconds, totalLinked, userId);

            return Ok(new
            {
                scanned = processed,
                linked = totalLinked,
                remaining = Math.Max(0, scannable.Count - processed),
                skippedNotScannable = all.Count - scannable.Count,
                elapsedMs = sw.ElapsedMilliseconds,
                engine = claudeOn ? "claude" : "tesseract",
                results
            });
        }

        private const string ClaudePodSystemPrompt =
            "You are a finance clerk reading scanned proof-of-delivery (POD) documents for a South African distributor. " +
            "Your only job is to find the company's sales INVOICE numbers printed or hand-written on the pages. " +
            "Invoice numbers always have the form IN followed by exactly 6 digits (e.g. IN012345). " +
            "Ignore order numbers, PO numbers, delivery-note numbers, barcodes that are not IN-numbers, phone numbers and dates. " +
            "Respond with JSON only, no prose, in the shape {\"invoices\":[{\"number\":\"IN012345\",\"confidence\":\"exact\"}]} " +
            "where confidence is \"exact\" when every character is clearly legible and \"unsure\" when any digit is doubtful. " +
            "If none are visible return {\"invoices\":[]}.";

        /// <summary>
        /// Ask Claude (vision) to read the invoice numbers off a POD. Returns null when Claude cannot be used
        /// (rendering failed, API error, unparseable reply) so the caller can fall back to tesseract.
        /// </summary>
        private async Task<(List<string> Numbers, HashSet<string> Unsure, int Pages)?> TryClaudeReadInvoicesAsync(IClaudeAIService claude, ServerOcrService ocr, PodDocument pod)
        {
            try
            {
                var images = await ocr.RenderPageImagesAsync(pod.FilePath, pod.ContentType, maxPages: 6, dpi: 150);
                if (images.Count == 0) return null;

                var reply = await claude.AnalyzeImagesAsync(
                    ClaudePodSystemPrompt,
                    $"These are the {images.Count} page(s) of POD {pod.PodNumber ?? pod.Id.ToString()}. List every invoice number you can see as JSON.",
                    images,
                    new CancellationTokenSource(TimeSpan.FromSeconds(40)).Token);

                // Tolerate ```json fences or stray prose around the object.
                var start = reply.IndexOf('{');
                var end = reply.LastIndexOf('}');
                if (start < 0 || end <= start) return null;
                using var doc = System.Text.Json.JsonDocument.Parse(reply.Substring(start, end - start + 1));
                if (!doc.RootElement.TryGetProperty("invoices", out var arr) || arr.ValueKind != System.Text.Json.JsonValueKind.Array) return null;

                var numbers = new List<string>();
                var unsure = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in arr.EnumerateArray())
                {
                    string? num = item.ValueKind == System.Text.Json.JsonValueKind.String
                        ? item.GetString()
                        : item.TryGetProperty("number", out var n) ? n.GetString() : null;
                    if (string.IsNullOrWhiteSpace(num)) continue;
                    num = num.Trim().ToUpperInvariant().Replace(" ", "").Replace("-", "");
                    if (!System.Text.RegularExpressions.Regex.IsMatch(num, @"^IN\d{6}$")) continue;
                    if (!numbers.Contains(num, StringComparer.OrdinalIgnoreCase)) numbers.Add(num);
                    var conf = item.ValueKind == System.Text.Json.JsonValueKind.Object && item.TryGetProperty("confidence", out var c) ? c.GetString() : "exact";
                    if (!string.Equals(conf, "exact", StringComparison.OrdinalIgnoreCase)) unsure.Add(num);
                }
                _logger.LogInformation("Claude read POD {Id}: {N} invoice number(s) across {P} page(s)", pod.Id, numbers.Count, images.Count);
                return (numbers, unsure, images.Count);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Claude vision read failed for POD {Id}; falling back to tesseract", pod.Id);
                return null;
            }
        }

        /// <summary>
        /// Detect invoice numbers from an uploaded file BEFORE it is saved as a POD.
        /// Used by the multi-POD Tools uploader so the user can auto-fill the invoice-number
        /// field (Welly reads the scan, auto-rotating upside-down pages) and edit before upload.
        /// </summary>
        [HttpPost("detect-invoices")]
        [RequestSizeLimit(25_000_000)]
        public async Task<IActionResult> DetectInvoices([FromForm] IFormFile file, [FromServices] ServerOcrService ocr)
        {
            if (file == null || file.Length == 0)
                return BadRequest("No file provided");

            if (!ServerOcrService.IsAvailable)
                return StatusCode(503, new { error = "Server OCR engine (tesseract) is not installed in this environment." });

            OcrExtractionResult result;
            try
            {
                using var stream = file.OpenReadStream();
                result = await ocr.ExtractFromStreamAsync(stream, file.FileName, file.ContentType);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = "Server OCR failed", detail = ex.Message });
            }

            var (matches, unmatched) = await BuildInvoiceMatchesAsync(result.Candidates);

            return Ok(new
            {
                matches,
                unmatched,
                candidates = result.Candidates,
                pageCount = result.PageCount,
                engine = "tesseract-server"
            });
        }

        /// applying common OCR character-confusion corrections.
        /// </summary>
        private static IEnumerable<string> NormalizeInvoiceCandidate(string raw)
        {
            var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Strip spaces/dashes and uppercase.
            var cleaned = raw.Trim().ToUpperInvariant().Replace(" ", "").Replace("-", "");
            if (cleaned.Length < 3) return results;

            // Ensure it starts with the IN prefix — OCR may read I/1/l and N/M loosely.
            if (!cleaned.StartsWith("IN"))
            {
                // Try to salvage a prefix like "1N", "Iated"→no; only accept if 2nd char is N-ish.
                if (cleaned.Length >= 2 && (cleaned[0] == 'I' || cleaned[0] == '1' || cleaned[0] == 'L') &&
                    (cleaned[1] == 'N' || cleaned[1] == 'M' || cleaned[1] == 'H'))
                {
                    cleaned = "IN" + cleaned.Substring(2);
                }
                else
                {
                    return results;
                }
            }

            var digitsPart = cleaned.Substring(2);

            // Map letters that OCR commonly confuses with digits.
            var mapped = new string(digitsPart.Select(c => c switch
            {
                'O' or 'Q' or 'D' => '0',
                'I' or 'L' => '1',
                'Z' => '2',
                'S' => '5',
                'B' => '8',
                'G' => '6',
                'T' => '7',
                _ => c
            }).ToArray());

            // Keep only if the mapped body is all digits and 6 long (your invoice format).
            var digitsOnly = new string(mapped.Where(char.IsDigit).ToArray());
            if (digitsOnly.Length == 6)
            {
                results.Add("IN" + digitsOnly);
            }
            else if (digitsOnly.Length > 6)
            {
                // OCR sometimes glues extra chars — try the first 6 digits.
                results.Add("IN" + digitsOnly.Substring(0, 6));
            }

            return results;
        }

        /// <summary>
        /// Delete a POD document
        /// </summary>
        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(int id)
        {
            var pod = await _context.PodDocuments.FindAsync(id);
            if (pod == null)
                return NotFound();

            // Delete file if exists
            if (System.IO.File.Exists(pod.FilePath))
            {
                try { System.IO.File.Delete(pod.FilePath); }
                catch (Exception ex) { _logger.LogWarning(ex, "Could not delete POD file: {Path}", pod.FilePath); }
            }

            _context.PodDocuments.Remove(pod);
            await _context.SaveChangesAsync();

            return NoContent();
        }

        // ─── Helper Methods ────────────────────────────────────────────────

        private string ParseRegion(string relativePath) => Services.Logistics.PodRegions.FromPath(relativePath);

        /// <summary>Most common delivery region across the invoices a POD covers (delivery province, then city).</summary>
        private static string? RegionFromInvoices(IEnumerable<Models.Logistics.ImportedInvoice> invoices)
        {
            var votes = invoices
                .Select(i => Services.Logistics.PodRegions.FromText(i.DeliveryProvince) ?? Services.Logistics.PodRegions.FromText(i.DeliveryCity))
                .Where(r => r != null)
                .GroupBy(r => r!).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            return votes;
        }

        private DateTime? ParseDate(string relativePath, string fileName)
        {
            // Try parsing from subfolder name like "PODS-02.03.26" or "PODS -05.01.26"
            var parts = relativePath.Replace("\\", "/").Split('/');
            foreach (var part in parts)
            {
                var match = System.Text.RegularExpressions.Regex.Match(
                    part, @"PODS?\s*-?\s*(\d{1,2})[.\-](\d{1,2})[.\-](\d{2,4})");
                if (match.Success)
                {
                    return ParseDateParts(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value);
                }
            }

            // Try parsing from filename like "BONGINKOSI PODS 02.03.26.pdf" or "Buhle 12-01-26.pdf"
            var fileMatch = System.Text.RegularExpressions.Regex.Match(
                fileName, @"(\d{1,2})[.\-](\d{1,2})[.\-](\d{2,4})");
            if (fileMatch.Success)
            {
                return ParseDateParts(fileMatch.Groups[1].Value, fileMatch.Groups[2].Value, fileMatch.Groups[3].Value);
            }

            return null;
        }

        private DateTime? ParseDateParts(string p1, string p2, string p3)
        {
            if (!int.TryParse(p1, out var n1) || !int.TryParse(p2, out var n2) || !int.TryParse(p3, out var n3))
                return null;

            // Handle 2-digit year
            if (n3 < 100) n3 += 2000;

            // Format is DD.MM.YY
            int day = n1, month = n2, year = n3;

            // Validate and try swapping if needed
            if (month > 12 && day <= 12)
            {
                (day, month) = (month, day);
            }

            if (month < 1 || month > 12 || day < 1 || day > 31 || year < 2020 || year > 2030)
                return null;

            try
            {
                return new DateTime(year, month, day);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// A POD linked to a trip sheet belongs to that trip sheet's driver. Fill the POD's driver from the load
        /// whenever it's blank/unknown or only a guessed first name (parsed from the file name) — the load is authoritative.
        /// </summary>
        private static void ApplyDriverFromLoad(PodDocument pod, Load? load)
        {
            if (load?.Driver == null) return;
            var full = $"{load.Driver.FirstName} {load.Driver.LastName}".Trim();
            if (string.IsNullOrWhiteSpace(full)) return;
            var cur = (pod.DriverName ?? "").Trim();
            var weak = cur.Length == 0 || cur.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                       || cur.Equals(load.Driver.FirstName?.Trim(), StringComparison.OrdinalIgnoreCase)
                       || cur.Equals(load.Driver.LastName?.Trim(), StringComparison.OrdinalIgnoreCase);
            if (pod.DriverId != null && pod.DriverId != load.DriverId) return; // someone deliberately chose a different driver
            pod.DriverId = load.DriverId;
            if (weak) pod.DriverName = full;
        }

        /// <summary>One-off repair: PODs already linked to a trip sheet but with no driver recorded take the trip sheet's driver.</summary>
        [HttpPost("backfill-drivers")]
        public async Task<IActionResult> BackfillDrivers()
        {
            var pods = await _context.PodDocuments
                .Include(p => p.Load).ThenInclude(l => l!.Driver)
                .Where(p => p.LoadId != null && p.Load!.DriverId != null)
                .ToListAsync();
            var before = pods.Count(p => string.IsNullOrWhiteSpace(p.DriverName) || p.DriverName == "Unknown");
            foreach (var p in pods) ApplyDriverFromLoad(p, p.Load);
            var changed = await _context.SaveChangesAsync();
            return Ok(new { linkedPods = pods.Count, blankBefore = before, updated = changed });
        }

        private string ParseDriverName(string fileName)
        {
            // Remove extension
            var name = Path.GetFileNameWithoutExtension(fileName);

            // Remove common prefixes/suffixes
            name = System.Text.RegularExpressions.Regex.Replace(name, @"\s*PODS?\s*", " ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            name = System.Text.RegularExpressions.Regex.Replace(name, @"KZN\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            // Remove date patterns (DD.MM.YY, DD-MM-YY, DD.MM.YYYY)
            name = System.Text.RegularExpressions.Regex.Replace(name, @"\d{1,2}[.\-]\d{1,2}[.\-]\d{2,4}", "");

            // Remove parenthetical numbers like (2)
            name = System.Text.RegularExpressions.Regex.Replace(name, @"\(\d+\)", "");

            // Remove trailing -1, -2 etc
            name = System.Text.RegularExpressions.Regex.Replace(name, @"-\d+$", "");

            // Clean up whitespace
            name = System.Text.RegularExpressions.Regex.Replace(name, @"\s+", " ").Trim();

            // Remove trailing/leading special chars
            name = name.Trim('-', '_', ' ');

            return string.IsNullOrEmpty(name) ? "Unknown" : name;
        }

        /// <summary>
        /// Assign a human-readable, barcode-friendly POD number if one is not set.
        /// Uses the auto-increment Id (guaranteed unique) e.g. "POD000123".
        /// Call AFTER the entity has been saved so pod.Id is populated.
        /// </summary>
        private async Task AssignPodNumberAsync(PodDocument pod)
        {
            if (!string.IsNullOrWhiteSpace(pod.PodNumber)) return;
            pod.PodNumber = $"POD{pod.Id:D6}";
            await _context.SaveChangesAsync();
        }

        /// <summary>
        /// Assign POD numbers to any documents that don't yet have one (used after
        /// batch imports and to backfill legacy rows).
        /// </summary>
        private async Task BackfillPodNumbersAsync()
        {
            var missing = await _context.PodDocuments
                .Where(p => p.PodNumber == null || p.PodNumber == "")
                .ToListAsync();
            if (missing.Count == 0) return;
            foreach (var pod in missing)
                pod.PodNumber = $"POD{pod.Id:D6}";
            await _context.SaveChangesAsync();
        }

        private string GetContentType(string filePath)
        {
            var extension = Path.GetExtension(filePath).ToLowerInvariant();
            return extension switch
            {
                ".pdf" => "application/pdf",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".xls" => "application/vnd.ms-excel",
                ".zip" => "application/zip",
                _ => "application/octet-stream"
            };
        }
    }

    public class BulkImportRequest
    {
        public string SourceFolder { get; set; } = string.Empty;
    }

    public class LinkPodRequest
    {
        public int LoadId { get; set; }
    }

    public class EditPodRequest
    {
        public string? DriverName { get; set; }
        public DateTime? DeliveryDate { get; set; }
        public string? Region { get; set; }
        public string? Notes { get; set; }
    }

    public class LinkPodInvoiceRequest
    {
        public int InvoiceId { get; set; }
    }

    public class LinkPodInvoicesRequest
    {
        public List<int> InvoiceIds { get; set; } = new();
        /// <summary>Typed invoice numbers not found yet: stored as pending links, matched once the invoice is imported.</summary>
        public List<string>? PendingNumbers { get; set; }
    }

    public class MatchInvoiceNumbersRequest
    {
        /// <summary>Raw invoice-number tokens extracted from a POD image via OCR.</summary>
        public List<string> Candidates { get; set; } = new();
    }

    public class WellyScanUnlinkedRequest
    {
        /// <summary>Only scan these POD ids (optional). When empty, every unlinked POD is a candidate.</summary>
        public List<int>? Ids { get; set; }
        /// <summary>PODs already scanned in this session (so ones that didn't link aren't scanned again).</summary>
        public List<int>? ExcludeIds { get; set; }
        /// <summary>Max PODs to scan in this call (the UI loops until <c>remaining</c> is 0).</summary>
        public int Limit { get; set; } = 10;
        /// <summary>Link invoices whose numbers were read verbatim. False = report only.</summary>
        public bool AutoLink { get; set; } = true;
        /// <summary>Optional filters mirroring the register.</summary>
        public string? Region { get; set; }
        public string? DriverName { get; set; }
        /// <summary>"claude" (default when configured) or "tesseract" to force Welly's server OCR for this batch.</summary>
        public string? Engine { get; set; }
    }

    public class CheckDuplicatesRequest
    {
        /// <summary>Original file names the user is about to upload.</summary>
        public List<string> FileNames { get; set; } = new();
    }
}
