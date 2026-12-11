using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Models.AI;
using ProjectTracker.API.Services.Logistics;

namespace ProjectTracker.API.Services.AI
{
    // ─── Trip sheet data integrity check (nightly, 00:00–01:00, every day) ────────────────────────────────────────
    /// <summary>
    /// Every night Claude goes over every trip sheet touched in the last day and checks three things against each
    /// other: the Excel that was imported (re-read from the load's attachments), what ended up on the trip sheet, and
    /// the Sales invoices in Sage. Anything short of 100% lands in the Welly inbox with the exact lines, and the
    /// people who built the sheet are told. Acknowledged part deliveries are not faults.
    /// </summary>
    public sealed class TripsheetIntegrityWorker : IAiWorker
    {
        public const string Key = "logistics.tripsheet_integrity";

        public AiWorkerInfo Info { get; } = new(Key, "tripsheet-integrity", "Trip sheet data integrity check: Excel vs trip sheet vs Sales", "Logistics", "logistics",
            "Logistics controller (checking each sheet by hand against the import and Sage)",
            "RF-001341: an edit replaced the Sales description and quantity on IN024870 and nobody noticed until the customer did. 10 other sheets carried a stock alias instead of the invoiced product.",
            "Every night between 00:00 and 01:00, takes every trip sheet created or edited in the last day, re-reads the imported Excel from the load's attachments, and compares Excel, trip sheet and Sales line by line (invoice, customer, product, quantity, value). Claude judges the description differences and writes the findings. Anything not 100% is prepared in the Welly inbox and the creator is notified.",
            "Prepares", "Daily 00:00–01:00", M.Claude, M.Gemma);

        public bool IsDue(DateTime now, DateTime? last) =>
            now.Hour == 0 && (last == null || last.Value.Date < now.Date);

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var verifier = run.Services.GetService<ITripsheetVerifier>();
            var importer = run.Services.GetService<TripSheetImportService>();
            var cfg = run.Services.GetRequiredService<IConfiguration>();
            var nas = cfg.GetValue<string>("DocumentsPath") ?? Path.Combine(Directory.GetCurrentDirectory(), "uploads");
            var attachmentsDir = Path.Combine(nas, "Logistics", "LoadAttachments");

            var since = DateTime.UtcNow.AddHours(-26);
            var loads = await db.Loads.AsNoTracking()
                .Where(l => l.CreatedAt >= since || (l.UpdatedAt != null && l.UpdatedAt >= since))
                .Where(l => l.Status != "Cancelled" && l.Status != "Draft")
                .OrderBy(l => l.Id)
                .Select(l => new { l.Id, l.LoadNumber, l.CreatedByUserId })
                .ToListAsync(run.Ct);
            run.Items = loads.Count;
            if (loads.Count == 0) { run.Note = "no trip sheets touched in the last day"; return; }

            var notifier = run.Services.GetService<INotificationBroadcaster>();
            int clean = 0, flagged = 0;

