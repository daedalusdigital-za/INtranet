using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Logistics;
using ProjectTracker.API.Services.AI;
using ProjectTracker.API.Services.Flows;

namespace ProjectTracker.API.Services.Logistics
{
    public interface ITripsheetVerifier
    {
        /// <summary>Run the check now and store the result. Never throws.</summary>
        Task<TripsheetVerification?> VerifyAsync(int loadId, string trigger = "save", int? requestedByUserId = null, CancellationToken ct = default);
        /// <summary>Run the check in the background after the current request has finished.</summary>
        void Queue(int loadId, string trigger = "save", int? requestedByUserId = null);
    }

    /// <summary>
    /// Compares every line on a trip sheet with the Sales invoice it quotes. The Sales import (ImportedInvoices
    /// from Sage) is the source of truth; the trip sheet is what the driver and the customer see. A line whose
    /// description, quantity, value or customer disagrees with Sales is a finding. Rules settle the obvious ones
    /// (quantity differs, value differs by more than VAT rounding, customer differs); description differences go
    /// to the model assigned to <see cref="AiTaskCatalog.TripsheetVerify"/> (Claude by default), which decides
    /// whether it is the same product under another name or a different item.
    /// </summary>
    public sealed class TripsheetVerifier : ITripsheetVerifier
    {
        public sealed class Finding
        {
            public string InvoiceNumber { get; set; } = "";
            public string? ProductCode { get; set; }
            public string Field { get; set; } = "";       // description | quantity | value | customer | invoice
            public string Severity { get; set; } = "warning"; // info | warning | mismatch
            public string? SheetValue { get; set; }
            public string? SalesValue { get; set; }
            public string Message { get; set; } = "";
            public string? Verdict { get; set; }          // same_product | different_product | pack_vs_units | unsure (model)
            public string? Reason { get; set; }           // model's one-line explanation
        }

        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<TripsheetVerifier> _log;
        private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

        public TripsheetVerifier(IServiceScopeFactory scopes, ILogger<TripsheetVerifier> log)
        { _scopes = scopes; _log = log; }

