using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Models.Finance.Creditors;
using ProjectTracker.API.Services;
using ProjectTracker.API.Services.Finance;

namespace ProjectTracker.API.Controllers.Finance;

/// <summary>
/// Claude's part of the creditors aging: reading aged payables that are not the Sage Excel layout (PDF prints, scans,
/// other systems' exports, CSV) and explaining a snapshot in plain language.
/// </summary>
public partial class CreditorAgingController
{
    private static object Opt(string type) => new { anyOf = new object[] { new { type }, new { type = "null" } } };

    private static readonly object BucketProps = new Dictionary<string, object>
    {
        ["current"] = new { type = "number" },
        ["days_1_30"] = new { type = "number" },
        ["days_31_60"] = new { type = "number" },
        ["days_61_90"] = new { type = "number" },
        ["over_90"] = new { type = "number" },
        ["total"] = new { type = "number" },
    };

    private static object AgingSchema(bool withDocuments)
    {
        var vendorProps = new Dictionary<string, object>((Dictionary<string, object>)BucketProps)
        {
            ["vendor_code"] = Opt("string"),
            ["vendor_name"] = new { type = "string" },
            ["currency"] = Opt("string"),
        };
        var props = new Dictionary<string, object>
        {
            ["is_aged_payables"] = new { type = "boolean" },
            ["report_company"] = Opt("string"),
            ["as_of_date"] = Opt("string"),
            ["printed_report_total"] = Opt("number"),
            ["notes"] = new { type = "string" },
            ["vendors"] = new
            {
                type = "array",
                items = new { type = "object", additionalProperties = false, required = vendorProps.Keys.ToArray(), properties = vendorProps }
            },
        };
        if (withDocuments)
        {
            var docProps = new Dictionary<string, object>((Dictionary<string, object>)BucketProps)
            {
                ["vendor_code"] = Opt("string"),
                ["vendor_name"] = new { type = "string" },
                ["doc_type"] = new { type = "string", @enum = new[] { "IN", "CR", "DB", "PI", "AD", "IT", "PY", "OTHER" } },
                ["doc_number"] = new { type = "string" },
                ["doc_date"] = Opt("string"),
                ["due_date"] = Opt("string"),
            };
            props["documents"] = new
            {
                type = "array",
                items = new { type = "object", additionalProperties = false, required = docProps.Keys.ToArray(), properties = docProps }
            };
        }
        return new { type = "object", additionalProperties = false, required = props.Keys.ToArray(), properties = props };
    }

    private const string AgingSystem =
        "You read creditors' age analyses (aged payables / aged creditors reports) for a South African finance team. They come from Sage 300, Sage Pastel, " +
        "Xero, QuickBooks, Excel workbooks or scanned print-outs. Report exactly what the document shows; never invent a supplier or a figure.\n" +
        "Map the report's ageing columns onto five buckets: current (not yet due), days_1_30, days_31_60, days_61_90, over_90. If the report uses other " +
        "columns (e.g. 30/60/90/120+ days by invoice date), put 'Current' or '0–30' in current and fold every column older than 90 days into over_90. " +
        "total is the supplier's balance as printed. Amounts are numbers in rand without separators; credit balances, brackets or a trailing minus are negative.\n" +
        "One entry per supplier in vendors: skip headings, page totals, sub-totals and the grand total. vendor_code is the supplier account code if printed, otherwise null. " +
        "Dates are YYYY-MM-DD; South African reports print dates day first. as_of_date is the date the report is aged at (not the print date, unless that is all there is). " +
        "report_company is the company the report belongs to (the payer, printed in the header), not a supplier. printed_report_total is the report's grand total if printed. " +
        "In notes, say in one or two short sentences anything the reader should check (unreadable pages, columns you had to guess, totals that do not add up); otherwise an empty string.";

    private const string AgingDocsRule =
        " If the report lists individual documents (invoices, credit notes, payments) under each supplier, also return every one of them in documents, " +
        "with the amount in the one bucket it sits in and the same figure in total; doc_type is IN invoice, CR credit note, DB debit note, PI prepayment, " +
        "AD adjustment, IT interest, PY payment, otherwise OTHER. vendors must then still hold one summary row per supplier. If it is a summary report, or it lists more than 400 documents, documents is an empty array (say in notes when you left documents out because there were too many).";

    /// <summary>File types Claude can read. Images and PDFs go as-is (Claude does the OCR); spreadsheets and CSV become text rows.</summary>
    internal static readonly string[] ClaudeExtensions = { ".pdf", ".png", ".jpg", ".jpeg", ".csv", ".xls", ".xlsx", ".txt" };

