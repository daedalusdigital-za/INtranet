using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Logistics;
using System.Text.RegularExpressions;

namespace ProjectTracker.API.Services;

/// <summary>
/// Service for parsing and importing Trip Sheet Excel files with smart matching
/// </summary>
public class TripSheetImportService
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<TripSheetImportService> _logger;

    // Invoice number patterns (e.g., IN161765, INV12345, CN010662, etc.)
    private static readonly Regex InvoicePattern = new(@"^(IN|INV|SI|TAX|CN|CR|DN|IMP)[\-\s]?\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Trip sheets frequently carry the column label inside the cell: "INV NO.140340",
    // "INV NO: 140340", "INVOICE 140340", "INV#140340". Strip that noise so the real
    // reference ("140340" / "IN140340") is what we detect, display and match on.
    private static readonly Regex InvoiceCellNoise = new(
        @"^\s*(?:TAX\s+)?(?:INVOICE|INV\s*(?:NO|NUM|NUMBER|#))\s*[.:#\-]*\s*(?=\S)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // A bare number in the invoice column ("140340") is still an invoice reference.
    private static readonly Regex BareInvoiceDigits = new(@"^\d{4,}$", RegexOptions.Compiled);

    // Never scan more than this many columns — stray cells in XFD make LastColumnUsed() = 16384.
    private const int MaxScanColumns = 64;

    // Address cues used to split "CUSTOMER NAME <address>" cells.
    private static readonly Regex AddressCue = new(
        @"\s+(?=(?:\d{1,5}[A-Z]?\s+[A-Z][A-Z'\.]+\s|STAND\s+NO|ERF\s+\d|PLOT\s+\d|CNR\.?\s|CORNER\s|C/O\s|UNIT\s+\d|SHOP\s+\d|PORTION\s+\d|FARM\s|P\.?O\.?\s*BOX|PRIVATE\s+BAG|OFF\s+[A-Z]+\s+(?:ROAD|RD|STREET|ST)\b))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    
    // Footer/summary markers that signal end of data
    private static readonly string[] FooterMarkers = new[]
    {
        "LOGISTICS CLERK", "LOGISTICS MANAGER", "VEHICLE MAKE", "SUMMARY OF FUEL",
        "TOLL COST", "FUEL COST", "SIGNATURE", "AUTHORIZED BY", "APPROVED BY",
        "TOTAL:", "GRAND TOTAL", "SUB TOTAL", "SUBTOTAL", "DRIVER SIGNATURE"
    };

    // Header markers to detect the data table start
    private static readonly string[] HeaderMarkers = new[]
    {
        "INV NO", "INVOICE", "CUSTOMER NAME", "CUSTOMER", "PRODUCT", "QTY", "VALUE", "AMOUNT"
    };

    private readonly ProjectTracker.API.Services.Logistics.ITripsheetVerifier? _verifier;

    public TripSheetImportService(ApplicationDbContext context, ILogger<TripSheetImportService> logger, ProjectTracker.API.Services.Logistics.ITripsheetVerifier? verifier = null)
    {
        _context = context;
        _logger = logger;
        _verifier = verifier;
    }

    /// <summary>
    /// Parse and preview a Trip Sheet Excel file with matching
    /// </summary>
    public async Task<TripSheetImportPreviewResponse> ParseAndPreviewAsync(
        Stream fileStream, 
        string fileName,
        string? sheetName = null,
        bool skipMatching = false)
    {
        var response = new TripSheetImportPreviewResponse
        {
            BatchId = Guid.NewGuid().ToString(),
            FileName = fileName,
            Rows = new List<TripSheetImportPreviewRow>()
        };

        try
        {
            using var workbook = new XLWorkbook(fileStream);
            
            // Select worksheet. Drivers' workbooks often have a near-empty first sheet
            // (one stray value) ahead of the real trip sheet, so prefer the first sheet
            // that actually contains the INV NO / CUSTOMER header row.
            IXLWorksheet? worksheet;
            if (!string.IsNullOrEmpty(sheetName))
            {
                worksheet = workbook.Worksheets.FirstOrDefault(ws => ws.Name.Equals(sheetName, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                worksheet = workbook.Worksheets.FirstOrDefault(ws =>
                {
                    if (IsEmptySheet(ws)) return false;
                    var lr = ws.LastRowUsed()?.RowNumber() ?? 0;
                    var lc = Math.Min(ws.LastColumnUsed()?.ColumnNumber() ?? 0, MaxScanColumns);
                    return FindHeaderRow(ws, lr, lc).RowIndex > 0;
                }) ?? workbook.Worksheets.FirstOrDefault(ws => !IsEmptySheet(ws));
            }

            if (worksheet == null)
            {
                response.Rows.Add(new TripSheetImportPreviewRow
                {
                    RowIndex = 0,
                    Status = ImportRowStatus.Error,
                    ValidationErrors = new List<string> { "No valid worksheet found in the Excel file" }
                });
                return response;
            }

            response.SheetName = worksheet.Name;

            // Clean and parse the worksheet. For DN Tripsheets (skipMatching) we relax the
            // invoice-number detection so non-standard references like "PIN056" or DN numbers
            // are still treated as line items instead of being ignored.
            var extractedRows = ExtractDeliveryRows(worksheet, fileName, skipMatching);

            // Collapse multiple line-item rows that share the same invoice number into a
            // single preview row. A single invoice can span several Excel rows (one per
            // product); previewing each separately made the same invoice appear duplicated.
            extractedRows = MergeRowsByInvoice(extractedRows);
            response.TotalRowsExtracted = extractedRows.Count;

            // Load existing data for matching
            var existingCustomers = await _context.LogisticsCustomers.AsNoTracking().ToListAsync();
            var existingInvoices = await _context.ImportedInvoices
                .AsNoTracking()
                .Where(i => i.Status != "Cancelled")
                .ToListAsync();

            // Process each extracted row
            foreach (var row in extractedRows)
            {
                var previewRow = new TripSheetImportPreviewRow
                {
                    RowIndex = row.SourceRowIndex,
                    Data = row,
                    ValidationErrors = new List<string>()
                };

                // Before validating, fill gaps from the Sales-imported invoice. Trip sheets
                // regularly carry only the invoice number (customer/address blank, or the
                // name typed in a column we don't recognise) — the invoice already knows
                // who it is for, so use it rather than rejecting the row.
                if (!skipMatching)
                {
                    BackfillFromKnownInvoice(row, existingInvoices);
                }

                // Validate required fields
                ValidateRow(previewRow);

                // If no hard errors, attempt matching. DN Tripsheets can contain a
                // mixture of real invoices and delivery notes (DNs): we link whatever
                // matches an invoice in our DB and simply accept the rest as Unmatched
                // (the user supplies customer/address manually after import).
                if (previewRow.Status != ImportRowStatus.Error)
                {
                    await MatchRowAsync(previewRow, existingCustomers, existingInvoices);
                }

                response.Rows.Add(previewRow);
            }

            // Calculate summary
            response.MatchedCount = response.Rows.Count(r => r.Status == ImportRowStatus.Matched);
            response.PartialMatchCount = response.Rows.Count(r => r.Status == ImportRowStatus.PartialMatch);
            response.UnmatchedCount = response.Rows.Count(r => r.Status == ImportRowStatus.Unmatched);
            response.ErrorCount = response.Rows.Count(r => r.Status == ImportRowStatus.Error);

            _logger.LogInformation(
                "Parsed {FileName}: {Total} rows, {Matched} matched, {Partial} partial, {Unmatched} unmatched, {Errors} errors",
                fileName, response.TotalRowsExtracted, response.MatchedCount, 
                response.PartialMatchCount, response.UnmatchedCount, response.ErrorCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parsing Trip Sheet file {FileName}", fileName);
            response.Rows.Add(new TripSheetImportPreviewRow
            {
                RowIndex = 0,
                Status = ImportRowStatus.Error,
                ValidationErrors = new List<string> { $"Failed to parse file: {ex.Message}" }
            });
        }

        return response;
    }

    /// <summary>
    /// Commit the import after user review/confirmation
    /// </summary>
    public async Task<TripSheetImportCommitResponse> CommitImportAsync(
        TripSheetImportCommitRequest request,
        int? userId = null)
    {
        var response = new TripSheetImportCommitResponse
        {
            BatchId = request.BatchId,
            Success = true
        };

        try
        {
            // Generate TripSheet number
            var lastLoad = await _context.Loads
                .Where(l => l.LoadNumber.StartsWith("RF-"))
                .OrderByDescending(l => l.LoadNumber)
                .FirstOrDefaultAsync();

            int nextNumber = 1;
            if (lastLoad != null && lastLoad.LoadNumber.StartsWith("RF-"))
            {
                var numPart = lastLoad.LoadNumber.Substring(3);
                if (int.TryParse(numPart, out int parsed))
                {
                    nextNumber = parsed + 1;
                }
            }
            var tripSheetNumber = $"RF-{nextNumber:D6}";

            // Get warehouse for origin
            Warehouse? warehouse = null;
            string pickupLocation = "Warehouse";
            if (request.WarehouseId.HasValue)
            {
                warehouse = await _context.Warehouses.FindAsync(request.WarehouseId.Value);
                if (warehouse != null)
                {
                    pickupLocation = !string.IsNullOrEmpty(warehouse.Address) 
                        ? warehouse.Address 
                        : warehouse.City ?? warehouse.Name ?? "Warehouse";
                }
            }

            // Create the Load (Trip Sheet)
            var load = new Load
            {
                LoadNumber = tripSheetNumber,
                Status = request.DriverId.HasValue && request.VehicleId.HasValue ? "Assigned" : "Available",
                Priority = "Normal",
                DriverId = request.DriverId,
                VehicleId = request.VehicleId,
                WarehouseId = request.WarehouseId,
                PickupLocation = pickupLocation,
                ScheduledPickupDate = request.ScheduledDate ?? DateTime.Today,
                CreatedAt = DateTime.UtcNow,
                CreatedByUserId = userId,
                SpecialInstructions = request.Notes,
                Notes = $"Contains {request.Confirmations.Count} stops imported on {DateTime.Now:yyyy-MM-dd HH:mm}"
            };

            _context.Loads.Add(load);
            await _context.SaveChangesAsync();

            int successCount = 0;
            int errorCount = 0;
            var errors = new List<string>();
            int stopSequence = 1;
            decimal totalDistance = 0;
            decimal totalValue = 0;

            // Tracks invoices already created OR linked during THIS import batch,
            // keyed by normalized invoice number. Prevents duplicate ImportedInvoice
            // rows when the same invoice number appears on multiple Excel rows
            // (one invoice = many product line items) — the DB dedup query alone
            // can't catch these because same-batch additions aren't saved yet.
            var processedInvoices = new Dictionary<string, ImportedInvoice>(StringComparer.OrdinalIgnoreCase);

            // Group confirmations by customer/address to create stops
            var stopGroups = request.Confirmations
                .GroupBy(c => new { 
                    Customer = (c.CustomerName ?? "").ToLower().Trim(),
                    Address = (c.DeliveryAddress ?? "").ToLower().Trim()
                })
                .ToList();

            foreach (var stopGroup in stopGroups)
            {
                var firstItem = stopGroup.First();
                
                try
                {
                    // Create LoadStop for this customer/address
                    var stop = new LoadStop
                    {
                        LoadId = load.Id,
                        StopSequence = stopSequence++,
                        StopType = "Delivery",
                        CompanyName = firstItem.CustomerName ?? "Unknown Customer",
                        CustomerId = firstItem.ConfirmedCustomerId!,
                        Address = firstItem.DeliveryAddress ?? "",
                        City = firstItem.City,
                        Province = firstItem.Province,
                        ContactPerson = firstItem.ContactPerson,
                        ContactPhone = firstItem.ContactPhone,
                        Status = "Pending",
                        CreatedAt = DateTime.UtcNow
                    };

                    _context.LoadStops.Add(stop);
                    await _context.SaveChangesAsync();

                    // Create commodities and invoices for each item in this stop group
                    foreach (var confirmation in stopGroup)
                    {
                        try
                        {
                            // Create StopCommodity rows for the PDF.
                            //
                            // PREFERRED SOURCE: the Sales-imported invoice lines. They carry the
                            // real per-product quantity and stock code, so Stock deducts the
                            // right amount. The Excel cell is only a fallback — sheets often
                            // write "20 x 50" (packs x units) which is NOT a quantity of 2050.
                            var salesLines = await GetSalesLinesForInvoiceAsync(confirmation.InvoiceNumber);
                            if (salesLines.Count > 0)
                            {
                                var codes = salesLines.Select(l => l.ProductCode).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToList();
                                var commodityByCode = codes.Count == 0
                                    ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                                    : (await _context.Commodities
                                        .Where(c => c.Code != null && codes.Contains(c.Code))
                                        .Select(c => new { c.Code, c.Id })
                                        .ToListAsync())
                                      .GroupBy(c => c.Code!, StringComparer.OrdinalIgnoreCase)
                                      .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

                                for (int li = 0; li < salesLines.Count; li++)
                                {
                                    var sl = salesLines[li];
                                    _context.StopCommodities.Add(new StopCommodity
                                    {
                                        LoadStopId = stop.Id,
                                        CommodityId = !string.IsNullOrWhiteSpace(sl.ProductCode) && commodityByCode.TryGetValue(sl.ProductCode, out var cid) ? cid : null,
                                        ProductCode = string.IsNullOrWhiteSpace(sl.ProductCode) ? null : sl.ProductCode,
                                        Quantity = sl.Quantity,
                                        UnitPrice = li == 0 ? (confirmation.SalesAmount ?? 0) : 0,
                                        TotalPrice = li == 0 ? (confirmation.SalesAmount ?? 0) : 0,
                                        InvoiceNumber = confirmation.InvoiceNumber,
                                        OrderNumber = confirmation.CustomerNumber,
                                        Brand = confirmation.Brand,
                                        Comment = string.IsNullOrWhiteSpace(sl.ProductDescription) ? (confirmation.ProductDescription ?? "Imported Item") : sl.ProductDescription,
                                        CreatedAt = DateTime.UtcNow
                                    });
                                }
                                _logger.LogInformation("Invoice {Inv}: built {Count} stop line(s) from Sales quantities instead of trip-sheet text",
                                    confirmation.InvoiceNumber, salesLines.Count);
                                totalValue += confirmation.SalesAmount ?? 0;
                            }
                            else
                            {
                            // FALLBACK (no Sales record yet):
                            // A merged invoice row carries its products as
                            // "NAME xQty; NAME xQty; ..." — split them back into ONE
                            // commodity per product so trip sheets show each item
                            // with its own quantity (combined totals confuse drivers).
                            var productParts = (confirmation.ProductDescription ?? "Imported Item")
                                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                                .Select(p => p.Trim())
                                .Where(p => p.Length > 0)
                                .ToList();
                            if (productParts.Count == 0) productParts.Add("Imported Item");

                            for (int pi = 0; pi < productParts.Count; pi++)
                            {
                                var partText = productParts[pi];
                                decimal partQty;
                                var qtyMatch = Regex.Match(partText, @"\sx(\d+(?:\.\d+)?)\s*$", RegexOptions.IgnoreCase);
                                if (qtyMatch.Success)
                                {
                                    partQty = decimal.Parse(qtyMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                                    partText = partText.Substring(0, qtyMatch.Index).Trim();
                                }
                                else
                                {
                                    // Single-product invoices keep the row quantity as-is.
                                    partQty = productParts.Count == 1 ? (confirmation.Quantity ?? 1) : 1;
                                }

                                var commodity = new StopCommodity
                                {
                                    LoadStopId = stop.Id,
                                    Quantity = partQty,
                                    // Value is per invoice, not per product line — carry it
                                    // on the first part so stop totals stay correct.
                                    UnitPrice = pi == 0 ? (confirmation.SalesAmount ?? 0) : 0,
                                    TotalPrice = pi == 0 ? (confirmation.SalesAmount ?? 0) : 0,
                                    InvoiceNumber = confirmation.InvoiceNumber,
                                    OrderNumber = confirmation.CustomerNumber,
                                    Brand = confirmation.Brand,
                                    Comment = partText,
                                    CreatedAt = DateTime.UtcNow
                                };
                                _context.StopCommodities.Add(commodity);
                            }

                            totalValue += confirmation.SalesAmount ?? 0;
                            }

                            // Create or update ImportedInvoice
                            var invoice = new ImportedInvoice
                            {
                                TransactionNumber = confirmation.InvoiceNumber ?? $"IMP-{Guid.NewGuid().ToString().Substring(0, 8).ToUpper()}",
                                CustomerName = confirmation.CustomerName ?? "Unknown Customer",
                                CustomerNumber = confirmation.CustomerNumber ?? string.Empty,
                                ProductCode = "IMP",
                                ProductDescription = confirmation.ProductDescription ?? "Imported Item",
                                Brand = confirmation.Brand,
                                DeliveryAddress = confirmation.DeliveryAddress,
                                DeliveryCity = confirmation.City,
                                DeliveryProvince = confirmation.Province,
                                ContactPerson = confirmation.ContactPerson,
                                ContactPhone = confirmation.ContactPhone,
                                Quantity = confirmation.Quantity ?? 1,
                                SalesAmount = confirmation.SalesAmount ?? 0,
                                ImportedAt = DateTime.UtcNow,
                                ImportBatchId = request.BatchId,
                                SourceSystem = $"TripSheet-{tripSheetNumber}",
                                // Not found in Sales at import time. Capture the sheet's values
                                // as-is and flag as a Query so it can be re-imported from Sales later.
                                Status = "Query",
                                DeliveryNotes = "QUERY: Invoice not found in Sales at import. Values captured from trip sheet Excel - verify against Sales and re-import.",
                                LoadId = load.Id,
                                CustomerId = confirmation.ConfirmedCustomerId
                            };

                            // If matched to existing invoice, update that instead
                            if (confirmation.ConfirmedInvoiceId.HasValue)
                            {
                                var existingInvoice = await _context.ImportedInvoices
                                    .FirstOrDefaultAsync(i => i.Id == confirmation.ConfirmedInvoiceId.Value);
                                
                                if (existingInvoice != null)
                                {
                                    existingInvoice.LoadId = load.Id;
                                    existingInvoice.Status = "Assigned";
                                    if (confirmation.ConfirmedCustomerId.HasValue)
                                    {
                                        existingInvoice.CustomerId = confirmation.ConfirmedCustomerId;
                                    }
                                    if (!string.IsNullOrEmpty(confirmation.InvoiceNumber))
                                    {
                                        processedInvoices[NormalizeInvoiceNumber(confirmation.InvoiceNumber)] = existingInvoice;
                                    }
                                }
                            }
                            else
                            {
                                // Try to find existing invoice by TransactionNumber before creating a duplicate
                                ImportedInvoice? existingByTxn = null;
                                var normalizedInvoiceNo = string.IsNullOrEmpty(confirmation.InvoiceNumber)
                                    ? null
                                    : NormalizeInvoiceNumber(confirmation.InvoiceNumber);

                                // 1) Have we already created/linked this invoice earlier in THIS batch?
                                //    (EF's DB query below won't see un-saved same-batch additions.)
                                if (normalizedInvoiceNo != null &&
                                    processedInvoices.TryGetValue(normalizedInvoiceNo, out var alreadyInBatch))
                                {
                                    // Same invoice, another line item — fold value into the existing
                                    // invoice instead of creating a duplicate row.
                                    alreadyInBatch.LoadId = load.Id;
                                    alreadyInBatch.Status = alreadyInBatch.Status == "Query" ? "Query" : "Assigned";
                                    alreadyInBatch.Quantity += confirmation.Quantity ?? 0;
                                    alreadyInBatch.SalesAmount += confirmation.SalesAmount ?? 0;
                                    alreadyInBatch.UpdatedAt = DateTime.UtcNow;
                                    _logger.LogInformation(
                                        "Merged duplicate line for invoice {TransactionNumber} within batch (load {LoadId})",
                                        alreadyInBatch.TransactionNumber, load.Id);
                                }
                                else
                                {
                                    if (!string.IsNullOrEmpty(confirmation.InvoiceNumber))
                                    {
                                        // Match any prior ImportedInvoice with this number — whether or
                                        // not it's already on a load — so re-imports never duplicate.
                                        existingByTxn = await _context.ImportedInvoices
                                            .FirstOrDefaultAsync(i => i.TransactionNumber == confirmation.InvoiceNumber);

                                        // If exact match not found, try normalized match
                                        if (existingByTxn == null && normalizedInvoiceNo != null)
                                        {
                                            var candidates = await _context.ImportedInvoices.ToListAsync();
                                            existingByTxn = candidates
                                                .FirstOrDefault(i => NormalizeInvoiceNumber(i.TransactionNumber) == normalizedInvoiceNo);
                                        }
                                    }

                                    if (existingByTxn != null)
                                    {
                                        // Update existing invoice instead of creating duplicate
                                        existingByTxn.LoadId = load.Id;
                                        existingByTxn.Status = "Assigned";
                                        existingByTxn.UpdatedAt = DateTime.UtcNow;
                                        if (confirmation.ConfirmedCustomerId.HasValue)
                                        {
                                            existingByTxn.CustomerId = confirmation.ConfirmedCustomerId;
                                        }
                                        _logger.LogInformation("Linked existing invoice {TransactionNumber} to load {LoadId} by TransactionNumber match",
                                            existingByTxn.TransactionNumber, load.Id);
                                        if (normalizedInvoiceNo != null) processedInvoices[normalizedInvoiceNo] = existingByTxn;
                                    }
                                    else
                                    {
                                        _context.ImportedInvoices.Add(invoice);
                                        if (normalizedInvoiceNo != null) processedInvoices[normalizedInvoiceNo] = invoice;
                                    }
                                }
                            }

                            // Update stop with invoice number(s). A single delivery can carry
                            // multiple invoices for the same customer, so collect all of them
                            // (comma-separated, de-duplicated) instead of keeping only the first.
                            if (!string.IsNullOrEmpty(confirmation.InvoiceNumber))
                            {
                                var existingNos = (stop.InvoiceNumber ?? string.Empty)
                                    .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                                    .Select(n => n.Trim())
                                    .Where(n => !string.IsNullOrEmpty(n))
                                    .ToList();
                                if (!existingNos.Contains(confirmation.InvoiceNumber.Trim(), StringComparer.OrdinalIgnoreCase))
                                {
                                    existingNos.Add(confirmation.InvoiceNumber.Trim());
                                    stop.InvoiceNumber = string.Join(", ", existingNos);
                                }
                            }

                            successCount++;
                        }
                        catch (Exception ex)
                        {
                            errorCount++;
                            errors.Add($"Row {confirmation.RowIndex}: {ex.Message}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    errorCount++;
                    errors.Add($"Stop for {firstItem.CustomerName}: {ex.Message}");
                }
            }

            // Update load with calculated values
            load.EstimatedDistance = totalDistance > 0 ? totalDistance : null;

            await _context.SaveChangesAsync();

            // Post-commit sync: link any remaining unlinked ImportedInvoices by matching
            // LoadStop invoice numbers to ImportedInvoices.TransactionNumber
            var syncedCount = await SyncInvoiceStatusesForLoad(load);
            if (syncedCount > 0)
            {
                _logger.LogInformation("Post-commit sync: linked {Count} additional invoices to load {LoadNumber}",
                    syncedCount, tripSheetNumber);
            }

            // Retroactively link any existing PODs whose invoices are on this tripsheet.
            await PodTripsheetLinker.LinkForLoadsAsync(_context, new[] { load.Id });

            // Link every line to its stock item: by code first, then by description (invoice lines, the
            // warehouse's items, the whole catalogue) so lines without a clean product code still deduct.
            try { await ProjectTracker.API.Services.Logistics.StopLineLinker.LinkAsync(_context, load.Id, createMissingCommodities: false); }
            catch (Exception linkEx) { _logger.LogWarning(linkEx, "Stock-line linking failed for load {LoadId}", load.Id); }

            // Independent check of the finished trip sheet against the Sales invoices it quotes.
            _verifier?.Queue(load.Id, "import", userId);

            response.TripSheetNumber = tripSheetNumber;
            response.LoadId = load.Id;
            response.ImportedCount = successCount + syncedCount;
            response.ErrorCount = errorCount;
            response.Errors = errors;
            response.TotalStops = stopSequence - 1;
            response.TotalValue = totalValue;

            _logger.LogInformation(
                "Committed import batch {BatchId} as {TripSheetNumber}: {Success} success, {Errors} errors, {Stops} stops, {Synced} synced",
                request.BatchId, tripSheetNumber, successCount, errorCount, stopSequence - 1, syncedCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error committing import batch {BatchId}", request.BatchId);
            response.Success = false;
            response.Errors = new List<string> { ex.Message };
        }

        return response;
    }

    /// <summary>
    /// After creating a load, sync any remaining unlinked ImportedInvoices by matching
    /// LoadStop invoice numbers to ImportedInvoices.TransactionNumber.
    /// Returns the number of invoices synced.
    /// </summary>
    private async Task<int> SyncInvoiceStatusesForLoad(Load load)
    {
        try
        {
            // Reload load with stops
            var loadWithStops = await _context.Loads
                .Include(l => l.Stops)
                .FirstOrDefaultAsync(l => l.Id == load.Id);
            
            if (loadWithStops == null) return 0;

            // Collect all invoice numbers from this load's stops
            var loadInvoiceNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var stop in loadWithStops.Stops)
            {
                if (!string.IsNullOrWhiteSpace(stop.InvoiceNumber))
                {
                    var invoiceNos = stop.InvoiceNumber.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var inv in invoiceNos)
                    {
                        loadInvoiceNumbers.Add(inv.Trim());
                    }
                }
            }

            if (!loadInvoiceNumbers.Any()) return 0;

            // Get all unlinked invoices
            var unlinkedInvoices = await _context.ImportedInvoices
                .Where(i => i.LoadId == null && (i.Status == "Pending" || i.Status == null))
                .ToListAsync();

            int syncedCount = 0;
            var targetStatus = loadWithStops.Status switch
            {
                "Delivered" => "Delivered",
                "InTransit" => "InTransit",
                "Assigned" => "Assigned",
                _ => "Assigned"
            };

            foreach (var invoiceNo in loadInvoiceNumbers)
            {
                var normalizedNo = NormalizeInvoiceNumber(invoiceNo);
                var matched = unlinkedInvoices
                    .Where(i => NormalizeInvoiceNumber(i.TransactionNumber) == normalizedNo && i.LoadId == null)
                    .ToList();

                foreach (var invoice in matched)
                {
                    invoice.LoadId = load.Id;
                    invoice.Status = targetStatus;
                    invoice.UpdatedAt = DateTime.UtcNow;
                    syncedCount++;
                }
            }

            if (syncedCount > 0)
            {
                await _context.SaveChangesAsync();
            }

            return syncedCount;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Post-commit invoice sync failed for load {LoadId}, non-critical", load.Id);
            return 0;
        }
    }

    #region Private Methods - Extraction

    private bool IsEmptySheet(IXLWorksheet worksheet)
    {
        var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 0;
        var lastCol = worksheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        return lastRow < 2 || lastCol < 2;
    }

    /// <summary>
    /// Collapse extracted rows that share the same invoice number into a single row.
    /// One invoice can span several Excel rows (one per product line item); we sum the
    /// quantities and amounts and combine the product descriptions so the preview and
    /// commit both treat it as one delivery/invoice — no duplicates.
    /// <summary>
    /// Parse a trip-sheet quantity cell safely. Sheets often write pack x unit, e.g.
    /// "20 x 50", "20x50ml", "20 X 50's". The OLD parser stripped every non-digit and
    /// turned that into 2050 — which then tried to deduct 2050 from stock. We now take
    /// the pack COUNT (the number before the x) and ignore the unit size. Also tolerates
    /// "x20" (leading x), trailing text ("20 boxes") and every thousands separator the
    /// sheets use: "1,000", "1.000", "1'000" and the South African space — "10 000 UNITS"
    /// (also non-breaking / narrow spaces). The space form used to be read as 10.
    /// </summary>
    internal static decimal? ParseTripsheetQuantity(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = NormalizeSpaces(raw).Trim().Replace('×', 'x').Replace('*', 'x').Replace('X', 'x');

        // "20 x 50" / "20x50ml" / "1 000 x 5" → the count before the x
        var m = Regex.Match(s, @"^\s*(" + GroupedNumber + @")\s*x\s*\d");
        if (m.Success) return ParseLocaleNumber(m.Groups[1].Value);

        // "x20" → 20
        m = Regex.Match(s, @"^\s*x\s*(" + GroupedNumber + ")");
        if (m.Success) return ParseLocaleNumber(m.Groups[1].Value);

        // First number in the cell ("20 boxes", "10 000 UNITS", "1,000", "20.5")
        m = Regex.Match(s, GroupedNumber);
        return m.Success ? ParseLocaleNumber(m.Value) : null;
    }

    /// <summary>
    /// A number with optional thousands groups (space, comma, dot or apostrophe) and an optional
    /// decimal part. A group only counts when it is exactly three digits and is not glued to a
    /// unit ("20 100ML" stays 20, "10 000 UNITS" is 10000).
    /// </summary>
    private const string GroupedNumber =
        @"\d{1,3}(?:[ ,.'](?:\d{3})(?![\d\p{L}]))+(?:[.,]\d+)?|\d+(?:[.,]\d+)?";

    private static string NormalizeSpaces(string s) =>
        s.Replace(' ', ' ').Replace(' ', ' ').Replace(' ', ' ').Replace(' ', ' ');

    /// <summary>
    /// Parse a number written either way round: "10 000", "10,000", "10.000", "1 234,50",
    /// "1,234.50", "2,5", "20.5". Never depends on the server's culture.
    /// </summary>
    internal static decimal? ParseLocaleNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var v = Regex.Replace(NormalizeSpaces(raw), @"[\s']", "");
        var neg = v.StartsWith("-") || (v.StartsWith("(") && v.EndsWith(")"));
        v = Regex.Replace(v, @"[^\d.,]", "");
        if (v.Length == 0) return null;

        int lastComma = v.LastIndexOf(','), lastDot = v.LastIndexOf('.');
        if (lastComma >= 0 && lastDot >= 0)
        {
            // Both present: whichever comes last is the decimal point.
            var dec = lastComma > lastDot ? ',' : '.';
            var grp = dec == ',' ? '.' : ',';
            v = v.Replace(grp.ToString(), "").Replace(dec, '.');
        }
        else if (lastComma >= 0 || lastDot >= 0)
        {
            var sep = lastComma >= 0 ? ',' : '.';
            var parts = v.Split(sep);
            // "1,000" / "2.000" / "1,000,000" → grouping; "2,5" / "20.5" / "1.25" → decimal
            var grouping = parts.Length > 2
                || (parts.Length == 2 && parts[1].Length == 3 && parts[0].Length is >= 1 and <= 3 && parts[0] != "0");
            v = grouping ? v.Replace(sep.ToString(), "") : v.Replace(sep, '.');
        }

        if (!decimal.TryParse(v, System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var d)) return null;
        return neg ? -d : d;
    }

    /// <summary>
    /// Look up the Sales-imported line items for an invoice number. These carry the
    /// real per-product quantities from the sales report and are authoritative over
    /// whatever was typed on the trip-sheet Excel.
    /// </summary>
    private async Task<List<ImportedInvoice>> GetSalesLinesForInvoiceAsync(string? invoiceNumber)
    {
        if (string.IsNullOrWhiteSpace(invoiceNumber)) return new List<ImportedInvoice>();
        var normalized = NormalizeInvoiceNumber(invoiceNumber);
        var trimmed = invoiceNumber.Trim();

        var candidates = await _context.ImportedInvoices
            .Where(i => i.ProductCode != "IMP"
                     && (i.SourceSystem == null || !i.SourceSystem.StartsWith("TripSheet"))
                     && i.Quantity > 0
                     && (i.TransactionNumber == trimmed || i.TransactionNumber.Contains(normalized)))
            .ToListAsync();

        return candidates
            .Where(i => NormalizeInvoiceNumber(i.TransactionNumber) == normalized)
            .OrderBy(i => i.Id)
            .ToList();
    }

    /// <summary>
    /// Rows without an invoice number are left as-is (can't be safely merged).
    /// </summary>
    private List<TripSheetImportRowDto> MergeRowsByInvoice(List<TripSheetImportRowDto> rows)
    {
        if (rows == null || rows.Count == 0) return rows ?? new List<TripSheetImportRowDto>();

        var merged = new List<TripSheetImportRowDto>();
        var byInvoice = new Dictionary<string, TripSheetImportRowDto>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            var key = string.IsNullOrWhiteSpace(row.InvoiceNumber)
                ? null
                : NormalizeInvoiceNumber(row.InvoiceNumber);

            // No invoice number → can't merge safely, keep as its own row.
            if (key == null)
            {
                merged.Add(row);
                continue;
            }

            if (byInvoice.TryGetValue(key, out var existing))
            {
                // Fold this line item into the already-seen invoice row.
                // IMPORTANT: each product keeps its OWN quantity, embedded as a
                // " x<qty>" suffix on its description part. The summed Quantity is
                // only the invoice total — at commit the parts are split back into
                // separate commodities so drivers see per-item counts, never one
                // confusing combined number.
                // First time we merge into this row, retro-tag the original part
                // with its own quantity (captured before we add the new one).
                if (!string.IsNullOrWhiteSpace(existing.ProductDescription) &&
                    !existing.ProductDescription.Contains(';') &&
                    !Regex.IsMatch(existing.ProductDescription, @"\sx\d+(\.\d+)?\s*$", RegexOptions.IgnoreCase) &&
                    existing.Quantity.HasValue)
                {
                    existing.ProductDescription = $"{existing.ProductDescription.Trim()} x{existing.Quantity.Value:0.##}";
                }

                existing.Quantity = (existing.Quantity ?? 0) + (row.Quantity ?? 0);
                existing.SalesAmount = (existing.SalesAmount ?? 0) + (row.SalesAmount ?? 0);

                // Combine product descriptions, each carrying its own quantity.
                if (!string.IsNullOrWhiteSpace(row.ProductDescription))
                {
                    var parts = (existing.ProductDescription ?? string.Empty)
                        .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(p => p.Trim())
                        .Where(p => p.Length > 0)
                        .ToList();
                    var incoming = row.Quantity.HasValue
                        ? $"{row.ProductDescription.Trim()} x{row.Quantity.Value:0.##}"
                        : row.ProductDescription.Trim();
                    // Same product on multiple rows still gets its own entry — the
                    // quantities differ, so de-dup only on the exact tagged string.
                    if (!parts.Contains(incoming, StringComparer.OrdinalIgnoreCase))
                    {
                        parts.Add(incoming);
                        existing.ProductDescription = string.Join("; ", parts);
                    }
                }

                // Backfill any customer/address details missing on the first row.
                existing.CustomerName ??= row.CustomerName;
                existing.CustomerNumber ??= row.CustomerNumber;
                existing.DeliveryAddress ??= row.DeliveryAddress;
                existing.City ??= row.City;
                existing.Province ??= row.Province;
                existing.PostalCode ??= row.PostalCode;
                existing.ContactPerson ??= row.ContactPerson;
                existing.ContactPhone ??= row.ContactPhone;
                existing.ContactEmail ??= row.ContactEmail;
            }
            else
            {
                byInvoice[key] = row;
                merged.Add(row);
            }
        }

        if (merged.Count != rows.Count)
        {
            _logger.LogInformation(
                "Merged {Original} extracted rows into {Merged} unique invoices for preview",
                rows.Count, merged.Count);
        }

        return merged;
    }

    private List<TripSheetImportRowDto> ExtractDeliveryRows(IXLWorksheet worksheet, string fileName, bool relaxedInvoiceDetection = false)
    {
        var rows = new List<TripSheetImportRowDto>();
        
        var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 0;
        // Sheets often have a stray value in column XFD (16384) — don't scan 16k columns.
        var lastCol = Math.Min(worksheet.LastColumnUsed()?.ColumnNumber() ?? 0, MaxScanColumns);

        if (lastRow < 2 || lastCol < 1)
        {
            return rows;
        }

        // Step 1: Find the header row
        var (headerRowIndex, columnMap) = FindHeaderRow(worksheet, lastRow, lastCol);
        
        if (headerRowIndex == 0 || columnMap.Count == 0)
        {
            _logger.LogWarning("Could not find header row in {FileName}, trying simple column mapping", fileName);
            // Fallback: try first row as header
            columnMap = BuildColumnMapFromRow(worksheet.Row(1), lastCol);
            headerRowIndex = 1;
        }

        // The drivers' template sometimes loses the "CUSTOMER NAME" header cell (the
        // column is still filled in). Infer it from the data so the import doesn't
        // reject every row with "Customer name is required".
        if (!columnMap.ContainsKey("CustomerName"))
        {
            var inferred = InferCustomerColumn(worksheet, headerRowIndex, lastRow, lastCol, columnMap);
            if (inferred > 0)
            {
                columnMap["CustomerName"] = inferred;
                _logger.LogInformation("No CUSTOMER NAME header in {FileName}; inferred customer column {Col}", fileName, inferred);
            }
        }

        _logger.LogInformation("Found header at row {Row} with {ColCount} mapped columns", headerRowIndex, columnMap.Count);

        // Step 2: Extract data rows
        TripSheetImportRowDto? lastRow2 = null;
        
        for (int rowIndex = headerRowIndex + 1; rowIndex <= lastRow; rowIndex++)
        {
            var row = worksheet.Row(rowIndex);
            
            // Check for footer markers
            if (IsFooterRow(row, lastCol))
            {
                _logger.LogInformation("Found footer marker at row {Row}, stopping extraction", rowIndex);
                break;
            }

            // Try to extract invoice number
            var invoiceNumber = CleanInvoiceCell(GetCellValue(row, columnMap, "InvoiceNumber"));
            var customerName = GetCellValue(row, columnMap, "CustomerName");
            var address = GetCellValue(row, columnMap, "DeliveryAddress");
            
            // Check if this is an invoice row (has invoice number matching pattern).
            // In relaxed (DN Tripsheet) mode, accept ANY non-empty, non-label reference
            // (e.g. "PIN056") so custom numbering schemes are imported as-is.
            // In strict mode we also accept a non-standard reference ("DN - NM147",
            // "PP SLIP - NM059", "PIN056") when the row carries its own customer name —
            // otherwise those lines were silently folded into the previous invoice.
            var trimmedRef = invoiceNumber?.Trim() ?? string.Empty;
            var isInvoiceRow = trimmedRef.Length > 0 && !IsLabelRow(trimmedRef) &&
                (relaxedInvoiceDetection
                    || LooksLikeInvoiceNumber(trimmedRef)
                    || (!string.IsNullOrWhiteSpace(customerName) && Regex.IsMatch(trimmedRef, @"\d") && trimmedRef.Length <= 40));
            
            if (isInvoiceRow)
            {
                // Sheets without an address column type "NAME - address" / "NAME 1 STREET TOWN"
                // into the customer cell. Separate them so matching sees just the name.
                var (splitName, splitAddress) = SplitCustomerAndAddress(customerName);
                if (string.IsNullOrWhiteSpace(address) && !string.IsNullOrWhiteSpace(splitAddress))
                {
                    customerName = splitName;
                    address = splitAddress;
                }

                // This is a new invoice row
                var dto = new TripSheetImportRowDto
                {
                    CustomerName = customerName?.Trim(),
                    CustomerNumber = GetCellValue(row, columnMap, "CustomerNumber"),
                    DeliveryAddress = address?.Trim(),
                    City = GetCellValue(row, columnMap, "City"),
                    Province = GetCellValue(row, columnMap, "Province"),
                    PostalCode = GetCellValue(row, columnMap, "PostalCode"),
                    InvoiceNumber = invoiceNumber?.Trim(),
                    ProductDescription = GetCellValue(row, columnMap, "ProductDescription"),
                    Brand = GetCellValue(row, columnMap, "Brand"),
                    QuantityText = GetCellValue(row, columnMap, "Quantity"),
                    ContactPerson = GetCellValue(row, columnMap, "ContactPerson"),
                    ContactPhone = GetCellValue(row, columnMap, "ContactPhone"),
                    ContactEmail = GetCellValue(row, columnMap, "ContactEmail"),
                    SourceFileName = fileName,
                    SourceSheetName = worksheet.Name,
                    SourceRowIndex = rowIndex
                };

                // Parse quantity ("20 x 50" = 20 packs, never 2050)
                dto.Quantity = ParseTripsheetQuantity(dto.QuantityText);

                // Parse sales amount
                var amountStr = GetCellValue(row, columnMap, "SalesAmount");
                if (!string.IsNullOrEmpty(amountStr))
                {
                    if (ParseLocaleNumber(amountStr) is decimal amount)
                    {
                        // Store the value exactly as captured on the trip sheet (VAT-inclusive),
                        // matching the sales invoice total.
                        dto.SalesAmount = amount;
                    }
                }

                rows.Add(dto);
                lastRow2 = dto;
            }
            else if (lastRow2 != null)
            {
                // Non-invoice row: could be a continuation line item or address continuation
                // Check if this row has quantity/amount data (= additional line item for same invoice)
                var continuationProduct = GetCellValue(row, columnMap, "ProductDescription");
                var continuationQtyStr = GetCellValue(row, columnMap, "Quantity");
                var continuationAmountStr = GetCellValue(row, columnMap, "SalesAmount");

                bool hasQuantity = ParseTripsheetQuantity(continuationQtyStr).HasValue;
                bool hasAmount = ParseLocaleNumber(continuationAmountStr).HasValue;

                // An amount on its own (no product, no quantity, no customer) is the sheet's
                // unlabelled grand-total row — never fold it into the previous invoice.
                bool amountOnly = hasAmount && !hasQuantity &&
                                  string.IsNullOrWhiteSpace(continuationProduct) &&
                                  string.IsNullOrWhiteSpace(customerName);

                if ((hasQuantity || hasAmount) && !amountOnly)
                {
                    var (contName, contAddress) = SplitCustomerAndAddress(customerName);
                    if (string.IsNullOrWhiteSpace(address) && !string.IsNullOrWhiteSpace(contAddress))
                    {
                        customerName = contName;
                        address = contAddress;
                    }

                    // This is an additional line item for the same invoice (same invoice number, different product/qty/amount)
                    var continuationDto = new TripSheetImportRowDto
                    {
                        // Inherit customer details from the previous invoice row
                        CustomerName = !string.IsNullOrEmpty(customerName) ? customerName.Trim() : lastRow2.CustomerName,
                        CustomerNumber = GetCellValue(row, columnMap, "CustomerNumber") ?? lastRow2.CustomerNumber,
                        DeliveryAddress = !string.IsNullOrEmpty(address) ? address.Trim() : lastRow2.DeliveryAddress,
                        City = GetCellValue(row, columnMap, "City") ?? lastRow2.City,
                        Province = GetCellValue(row, columnMap, "Province") ?? lastRow2.Province,
                        PostalCode = GetCellValue(row, columnMap, "PostalCode") ?? lastRow2.PostalCode,
                        InvoiceNumber = lastRow2.InvoiceNumber, // Same invoice number
                        ProductDescription = continuationProduct?.Trim() ?? lastRow2.ProductDescription,
                        Brand = GetCellValue(row, columnMap, "Brand"),
                        QuantityText = continuationQtyStr,
                        ContactPerson = GetCellValue(row, columnMap, "ContactPerson") ?? lastRow2.ContactPerson,
                        ContactPhone = GetCellValue(row, columnMap, "ContactPhone") ?? lastRow2.ContactPhone,
                        ContactEmail = GetCellValue(row, columnMap, "ContactEmail") ?? lastRow2.ContactEmail,
                        SourceFileName = fileName,
                        SourceSheetName = worksheet.Name,
                        SourceRowIndex = rowIndex
                    };

                    // Parse quantity ("20 x 50" = 20 packs, never 2050)
                    continuationDto.Quantity = ParseTripsheetQuantity(continuationQtyStr);

                    // Parse sales amount
                    if (!string.IsNullOrEmpty(continuationAmountStr))
                    {
                        if (ParseLocaleNumber(continuationAmountStr) is decimal contAmount)
                        {
                            // Store the value exactly as captured on the trip sheet (VAT-inclusive).
                            continuationDto.SalesAmount = contAmount;
                        }
                    }

                    rows.Add(continuationDto);
                    _logger.LogInformation(
                        "Row {Row}: continuation line item for invoice {Invoice} - Product: {Product}, Qty: {Qty}, Amount: {Amount}",
                        rowIndex, lastRow2.InvoiceNumber, continuationDto.ProductDescription, 
                        continuationDto.Quantity, continuationDto.SalesAmount);
                }
                else if (string.IsNullOrEmpty(lastRow2.DeliveryAddress))
                {
                    // This might be an address continuation row
                    var potentialAddress = customerName ?? address;
                    if (!string.IsNullOrWhiteSpace(potentialAddress) && 
                        !IsLabelRow(potentialAddress) &&
                        !InvoicePattern.IsMatch(potentialAddress))
                    {
                        lastRow2.DeliveryAddress = potentialAddress.Trim();
                        
                        // Check next row for additional address lines
                        if (rowIndex + 1 <= lastRow)
                        {
                            var nextRow = worksheet.Row(rowIndex + 1);
                            var nextValue = GetCellValue(nextRow, columnMap, "CustomerName") ?? 
                                           GetCellValue(nextRow, columnMap, "DeliveryAddress");
                            
                            if (!string.IsNullOrWhiteSpace(nextValue) && 
                                !IsLabelRow(nextValue) &&
                                !InvoicePattern.IsMatch(nextValue) &&
                                nextValue.Length < 100)
                            {
                                lastRow2.DeliveryAddress += ", " + nextValue.Trim();
                            }
                        }
                    }
                }
            }
        }

        return rows;
    }

    private (int RowIndex, Dictionary<string, int> ColumnMap) FindHeaderRow(
        IXLWorksheet worksheet, int lastRow, int lastCol)
    {
        for (int rowIndex = 1; rowIndex <= Math.Min(lastRow, 20); rowIndex++)
        {
            var row = worksheet.Row(rowIndex);
            var rowText = string.Join(" ", 
                Enumerable.Range(1, lastCol)
                    .Select(c => row.Cell(c).GetValue<string>()?.ToUpper() ?? "")
                    .Where(s => !string.IsNullOrEmpty(s)));

            // Check if this row contains header markers
            var matchCount = HeaderMarkers.Count(marker => rowText.Contains(marker));
            if (matchCount >= 2)
            {
                var columnMap = BuildColumnMapFromRow(row, lastCol);
                if (columnMap.Count >= 2)
                {
                    return (rowIndex, columnMap);
                }
            }
        }

        return (0, new Dictionary<string, int>());
    }

    private Dictionary<string, int> BuildColumnMapFromRow(IXLRow row, int lastCol)
    {
        var columnMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (int col = 1; col <= lastCol; col++)
        {
            var header = row.Cell(col).GetValue<string>()?.Trim();
            if (!string.IsNullOrEmpty(header))
            {
                var normalizedHeader = NormalizeColumnHeader(header);
                if (!string.IsNullOrEmpty(normalizedHeader) && !columnMap.ContainsKey(normalizedHeader))
                {
                    columnMap[normalizedHeader] = col;
                }
            }
        }

        return columnMap;
    }

    private bool IsFooterRow(IXLRow row, int lastCol)
    {
        // Examine each cell individually so we can catch a standalone summary/total
        // cell (e.g. a "Total" label sitting near the end of the row above the grand
        // total value). Substring matching on the whole row would miss "Total" and
        // could also mis-fire on product descriptions, so we check per-cell.
        var cellValues = Enumerable.Range(1, Math.Min(lastCol, 12))
            .Select(c => (row.Cell(c).GetValue<string>() ?? string.Empty).Trim().ToUpper())
            .Where(s => !string.IsNullOrEmpty(s))
            .ToList();

        // Standalone total/summary label in any cell → this is a footer/summary row.
        if (cellValues.Any(v =>
                v == "TOTAL" || v == "TOTALS" || v == "SUBTOTAL" || v == "SUB TOTAL" ||
                v == "GRAND TOTAL" || v.StartsWith("TOTAL ") || v.StartsWith("TOTAL:")))
        {
            return true;
        }

        var rowText = string.Join(" ", cellValues);
        return FooterMarkers.Any(marker => rowText.Contains(marker));
    }

    private bool IsLabelRow(string text)
    {
        if (string.IsNullOrEmpty(text)) return true;
        var upper = text.ToUpper().Trim();
        return FooterMarkers.Any(m => upper.Contains(m)) ||
               upper == "TOTAL" || upper == "SUBTOTAL" ||
               upper.StartsWith("PAGE ") || 
               upper.Contains("SIGNATURE");
    }

    private string? GetCellValue(IXLRow row, Dictionary<string, int> columnMap, string fieldName)
    {
        if (columnMap.TryGetValue(fieldName, out int col))
        {
            var cell = row.Cell(col);
            // Numeric cells: write the raw number invariantly so a culture with a comma decimal
            // or a grouping separator can never change what the quantity/amount parsers see.
            var value = cell.DataType == XLDataType.Number
                ? cell.GetDouble().ToString("0.############", System.Globalization.CultureInfo.InvariantCulture)
                : cell.GetValue<string>();
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        return null;
    }

    /// <summary>
    /// Strip the column label people type into the invoice cell itself
    /// ("INV NO.140340" → "140340", "INV NO: IN140340" → "IN140340").
    /// </summary>
    internal static string? CleanInvoiceCell(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = NormalizeSpaces(raw).Trim();
        // Only strip when something meaningful follows the label.
        var stripped = InvoiceCellNoise.Replace(s, string.Empty).Trim();
        if (stripped.Length > 0 && stripped.Length < s.Length) s = stripped;
        // Excel sometimes stores the number as a double → "140340" via GetCellValue, fine;
        // but a text cell can carry "140340.0" — drop a trailing .0
        if (Regex.IsMatch(s, @"^\d+\.0+$")) s = s.Substring(0, s.IndexOf('.'));
        return s.Length == 0 ? null : s;
    }

    /// <summary>
    /// Invoice column detection: prefixed references (IN140340, INV-140340, CN010662)
    /// or a bare number of at least 4 digits (the sheet's "INV NO." column holding 140340).
    /// </summary>
    private static bool LooksLikeInvoiceNumber(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var v = value.Trim();
        return InvoicePattern.IsMatch(v) || BareInvoiceDigits.IsMatch(v);
    }

    /// <summary>
    /// If the invoice number on the sheet is already known from Sales, copy the
    /// customer/address details we don't have from that invoice onto the row.
    /// Never overwrites values the sheet actually supplied.
    /// </summary>
    private void BackfillFromKnownInvoice(TripSheetImportRowDto row, List<ImportedInvoice> invoices)
    {
        if (string.IsNullOrWhiteSpace(row.InvoiceNumber)) return;
        var match = FindInvoice(row.InvoiceNumber, invoices);
        if (match == null) return;

        var sheetName = row.CustomerName?.Trim();
        var salesName = match.CustomerName?.Trim();
        if (string.IsNullOrEmpty(sheetName) || IsLabelRow(sheetName))
        {
            if (!string.IsNullOrEmpty(salesName)) row.CustomerName = salesName;
        }
        else if (!string.IsNullOrEmpty(salesName) && !sheetName.Equals(salesName, StringComparison.OrdinalIgnoreCase))
        {
            // The invoice is authoritative for who the customer is. If the sheet's cell was
            // "SALES NAME <address>", keep the remainder as the delivery address.
            var idx = sheetName.IndexOf(salesName, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var remainder = (sheetName.Substring(0, idx) + " " + sheetName.Substring(idx + salesName.Length))
                    .Trim(' ', '-', ',', '–', '|');
                if (string.IsNullOrWhiteSpace(row.DeliveryAddress) && remainder.Length >= 4)
                    row.DeliveryAddress = remainder;
                row.CustomerName = salesName;
            }
            else if (CalculateSimilarity(NormalizeName(sheetName), NormalizeName(salesName)) >= 0.80)
            {
                row.CustomerName = salesName;
            }
            // Otherwise the names genuinely differ (e.g. deliver-to site vs. account holder):
            // keep what the driver's sheet says for the stop.
        }
        if (string.IsNullOrWhiteSpace(row.CustomerNumber) && !string.IsNullOrWhiteSpace(match.CustomerNumber))
            row.CustomerNumber = match.CustomerNumber.Trim();
        if (string.IsNullOrWhiteSpace(row.DeliveryAddress) && !string.IsNullOrWhiteSpace(match.DeliveryAddress))
            row.DeliveryAddress = match.DeliveryAddress.Trim();
        if (string.IsNullOrWhiteSpace(row.City) && !string.IsNullOrWhiteSpace(match.DeliveryCity))
            row.City = match.DeliveryCity.Trim();
        if (string.IsNullOrWhiteSpace(row.Province) && !string.IsNullOrWhiteSpace(match.DeliveryProvince))
            row.Province = match.DeliveryProvince.Trim();
        if (string.IsNullOrWhiteSpace(row.ContactPerson) && !string.IsNullOrWhiteSpace(match.ContactPerson))
            row.ContactPerson = match.ContactPerson.Trim();
        if (string.IsNullOrWhiteSpace(row.ContactPhone) && !string.IsNullOrWhiteSpace(match.ContactPhone))
            row.ContactPhone = match.ContactPhone.Trim();

        // Use the canonical Sales transaction number ("IN140340") when the sheet only
        // had the digits, so stops/commodities link cleanly to the invoice later.
        if (!string.IsNullOrWhiteSpace(match.TransactionNumber) &&
            !match.TransactionNumber.Equals(row.InvoiceNumber, StringComparison.OrdinalIgnoreCase) &&
            BareInvoiceDigits.IsMatch(row.InvoiceNumber.Trim()))
        {
            row.InvoiceNumber = match.TransactionNumber.Trim();
        }
    }

    /// <summary>
    /// Locate a Sales invoice for a sheet reference: exact → normalised → digits-only
    /// ("140340" vs "IN140340") → contains. Prefers rows that already carry a customer.
    /// </summary>
    private static ImportedInvoice? FindInvoice(string invoiceNo, List<ImportedInvoice> invoices)
    {
        var trimmed = invoiceNo.Trim();
        if (trimmed.Length == 0) return null;
        var normalized = NormalizeInvoiceNumber(trimmed);
        var digits = DigitsOnly(trimmed);

        IEnumerable<ImportedInvoice> Prefer(IEnumerable<ImportedInvoice> src) =>
            src.OrderByDescending(i => i.CustomerId.HasValue)
               .ThenByDescending(i => !string.IsNullOrWhiteSpace(i.CustomerName));

        var hit = Prefer(invoices.Where(i => i.TransactionNumber.Equals(trimmed, StringComparison.OrdinalIgnoreCase))).FirstOrDefault();
        if (hit != null) return hit;

        if (!string.IsNullOrEmpty(normalized))
        {
            hit = Prefer(invoices.Where(i => NormalizeInvoiceNumber(i.TransactionNumber).Equals(normalized, StringComparison.OrdinalIgnoreCase))).FirstOrDefault();
            if (hit != null) return hit;
        }

        // Digit-only comparison: "140340" ↔ "IN140340" / "INV-140340"
        if (digits.Length >= 4)
        {
            hit = Prefer(invoices.Where(i => DigitsOnly(i.TransactionNumber) == digits)).FirstOrDefault();
            if (hit != null) return hit;
        }

        // Contains (only for sufficiently long references, to avoid "12" matching everything)
        if (trimmed.Length >= 5)
        {
            hit = Prefer(invoices.Where(i =>
                i.TransactionNumber.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains(i.TransactionNumber, StringComparison.OrdinalIgnoreCase))).FirstOrDefault();
        }
        return hit;
    }

    private static string DigitsOnly(string? s) =>
        string.IsNullOrEmpty(s) ? string.Empty : new string(s.Where(char.IsDigit).ToArray()).TrimStart('0');

    /// <summary>
    /// Find the customer column when its header cell is missing: the unmapped column
    /// (preferably between INV NO and PRODUCT) whose data cells are mostly text.
    /// </summary>
    private int InferCustomerColumn(IXLWorksheet ws, int headerRow, int lastRow, int lastCol, Dictionary<string, int> columnMap)
    {
        var mapped = new HashSet<int>(columnMap.Values);
        columnMap.TryGetValue("InvoiceNumber", out var invCol);
        columnMap.TryGetValue("ProductDescription", out var prodCol);

        var sampleEnd = Math.Min(lastRow, headerRow + 25);
        int bestCol = 0; double bestScore = 0;

        for (int col = 1; col <= lastCol; col++)
        {
            if (mapped.Contains(col)) continue;
            int textCells = 0, total = 0, longText = 0;
            for (int r = headerRow + 1; r <= sampleEnd; r++)
            {
                var cell = ws.Cell(r, col);
                var v = cell.GetValue<string>()?.Trim();
                if (string.IsNullOrEmpty(v)) continue;
                total++;
                if (cell.DataType == XLDataType.Text && Regex.IsMatch(v, @"[A-Za-z]{3,}") && !LooksLikeInvoiceNumber(v) && !IsLabelRow(v))
                {
                    textCells++;
                    if (v.Length >= 8) longText++;
                }
            }
            if (total == 0 || longText == 0) continue;
            double score = (double)textCells / total * longText;
            // Prefer the column sitting between invoice number and product description.
            if (invCol > 0 && prodCol > 0 && col > invCol && col < prodCol) score *= 3;
            if (score > bestScore) { bestScore = score; bestCol = col; }
        }
        return bestCol;
    }

    /// <summary>
    /// "MOSES KOTANE HOSPITAL - STAND NO:00004 PATSIMA ROAD" → ("MOSES KOTANE HOSPITAL", "STAND NO:00004 PATSIMA ROAD")
    /// "PORT SHEPSTONE HOSPITAL 1 BRAZLEY STREET PORT SHEPSTONE" → ("PORT SHEPSTONE HOSPITAL", "1 BRAZLEY STREET PORT SHEPSTONE")
    /// Returns the original text with a null address when no split is found.
    /// </summary>
    internal static (string? Name, string? Address) SplitCustomerAndAddress(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (raw, null);
        var s = Regex.Replace(NormalizeSpaces(raw), @"\s{2,}", " ").Trim();

        // Explicit separator: " - " / " – " / " | " / " , "
        var sep = Regex.Match(s, @"\s+[-\u2013|]\s+|\s*,\s+(?=\S)");
        if (sep.Success && sep.Index >= 3)
        {
            var name = s.Substring(0, sep.Index).Trim();
            var addr = s.Substring(sep.Index + sep.Length).Trim();
            if (name.Length >= 3 && addr.Length >= 3 && !Regex.IsMatch(name, @"^\d"))
                return (name, addr);
        }

        // Address cue inside the text ("1 BRAZLEY STREET", "CNR …", "STAND NO…").
        var cue = AddressCue.Match(s);
        if (cue.Success && cue.Index >= 3)
        {
            var name = s.Substring(0, cue.Index).Trim();
            var addr = s.Substring(cue.Index).Trim();
            // Don't split names that are themselves numeric-led ("3RD AVENUE CLINIC") or too short.
            if (name.Length >= 3 && addr.Length >= 4 && Regex.IsMatch(name, @"[A-Za-z]{3,}"))
                return (name, addr);
        }

        // Last resort: "… UMZUMBE MAGISTRATES COURT ROAD WARD 19" — take the two words before a
        // street-type word as the start of the address, as long as the name keeps ≥ 2 words.
        var street = Regex.Match(s, @"\b(?:[A-Z][A-Z'\.]*\s+){1,2}(?:ROAD|RD|STREET|STR|AVENUE|AVE|DRIVE|DR|LANE|CRESCENT|CRES|BOULEVARD|BLVD|HIGHWAY|HWY)\b", RegexOptions.IgnoreCase);
        if (street.Success && street.Index >= 3)
        {
            var name = s.Substring(0, street.Index).Trim();
            var addr = s.Substring(street.Index).Trim();
            if (name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2 && addr.Length >= 4)
                return (name, addr);
        }

        return (s, null);
    }

    private string? NormalizeColumnHeader(string header)
    {
        // Treat "No"/"Nr" only as whole words ("ORDER NO", "INV NO.") — the old blanket
        // Replace("no","number") mangled words like "phone"/"notes"/"consignee".
        var lowered = Regex.Replace(header.ToLower(), @"\b(no|nr|nos)\b\.?", "number");
        var normalized = lowered
            .Replace(" ", "")
            .Replace("_", "")
            .Replace("-", "")
            .Replace(".", "")
            .Replace("#", "")
            .Replace("/", "")
            .Replace("(", "")
            .Replace(")", "")
            .Replace(":", "");

        return normalized switch
        {
            // Invoice number variations
            var h when h.Contains("inv") && (h.Contains("number") || h.Contains("num") || h.EndsWith("inv")) 
                => "InvoiceNumber",
            "invoicenumber" or "invoice" or "invnumber" or "transactionnumber" or "transnumber" or "docnumber" 
                => "InvoiceNumber",

            // Customer name variations  
            var h when h.Contains("customer") && h.Contains("name") => "CustomerName",
            var h when h.Contains("client") && h.Contains("name") => "CustomerName",
            var h when h.Contains("consignee") || h.Contains("deliveredto") || h.Contains("deliverto") || h.Contains("shipto") => "CustomerName",
            "customername" or "customer" or "companyname" or "company" or "accountname" or "name" or "recipient" or "client"
                or "customers" or "clients" or "facility" or "facilityname" or "hospital" or "institution" or "site" or "sitename"
                or "deliveryname" or "receivername"
                => "CustomerName",

            // Customer number variations
            var h when h.Contains("customer") && (h.Contains("number") || h.Contains("code")) => "CustomerNumber",
            "customernumber" or "customercode" or "accountnumber" or "accountcode" or "custnumber" or "accnumber"
                => "CustomerNumber",

            // Address variations
            var h when h.Contains("delivery") && h.Contains("address") => "DeliveryAddress",
            var h when h.Contains("address") && !h.Contains("email") => "DeliveryAddress",
            "deliveryaddress" or "address" or "streetaddress" or "street" or "address1" or "deliverylocation" or "location"
                => "DeliveryAddress",

            // City variations
            "city" or "town" or "deliverycity" or "suburb" or "area" => "City",

            // Province variations
            "province" or "state" or "region" or "deliveryprovince" => "Province",

            // Postal code variations
            "postalcode" or "postcode" or "zipcode" or "zip" or "code" => "PostalCode",

            // Brand variations (optional column — can be blank)
            var h when h.Contains("brand") => "Brand",

            // Product variations
            var h when h.Contains("product") && h.Contains("description") => "ProductDescription",
            "productdescription" or "product" or "description" or "itemdescription" or "item" or "productname" or "goods"
                => "ProductDescription",

            // Quantity variations
            "quantity" or "qty" or "units" or "count" or "pcs" or "pieces" => "Quantity",

            // Amount variations
            var h when h.Contains("sales") || h.Contains("value") || h.Contains("amount") || h.Contains("total") 
                => "SalesAmount",
            "salesamount" or "amount" or "total" or "value" or "netsales" or "invoiceamount" or "invoicevalue" or "price"
                => "SalesAmount",

            // Contact variations
            var h when h.Contains("contact") && h.Contains("person") => "ContactPerson",
            "contactperson" or "contact" or "contactname" or "receiver" or "attentionof" or "attn" or "attention"
                => "ContactPerson",

            var h when h.Contains("contact") && (h.Contains("phone") || h.Contains("tel")) => "ContactPhone",
            "contactphone" or "phone" or "telephone" or "tel" or "mobile" or "cellphone" or "phonenumber" or "cell"
                => "ContactPhone",

            var h when h.Contains("email") => "ContactEmail",
            "contactemail" or "email" or "emailaddress" => "ContactEmail",

            _ => null
        };
    }

    #endregion

    #region Private Methods - Validation

    private void ValidateRow(TripSheetImportPreviewRow row)
    {
        var errors = new List<string>();
        var data = row.Data;

        // Hard validation - required fields
        if (string.IsNullOrWhiteSpace(data.CustomerName))
        {
            errors.Add("Customer name is required");
        }
        else if (IsLabelRow(data.CustomerName))
        {
            errors.Add("Customer name appears to be a label/header");
        }

        // Delivery address is now a soft validation - can be fixed from customer database
        if (string.IsNullOrWhiteSpace(data.DeliveryAddress))
        {
            row.Warnings ??= new List<string>();
            row.Warnings.Add("Delivery address is missing - can be matched from customer database");
        }

        if (string.IsNullOrWhiteSpace(data.InvoiceNumber))
        {
            errors.Add("Invoice number is required");
        }

        // Soft validation - warnings
        if (!data.SalesAmount.HasValue || data.SalesAmount == 0)
        {
            row.Warnings ??= new List<string>();
            row.Warnings.Add("Sales amount is missing or zero");
        }

        if (string.IsNullOrWhiteSpace(data.QuantityText) && !data.Quantity.HasValue)
        {
            row.Warnings ??= new List<string>();
            row.Warnings.Add("Quantity is missing");
        }

        row.ValidationErrors = errors;
        row.Status = errors.Count > 0 ? ImportRowStatus.Error : ImportRowStatus.Unmatched;
    }

    #endregion

    #region Private Methods - Matching

    private async Task MatchRowAsync(
        TripSheetImportPreviewRow row,
        List<Customer> customers,
        List<ImportedInvoice> invoices)
    {
        var data = row.Data;
        row.SuggestedCustomers = new List<SuggestedMatch>();
        row.SuggestedInvoices = new List<SuggestedMatch>();

        // Step 1: Try invoice matching first (highest priority)
        if (!string.IsNullOrEmpty(data.InvoiceNumber))
        {
            var invoiceMatch = FindInvoice(data.InvoiceNumber, invoices);

            if (invoiceMatch != null)
            {
                row.MatchedInvoiceId = invoiceMatch.Id;
                row.Status = ImportRowStatus.Matched;
                row.ConfidenceScore = 1.0;
                
                // If invoice has customer, use that too
                if (invoiceMatch.CustomerId.HasValue)
                {
                    row.MatchedCustomerId = invoiceMatch.CustomerId;
                    return;
                }

                // Invoice known but not yet linked to a customer record: resolve the
                // customer by account code / name so the stop gets a CustomerId too.
                var lookupCode = !string.IsNullOrWhiteSpace(data.CustomerNumber) ? data.CustomerNumber.Trim()
                               : !string.IsNullOrWhiteSpace(invoiceMatch.CustomerNumber) ? invoiceMatch.CustomerNumber.Trim() : null;
                var lookupName = !string.IsNullOrWhiteSpace(data.CustomerName) ? data.CustomerName.Trim()
                               : !string.IsNullOrWhiteSpace(invoiceMatch.CustomerName) ? invoiceMatch.CustomerName.Trim() : null;

                Customer? cust = null;
                if (!string.IsNullOrEmpty(lookupCode))
                {
                    cust = customers.FirstOrDefault(c => !string.IsNullOrEmpty(c.CustomerCode) &&
                        c.CustomerCode.Equals(lookupCode, StringComparison.OrdinalIgnoreCase));
                }
                if (cust == null && !string.IsNullOrEmpty(lookupName))
                {
                    var norm = NormalizeName(lookupName);
                    cust = customers.FirstOrDefault(c => NormalizeName(c.Name).Equals(norm, StringComparison.OrdinalIgnoreCase));
                    if (cust == null)
                    {
                        var best = customers
                            .Select(c => new { C = c, S = CalculateSimilarity(norm, NormalizeName(c.Name)) })
                            .Where(x => x.S >= 0.92)
                            .OrderByDescending(x => x.S)
                            .FirstOrDefault();
                        cust = best?.C;
                    }
                }
                if (cust != null) row.MatchedCustomerId = cust.Id;
                return;
            }

            // Fuzzy invoice matching
            var invoiceSuggestions = invoices
                .Select(i => new { Invoice = i, Score = CalculateSimilarity(data.InvoiceNumber, i.TransactionNumber) })
                .Where(x => x.Score >= 0.7)
                .OrderByDescending(x => x.Score)
                .Take(3)
                .ToList();

            foreach (var suggestion in invoiceSuggestions)
            {
                row.SuggestedInvoices.Add(new SuggestedMatch
                {
                    Id = suggestion.Invoice.Id,
                    DisplayName = $"{suggestion.Invoice.TransactionNumber} - {suggestion.Invoice.CustomerName}",
                    Score = suggestion.Score
                });
            }
        }

        // Step 2: Customer matching
        if (!string.IsNullOrEmpty(data.CustomerName))
        {
            var normalizedName = NormalizeName(data.CustomerName);

            // Exact match by customer code
            if (!string.IsNullOrEmpty(data.CustomerNumber))
            {
                var codeMatch = customers.FirstOrDefault(c => 
                    !string.IsNullOrEmpty(c.CustomerCode) &&
                    c.CustomerCode.Equals(data.CustomerNumber.Trim(), StringComparison.OrdinalIgnoreCase));

                if (codeMatch != null)
                {
                    row.MatchedCustomerId = codeMatch.Id;
                    row.Status = ImportRowStatus.Matched;
                    row.ConfidenceScore = 1.0;
                    return;
                }
            }

            // Exact name match
            var exactMatch = customers.FirstOrDefault(c => 
                NormalizeName(c.Name).Equals(normalizedName, StringComparison.OrdinalIgnoreCase));

            if (exactMatch != null)
            {
                row.MatchedCustomerId = exactMatch.Id;
                row.Status = ImportRowStatus.Matched;
                row.ConfidenceScore = 0.95;
                return;
            }

            // Fuzzy name matching with address consideration
            var customerScores = customers
                .Select(c => new 
                { 
                    Customer = c, 
                    NameScore = CalculateSimilarity(normalizedName, NormalizeName(c.Name)),
                    AddressScore = !string.IsNullOrEmpty(data.DeliveryAddress) && !string.IsNullOrEmpty(c.DeliveryAddress)
                        ? CalculateSimilarity(
                            NormalizeAddress(data.DeliveryAddress), 
                            NormalizeAddress(c.DeliveryAddress))
                        : 0.0
                })
                .Select(x => new 
                { 
                    x.Customer, 
                    x.NameScore, 
                    x.AddressScore,
                    // Combined score: 70% name, 30% address (if address available)
                    CombinedScore = x.AddressScore > 0 
                        ? (x.NameScore * 0.7) + (x.AddressScore * 0.3)
                        : x.NameScore
                })
                .Where(x => x.CombinedScore >= 0.6)
                .OrderByDescending(x => x.CombinedScore)
                .Take(5)
                .ToList();

            if (customerScores.Any())
            {
                var bestMatch = customerScores.First();
                
                if (bestMatch.CombinedScore >= 0.92)
                {
                    // Auto-match
                    row.MatchedCustomerId = bestMatch.Customer.Id;
                    row.Status = ImportRowStatus.Matched;
                    row.ConfidenceScore = bestMatch.CombinedScore;
                }
                else if (bestMatch.CombinedScore >= 0.80)
                {
                    // Partial match - needs review
                    row.Status = ImportRowStatus.PartialMatch;
                    row.ConfidenceScore = bestMatch.CombinedScore;
                }
                else
                {
                    row.Status = ImportRowStatus.Unmatched;
                }

                // Add suggestions
                foreach (var score in customerScores.Take(3))
                {
                    row.SuggestedCustomers.Add(new SuggestedMatch
                    {
                        Id = score.Customer.Id,
                        DisplayName = $"{score.Customer.Name}" + 
                            (!string.IsNullOrEmpty(score.Customer.CustomerCode) ? $" ({score.Customer.CustomerCode})" : ""),
                        Score = score.CombinedScore
                    });
                }
            }
            else
            {
                row.Status = ImportRowStatus.Unmatched;
            }
        }
    }

    private string NormalizeName(string name)
    {
        if (string.IsNullOrEmpty(name)) return string.Empty;
        
        return Regex.Replace(name.ToUpper(), @"[^A-Z0-9\s]", "")
            .Replace("  ", " ")
            .Trim();
    }

    private string NormalizeAddress(string address)
    {
        if (string.IsNullOrEmpty(address)) return string.Empty;
        
        return Regex.Replace(address.ToUpper(), @"[^A-Z0-9\s]", "")
            .Replace("STREET", "ST")
            .Replace("ROAD", "RD")
            .Replace("AVENUE", "AVE")
            .Replace("DRIVE", "DR")
            .Replace("  ", " ")
            .Trim();
    }

    /// <summary>
    /// Normalize invoice number for flexible matching - strips prefixes, spaces, hyphens
    /// </summary>
    private static string NormalizeInvoiceNumber(string invoiceNo)
    {
        if (string.IsNullOrWhiteSpace(invoiceNo))
            return string.Empty;

        // Remove spaces, hyphens, and normalize to uppercase
        var normalized = invoiceNo.Trim().ToUpperInvariant()
            .Replace(" ", "")
            .Replace("-", "");

        // Extract the numeric portion by stripping common prefixes
        var prefixes = new[] { "INV", "IN", "SI", "TAX", "CN", "CR", "DN", "IMP" };
        foreach (var prefix in prefixes)
        {
            if (normalized.StartsWith(prefix) && normalized.Length > prefix.Length)
            {
                var rest = normalized.Substring(prefix.Length);
                if (rest.All(char.IsDigit))
                {
                    return normalized; // Return full normalized form (prefix + digits)
                }
            }
        }

        return normalized;
    }

    /// <summary>
    /// Calculate Jaro-Winkler similarity between two strings
    /// </summary>
    private double CalculateSimilarity(string s1, string s2)
    {
        if (string.IsNullOrEmpty(s1) || string.IsNullOrEmpty(s2)) return 0.0;
        if (s1.Equals(s2, StringComparison.OrdinalIgnoreCase)) return 1.0;

        s1 = s1.ToLower();
        s2 = s2.ToLower();

        // Jaro similarity
        int s1Len = s1.Length;
        int s2Len = s2.Length;
        int matchDistance = Math.Max(s1Len, s2Len) / 2 - 1;
        if (matchDistance < 0) matchDistance = 0;

        var s1Matches = new bool[s1Len];
        var s2Matches = new bool[s2Len];
        int matches = 0;
        int transpositions = 0;

        for (int i = 0; i < s1Len; i++)
        {
            int start = Math.Max(0, i - matchDistance);
            int end = Math.Min(i + matchDistance + 1, s2Len);

            for (int j = start; j < end; j++)
            {
                if (s2Matches[j] || s1[i] != s2[j]) continue;
                s1Matches[i] = true;
                s2Matches[j] = true;
                matches++;
                break;
            }
        }

        if (matches == 0) return 0.0;

        int k = 0;
        for (int i = 0; i < s1Len; i++)
        {
            if (!s1Matches[i]) continue;
            while (!s2Matches[k]) k++;
            if (s1[i] != s2[k]) transpositions++;
            k++;
        }

        double jaro = ((double)matches / s1Len + (double)matches / s2Len + 
                       (double)(matches - transpositions / 2) / matches) / 3;

        // Winkler modification - boost for common prefix
        int prefix = 0;
        for (int i = 0; i < Math.Min(4, Math.Min(s1Len, s2Len)); i++)
        {
            if (s1[i] == s2[i]) prefix++;
            else break;
        }

        return jaro + (prefix * 0.1 * (1 - jaro));
    }

    #endregion
}

#region DTOs

public class TripSheetImportRowDto
{
    public string? CustomerName { get; set; }
    public string? CustomerNumber { get; set; }
    public string? DeliveryAddress { get; set; }
    public string? City { get; set; }
    public string? Province { get; set; }
    public string? PostalCode { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? ProductDescription { get; set; }
    public string? Brand { get; set; }
    public string? QuantityText { get; set; }
    public decimal? Quantity { get; set; }
    public decimal? SalesAmount { get; set; }
    public string? ContactPerson { get; set; }
    public string? ContactPhone { get; set; }
    public string? ContactEmail { get; set; }
    public string? SourceFileName { get; set; }
    public string? SourceSheetName { get; set; }
    public int SourceRowIndex { get; set; }
}

public class TripSheetImportPreviewResponse
{
    public string BatchId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string? SheetName { get; set; }
    public int TotalRowsExtracted { get; set; }
    public int MatchedCount { get; set; }
    public int PartialMatchCount { get; set; }
    public int UnmatchedCount { get; set; }
    public int ErrorCount { get; set; }
    public List<TripSheetImportPreviewRow> Rows { get; set; } = new();
}

public class TripSheetImportPreviewRow
{
    public int RowIndex { get; set; }
    public TripSheetImportRowDto Data { get; set; } = new();
    public ImportRowStatus Status { get; set; }
    public int? MatchedCustomerId { get; set; }
    public int? MatchedInvoiceId { get; set; }
    public double? ConfidenceScore { get; set; }
    public List<SuggestedMatch>? SuggestedCustomers { get; set; }
    public List<SuggestedMatch>? SuggestedInvoices { get; set; }
    public List<string>? ValidationErrors { get; set; }
    public List<string>? Warnings { get; set; }
}

public class SuggestedMatch
{
    public int Id { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public double Score { get; set; }
}

public enum ImportRowStatus
{
    Matched,
    PartialMatch,
    Unmatched,
    Error
}

public class TripSheetImportConfirmation
{
    public int RowIndex { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerNumber { get; set; }
    public string? DeliveryAddress { get; set; }
    public string? City { get; set; }
    public string? Province { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? ProductDescription { get; set; }
    public string? Brand { get; set; }
    public decimal? Quantity { get; set; }
    public decimal? SalesAmount { get; set; }
    public string? ContactPerson { get; set; }
    public string? ContactPhone { get; set; }
    public int? ConfirmedCustomerId { get; set; }
    public int? ConfirmedInvoiceId { get; set; }
    public bool CreateNewCustomer { get; set; }
}

public class TripSheetImportCommitRequest
{
    public string BatchId { get; set; } = string.Empty;
    public int? DriverId { get; set; }
    public int? VehicleId { get; set; }
    public int? WarehouseId { get; set; }
    public DateTime? ScheduledDate { get; set; }
    public string? Notes { get; set; }
    public List<TripSheetImportConfirmation> Confirmations { get; set; } = new();
}

public class TripSheetImportCommitResponse
{
    public string BatchId { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string? TripSheetNumber { get; set; }
    public int? LoadId { get; set; }
    public int ImportedCount { get; set; }
    public int TotalStops { get; set; }
    public decimal TotalValue { get; set; }
    public int ErrorCount { get; set; }
    public List<string>? Errors { get; set; }
}

#endregion