        public void Queue(int loadId, string trigger = "save", int? requestedByUserId = null)
        {
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(1500); await VerifyAsync(loadId, trigger, requestedByUserId); }
                catch (Exception ex) { _log.LogWarning(ex, "Queued trip sheet verification failed for load {LoadId}", loadId); }
            });
        }

        public async Task<TripsheetVerification?> VerifyAsync(int loadId, string trigger = "save", int? requestedByUserId = null, CancellationToken ct = default)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var router = scope.ServiceProvider.GetService<IAiModelRouter>();

                var load = await db.Loads.AsNoTracking()
                    .Include(l => l.Stops).ThenInclude(s => s.Commodities).ThenInclude(c => c.Commodity)
                    .FirstOrDefaultAsync(l => l.Id == loadId, ct);
                if (load == null) return null;

                var lines = load.Stops.OrderBy(s => s.StopSequence)
                    .SelectMany(s => s.Commodities.Select(c => (Stop: s, Line: c)))
                    .ToList();

                var invoiceNos = lines.Select(x => Clean(x.Line.InvoiceNumber))
                    .Concat(load.Stops.SelectMany(s => SplitInvoices(s.InvoiceNumber)))
                    .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                var sales = invoiceNos.Count == 0 ? new List<ImportedInvoice>() :
                    (await db.ImportedInvoices.AsNoTracking()
                        .Where(i => i.ProductCode != "IMP" && (i.SourceSystem == null || !i.SourceSystem.StartsWith("TripSheet")) && i.Status != "Cancelled")
                        .Where(i => invoiceNos.Contains(i.TransactionNumber))
                        .ToListAsync(ct));
                var salesByInv = sales.GroupBy(i => Clean(i.TransactionNumber), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

                var findings = new List<Finding>();
                var toAdjudicate = new List<(Finding F, string SheetDesc, string SalesDesc, decimal SheetQty, decimal SalesQty)>();
                int linesWithoutSales = 0, checkedLines = 0;

                // Lines grouped per invoice so a multi-line invoice is compared as a set.
                foreach (var grp in lines.GroupBy(x => Clean(x.Line.InvoiceNumber), StringComparer.OrdinalIgnoreCase))
                {
                    var inv = grp.Key;
                    if (inv.Length == 0) continue;
                    if (!salesByInv.TryGetValue(inv, out var salesLines) || salesLines.Count == 0)
                    {
                        linesWithoutSales += grp.Count();
                        findings.Add(new Finding { InvoiceNumber = inv, Field = "invoice", Severity = "info",
                            Message = "Not in Sales yet — nothing to compare against. Re-check after the next Sales import." });
                        continue;
                    }

                    // Customer
                    var sheetCustomer = grp.First().Stop.CompanyName ?? "";
                    var salesCustomer = salesLines.Select(s => s.CustomerName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "";
                    if (sheetCustomer.Length > 0 && salesCustomer.Length > 0 && !SameName(sheetCustomer, salesCustomer))
                    {
                        // Sales holds the bill-to account (often a provincial depot); the stop is the ship-to site.
                        // That is normal, so it is informational unless the Sales customer is not a depot/account.
                        var billTo = Regex.IsMatch(salesCustomer, @"DEPOT|SUPPLY|PHARM|PROVINCIAL|DEPARTMENT|DOH|HEAD OFFICE", RegexOptions.IgnoreCase);
                        findings.Add(new Finding { InvoiceNumber = inv, Field = "customer", Severity = billTo ? "info" : "warning",
                            SheetValue = sheetCustomer, SalesValue = salesCustomer,
                            Message = billTo
                                ? $"Delivered to {sheetCustomer}; invoiced to {salesCustomer}."
                                : $"Trip sheet says {sheetCustomer}; Sales invoice is made out to {salesCustomer}." });
                    }

                    // Value: sheet carries VAT-inclusive totals, Sales is ex-VAT. Accept either.
                    var sheetValue = grp.Sum(x => x.Line.TotalPrice ?? (x.Line.Quantity * (x.Line.UnitPrice ?? 0)));
                    var salesNet = salesLines.Sum(s => s.NetSales);
                    if (sheetValue > 0 && salesNet > 0 && !Near(sheetValue, salesNet) && !Near(sheetValue, salesNet * 1.15m))
                    {
                        findings.Add(new Finding { InvoiceNumber = inv, Field = "value", Severity = "mismatch",
                            SheetValue = sheetValue.ToString("0.00"), SalesValue = $"{salesNet:0.00} ex VAT ({salesNet * 1.15m:0.00} incl)",
                            Message = $"Value on the trip sheet (R {sheetValue:N2}) is not the invoice total (R {salesNet:N2} ex VAT / R {salesNet * 1.15m:N2} incl)." });
                    }

                    // Per product line
                    var salesUsed = new HashSet<int>();
                    foreach (var (stop, line) in grp)
                    {
                        checkedLines++;
                        var sheetDesc = Controllers.Logistics.TripSheetController.LineDescription(line.Comment, line.ProductCode ?? line.Commodity?.Code)
                                        ?? line.Commodity?.Name ?? "";
                        var code = Clean(line.ProductCode ?? line.Commodity?.Code);

                        // Match the Sales line: by code, else by best description, else the only one left.
                        ImportedInvoice? s = null;
                        if (code.Length > 0) s = salesLines.FirstOrDefault(x => !salesUsed.Contains(x.Id) && Clean(x.ProductCode).Equals(code, StringComparison.OrdinalIgnoreCase));
                        s ??= StopLineLinker.BestByDescription(sheetDesc, salesLines.Where(x => !salesUsed.Contains(x.Id)), x => x.ProductDescription);
                        if (s == null && salesLines.Count(x => !salesUsed.Contains(x.Id)) == 1) s = salesLines.First(x => !salesUsed.Contains(x.Id));
                        if (s == null)
                        {
                            findings.Add(new Finding { InvoiceNumber = inv, ProductCode = code, Field = "description", Severity = "mismatch",
                                SheetValue = sheetDesc, SalesValue = string.Join(" | ", salesLines.Select(x => $"{x.ProductCode} {x.ProductDescription}")),
                                Message = $"\"{sheetDesc}\" is not one of the products on invoice {inv}." });
                            continue;
                        }
                        salesUsed.Add(s.Id);

                        // Quantity
                        if (s.Quantity > 0 && line.Quantity != s.Quantity)
                        {
                            findings.Add(new Finding { InvoiceNumber = inv, ProductCode = code, Field = "quantity", Severity = "mismatch",
                                SheetValue = line.Quantity.ToString("0.##"), SalesValue = s.Quantity.ToString("0.##"),
                                Message = $"Quantity on the trip sheet is {line.Quantity:0.##}; Sales invoiced {s.Quantity:0.##} of {s.ProductDescription}." });
                        }

                        // Description
                        var salesDesc = s.ProductDescription ?? "";
                        if (sheetDesc.Length > 0 && salesDesc.Length > 0 && !SameDescription(sheetDesc, salesDesc))
                        {
                            var f = new Finding { InvoiceNumber = inv, ProductCode = code, Field = "description", Severity = "warning",
                                SheetValue = sheetDesc, SalesValue = salesDesc,
                                Message = $"Trip sheet reads \"{sheetDesc}\"; the Sales invoice line is \"{salesDesc}\"." };
                            findings.Add(f);
                            toAdjudicate.Add((f, sheetDesc, salesDesc, line.Quantity, s.Quantity));
                        }
                    }
                }

                // Ask the assigned model (Claude) about the description differences.
                string? modelName = null;
                if (toAdjudicate.Count > 0 && router != null)
                    modelName = await AdjudicateAsync(router, load.LoadNumber, toAdjudicate, ct);

                var mismatches = findings.Count(f => f.Severity == "mismatch");
                var warnings = findings.Count(f => f.Severity == "warning");
                var status = mismatches > 0 ? "mismatch" : warnings > 0 ? "warning" : "ok";

                var summary = status == "ok"
                    ? (linesWithoutSales > 0 ? $"{checkedLines} line(s) agree with Sales; {linesWithoutSales} not in Sales yet." : $"All {checkedLines} line(s) agree with Sales.")
                    : string.Join(" ", findings.Where(f => f.Severity != "info").Take(3).Select(f => $"{f.InvoiceNumber}: {Short(f)}"));

                var rec = new TripsheetVerification
                {
                    LoadId = load.Id, LoadNumber = load.LoadNumber, Status = status,
                    LinesChecked = checkedLines, LinesWithoutSales = linesWithoutSales,
                    Mismatches = mismatches, Warnings = warnings,
                    Summary = summary.Length > 500 ? summary[..497] + "…" : summary,
                    FindingsJson = JsonSerializer.Serialize(findings, JsonOpts),
                    ModelName = modelName, Trigger = trigger, RequestedByUserId = requestedByUserId
                };
                db.TripsheetVerifications.Add(rec);
                await db.SaveChangesAsync(ct);

                if (status != "ok")
                {
                    await NotifyAsync(scope.ServiceProvider, db, load, rec, findings, ct);
                }
                _log.LogInformation("Trip sheet {LoadNumber} verified: {Status} ({Mismatches} mismatch, {Warnings} warning, {NoSales} not in Sales) via {Model}",
                    load.LoadNumber, status, mismatches, warnings, linesWithoutSales, modelName ?? "rules");
                return rec;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Trip sheet verification failed for load {LoadId}", loadId);
                return null;
            }
        }

        private async Task<string?> AdjudicateAsync(IAiModelRouter router, string loadNumber,
            List<(Finding F, string SheetDesc, string SalesDesc, decimal SheetQty, decimal SalesQty)> items, CancellationToken ct)
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"Trip sheet {loadNumber}. For each numbered item decide whether the TRIP SHEET description and the SALES INVOICE description are the same product.");
                sb.AppendLine("Medical/consumable stock in South Africa; descriptions come from different systems so wording, order and abbreviations differ. Pack sizes matter: '90 PCS', 'x 50', '500g', sizes (XL/XXL, 6.5/7), ply counts and dimensions must agree.");
                sb.AppendLine("Reply with ONLY a JSON object: {\"items\":[{\"n\":1,\"verdict\":\"same_product|different_product|pack_vs_units|unsure\",\"reason\":\"<= 20 words\"}]}");
                sb.AppendLine("verdict pack_vs_units = same product but the quantities are in different units (packs vs pieces).");
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    sb.AppendLine($"{i + 1}. invoice {it.F.InvoiceNumber} code {it.F.ProductCode ?? "-"}");
                    sb.AppendLine($"   TRIP SHEET: \"{it.SheetDesc}\" qty {it.SheetQty:0.##}");
                    sb.AppendLine($"   SALES:      \"{it.SalesDesc}\" qty {it.SalesQty:0.##}");
                }

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(90));
                var c = await router.CompleteWithFallbackAsync(AiTaskCatalog.TripsheetVerify,
                    "You verify delivery trip sheets against the invoices they were built from. Be strict about pack size, size and ply; be lenient about word order, abbreviations and case. JSON only.",
                    sb.ToString(), cts.Token);

                var obj = IAiModelRouter.ExtractJsonObject(c.Text);
                if (obj?["items"] is JsonArray arr)
                {
                    foreach (var node in arr)
                    {
                        if (node is not JsonObject o) continue;
                        var n = o["n"]?.GetValue<int>() ?? 0;
                        if (n < 1 || n > items.Count) continue;
                        var f = items[n - 1].F;
                        f.Verdict = o["verdict"]?.ToString();
                        f.Reason = o["reason"]?.ToString();
                        f.Severity = f.Verdict switch
                        {
                            "same_product" => "info",
                            "different_product" => "mismatch",
                            "pack_vs_units" => "mismatch",
                            _ => "warning"
                        };
                        if (f.Verdict == "same_product")
                            f.Message = $"Same product, different wording ({f.Reason}). Trip sheet: \"{f.SheetValue}\" / Sales: \"{f.SalesValue}\".";
                        else if (f.Verdict == "different_product")
                            f.Message = $"DIFFERENT PRODUCT on the trip sheet: \"{f.SheetValue}\" but Sales invoiced \"{f.SalesValue}\" ({f.Reason}).";
                        else if (f.Verdict == "pack_vs_units")
                            f.Message = $"Same product but the quantity is in different units: trip sheet \"{f.SheetValue}\" vs Sales \"{f.SalesValue}\" ({f.Reason}).";
                    }
                }
                return c.Model?.Name;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Trip sheet {LoadNumber}: model adjudication unavailable, keeping rule findings", loadNumber);
                return null;
            }
        }

        private async Task NotifyAsync(IServiceProvider sp, ApplicationDbContext db, Load load, TripsheetVerification rec, List<Finding> findings, CancellationToken ct)
        {
            try
            {
                var ids = new List<int>();
                if (load.CreatedByUserId is > 0) ids.Add(load.CreatedByUserId.Value);
                if (rec.RequestedByUserId is > 0) ids.Add(rec.RequestedByUserId.Value);
                // Logistics managers / admins who have the import permission
                var managers = await db.Users.AsNoTracking()
                    .Where(u => u.IsActive && (u.Role == "Admin" || u.Role == "LogisticsManager" || u.Role == "Logistics Manager"))
                    .Select(u => u.UserId).ToListAsync(ct);
                ids.AddRange(managers);

                var notify = sp.GetService<INotificationBroadcaster>();
                if (notify != null && ids.Count > 0)
                {
                    var title = rec.Status == "mismatch"
                        ? $"Trip sheet {load.LoadNumber} does not match Sales ({rec.Mismatches} line{(rec.Mismatches == 1 ? "" : "s")})"
                        : $"Trip sheet {load.LoadNumber}: check {rec.Warnings} line{(rec.Warnings == 1 ? "" : "s")} against Sales";
                    await notify.NotifyUsersAsync(ids.Distinct(), new NotificationPayload
                    {
                        Type = rec.Status == "mismatch" ? "warning" : "info",
                        Title = title,
                        Body = rec.Summary ?? "",
                        Url = $"/logistics?tripsheet={load.Id}&tab=verification"
                    });
                }

                var events = sp.GetService<IFlowEventPublisher>();
                events?.Publish("tripsheet.verification." + rec.Status, new JsonObject
                {
                    ["loadId"] = load.Id, ["loadNumber"] = load.LoadNumber, ["status"] = rec.Status,
                    ["mismatches"] = rec.Mismatches, ["warnings"] = rec.Warnings, ["summary"] = rec.Summary,
                    ["model"] = rec.ModelName, ["driverId"] = load.DriverId,
                    ["findings"] = JsonNode.Parse(JsonSerializer.Serialize(findings, JsonOpts))
                }, "load", load.Id.ToString());
            }
            catch (Exception ex) { _log.LogWarning(ex, "Trip sheet verification notify failed for {LoadNumber}", load.LoadNumber); }
        }

        // ---- helpers ----
        private static string Clean(string? s) => (s ?? "").Trim();
        private static IEnumerable<string> SplitInvoices(string? s) =>
            (s ?? "").Split(new[] { ',', ';', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        private static bool Near(decimal a, decimal b) => Math.Abs(a - b) <= Math.Max(1m, Math.Abs(b) * 0.005m);
        private static string Norm(string s) => Regex.Replace(s.ToUpperInvariant(), @"[^A-Z0-9]+", " ").Trim();

        private static bool SameName(string a, string b)
        {
            var na = Norm(a); var nb = Norm(b);
            if (na == nb || na.Contains(nb) || nb.Contains(na)) return true;
            var ta = StopLineLinker.DescriptionTokens(a); var tb = StopLineLinker.DescriptionTokens(b);
            var common = ta.Intersect(tb).Count();
            return common >= 2 && common >= Math.Min(ta.Count, tb.Count) * 0.6;
        }

        private static bool SameDescription(string sheet, string sales)
        {
            var a = Norm(sheet); var b = Norm(sales);
            if (a == b) return true;
            var ta = StopLineLinker.DescriptionTokens(sheet); var tb = StopLineLinker.DescriptionTokens(sales);
            // Both directions must cover ≥ 75% and numbers must agree — anything looser goes to the model.
            return StopLineLinker.DescriptionScore(ta, tb) >= 0.75 && StopLineLinker.DescriptionScore(tb, ta) >= 0.75;
        }

        private static string Short(Finding f) => f.Field switch
        {
            "quantity" => $"qty {f.SheetValue} vs {f.SalesValue}",
            "value" => $"value {f.SheetValue} vs {f.SalesValue}",
            "customer" => $"customer \"{f.SheetValue}\" vs \"{f.SalesValue}\"",
            _ => f.Verdict == "different_product" ? $"different product (\"{f.SheetValue}\" vs \"{f.SalesValue}\")" : $"description \"{f.SheetValue}\" vs \"{f.SalesValue}\""
        };
    }
}