    /// <summary>
    /// Ask Claude to read an aged payables report. Tries with every document first; when that is too long for one reply,
    /// reads the supplier totals only. Returns the parsed aging plus checks for the reader.
    /// </summary>
    private async Task<(ParsedAging Parsed, List<string> Warnings)> ReadWithClaudeAsync(byte[] data, string fileName, string? companyHint, CancellationToken ct)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var att = ext == ".pdf" ? new ClaudeAttachment(ClaudeAttachmentKind.Pdf, fileName, "application/pdf", data, null)
            : ext is ".png" or ".jpg" or ".jpeg" ? new ClaudeAttachment(ClaudeAttachmentKind.Image, fileName, ext == ".png" ? "image/png" : "image/jpeg", data, null)
            : new ClaudeAttachment(ClaudeAttachmentKind.Text, fileName, "text/plain", null, BankStatementParser.ToText(data, fileName));
        var prompt = "Read this aged payables report." + (string.IsNullOrWhiteSpace(companyHint) ? "" : $" The user says it is for {companyHint}.");

        var warnings = new List<string>();
        string json;
        try
        {
            json = await _claude.ExtractJsonAsync(AgingSystem + AgingDocsRule, prompt, att, AgingSchema(true), ct, maxTokens: 64000, stream: true);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("cut off"))
        {
            _log.LogInformation("Aging {File} too long for a per-document read; reading supplier totals only", fileName);
            json = await _claude.ExtractJsonAsync(AgingSystem, prompt + " Return supplier totals only.", att, AgingSchema(false), ct, maxTokens: 64000, stream: true);
            warnings.Add("The report was too long to read invoice by invoice, so only supplier totals were imported.");
        }

        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        static string? Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : null;
        static decimal Num(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? Math.Round(v.GetDecimal(), 2) : 0m;
        static DateTime? Dt(JsonElement e, string n) => DateTime.TryParseExact(Str(e, n), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

        if (r.TryGetProperty("is_aged_payables", out var isA) && isA.ValueKind == JsonValueKind.False)
            throw new InvalidOperationException("Claude says this file is not an aged payables report." + (Str(r, "notes") is { } n0 ? " " + n0 : ""));

        var p = new ParsedAging { ReportCompany = Str(r, "report_company"), AsOf = Dt(r, "as_of_date") };
        if (Str(r, "notes") is { } n) warnings.Add(n);
        if (p.AsOf == null) warnings.Add("No as-at date was found on the report, so today's date was used.");

        string CodeFor(JsonElement e) => Trunc(Str(e, "vendor_code") ?? Key(Str(e, "vendor_name") ?? ""), 50) ?? "UNKNOWN";
        var byCode = new Dictionary<string, ApAgingVendor>(StringComparer.OrdinalIgnoreCase);
        var mismatched = 0;
        foreach (var v in r.GetProperty("vendors").EnumerateArray())
        {
            var name = Str(v, "vendor_name"); if (name == null) continue;
            var code = CodeFor(v);
            var row = new ApAgingVendor
            {
                VendorCode = code, VendorName = Trunc(name, 255)!, Currency = Trunc(Str(v, "currency"), 5),
                Current = Num(v, "current"), Days30 = Num(v, "days_1_30"), Days60 = Num(v, "days_31_60"), Days90 = Num(v, "days_61_90"), Over90 = Num(v, "over_90"), Total = Num(v, "total"),
            };
            var sum = row.Current + row.Days30 + row.Days60 + row.Days90 + row.Over90;
            if (row.Total == 0 && sum != 0) row.Total = sum;
            else if (Math.Abs(sum - row.Total) > 1m) mismatched++;
            row.Overdue = row.Days30 + row.Days60 + row.Days90 + row.Over90;
            if (byCode.TryGetValue(code, out var existing))
            {
                // Same supplier printed twice (page break) — add up rather than lose a line.
                existing.Current += row.Current; existing.Days30 += row.Days30; existing.Days60 += row.Days60; existing.Days90 += row.Days90; existing.Over90 += row.Over90; existing.Overdue += row.Overdue; existing.Total += row.Total;
            }
            else byCode[code] = row;
        }
        p.Vendors = byCode.Values.ToList();
        if (mismatched > 0) warnings.Add($"{mismatched} supplier{(mismatched == 1 ? "'s" : "s'")} ageing columns do not add up to the balance printed. Check them against the report.");

        if (r.TryGetProperty("documents", out var docs) && docs.ValueKind == JsonValueKind.Array && docs.GetArrayLength() > 0)
        {
            foreach (var d in docs.EnumerateArray())
            {
                var vname = Str(d, "vendor_name") ?? ""; var code = CodeFor(d);
                var type = Str(d, "doc_type") ?? "IN";
                var dd = new ApAgingDocument
                {
                    VendorCode = code, VendorName = Trunc(vname.Length > 0 ? vname : code, 255)!,
                    DocType = type == "OTHER" ? "AD" : type,
                    DocNumber = Trunc(Str(d, "doc_number"), 60) ?? "", DocDate = Dt(d, "doc_date"), DueDate = Dt(d, "due_date"),
                    Current = Num(d, "current"), Days30 = Num(d, "days_1_30"), Days60 = Num(d, "days_31_60"), Days90 = Num(d, "days_61_90"), Over90 = Num(d, "over_90"), Total = Num(d, "total"),
                };
                var sum = dd.Current + dd.Days30 + dd.Days60 + dd.Days90 + dd.Over90;
                if (dd.Total == 0) dd.Total = sum;
                if (sum == 0 && dd.Total == 0) continue;
                if (dd.DocNumber == "") dd.DocNumber = $"{dd.DocType}-{dd.DocDate:yyyyMMdd}";
                dd.Overdue = dd.Days30 + dd.Days60 + dd.Days90 + dd.Over90;
                dd.Bucket = dd.Over90 != 0 ? 4 : dd.Days90 != 0 ? 3 : dd.Days60 != 0 ? 2 : dd.Days30 != 0 ? 1 : 0;
                p.Documents.Add(dd);
            }
            p.IsDetail = p.Documents.Count > 0;
            // Suppliers that only appear in the documents still need a summary row.
            foreach (var g in p.Documents.GroupBy(x => x.VendorCode, StringComparer.OrdinalIgnoreCase).Where(g => !byCode.ContainsKey(g.Key)))
            {
                var f = g.First();
                p.Vendors.Add(new ApAgingVendor
                {
                    VendorCode = f.VendorCode, VendorName = f.VendorName, Current = g.Sum(x => x.Current), Days30 = g.Sum(x => x.Days30), Days60 = g.Sum(x => x.Days60),
                    Days90 = g.Sum(x => x.Days90), Over90 = g.Sum(x => x.Over90), Overdue = g.Sum(x => x.Overdue), Total = g.Sum(x => x.Total)
                });
            }
        }

        var printed = r.TryGetProperty("printed_report_total", out var pt) && pt.ValueKind == JsonValueKind.Number ? pt.GetDecimal() : (decimal?)null;
        var read = p.Vendors.Sum(v => v.Total);
        if (printed is { } pr && Math.Abs(pr - read) > 1m)
            warnings.Add($"The suppliers read add up to R {read:N2}, but the report total is R {pr:N2} (difference R {pr - read:N2}). Some lines may have been missed.");
        return (p, warnings);
    }

    // ───────────────────────── explain ─────────────────────────

    private static readonly object ExplainSchema = new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "headline", "points", "actions" },
        properties = new Dictionary<string, object>
        {
            ["headline"] = new { type = "string" },
            ["points"] = new { type = "array", items = new { type = "string" } },
            ["actions"] = new { type = "array", items = new { type = "string" } },
        }
    };

    private const string ExplainSystem =
        "You are a creditors controller explaining an aged payables snapshot to a South African finance team and its directors. Use only the figures given; " +
        "never invent a supplier or a number. Amounts are rand: write them like R 1 234 567. Be short and concrete.\n" +
        "headline: one sentence on the overall position. points: 3 to 6 observations, one sentence each — how much is overdue and how old, which suppliers carry the most " +
        "overdue or over-90 balance, concentration, credit balances (negative) that may be unapplied credits or overpayments, what is already in payment packs, and how " +
        "the position moved since the previous snapshot if one is given. actions: 2 to 4 practical next steps (who to pay or query first, credits to follow up).";

    /// <summary>Claude explains one snapshot: the overall position, what stands out, and what to do next. Nothing is stored.</summary>
    [HttpPost("snapshots/{id:int}/explain")]
    public async Task<IActionResult> Explain(int id, CancellationToken ct)
    {
        if (!_claude.IsConfigured) return BadRequest(new { message = "Claude is not set up (Admin settings → Integrations)." });
        var snap = await _db.ApAgingSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (snap == null) return NotFound();
        if (!(await ScopeAsync()).Allows(snap.CompanyCode)) return NotYourCompany();

        var vendors = await _db.ApAgingVendors.AsNoTracking().Where(v => v.SnapshotId == id && (v.Total != 0 || v.Overdue != 0))
            .OrderByDescending(v => v.Overdue).ThenByDescending(v => v.Total).Take(150).ToListAsync(ct);
        var prev = await _db.ApAgingSnapshots.AsNoTracking().Where(s => s.CompanyCode == snap.CompanyCode && s.AsOfDate < snap.AsOfDate)
            .OrderByDescending(s => s.AsOfDate).FirstOrDefaultAsync(ct);
        var prevVendors = prev == null ? new Dictionary<string, decimal>()
            : await _db.ApAgingVendors.AsNoTracking().Where(v => v.SnapshotId == prev.Id).GroupBy(v => v.VendorCode).Select(g => new { g.Key, t = g.Sum(x => x.Total) }).ToDictionaryAsync(x => x.Key, x => x.t, ct);
        var inPacks = (await _db.PaymentBatchItems.AsNoTracking()
            .Where(i => i.Batch!.CompanyCode == snap.CompanyCode && i.DecisionStatus != "Rejected" && i.DecisionStatus != "SentBack" && i.Batch.Status != CreditorWorkflow.Paid && i.Batch.Status != CreditorWorkflow.Closed && i.Batch.Status != CreditorWorkflow.Rejected)
            .Select(i => new { i.SupplierName, i.Amount }).ToListAsync(ct))
            .GroupBy(i => Key(i.SupplierName)).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var company = await _db.CreditorCompanies.AsNoTracking().Where(c => c.Code == snap.CompanyCode).Select(c => c.Name).FirstOrDefaultAsync(ct) ?? snap.CompanyCode;

        var sb = new StringBuilder();
        sb.AppendLine($"Company: {company} ({snap.CompanyCode}). Aged as at {snap.AsOfDate:yyyy-MM-dd}. Suppliers with a balance: {snap.ActiveVendorCount}.");
        sb.AppendLine($"Total payables R {snap.TotalPayables:N2}; current R {snap.TotalCurrent:N2}; overdue R {snap.TotalOverdue:N2}.");
        if (prev != null) sb.AppendLine($"Previous snapshot {prev.AsOfDate:yyyy-MM-dd}: total R {prev.TotalPayables:N2}; overdue R {prev.TotalOverdue:N2}.");
        else sb.AppendLine("No previous snapshot to compare with.");
        sb.AppendLine($"Top {vendors.Count} suppliers by overdue (tab separated):");
        sb.AppendLine("code\tname\tcurrent\t1-30\t31-60\t61-90\tover90\ttotal\tprevious_total\tin_payment_packs");
        foreach (var v in vendors)
            sb.AppendLine(string.Join('\t', v.VendorCode, v.VendorName, v.Current.ToString("0.00", CultureInfo.InvariantCulture), v.Days30.ToString("0.00", CultureInfo.InvariantCulture),
                v.Days60.ToString("0.00", CultureInfo.InvariantCulture), v.Days90.ToString("0.00", CultureInfo.InvariantCulture), v.Over90.ToString("0.00", CultureInfo.InvariantCulture),
                v.Total.ToString("0.00", CultureInfo.InvariantCulture),
                prevVendors.TryGetValue(v.VendorCode, out var pv) ? pv.ToString("0.00", CultureInfo.InvariantCulture) : (prev == null ? "" : "new"),
                inPacks.TryGetValue(Key(v.VendorName), out var ip) ? ip.ToString("0.00", CultureInfo.InvariantCulture) : "0"));

        try
        {
            var json = await _claude.ExtractJsonAsync(ExplainSystem, "Explain this creditors aging.", new[] { new ClaudeAttachment(ClaudeAttachmentKind.Text, "aging.tsv", "text/plain", null, sb.ToString()) }, ExplainSchema, ct, maxTokens: 8000);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            return Ok(new
            {
                headline = r.GetProperty("headline").GetString(),
                points = r.GetProperty("points").EnumerateArray().Select(x => x.GetString()).ToList(),
                actions = r.GetProperty("actions").EnumerateArray().Select(x => x.GetString()).ToList(),
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Claude could not explain aging snapshot {Id}", id);
            return StatusCode(502, new { message = "Claude could not explain this aging right now. Try again in a minute." });
        }
    }
}
