using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using iText.IO.Image;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas.Parser;
using iText.Layout;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Models.Finance.Creditors;
using ProjectTracker.API.Services;
using ProjectTracker.API.Services.Finance;

namespace ProjectTracker.API.Controllers.Finance;

/// <summary>
/// Batch scan for a payment pack (monthly creditors): the clerk scans a whole pile of paper once — invoices, recons,
/// statements, GRVs, delivery notes and the bank confirmation letter — and uploads it as one file. Every page is read
/// and shown back with a suggested type and payment; the clerk tags each page, decides where one document ends and the
/// next begins, and the pages are cut into separate documents on the pack. Nothing is stored on the pack until commit.
/// </summary>
public partial class CreditorPacksController
{
    private const int ScanMaxPages = 150;
    private const long ScanMaxBytes = 200L * 1024 * 1024;
    private static readonly JsonSerializerOptions ScanJson = new(JsonSerializerDefaults.Web);
    private static readonly Regex ScanContinuationRx = new(@"PAGE\s*([2-9]|\d{2})\s*(?:OF|/)\s*\d+|CONTINUED|BROUGHT\s+FORWARD|\bB/F\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ScanFirstPageRx = new(@"PAGE\s*1\s*(?:OF|/)\s*\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>What a page can be tagged as in the split dialog → the document type it is stored under.</summary>
    public static readonly (string Kind, string Title, string? DocType)[] ScanKinds =
    {
        ("TaxInvoice", "Invoice", CreditorDocTypes.TaxInvoice),
        ("SupplierRecon", "Recon", CreditorDocTypes.SupplierRecon),
        ("SupplierStatement", "Statement", CreditorDocTypes.SupplierStatement),
        ("GRV", "GRV", CreditorDocTypes.Grv),
        ("DeliveryNote", "Delivery note", CreditorDocTypes.Grv),
        ("BankLetter", "Bank confirmation letter", CreditorDocTypes.BankLetter),
        ("PurchaseOrder", "Purchase order", CreditorDocTypes.PurchaseOrder),
        ("SageAgedPayables", "Sage aged payables", CreditorDocTypes.SageAgedPayables),
        ("Other", "Other", CreditorDocTypes.Other),
        ("Skip", "Leave out", null),
    };

    private sealed class ScanState
    {
        public int BatchId { get; set; }
        public int CreatedBy { get; set; }
        public string FileName { get; set; } = "";
        public string Method { get; set; } = "none";
        public List<string> Texts { get; set; } = new();
        public List<bool> Images { get; set; } = new();
    }

    private string ScanRoot(int batchId) => Path.Combine(_root, "Finance", "Creditors", "_scans", batchId.ToString());
    private string? ScanDir(int batchId, string scanId) => Regex.IsMatch(scanId ?? "", "^[a-f0-9]{32}$") ? Path.Combine(ScanRoot(batchId), scanId!) : null;

    private async Task<ScanState?> LoadScanAsync(int batchId, string scanId)
    {
        var dir = ScanDir(batchId, scanId);
        if (dir == null) return null;
        var f = Path.Combine(dir, "scan.json");
        if (!System.IO.File.Exists(f)) return null;
        var st = JsonSerializer.Deserialize<ScanState>(await System.IO.File.ReadAllTextAsync(f), ScanJson);
        return st?.BatchId == batchId ? st : null;
    }

    /// <summary>Kind for one page, from its text. Delivery notes are kept apart from GRVs (both are stored as GRV).</summary>
    private static string ScanKindOf(string text)
    {
        var t = (text ?? "").ToUpperInvariant();
        var dt = CreditorChecksService.SuggestType("", t);
        if (dt == CreditorDocTypes.Grv) return t.Contains("GOODS RECEIVED") || Regex.IsMatch(t, @"\bGRV\b") ? "GRV" : "DeliveryNote";
        return dt switch
        {
            CreditorDocTypes.TaxInvoice or CreditorDocTypes.SupplierRecon or CreditorDocTypes.SupplierStatement or CreditorDocTypes.BankLetter
                or CreditorDocTypes.PurchaseOrder or CreditorDocTypes.SageAgedPayables => dt,
            // A "creditors recon" is the supplier recon.
            CreditorDocTypes.CreditorsRecon => "SupplierRecon",
            _ => "Other",
        };
    }

    /// <summary>The payment a page most likely belongs to: invoice number on the line, else the supplier's name on the page.</summary>
    private static int? ScanItemOf(string text, List<PaymentBatchItem> items)
    {
        if (items.Count == 0 || string.IsNullOrWhiteSpace(text)) return null;
        var t = text.ToUpperInvariant();
        foreach (var it in items)
            foreach (var inv in (it.InvoiceNumbers ?? "").Split(new[] { ',', ';', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries))
                if (inv.Length >= 4 && t.Contains(inv.ToUpperInvariant())) return it.Id;
        var stop = new HashSet<string> { "PTY", "LTD", "(PTY)", "CC", "INC", "THE", "AND", "TRADING", "GROUP", "SERVICES", "HOLDINGS", "SOUTH", "AFRICA", "SA" };
        var scored = items.Select(it =>
        {
            var toks = Regex.Split(it.SupplierName.ToUpperInvariant(), @"[^A-Z0-9&]+").Where(w => w.Length >= 3 && !stop.Contains(w)).Distinct().ToList();
            var hit = toks.Count(w => Regex.IsMatch(t, $@"\b{Regex.Escape(w)}\b"));
            return (it.Id, Score: toks.Count == 0 ? 0 : hit / (double)toks.Count, hit);
        }).Where(x => x.hit > 0).OrderByDescending(x => x.Score).ThenByDescending(x => x.hit).ToList();
        if (scored.Count == 0) return null;
        if (scored.Count > 1 && Math.Abs(scored[0].Score - scored[1].Score) < 0.001) return null; // tie — let the page inherit
        return scored[0].Score >= 0.5 ? scored[0].Id : null;
    }

    /// <summary>
    /// Upload the scan (one PDF, or several PDFs / photos that are joined in the order given). Every page is read — text
    /// layer when there is one, OCR otherwise — and a preview kept. Returns each page with a suggested type, payment and
    /// whether it starts a new document.
    /// </summary>
    [HttpPost("batches/{id:int}/scan")]
    [RequestSizeLimit(ScanMaxBytes + 1_000_000)]
    public async Task<IActionResult> ScanUpload(int id, [FromForm] List<IFormFile> files, [FromForm] int? itemId, [FromServices] ServerOcrService ocr)
    {
        var b = await Load(id); if (b == null) return NotFound();
        if (!CreditorWorkflow.PreparerEditable.Contains(b.Status)) return Conflict(new { message = "This batch can no longer be edited." });
        if (!await CanPrepareAsync(b)) return Forbid();
        files = (files ?? new()).Where(f => f != null && f.Length > 0).ToList();
        if (files.Count == 0) return BadRequest(new { message = "No file." });
        if (files.Sum(f => f.Length) > ScanMaxBytes) return BadRequest(new { message = "The scan is larger than 200 MB — split it in two." });
        foreach (var f in files)
            if (Path.GetExtension(f.FileName).ToLowerInvariant() is not (".pdf" or ".jpg" or ".jpeg" or ".png")) return BadRequest(new { message = $"{f.FileName}: only PDF, JPG or PNG." });

        // Old scans that were never saved or discarded (closed tab) — clear anything older than two days.
        try
        {
            var all = Path.Combine(_root, "Finance", "Creditors", "_scans");
            if (Directory.Exists(all))
                foreach (var d in Directory.GetDirectories(all).SelectMany(Directory.GetDirectories).Where(d => Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-2)))
                    try { Directory.Delete(d, true); } catch { }
        }
        catch { }

        var scanId = Guid.NewGuid().ToString("N");
        var dir = ScanDir(id, scanId)!;
        Directory.CreateDirectory(dir);
        var src = Path.Combine(dir, "source.pdf");
        try
        {
            // 1. One PDF for the whole pile (photos become A4 pages).
            var parts = new List<(string Path, bool IsPdf)>();
            for (var i = 0; i < files.Count; i++)
            {
                var ext = Path.GetExtension(files[i].FileName).ToLowerInvariant();
                var p = Path.Combine(dir, $"in{i:D2}{ext}");
                await using (var fs = System.IO.File.Create(p)) await files[i].CopyToAsync(fs);
                parts.Add((p, ext == ".pdf"));
            }
            try { ScanMerge(parts, src); }
            catch (iText.Kernel.Exceptions.BadPasswordException) { return ScanFail(dir, "Password-protected PDFs are not accepted."); }
            catch (Exception ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase)) { return ScanFail(dir, "Password-protected PDFs are not accepted."); }
            catch (Exception ex) { _log.LogWarning(ex, "Scan merge failed for batch {Id}", id); return ScanFail(dir, "The file could not be opened — is it a damaged PDF?"); }
            foreach (var (p, _) in parts) TryDelete(p);

            // 2. Text per page: the text layer where there is one; OCR the pages that have none.
            var texts = new List<string>();
            using (var pdf = new PdfDocument(new PdfReader(src)))
            {
                var n = pdf.GetNumberOfPages();
                if (n == 0) return ScanFail(dir, "The scan has no pages.");
                if (n > ScanMaxPages) return ScanFail(dir, $"The scan has {n} pages — at most {ScanMaxPages} per upload. Split it in two.");
                for (var i = 1; i <= n; i++) { try { texts.Add(PdfTextExtractor.GetTextFromPage(pdf.GetPage(i)) ?? ""); } catch { texts.Add(""); } }
            }
            var method = "itext";
            var blank = texts.Select((t, i) => (t, i)).Where(x => x.t.Trim().Length < 40).Select(x => x.i).ToList();
            if (blank.Count > 0 && ServerOcrService.IsAvailable)
            {
                try
                {
                    var ocrTexts = await ocr.ExtractPageTextsFastAsync(src, "application/pdf", texts.Count);
                    foreach (var i in blank) if (i < ocrTexts.Count && ocrTexts[i].Trim().Length > texts[i].Trim().Length) texts[i] = ocrTexts[i];
                    method = blank.Count == texts.Count ? "ocr" : "mixed";
                }
                catch (Exception ex) { _log.LogWarning(ex, "Scan OCR failed for batch {Id}", id); method = blank.Count == texts.Count ? "none" : "itext"; }
            }
            else if (blank.Count == texts.Count) method = "none";

            // 3. Page previews for the dialog.
            var images = texts.Select(_ => false).ToList();
            if (ServerOcrService.CanRenderPdf)
            {
                try
                {
                    var imgs = await ocr.RenderThumbnailsAsync(src, Path.Combine(dir, "pages"), 1100);
                    for (var i = 0; i < images.Count && i < imgs.Count; i++) images[i] = true;
                }
                catch (Exception ex) { _log.LogDebug(ex, "Scan previews failed for batch {Id}", id); }
            }

            var st = new ScanState
            {
                BatchId = id, CreatedBy = UserId, Method = method, Texts = texts, Images = images,
                FileName = files.Count == 1 ? Path.GetFileName(files[0].FileName) : $"{files.Count} files",
            };
            await System.IO.File.WriteAllTextAsync(Path.Combine(dir, "scan.json"), JsonSerializer.Serialize(st, ScanJson));
            return Ok(await ScanDtoAsync(scanId, st, b, itemId));
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Scan upload failed for batch {Id}", id);
            return ScanFail(dir, "Reading the scan failed: " + ex.Message);
        }
    }