            foreach (var l in loads)
            {
                run.Ct.ThrowIfCancellationRequested();
                try
                {
                    // 1. Trip sheet vs Sales (rules + Claude on descriptions). Stored on the load.
                    var v = verifier == null ? null : await verifier.VerifyAsync(l.Id, "nightly", null, run.Ct);
                    if (v?.ModelName != null) run.ModelsUsed.Add(v.ModelName);

                    // 2. Excel vs trip sheet: re-read the imported file(s) and line them up with the saved lines.
                    var excelIssues = importer == null ? new List<string>() : await ExcelIssuesAsync(db, importer, attachmentsDir, l.Id, run.Ct);

                    var findings = v == null ? new List<TripsheetVerifier.Finding>() :
                        JsonSerializer.Deserialize<List<TripsheetVerifier.Finding>>(v.FindingsJson ?? "[]", new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
                    var faults = findings.Where(f => f.Severity is "mismatch" or "warning").ToList();
                    var ok = faults.Count == 0 && excelIssues.Count == 0;
                    if (ok) { clean++; continue; }
                    flagged++;

                    // 3. Claude writes the finding in plain words for the inbox.
                    var sb = new StringBuilder();
                    sb.AppendLine($"Trip sheet {l.LoadNumber}. Status against Sales: {v?.Status ?? "unchecked"} ({v?.LinesChecked ?? 0} lines, {v?.LinesWithoutSales ?? 0} not in Sales).");
                    foreach (var f in faults) sb.AppendLine($"- [{f.Severity}] {f.InvoiceNumber} {f.Field}: {f.Message}");
                    foreach (var e in excelIssues) sb.AppendLine($"- [excel] {e}");
                    var text = await run.AskAsync(
                        "You are checking a delivery trip sheet for data integrity. Write a short numbered list for the logistics controller: what is wrong on each line, which source is right (the Sales invoice is the source of truth; the imported Excel shows what the person intended), and what to do (fix the sheet, confirm a part delivery, or re-import). Plain words, no made-up facts, under 150 words.",
                        sb.ToString(), 400);

                    var worst = faults.Any(f => f.Severity == "mismatch") || excelIssues.Count > 0 ? "mismatch" : "warning";
                    var title = worst == "mismatch"
                        ? $"{l.LoadNumber} does not match: {faults.FirstOrDefault(f => f.Severity == "mismatch")?.InvoiceNumber ?? excelIssues.FirstOrDefault()?.Split(':')[0]}"
                        : $"{l.LoadNumber}: {faults.Count} line(s) to check against Sales";
                    var summary = string.Join("; ", faults.Take(3).Select(f => $"{f.InvoiceNumber} {f.Field} {f.SheetValue} vs {f.SalesValue}").Concat(excelIssues.Take(2)));
                    var evidence = new List<(string, string?, string?)> { ("Trip sheet", l.LoadNumber, $"/logistics?tripsheet={l.Id}&tab=verification") };
                    if (v != null) evidence.Add(("Checked", $"{v.LinesChecked} lines · {v.Mismatches} mismatch · {v.Warnings} warning", null));
                    if (excelIssues.Count > 0) evidence.Add(("Excel", $"{excelIssues.Count} difference(s) between the imported file and the sheet", null));

                    await run.ProposeAsync("load:" + l.Id + ":" + DateTime.UtcNow.ToString("yyyyMMdd"), title, summary,
                        text ?? sb.ToString(), "none", new { loadId = l.Id, verificationId = v?.Id }, worst == "mismatch" ? 0.9 : 0.6,
                        AiProposalStatus.Pending, evidence, $"/logistics?tripsheet={l.Id}&tab=verification", l.CreatedByUserId, quietDays: 1);

                    if (notifier != null && l.CreatedByUserId is > 0)
                        await notifier.NotifyUsersAsync(new[] { l.CreatedByUserId.Value }, new NotificationPayload
                        {
                            Type = worst == "mismatch" ? "warning" : "info",
                            Title = $"Data integrity: {title}",
                            Body = AiWorkerRun.Clip(summary, 200) ?? "",
                            Url = $"/logistics?tripsheet={l.Id}&tab=verification"
                        });
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { run.Failed++; run.Log.LogWarning(ex, "{Key}: {Load} could not be checked", Key, l.LoadNumber); }
            }
            run.Note = $"{clean} sheets 100%, {flagged} flagged";
        }

        /// <summary>Lines in the imported Excel that are missing from, or differ on, the saved trip sheet.</summary>
        private static async Task<List<string>> ExcelIssuesAsync(Data.ApplicationDbContext db, TripSheetImportService importer, string attachmentsDir, int loadId, CancellationToken ct)
        {
            var issues = new List<string>();
            var files = await db.LoadAttachments.AsNoTracking().Where(a => a.LoadId == loadId && a.Category == "ImportExcel").ToListAsync(ct);
            if (files.Count == 0) return issues;
            var lines = await db.StopCommodities.AsNoTracking().Include(c => c.LoadStop)
                .Where(c => c.LoadStop.LoadId == loadId).ToListAsync(ct);
            var sheetByInv = lines.GroupBy(c => (c.InvoiceNumber ?? "").Trim().ToUpperInvariant()).ToDictionary(g => g.Key, g => g.ToList());

            foreach (var f in files)
            {
                var path = Path.Combine(attachmentsDir, f.StoredFileName);
                if (!File.Exists(path)) { issues.Add($"{f.FileName}: imported Excel no longer on disk, could not re-check"); continue; }
                TripSheetImportPreviewResponse parsed;
                using (var fs = File.OpenRead(path)) parsed = await importer.ParseAndPreviewAsync(fs, f.FileName, null, skipMatching: true);
                foreach (var grp in parsed.Rows.Where(r => r.Status != ImportRowStatus.Error && !string.IsNullOrWhiteSpace(r.Data.InvoiceNumber))
                             .GroupBy(r => r.Data.InvoiceNumber!.Trim().ToUpperInvariant()))
                {
                    if (!sheetByInv.TryGetValue(grp.Key, out var onSheet))
                    {
                        issues.Add($"{grp.Key}: in the Excel ({grp.First().Data.CustomerName}) but not on the trip sheet");
                        continue;
                    }
                    var excelQty = grp.Sum(r => r.Data.Quantity ?? 0);
                    var sheetQty = onSheet.Sum(c => c.Quantity);
                    if (excelQty > 0 && sheetQty > 0 && excelQty != sheetQty)
                        issues.Add($"{grp.Key}: Excel says qty {excelQty:0.##}, trip sheet has {sheetQty:0.##}");
                    var excelVal = grp.Sum(r => r.Data.SalesAmount ?? 0);
                    var sheetVal = onSheet.Sum(c => c.TotalPrice ?? 0);
                    if (excelVal > 0 && sheetVal > 0 && Math.Abs(excelVal - sheetVal) > Math.Max(1m, excelVal * 0.005m) && Math.Abs(excelVal * 1.15m - sheetVal) > Math.Max(1m, excelVal * 0.005m))
                        issues.Add($"{grp.Key}: Excel value R {excelVal:N2}, trip sheet R {sheetVal:N2}");
                    var excelCust = grp.First().Data.CustomerName ?? "";
                    var sheetCust = onSheet.First().LoadStop?.CompanyName ?? "";
                    if (excelCust.Length > 3 && sheetCust.Length > 3 && !Similar(excelCust, sheetCust))
                        issues.Add($"{grp.Key}: Excel customer \"{excelCust}\", trip sheet \"{sheetCust}\"");
                    var excelDesc = string.Join(" ", grp.Select(r => r.Data.ProductDescription).Where(d => !string.IsNullOrWhiteSpace(d)));
                    var sheetDesc = string.Join(" ", onSheet.Select(c => Controllers.Logistics.TripSheetController.LineDescription(c.Comment, c.ProductCode) ?? ""));
                    if (excelDesc.Length > 3 && sheetDesc.Length > 3)
                    {
                        var te = StopLineLinker.DescriptionTokens(excelDesc); var ts = StopLineLinker.DescriptionTokens(sheetDesc);
                        if (StopLineLinker.DescriptionScore(te, ts) < 0.5)
                            issues.Add($"{grp.Key}: Excel product \"{AiWorkerRun.Clip(excelDesc, 60)}\", trip sheet \"{AiWorkerRun.Clip(sheetDesc, 60)}\"");
                    }
                }
                var excelInvoices = parsed.Rows.Where(r => !string.IsNullOrWhiteSpace(r.Data.InvoiceNumber)).Select(r => r.Data.InvoiceNumber!.Trim().ToUpperInvariant()).ToHashSet();
                foreach (var inv in sheetByInv.Keys.Where(k => k.Length > 0 && !excelInvoices.Contains(k)))
                    issues.Add($"{inv}: on the trip sheet but not in the imported Excel");
            }
            return issues;
        }

        private static bool Similar(string a, string b)
        {
            var ta = StopLineLinker.DescriptionTokens(a); var tb = StopLineLinker.DescriptionTokens(b);
            var common = ta.Intersect(tb).Count();
            return common >= 1 && common >= Math.Min(ta.Count, tb.Count) * 0.5;
        }
    }
}