    private IActionResult ScanFail(string dir, string message)
    {
        try { Directory.Delete(dir, true); } catch { }
        return BadRequest(new { message });
    }

    /// <summary>Join PDFs and photos into one PDF, in the order given. Photos become one A4 page each, scaled to fit.</summary>
    private static void ScanMerge(List<(string Path, bool IsPdf)> parts, string outPath)
    {
        using var writer = new PdfDocument(new PdfWriter(outPath));
        foreach (var (p, isPdf) in parts)
        {
            if (isPdf)
            {
                using var r = new PdfDocument(new PdfReader(p));
                r.CopyPagesTo(1, r.GetNumberOfPages(), writer);
                continue;
            }
            using var ms = new MemoryStream();
            using (var w = new PdfWriter(ms)) using (var tmp = new PdfDocument(w))
            {
                var size = iText.Kernel.Geom.PageSize.A4;
                tmp.SetDefaultPageSize(size);
                using var doc = new Document(tmp, size, false);
                doc.SetMargins(18, 18, 18, 18);
                var img = new iText.Layout.Element.Image(ImageDataFactory.Create(p));
                img.SetAutoScale(true);
                doc.Add(img);
            }
            using var one = new PdfDocument(new PdfReader(new MemoryStream(ms.ToArray())));
            one.CopyPagesTo(1, one.GetNumberOfPages(), writer);
        }
    }

    /// <summary>Supplier names we already know (earlier packs, Books, the creditors aging) — longest first, so "ACME STEEL" beats "ACME".</summary>
    private async Task<List<string>> KnownSupplierNamesAsync()
    {
        var names = await _db.PaymentBatchItems.AsNoTracking().Select(i => i.SupplierName).Distinct().Take(3000).ToListAsync();
        names.AddRange(await _db.BookInvoices.AsNoTracking().Select(x => x.SupplierName).Distinct().Take(3000).ToListAsync());
        names.AddRange(await _db.ApAgingVendors.AsNoTracking().Select(v => v.VendorName).Distinct().Take(5000).ToListAsync());
        return names.Where(n => !string.IsNullOrWhiteSpace(n) && n.Trim().Length >= 4).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length).ToList();
    }

    private static string SupplierKey(string name) => Regex.Replace(name.ToUpperInvariant(), @"\b(PTY|LTD|CC|INC|LIMITED|PROPRIETARY)\b|[^A-Z0-9]", "");

    /// <summary>Documents that cover every payment to a supplier: one recon, one statement, one bank confirmation letter for the lot.</summary>
    public static readonly HashSet<string> ScanSharedKinds = new() { "SupplierRecon", "SupplierStatement", "BankLetter", "SageAgedPayables" };

    private sealed class ScanRow
    {
        public int N; public string Kind = "Other"; public bool Follows; public bool Faint; public bool Cont; public bool FirstPage;
        public int? ItemId; public string? NewKey; public string? ShareGroup; public string? Group;
        public string? InvoiceNumber; public decimal? Amount; public DateTime? Date; public string? Supplier; public string Snippet = ""; public bool HasImage;
    }

    /// <summary>The payment already on the pack whose invoice number is printed on the page.</summary>
    private static int? ScanItemByInvoice(string text, List<PaymentBatchItem> items)
    {
        var t = (text ?? "").ToUpperInvariant();
        foreach (var it in items)
            foreach (var inv in (it.InvoiceNumbers ?? "").Split(new[] { ',', ';', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries))
                if (inv.Length >= 4 && t.Contains(inv.ToUpperInvariant())) return it.Id;
        return null;
    }

    /// <summary>
    /// Pages with their suggested kind, payment and document breaks. The pile is scanned one payment after another, so
    /// every invoice starts a payment and the GRVs / delivery notes / orders after it belong to that payment. The recon,
    /// statement and bank confirmation letter are shared by all payments to that supplier (ShareGroup). Invoices whose
    /// number is already on a payment go to it; the rest are proposed as new payments. The clerk can change all of it.
    /// </summary>
    private async Task<object> ScanDtoAsync(string scanId, ScanState st, PaymentBatch b, int? defaultItemId)
    {
        var items = b.Items.OrderBy(i => i.SortOrder).ToList();
        int? fallback = defaultItemId != null && items.Any(i => i.Id == defaultItemId) ? defaultItemId : items.Count == 1 ? items[0].Id : null;
        var known = (await KnownSupplierNamesAsync()).Select(n => (Name: n, Up: n.ToUpperInvariant())).ToList();
        var proposals = new List<(string Key, string Name, string Group, string? Invoice)>();
        var groupName = new Dictionary<string, string>();
        foreach (var it in items) groupName.TryAdd(SupplierKey(it.SupplierName), it.SupplierName);

        var rows = new List<ScanRow>();
        string? curGroup = fallback != null ? SupplierKey(items.First(i => i.Id == fallback).SupplierName) : null;
        int? curItem = fallback; string? curNew = null; string? curInv = null;
        var seq = 0;
        for (var i = 0; i < st.Texts.Count; i++)
        {
            var text = st.Texts[i] ?? "";
            var prev = rows.Count > 0 ? rows[^1] : null;
            var r = new ScanRow { N = i + 1, Faint = text.Trim().Length < 40, Cont = ScanContinuationRx.IsMatch(text), FirstPage = ScanFirstPageRx.IsMatch(text), Snippet = Snip(text), HasImage = i < st.Images.Count && st.Images[i] };
            var fields = _checks.FillFromText(new CreditorChecksService.Extracted { Text = text }, "");
            r.InvoiceNumber = fields.InvoiceNumber; r.Amount = fields.Amount; r.Date = fields.DocumentDate; r.Supplier = fields.SupplierName;
            // A near-empty or "page 2 of 3" page belongs to the document before it.
            r.Follows = prev != null && (r.Faint || (r.Cont && !r.FirstPage));
            r.Kind = r.Follows ? prev!.Kind : ScanKindOf(text);
            rows.Add(r);
            if (r.Follows) { r.ItemId = prev!.ItemId; r.NewKey = prev.NewKey; r.ShareGroup = prev.ShareGroup; r.Group = prev.Group; continue; }

            // Which supplier is this page from? An invoice number already on the pack, a supplier we know by name, else the letterhead.
            var byInvoice = ScanItemByInvoice(text, items);
            string? name = byInvoice != null ? items.First(x => x.Id == byInvoice).SupplierName : null;
            if (name == null) { var up = text.ToUpperInvariant(); name = known.FirstOrDefault(n => up.Contains(n.Up)).Name; }
            if (name == null && r.Kind is "TaxInvoice" or "SupplierStatement" or "BankLetter") name = fields.SupplierName;
            var key = name != null && SupplierKey(name).Length >= 3 ? SupplierKey(name) : null;
            if (key != null && key != curGroup)
            {
                // Next supplier in the pile: start fresh (an existing single payment to them is the default home).
                curGroup = key; groupName.TryAdd(key, name!);
                var theirs = items.Where(x => SupplierKey(x.SupplierName) == key).ToList();
                curItem = theirs.Count == 1 ? theirs[0].Id : null; curNew = null; curInv = null;
            }
            r.Group = curGroup;

            if (ScanSharedKinds.Contains(r.Kind)) { r.ShareGroup = curGroup; continue; }
            if (r.Kind == "TaxInvoice")
            {
                var inv = fields.InvoiceNumber;
                var sameInvoice = prev is { Kind: "TaxInvoice" } && prev.ShareGroup == null && (inv == null || inv == curInv) && !r.FirstPage && (curItem != null || curNew != null);
                if (byInvoice != null) { curItem = byInvoice; curNew = null; }
                else if (!sameInvoice)
                {
                    // Each invoice is its own payment.
                    var k = $"{curGroup ?? "SUPPLIER"}#{++seq}";
                    proposals.Add((k, curGroup != null ? groupName[curGroup] : (fields.SupplierName ?? ""), curGroup ?? "", inv));
                    curNew = k; curItem = null;
                }
                if (inv != null) curInv = inv;
            }
            // GRVs, delivery notes, orders and anything else follow the payment they were scanned with.
            r.ItemId = curItem; r.NewKey = curNew;
        }

        // Supporting pages scanned in front of their invoice: give them to the next payment of the same supplier.
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.ShareGroup != null || r.ItemId != null || r.NewKey != null || ScanSharedKinds.Contains(r.Kind)) continue;
            var next = rows.Skip(i + 1).FirstOrDefault(x => (x.ItemId != null || x.NewKey != null) && (r.Group == null || x.Group == r.Group));
            if (next != null) { r.ItemId = next.ItemId; r.NewKey = next.NewKey; r.Group ??= next.Group; }
        }
        // Shared pages with no supplier read: the supplier of the payments around them.
        foreach (var r in rows.Where(r => ScanSharedKinds.Contains(r.Kind) && r.ShareGroup == null))
            r.ShareGroup = r.Group ?? rows.Where(x => x.Group != null).Select(x => x.Group).FirstOrDefault() ?? (fallback != null ? SupplierKey(items.First(x => x.Id == fallback).SupplierName) : null);

        // Document breaks: a new kind, a new payment, "page 1 of", or a different invoice number.
        var pages = new List<object>();
        ScanRow? p0 = null; string? lastInv = null;
        foreach (var r in rows)
        {
            var samePay = p0 != null && r.ItemId == p0.ItemId && r.NewKey == p0.NewKey && r.ShareGroup == p0.ShareGroup;
            var startsNew = p0 == null || r.Kind != p0.Kind || !samePay || r.FirstPage
                || (r.Kind == "TaxInvoice" && r.InvoiceNumber != null && lastInv != null && r.InvoiceNumber != lastInv && !r.Cont);
            if (r.Follows && p0 != null && r.Kind == p0.Kind && samePay) startsNew = false;
            if (r.Kind == "TaxInvoice") lastInv = r.InvoiceNumber ?? lastInv; else lastInv = null;
            pages.Add(new
            {
                n = r.N, kind = r.Kind, itemId = r.ItemId, newKey = r.NewKey, shareGroup = r.ShareGroup, startsNew, hasImage = r.HasImage, faint = r.Faint,
                invoiceNumber = r.InvoiceNumber, amount = r.Amount, date = r.Date, supplier = r.Supplier, snippet = r.Snippet,
            });
            p0 = r;
        }
        return new
        {
            scanId, fileName = st.FileName, method = st.Method, pageCount = st.Texts.Count, pages,
            kinds = ScanKinds.Select(k => new { kind = k.Kind, title = k.Title, docType = k.DocType, batchLevel = k.DocType != null && CreditorDocTypes.IsBatchLevel(k.DocType), shared = ScanSharedKinds.Contains(k.Kind) }),
            items = items.Select(i => new { id = i.Id, supplierName = i.SupplierName, invoiceNumbers = i.InvoiceNumbers, amount = i.Amount, group = SupplierKey(i.SupplierName) }),
            proposals = proposals.Select(p => new { key = p.Key, supplierName = p.Name, group = p.Group, invoiceNumber = p.Invoice }),
            groups = groupName.Select(g => new { key = g.Key, name = g.Value }),
            ocrAvailable = ServerOcrService.IsAvailable,
        };
    }

    private static string Snip(string text) { var s = Regex.Replace(text ?? "", @"\s+", " ").Trim(); return s.Length > 280 ? s[..280] : s; }

    [HttpGet("batches/{id:int}/scan/{scanId}/page/{n:int}/image")]
    public async Task<IActionResult> ScanPageImage(int id, string scanId, int n)
    {
        var b = await Load(id); if (b == null) return NotFound();
        var st = await LoadScanAsync(id, scanId);
        if (st == null || n < 1 || n > st.Texts.Count) return NotFound();
        var f = Path.Combine(ScanDir(id, scanId)!, "pages", $"p{n:D3}.png");
        if (!System.IO.File.Exists(f)) return NotFound(new { message = "No preview for this page." });
        return PhysicalFile(f, "image/png");
    }

    [HttpDelete("batches/{id:int}/scan/{scanId}")]
    public async Task<IActionResult> ScanDiscard(int id, string scanId)
    {
        var b = await Load(id); if (b == null) return NotFound();
        var dir = ScanDir(id, scanId);
        if (dir == null) return BadRequest();
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        return NoContent();
    }

    /// <summary>One document cut from the scan. Belongs to an existing payment (ItemId) or to a payment created by this save (NewKey).</summary>
    public record ScanDocForm(string Kind, int? ItemId, List<int> Pages, string? NewKey = null, List<int>? ShareItemIds = null, List<string>? ShareNewKeys = null)
    {
        /// <summary>Every payment this document goes on: its own payment, plus all payments it is shared with (one recon / bank letter for several invoices).</summary>
        public List<(int? ItemId, string? NewKey)> Targets() =>
            new[] { (ItemId, NewKey) }.Where(t => t.ItemId != null || t.NewKey != null)
                .Concat((ShareItemIds ?? new()).Select(i => ((int?)i, (string?)null)))
                .Concat((ShareNewKeys ?? new()).Select(k => ((int?)null, (string?)k)))
                .Distinct().ToList();
    }
    /// <summary>A payment to create from the scan. Amount / invoice numbers left empty are filled from its documents.</summary>
    public record ScanNewPayment(string Key, string SupplierName, decimal? Amount, string? InvoiceNumbers);
    public record ScanCommitForm(List<ScanDocForm> Documents, List<ScanNewPayment>? NewPayments = null);

    /// <summary>
    /// Cut the scan into documents as tagged: each entry's pages (in the order given) become one PDF on the pack under
    /// that document type and payment. Payments that are new are created first — supplier from the clerk, amount from the
    /// recon (else the invoices), invoice numbers from the invoices, bank details from the bank confirmation letter.
    /// Documents are independent — a duplicate is reported and the rest are still saved.
    /// </summary>
    [HttpPost("batches/{id:int}/scan/{scanId}/commit")]
    public async Task<IActionResult> ScanCommit(int id, string scanId, [FromBody] ScanCommitForm form)
    {
        var b = await Load(id); if (b == null) return NotFound();
        if (!CreditorWorkflow.PreparerEditable.Contains(b.Status)) return Conflict(new { message = "This batch can no longer be edited." });
        if (!await CanPrepareAsync(b)) return Forbid();
        var st = await LoadScanAsync(id, scanId);
        if (st == null) return NotFound(new { message = "This scan has expired — upload it again." });
        var docs = (form?.Documents ?? new()).Where(d => d.Kind != "Skip").ToList();
        if (docs.Count == 0) return BadRequest(new { message = "Nothing to save — tag at least one page." });
        var newPays = (form?.NewPayments ?? new()).Where(p => !string.IsNullOrWhiteSpace(p.Key)).GroupBy(p => p.Key).Select(g => g.First()).ToDictionary(p => p.Key);
        var dir = ScanDir(id, scanId)!;
        var src = Path.Combine(dir, "source.pdf");

        // Validate everything up front so a typo doesn't leave half a pack behind.
        var used = new HashSet<int>();
        for (var i = 0; i < docs.Count; i++)
        {
            var d = docs[i];
            var k = ScanKinds.FirstOrDefault(x => x.Kind == d.Kind);
            if (k.DocType == null) return BadRequest(new { message = $"Document {i + 1}: unknown type '{d.Kind}'." });
            var pages = (d.Pages ?? new()).Distinct().ToList();
            if (pages.Count == 0 || pages.Any(n => n < 1 || n > st.Texts.Count)) return BadRequest(new { message = $"Document {i + 1}: page numbers are out of range." });
            var clash = pages.FirstOrDefault(n => !used.Add(n));
            if (clash != 0) return BadRequest(new { message = $"Page {clash} is in two documents." });
            if (CreditorDocTypes.IsBatchLevel(k.DocType)) continue;
            var targets = d.Targets();
            if (targets.Count == 0) return BadRequest(new { message = $"{k.Title} (page {pages.Min()}): choose which payment it belongs to." });
            foreach (var (tItem, tNew) in targets)
            {
                if (tNew != null)
                {
                    if (!newPays.TryGetValue(tNew, out var np)) return BadRequest(new { message = $"{k.Title} (page {pages.Min()}): its new payment is missing." });
                    if (string.IsNullOrWhiteSpace(np.SupplierName)) return BadRequest(new { message = $"Give the new payment for page {pages.Min()} a supplier name." });
                }
                else if (b.Items.All(it => it.Id != tItem)) return BadRequest(new { message = $"{k.Title} (page {pages.Min()}): that payment is not on this batch." });
            }
        }

        // Read each document's text once — used for the new payments and for the stored document.
        var read = docs.Select(d =>
        {
            var pages = d.Pages.Distinct().ToList();
            var text = string.Join("\n", pages.Select(n => st.Texts[n - 1]));
            var method = st.Method == "none" ? "none" : st.Method == "itext" ? "itext" : "ocr";
            return (Doc: d, Pages: pages, Ex: _checks.FillFromText(new CreditorChecksService.Extracted { Text = text, Pages = pages.Count, Method = method }, ""));
        }).ToList();

        // 1. Create the new payments the documents point at.
        var keyToItem = new Dictionary<string, int>();
        var created = new List<string>();
        foreach (var np in newPays.Values.Where(p => docs.Any(d => d.Targets().Any(t => t.NewKey == p.Key))))
        {
            var mine = read.Where(r => r.Doc.Targets().Any(t => t.NewKey == np.Key)).ToList();
            CreditorChecksService.Extracted? Of(string kind) =>
                mine.Where(r => r.Doc.Kind == kind).Select(r => r.Ex).FirstOrDefault(e => e.Amount != null || e.AccountNumber != null)
                ?? mine.Where(r => r.Doc.Kind == kind).Select(r => r.Ex).FirstOrDefault();
            var invoices = mine.Where(r => r.Doc.Kind == "TaxInvoice").Select(r => r.Ex).ToList();
            var bank = Of("BankLetter");
            // A recon / statement that covers several payments carries the total for all of them — only use its amount when it is this payment's alone.
            bool Own(string kind) => mine.Any(r => r.Doc.Kind == kind && r.Doc.Targets().Count == 1);
            var recon = Own("SupplierRecon") ? Of("SupplierRecon") : null;
            var stmt = Own("SupplierStatement") ? Of("SupplierStatement") : null;
            var invTotal = invoices.Any(e => e.Amount != null) ? invoices.Sum(e => e.Amount ?? 0) : (decimal?)null;
            var amount = np.Amount ?? (recon?.Amount != null && invoices.Count <= 1 ? recon.Amount : null) ?? invTotal ?? recon?.Amount ?? stmt?.Amount ?? 0m;
            var invNos = !string.IsNullOrWhiteSpace(np.InvoiceNumbers) ? np.InvoiceNumbers!.Trim()
                : string.Join(", ", invoices.Select(e => e.InvoiceNumber).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
            if (invNos.Length > 1000) invNos = invNos[..1000];
            var name = np.SupplierName.Trim(); if (name.Length > 200) name = name[..200];
            var dto = new ItemDto(name, invoices.Select(e => e.VatNumber).FirstOrDefault(v => v != null), invNos.Length > 0 ? invNos : null,
                invoices.Select(e => e.Description).FirstOrDefault(x => x != null), amount,
                bank?.BankName, bank?.AccountNumber, bank?.BranchCode, bank?.AccountHolder, null, false);
            // No bank letter in the scan: take the bank details last used for this supplier.
            if (bank?.AccountNumber == null && await Suppliers(name, 1) is OkObjectResult { Value: List<SupplierHit> { Count: > 0 } hits }
                && SupplierKey(hits[0].Name) == SupplierKey(name) && !string.IsNullOrWhiteSpace(hits[0].AccountNumber))
                dto = dto with { BankName = hits[0].BankName, AccountNumber = hits[0].AccountNumber, BranchCode = hits[0].BranchCode, AccountHolder = hits[0].AccountHolder, SupplierVatNumber = dto.SupplierVatNumber ?? hits[0].VatNumber, PaymentReference = hits[0].PaymentReference };
            var it = new PaymentBatchItem { BatchId = id, SortOrder = b.Items.Count + 1, PrepaymentOpen = b.PaymentType == CreditorPaymentTypes.Prepayment };
            Apply(it, dto, b.PaymentType);
            b.Items.Add(it);
            b.Events.Add(Ev("ItemAdded", null, null, $"{it.SupplierName} R{it.Amount:N2} (from batch scan)"));
            await _db.SaveChangesAsync();
            keyToItem[np.Key] = it.Id;
            created.Add(it.SupplierName);
        }
        if (created.Count > 0) { Recalc(b); await _db.SaveChangesAsync(); }

        // 2. Cut the documents.
        var saved = 0;
        var errors = new List<string>();
        var counts = new Dictionary<string, int>();
        using (var reader = new PdfDocument(new PdfReader(src)))
        {
            foreach (var (d, pages, ex) in read)
            {
                var k = ScanKinds.First(x => x.Kind == d.Kind);
                var docType = k.DocType!;
                var targetIds = CreditorDocTypes.IsBatchLevel(docType) ? new List<int?> { null }
                    : d.Targets().Select(t => t.NewKey != null ? keyToItem[t.NewKey] : t.ItemId).Distinct().ToList();
                var range = pages.Count == 1 ? $"p{pages[0]}" : $"p{pages.Min()}-{pages.Max()}";
                try
                {
                    byte[] bytes;
                    using (var ms = new MemoryStream())
                    {
                        using (var w = new PdfDocument(new PdfWriter(ms)))
                            foreach (var n in pages) reader.CopyPagesTo(n, n, w);
                        bytes = ms.ToArray();
                    }
                    var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                    if (b.Documents.Any(x => x.Sha256 == sha)) { errors.Add($"{k.Title} ({range}) is already on the batch."); continue; }

                    var fileName = $"{k.Title} {range}" + (targetIds.Count > 1 ? $" (shared by {targetIds.Count} payments)" : "") + $" - {Path.GetFileNameWithoutExtension(st.FileName)}";
                    if (fileName.Length > 240) fileName = fileName[..240];
                    // A shared recon / bank letter goes on every payment it covers, so each payment reads like a single upload and its own
                    // checks find it. Each copy is its own file (removing one never breaks another); only the first carries the duplicate-detection hash.
                    var first = true;
                    foreach (var itemId in targetIds)
                    {
                        var rel = $"Finance/Creditors/{b.CompanyCode}/{b.BatchNumber}/{Guid.NewGuid():N}.pdf";
                        var abs = Abs(rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
                        await System.IO.File.WriteAllBytesAsync(abs, bytes);
                        var na = b.Documents.FirstOrDefault(x => x.IsNotApplicable && x.DocType == docType && x.ItemId == itemId);
                        if (na != null) { _db.PaymentBatchDocuments.Remove(na); b.Documents.Remove(na); }
                        b.Documents.Add(new PaymentBatchDocument
                        {
                            BatchId = id, ItemId = itemId, DocType = docType, SuggestedDocType = ex.SuggestedType,
                            FileName = Path.GetFileName(rel), OriginalFileName = fileName + ".pdf", ContentType = "application/pdf", Size = bytes.Length,
                            StoragePath = rel, Sha256 = first ? sha : null, PageCount = pages.Count, ExtractedText = ex.Text, TextMethod = ex.Method,
                            DocumentDate = ex.DocumentDate, ExtractedAccountNumber = ex.AccountNumber, ExtractedVatNumber = ex.VatNumber, ExtractedInvoiceNumber = ex.InvoiceNumber, ExtractedAmount = ex.Amount,
                            UploadedByUserId = UserId, UploadedByName = UserName
                        });
                        first = false;
                    }
                    saved++;
                    counts[k.Title] = counts.GetValueOrDefault(k.Title) + 1;
                }
                catch (Exception e)
                {
                    _log.LogWarning(e, "Scan commit: document {Kind} {Range} failed for batch {Id}", d.Kind, range, id);
                    errors.Add($"{k.Title} ({range}) could not be saved: {e.Message}");
                }
            }
        }

        if (saved > 0)
        {
            var skipped = st.Texts.Count - used.Count;
            b.Events.Add(Ev("DocumentUploaded", null, null,
                $"Batch scan {st.FileName} split into {saved} document{(saved == 1 ? "" : "s")}: " + string.Join(", ", counts.Select(c => $"{c.Value} × {c.Key}"))
                + (created.Count > 0 ? $" · {created.Count} payment{(created.Count == 1 ? "" : "s")} created" : "") + (skipped > 0 ? $" · {skipped} page(s) left out" : "")));
            b.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }
        if (errors.Count == 0) { try { Directory.Delete(dir, true); } catch { } }
        return Ok(new { saved, created = created.Count, errors, scanKept = errors.Count > 0, batch = await DetailAsync(id) });
    }
}
