using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Models.AI;

namespace ProjectTracker.API.Services.AI
{
    // The AI workers. Each one names the person / routine it takes over and the Shadow or volume evidence behind it.
    // Rules find the work in the database; the model reads, judges or writes; the result is done by Welly (safe and
    // reversible only) or prepared for a person to approve in the Welly inbox.

    internal static class M
    {
        public const string Gemma = AiInsightCatalog.Gemma, Claude = AiInsightCatalog.Claude, Overseer = AiInsightCatalog.Overseer,
            Night = AiInsightCatalog.NightWorker, Debs = AiInsightCatalog.Debs;
        public static string Money(decimal v) => "R " + v.ToString("#,##0", System.Globalization.CultureInfo.InvariantCulture).Replace(",", " ");
        public static string Lines(IEnumerable<string> lines) => string.Join("\n", lines);
    }

    /// <summary>Every AI worker (one instance each, registered as singletons) and their task keys for AI models &amp; tasks.</summary>
    public static class AiWorkerList
    {
        public static readonly IAiWorker[] All =
        {
            new PodReaderWorker(), new AddressFillerWorker(), new TripPlannerWorker(), new DeliveredCleanupWorker(), new CollectionsWorker(),
            new PackCheckerWorker(), new ReorderWatchWorker(), new MorningBriefWorker(), new ShadowRoutinesWorker(), new Network.NetworkScanWorker(), new AddressConsensusWorker(), new CallSummaryWorker(),
            new TripsheetIntegrityWorker(), new StockIntegrityWorker()
        };

        public static IEnumerable<AiTaskInfo> TaskInfos() => All.Where(w => w.Info.DefaultModel != null).Select(w => new AiTaskInfo(
            w.Info.Key, "AI worker: " + w.Info.Title, w.Info.WhatItDoes + " Off until switched on under AI workers." + (w.Info.Vision ? " Needs a model that can read images (vision) or Claude." : ""),
            "AI workers", "worker", Overnightable: false));
    }

    internal static class Actor
    {
        /// <summary>The admin who switched a worker on, as a signed-in person, so "done" steps run with their rights.</summary>
        public static async Task<ClaimsPrincipal?> ForAsync(AiWorkerRun run)
        {
            if (run.ActAsUserId == null) return null;
            var u = await run.Db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == run.ActAsUserId && x.IsActive, run.Ct);
            if (u == null) return null;
            var id = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, u.UserId.ToString()), new Claim(ClaimTypes.Name, $"{u.Name} {u.Surname}".Trim()),
                new Claim(ClaimTypes.Role, u.Role ?? ""), new Claim("permissions", u.Permissions ?? "")
            }, "ai-worker");
            return new ClaimsPrincipal(id);
        }
    }

    // ─── 1. POD reader (Mbali, Sne: "Link invoice numbers…" 58×, 14,528 links typed in 30 days) ─────────────────────
    public sealed class PodReaderWorker : IAiWorker
    {
        public AiWorkerInfo Info { get; } = new("auto.pod_reader", "pod-reader", "POD reader: link invoice numbers on scanned PODs", "Finance", "finance",
            "Mbali, Sne (POD clerks)", "Shadow: \"Link invoice numbers…\" 58×, upload + type date 43×. 1,319 PODs uploaded and 14,528 invoice links typed in 30 days; ~100 PODs sit unlinked.",
            "Every hour, reads unlinked PODs (page images to a vision model, server OCR if no model answers). Invoice numbers it reads clearly, that exist in Sage, on a signed POD: Welly links them (same as the Link menu: status Delivered, trip sheet, hand-off). Unsure, unsigned or not-yet-imported: prepared for a POD clerk to approve.",
            "Does it + prepares", "Hourly", M.Debs, M.Claude, Vision: true);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Every(now, last, 60);

        private const string System =
            "You read scanned proof-of-delivery (POD) pages for a South African medical distributor. Find the company's sales INVOICE numbers: " +
            "IN followed by exactly 6 digits (IN012345). Ignore order, PO, delivery-note and phone numbers. Also say whether the customer signed, " +
            "stamped and dated the delivery. Reply JSON only: {\"invoices\":[{\"number\":\"IN012345\",\"confidence\":\"exact|unsure\"}],\"signed\":true,\"stamped\":true,\"dated\":true}.";

        private sealed record Read(List<string> Exact, List<string> Unsure, List<string> Ocr, bool? Signed, bool? Stamped, string Engine, string? Error);

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var seen = (await db.AiProposals.AsNoTracking().Where(p => p.AutomationKey == Info.Key && p.Status != AiProposalStatus.Expired && p.UpdatedAt > DateTime.UtcNow.AddDays(-7)).Select(p => p.ItemKey).ToListAsync(run.Ct)).ToHashSet();
            var pods = (await db.PodDocuments.AsNoTracking()
                    .Where(p => p.LoadId == null && p.InvoiceId == null && !db.PodDocumentInvoiceLinks.Any(l => l.PodDocumentId == p.Id))
                    .OrderByDescending(p => p.DeliveryDate).ThenByDescending(p => p.Id).Take(400).ToListAsync(run.Ct))
                .Where(p => !seen.Contains("pod:" + p.Id) && File.Exists(p.FilePath)).Take(25).ToList();
            run.Items = pods.Count;
            if (pods.Count == 0) { run.Note = "no unlinked PODs waiting"; return; }

            await run.WarmAsync();
            // Every invoice number Sage has, so misreads (phone numbers, postcodes, IN000000) are dropped instead of kept as "waiting".
            var known = (await db.ImportedInvoices.AsNoTracking().Where(i => i.TransactionType == "IN").Select(i => i.TransactionNumber).Distinct().ToListAsync(run.Ct))
                .Select(n => n.ToUpperInvariant()).Where(n => Regex.IsMatch(n, @"^IN\d{6}$")).Select(n => int.Parse(n[2..])).OrderBy(n => n).ToArray();
            bool Plausible(string n)
            {
                var v = int.Parse(n[2..]);
                var i = Array.BinarySearch(known, v);
                if (i >= 0) return true;
                i = ~i;
                return (i < known.Length && known[i] - v <= 3000) || (i > 0 && v - known[i - 1] <= 3000);
            }
            // Read in parallel (each model's own MaxParallel gate decides how many at once); database work after, in order.
            var reads = await Task.WhenAll(pods.Select(async pod => (pod, read: await ReadAsync(run, pod))));
            var principal = await Actor.ForAsync(run);
            foreach (var (pod, r) in reads)
            {
                var key = "pod:" + pod.Id;
                var label = pod.PodNumber ?? $"POD-{pod.Id}";
                var read = r.Exact.Concat(r.Unsure).Concat(r.Ocr).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var junk = read.Where(n => !Plausible(n)).ToList();
                var all = read.Except(junk).ToList();
                var ev = new List<(string, string?, string?)> { ("Driver", pod.DriverName, null), ("Delivered", pod.DeliveryDate.ToString("d MMM yyyy"), null), ("Region", pod.Region, null), ("Read by", r.Engine, null) };
                if (r.Signed != null) ev.Add(("Signed", r.Signed == true ? "yes" : "NO", null));
                if (r.Stamped != null) ev.Add(("Stamped", r.Stamped == true ? "yes" : "no", null));
                if (junk.Count > 0) ev.Add(("Ignored (not invoice numbers)", string.Join(", ", junk), null));
                if (all.Count == 0)
                {
                    await run.ProposeAsync(key, $"{label}: no invoice number could be read", r.Error ?? "Open the POD and type the number.", null, "none", null, 0.2,
                        AiProposalStatus.Pending, ev, "/finance");
                    await db.SaveChangesAsync(run.Ct);
                    continue;
                }
                var lines = await db.ImportedInvoices.AsNoTracking().Where(i => all.Contains(i.TransactionNumber) && i.TransactionType == "IN")
                    .Select(i => new { i.Id, i.TransactionNumber, i.CustomerName }).ToListAsync(run.Ct);
                var byNum = lines.GroupBy(l => l.TransactionNumber.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Id).First());
                var elsewhere = await db.PodDocumentInvoiceLinks.AsNoTracking()
                    .Where(l => l.PodDocumentId != pod.Id && ((l.InvoiceNumber != null && all.Contains(l.InvoiceNumber)) || (l.Invoice != null && all.Contains(l.Invoice.TransactionNumber))))
                    .Select(l => new { Number = l.InvoiceNumber ?? l.Invoice!.TransactionNumber, l.PodDocumentId, l.PodDocument!.PodNumber }).ToListAsync(run.Ct);
                var linkedElsewhere = elsewhere.Select(e => e.Number.ToUpperInvariant()).ToHashSet();
                // Two independent readers agreeing (vision model + server OCR) makes an "unsure" number sure.
                var ocr = r.Ocr.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var sure = r.Exact.Concat(r.Unsure.Where(ocr.Contains)).Distinct().Where(byNum.ContainsKey).ToList();
                var unsure = all.Where(n => byNum.ContainsKey(n) && !sure.Contains(n)).ToList();
                var notImported = all.Where(n => !byNum.ContainsKey(n)).ToList();
                var customer = lines.Select(l => l.CustomerName).FirstOrDefault();
                ev.Add(("Read", string.Join(", ", all), null));
                if (customer != null) ev.Add(("Customer", customer, null));
                if (linkedElsewhere.Count > 0) ev.Add(("Already on another POD", string.Join(", ", elsewhere.Select(e => $"{e.Number} ({e.PodNumber ?? "POD-" + e.PodDocumentId})").Distinct().Take(8)), null));

                // Every number already on one other POD: this is most likely the same scan uploaded twice.
                var inSage = all.Where(byNum.ContainsKey).ToList();
                if (inSage.Count > 0 && inSage.All(linkedElsewhere.Contains))
                {
                    var twin = elsewhere.GroupBy(e => e.PodNumber ?? "POD-" + e.PodDocumentId).OrderByDescending(g => g.Count()).First().Key;
                    await run.ProposeAsync(key, $"{label} looks like a duplicate of {twin}", $"All {inSage.Count} invoice number(s) on it are already linked to {twin}. Check and delete the duplicate upload.",
                        null, "none", null, 0.8, AiProposalStatus.Pending, ev, "/finance");
                    await db.SaveChangesAsync(run.Ct);
                    continue;
                }

                // Welly links the sure, signed, unclaimed numbers itself; the rest waits for a clerk.
                var autoNums = principal != null && r.Signed != false ? sure.Where(n => !linkedElsewhere.Contains(n)).ToList() : new List<string>();
                if (autoNums.Count > 0)
                {
                    var p = await run.ProposeAsync(key, $"{label} linked to {string.Join(", ", autoNums)}", customer, null, "pod.link",
                        new { podId = pod.Id, invoiceIds = autoNums.Select(n => byNum[n].Id).ToList(), pendingNumbers = new List<string>() }, 0.95, AiProposalStatus.Done, ev, "/finance");
                    if (p != null)
                    {
                        try { p.ResultMessage = AiWorkerRun.Clip(await AiInbox.ApplyAsync(run.Services, db, p, principal!, run.Ct), 1000); }
                        catch (Exception ex) { p.Status = AiProposalStatus.Pending; p.ResultMessage = AiWorkerRun.Clip("Welly could not link it: " + ex.Message, 1000); Interlocked.Decrement(ref run.Done); Interlocked.Increment(ref run.Prepared); }
                    }
                }
                var rest = unsure.Concat(sure.Except(autoNums)).Where(n => !linkedElsewhere.Contains(n)).ToList();
                if (rest.Count > 0 || notImported.Count > 0)
                {
                    var why = new List<string>();
                    if (unsure.Count > 0) why.Add($"unsure about {string.Join(", ", unsure.Where(n => !linkedElsewhere.Contains(n)))}");
                    if (notImported.Count > 0) why.Add($"{string.Join(", ", notImported)} not in Sage yet (kept as waiting if approved)");
                    if (r.Signed == false) why.Add("the POD does not look signed");
                    if (principal == null) why.Add("switch the worker on again to let Welly link clear ones itself");
                    await run.ProposeAsync(autoNums.Count > 0 ? key + ":rest" : key, $"Link {label} to {string.Join(", ", rest.Concat(notImported))}", string.Join("; ", why), null, "pod.link",
                        new { podId = pod.Id, invoiceIds = rest.Select(n => byNum[n].Id).ToList(), pendingNumbers = notImported },
                        r.Signed == false ? 0.5 : unsure.Count > 0 ? 0.65 : 0.8, AiProposalStatus.Pending, ev, "/finance");
                }
                await db.SaveChangesAsync(run.Ct);
            }
        }

        private static readonly SemaphoreSlim OcrGate = new(3);

        private static async Task<Read> ReadAsync(AiWorkerRun run, Models.Logistics.PodDocument pod)
        {
            var ocrSvc = run.Services.GetRequiredService<ServerOcrService>();
            // Server OCR runs alongside the vision model: where both read the same number, it counts as sure.
            var ocrTask = Task.Run(async () =>
            {
                if (!ServerOcrService.IsAvailable) return new List<string>();
                await OcrGate.WaitAsync(run.Ct);
                try
                {
                    var res = await ocrSvc.ExtractInvoiceCandidatesAsync(pod.FilePath, pod.ContentType);
                    return res.Candidates.Select(c => c.ToUpperInvariant()).Where(c => Regex.IsMatch(c, @"^IN\d{6}$")).Distinct().ToList();
                }
                catch { return new List<string>(); }
                finally { OcrGate.Release(); }
            });
            string? error = null;
            try
            {
                var images = await ocrSvc.RenderPageImagesAsync(pod.FilePath, pod.ContentType, maxPages: 4, dpi: 150);
                if (images.Count > 0)
                {
                    var reply = await run.AskVisionAsync(System, $"The {images.Count} page(s) of POD {pod.PodNumber ?? pod.Id.ToString()}. JSON only.", images, 1500);
                    if (AiWorkerRun.Json(reply) is JsonObject o)
                    {
                        var exact = new List<string>(); var unsure = new List<string>();
                        foreach (var it in o["invoices"] as JsonArray ?? new JsonArray())
                        {
                            var num = (it is JsonObject io ? io["number"]?.ToString() : it?.ToString())?.ToUpperInvariant().Replace(" ", "").Replace("-", "");
                            if (num == null || !Regex.IsMatch(num, @"^IN\d{6}$")) continue;
                            var conf = it is JsonObject io2 ? io2["confidence"]?.ToString() : "exact";
                            (string.Equals(conf, "exact", StringComparison.OrdinalIgnoreCase) ? exact : unsure).Add(num);
                        }
                        bool? B(string k) => o[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
                        var ocrNums = await ocrTask;
                        return new Read(exact.Distinct().ToList(), unsure.Except(exact).Distinct().ToList(), ocrNums, B("signed"), B("stamped"),
                            (run.ModelsUsed.LastOrDefault() ?? "AI") + (ocrNums.Count > 0 ? " + server OCR" : ""), null);
                    }
                    error = "The AI model's answer could not be read.";
                }
            }
            catch (OperationCanceledException) when (run.Ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { error = "Could not read the file: " + ex.Message; run.Log.LogInformation("POD reader: images for POD {Id} failed ({Msg})", pod.Id, ex.Message); }
            var only = await ocrTask;
            return new Read(new(), new(), only, null, null, only.Count > 0 ? "server OCR only" : "none", only.Count > 0 ? null : error ?? "No AI model answered.");
        }
    }

    // ─── 2. Delivery address filler (Nerice, Nelly retyping addresses; 759 pending invoices have none) ─────────────
    public sealed class AddressFillerWorker : IAiWorker
    {
        public AiWorkerInfo Info { get; } = new("auto.address_filler", "address-filler", "Delivery address filler", "Logistics", "logistics",
            "Nerice, Nelly, Nkosikhona (logistics controllers)", "Shadow: \"Fill Delivery Address\" 20× in one trip-sheet session. 759 pending invoices (60 days) have no delivery address; 343 customers.",
            "Each weekday morning, finds pending invoices without a delivery address and looks up the customer in the logistics customer list and on past trip-sheet stops. One clear match: prepared with the address. Several candidates or a name that differs: the model picks the right one and says why.",
            "Prepares", "Weekdays 06:00", M.Overseer, M.Gemma);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Daily(now, last, 6, 0);

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var since = DateTime.UtcNow.AddDays(-60);
            var missing = await db.ImportedInvoices.AsNoTracking()
                .Where(i => i.Status == "Pending" && i.TransactionType == "IN" && (i.DeliveryAddress == null || i.DeliveryAddress == "") && i.ImportedAt > since)
                .Select(i => new { i.TransactionNumber, i.CustomerNumber, i.CustomerName, i.SourceCompany }).Distinct().ToListAsync(run.Ct);
            var customers = missing.GroupBy(m => (m.CustomerNumber, m.CustomerName)).OrderByDescending(g => g.Count()).Take(60).ToList();
            run.Items = customers.Count;
            if (customers.Count == 0) { run.Note = "every pending invoice has an address"; return; }
            await run.WarmAsync();

            var names = customers.Select(c => c.Key.CustomerName).Distinct().ToList();
            var codes = customers.Select(c => c.Key.CustomerNumber).Distinct().ToList();
            var logi = await db.LogisticsCustomers.AsNoTracking().Where(c => names.Contains(c.Name) || (c.CustomerCode != null && codes.Contains(c.CustomerCode)))
                .Select(c => new { c.Id, c.Name, c.CustomerCode, Addr = c.DeliveryAddress ?? c.Address ?? c.PhysicalAddress, City = c.DeliveryCity ?? c.City, Prov = c.DeliveryProvince ?? c.Province, Post = c.DeliveryPostalCode ?? c.PostalCode, c.AddressVerified, c.ContactPerson, Phone = c.ContactPhone ?? c.PhoneNumber })
                .ToListAsync(run.Ct);
            var stops = await db.LoadStops.AsNoTracking().Where(s => s.CompanyName != null && names.Contains(s.CompanyName) && s.Address != null && s.Address != "")
                .GroupBy(s => new { s.CompanyName, s.Address, s.City, s.Province, s.PostalCode })
                .Select(g => new { g.Key.CompanyName, g.Key.Address, g.Key.City, g.Key.Province, g.Key.PostalCode, Uses = g.Count(), Last = g.Max(x => x.CreatedAt) }).ToListAsync(run.Ct);

            var jobs = customers.Select(async g =>
            {
                var (num, name) = g.Key;
                var cands = new List<Cand>();
                foreach (var c in logi.Where(c => (c.Name == name || c.CustomerCode == num) && !string.IsNullOrWhiteSpace(c.Addr)))
                    cands.Add(new Cand("customer list", c.Addr!, c.City, c.Prov, c.Post, c.Id, c.ContactPerson, c.Phone, (c.AddressVerified == true ? "verified address" : "address on file") + (c.CustomerCode == num ? ", same customer code" : ", same name")));
                foreach (var s in stops.Where(s => s.CompanyName == name).OrderByDescending(s => s.Uses).Take(4))
                    cands.Add(new Cand("past trip sheets", s.Address!, s.City, s.Province, s.PostalCode, null, null, null, $"delivered here {s.Uses}× (last {s.Last:d MMM yyyy})"));
                cands = cands.GroupBy(c => Norm(c.Address)).Select(x => x.First()).ToList();
                if (cands.Count == 0) return (g, pick: (int?)null, cands, why: (string?)null);
                if (cands.Count == 1) return (g, (int?)0, cands, "Only one address is known for this customer.");
                var prompt = $"Customer on invoices: {name} ({num}).\nCandidate delivery addresses:\n" +
                             M.Lines(cands.Select((c, i) => $"{i + 1}. {c.Address}, {c.City}, {c.Province} — {c.Source}: {c.Why}")) +
                             "\nWhich one should these invoices be delivered to? Prefer a verified address, then the most-used recent one. Reply JSON {\"choice\":1,\"why\":\"one short sentence\"}; choice 0 if none fits.";
                var reply = AiWorkerRun.Json(await run.AskAsync("You help a logistics controller pick the right delivery address. Be brief.", prompt, 200, spread: true)) as JsonObject;
                var choice = reply?["choice"] is JsonValue v && v.TryGetValue<int>(out var n) ? n - 1 : 0;
                if (choice < -1 || choice >= cands.Count) choice = 0;
                return (g, choice < 0 ? null : (int?)choice, cands, reply?["why"]?.ToString() ?? "Most-used address (no model answered).");
            });
            foreach (var (g, pick, cands, why) in await Task.WhenAll(jobs))
            {
                var invoices = g.Select(x => x.TransactionNumber).Distinct().ToList();
                var key = "cust:" + (g.Key.CustomerNumber ?? g.Key.CustomerName);
                if (pick == null)
                {
                    await run.ProposeAsync(key, $"No delivery address known for {g.Key.CustomerName}", $"{invoices.Count} pending invoice(s): {string.Join(", ", invoices.Take(8))}. Add the customer's address once on Logistics › Customers and Welly fills the rest.",
                        null, "none", null, 0.3, AiProposalStatus.Noted, null, "/logistics", quietDays: 7);
                    continue;
                }
                var c = cands[pick.Value];
                // A town or suburb alone is not a delivery point (e.g. "Middelburg, 1055"): say so and ask for a check.
                var first = c.Address.Split(',')[0];
                var vague = !Regex.IsMatch(first, @"\d") && !Regex.IsMatch(c.Address, @"\b(road|rd|street|st|avenue|ave|drive|dr|lane|crescent|cres|hospital|clinic|depot|warehouse|park|centre|center)\b", RegexOptions.IgnoreCase);
                var note = vague ? "Only a town or suburb is on file — confirm the exact delivery point before approving. " + why : why;
                await run.ProposeAsync(key, $"Deliver {invoices.Count} invoice(s) for {g.Key.CustomerName} to {c.Address}", note,
                    M.Lines(cands.Select(x => $"• {x.Address}, {x.City} ({x.Source}: {x.Why})")), "invoice.set_address",
                    new { invoiceNumbers = invoices, address = c.Address, city = c.City, province = c.Province, postalCode = c.Postal, contact = c.Contact, phone = c.Phone, logisticsCustomerId = c.LogiId },
                    vague ? 0.45 : cands.Count == 1 ? 0.85 : 0.7, AiProposalStatus.Pending,
                    new[] { ("Invoices", (string?)string.Join(", ", invoices.Take(10)) + (invoices.Count > 10 ? $" +{invoices.Count - 10}" : ""), (string?)null), ("Customer code", g.Key.CustomerNumber, null) }, "/logistics");
            }
        }

        private sealed record Cand(string Source, string Address, string? City, string? Province, string? Postal, int? LogiId, string? Contact, string? Phone, string Why);
        private static string Norm(string s) => Regex.Replace(s.ToUpperInvariant(), "[^A-Z0-9]", "");
    }

    // ─── 3. Trip sheet planner (logistics controllers build 242 trip sheets a month by hand) ─────────────────────────
    public sealed class TripPlannerWorker : IAiWorker
    {
        public AiWorkerInfo Info { get; } = new("auto.trip_planner", "trip-planner", "Trip sheet planner", "Logistics", "logistics",
            "Nerice, Nelly, Nkosikhona, Joyce", "Shadow: Create Trip Sheet, Calculate Distance, Optimize Route, pick Driver/Vehicle on every load; 242 trip sheets in 30 days.",
            "Every weekday at 06:15, groups the invoices waiting for delivery (not on a trip sheet yet) by company, province and town, oldest first, and writes a plan per trip: which invoices go together, the order to drop them and which vehicle size fits. The controller builds the trip sheet from it.",
            "Prepares", "Weekdays 06:15", M.Gemma, M.Claude);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Daily(now, last, 6, 15);

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var since = DateTime.UtcNow.AddDays(-30);
            var waiting = await db.ImportedInvoices.AsNoTracking()
                .Where(i => i.Status == "Pending" && i.TransactionType == "IN" && i.LoadId == null && i.ImportedAt > since
                            && !db.LoadStops.Any(s => s.InvoiceNumber == i.TransactionNumber))
                .GroupBy(i => new { i.TransactionNumber, i.CustomerName, i.SourceCompany, i.DeliveryCity, i.DeliveryProvince, i.DeliveryAddress })
                .Select(g => new { g.Key.TransactionNumber, g.Key.CustomerName, g.Key.SourceCompany, g.Key.DeliveryCity, g.Key.DeliveryProvince, g.Key.DeliveryAddress, Value = g.Sum(x => x.SalesAmount), Date = g.Min(x => x.TransactionDate) })
                .ToListAsync(run.Ct);
            var vehicles = await db.Vehicles.AsNoTracking().Where(v => v.Status != "Inactive" && v.Status != "Sold")
                .Select(v => new { v.Province, v.RegistrationNumber, v.Status }).ToListAsync(run.Ct);
            var groups = waiting.GroupBy(w => (Company: w.SourceCompany ?? "?", Province: Province(w.DeliveryProvince)))
                .OrderBy(g => g.Min(x => x.Date)).Take(10).ToList();
            run.Items = groups.Count;
            if (groups.Count == 0) { run.Note = "nothing waiting for a trip sheet"; return; }
            await run.WarmAsync();
            var day = AiSchedule.SastNow().ToString("yyyy-MM-dd");

            var plans = await Task.WhenAll(groups.Select(async g =>
            {
                var vs = vehicles.Where(v => Province(v.Province) == g.Key.Province).ToList();
                var lines = g.OrderBy(x => x.DeliveryCity).ThenBy(x => x.Date).Take(60)
                    .Select(x => $"{x.TransactionNumber} | {x.CustomerName} | {(string.IsNullOrWhiteSpace(x.DeliveryAddress) ? "NO ADDRESS" : x.DeliveryAddress)} | {x.DeliveryCity} | invoiced {x.Date:d MMM} | {M.Money(x.Value)}");
                var prompt = $"Company {g.Key.Company}, province {g.Key.Province}. {g.Count()} invoices wait for delivery. Vehicles in this province: {vs.Count} ({string.Join(", ", vs.Select(v => v.RegistrationNumber).Take(8))}).\n" +
                             "Invoice | customer | address | town | invoiced | value\n" + M.Lines(lines) +
                             "\n\nPlan the trips for today: group stops by town/route, oldest invoices first, at most 12 stops a trip. For each trip give a name, the invoice numbers in drop order and one line why. " +
                             "List invoices with NO ADDRESS separately. Plain text, short.";
                var text = await run.AskAsync("You are a logistics controller planning delivery trip sheets in South Africa. Be practical and brief.", prompt, 900, spread: true);
                return (g, text);
            }));
            foreach (var (g, text) in plans)
            {
                var oldest = g.Min(x => x.Date);
                await run.ProposeAsync($"{day}:{g.Key.Company}:{g.Key.Province}",
                    $"Trip plan {g.Key.Company} · {g.Key.Province}: {g.Count()} invoices waiting (oldest {oldest:d MMM})",
                    $"{M.Money(g.Sum(x => x.Value))} waiting; {g.Count(x => string.IsNullOrWhiteSpace(x.DeliveryAddress))} without an address.",
                    text ?? "No AI model answered; the invoices are listed below.\n" + M.Lines(g.Take(40).Select(x => $"{x.TransactionNumber} {x.CustomerName} {x.DeliveryCity}")),
                    "brief", null, text == null ? 0.4 : 0.75, AiProposalStatus.Pending, null, "/logistics/trip-sheets");
            }
        }

        private static string Province(string? p)
        {
            var s = (p ?? "").Trim().ToUpperInvariant();
            return s switch
            {
                "KZN" or "KWAZULU-NATAL" or "KWAZULU NATAL" => "KwaZulu-Natal",
                "GP" or "GAUTENG" => "Gauteng",
                "WC" or "CPT" or "WESTERN CAPE" => "Western Cape",
                "EC" or "PE" or "EASTERN CAPE" => "Eastern Cape",
                "" => "Unknown",
                _ => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant())
            };
        }
    }

    // ─── 4. Delivered but still "Pending" (536 invoices on delivered trip sheets still say Pending) ─────────────────
    public sealed class DeliveredCleanupWorker : IAiWorker
    {
        public AiWorkerInfo Info { get; } = new("auto.delivered_cleanup", "delivered-cleanup", "Delivered but still Pending: clean-up", "Logistics", "logistics",
            "Sales and Debtors fixing statuses by hand", "536 invoices sit on trip sheets marked Delivered but still say Pending; 6,292 invoices say Pending in total, which hides what really waits.",
            "Each weekday at 05:00, finds invoices still Pending that are on a delivered trip sheet (by link or by invoice number on a stop) and prepares one approval per trip sheet to set them to Delivered with the trip's delivery date. Pure rules, no AI needed.",
            "Prepares", "Weekdays 05:00", null, null);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Daily(now, last, 5, 0);

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var byLink = await db.ImportedInvoices.AsNoTracking()
                .Where(i => i.Status != "Delivered" && i.Status != "Cancelled" && i.TransactionType == "IN" && i.Load != null && i.Load.Status == "Delivered")
                .Select(i => new { i.TransactionNumber, i.CustomerName, LoadId = i.LoadId!.Value, i.Load!.LoadNumber, When = i.Load.ActualDeliveryDate ?? i.Load.ScheduledDeliveryDate }).Distinct().ToListAsync(run.Ct);
            var byStop = await (from i in db.ImportedInvoices.AsNoTracking()
                                join s in db.LoadStops.AsNoTracking() on i.TransactionNumber equals s.InvoiceNumber
                                join l in db.Loads.AsNoTracking() on s.LoadId equals l.Id
                                where i.Status == "Pending" && i.TransactionType == "IN" && l.Status == "Delivered"
                                select new { i.TransactionNumber, i.CustomerName, LoadId = l.Id, l.LoadNumber, When = l.ActualDeliveryDate ?? l.ScheduledDeliveryDate }).Distinct().ToListAsync(run.Ct);
            var loads = byLink.Concat(byStop).GroupBy(x => (x.LoadId, x.LoadNumber)).OrderByDescending(g => g.Count()).Take(100).ToList();
            run.Items = loads.Count;
            foreach (var g in loads)
            {
                var nums = g.Select(x => x.TransactionNumber).Distinct().ToList();
                var when = g.Select(x => x.When).FirstOrDefault(x => x != null);
                await run.ProposeAsync("load:" + g.Key.LoadId, $"Set {nums.Count} invoice(s) on {g.Key.LoadNumber} to Delivered",
                    $"Trip sheet {g.Key.LoadNumber} is Delivered{(when != null ? $" ({when:d MMM yyyy})" : "")} but these invoices still say Pending.",
                    M.Lines(g.GroupBy(x => x.TransactionNumber).Select(x => $"• {x.Key} — {x.First().CustomerName}")), "invoice.mark_delivered",
                    new { invoiceNumbers = nums, deliveredOn = when?.ToString("yyyy-MM-dd") }, 0.9, AiProposalStatus.Pending,
                    new[] { ("Trip sheet", (string?)g.Key.LoadNumber, (string?)$"/logistics/trip-sheets/{g.Key.LoadNumber}") }, $"/logistics/trip-sheets/{g.Key.LoadNumber}");
            }
        }
    }

    // ─── 5. Collections morning list (Peggy, Colene, Sne, Mamo set priorities by hand each morning) ─────────────────
    public sealed class CollectionsWorker : IAiWorker
    {
        public AiWorkerInfo Info { get; } = new("auto.collections", "collections", "Collections morning list with call notes and emails", "Finance", "finance",
            "Peggy, Colene, Sne, Mamo (debtors)", "Blueprints: \"collections priorities set by hand each morning\", \"who promised what lives in memory\". 4,828 age-analysis lines, R 163 m on the books.",
            "Each weekday at 05:00, ranks overdue accounts per company by balance × days over, checks whether a POD backs every overdue invoice and when the customer last paid, then the model writes the call note and a payment-request email. One item per account, top 8 per company.",
            "Prepares", "Weekdays 05:00", M.Night, M.Gemma);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Daily(now, last, 5, 0);

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var snaps = (await db.ArAgingSnapshots.AsNoTracking().ToListAsync(run.Ct)).GroupBy(s => s.Company).Select(g => g.OrderByDescending(s => s.AsOfDate).First()).ToList();
            var day = AiSchedule.SastNow().ToString("yyyy-MM-dd");
            var accounts = new List<(string Company, DateTime AsOf, string Code, string Name, List<Models.Finance.ArAgingItem> Items)>();
            foreach (var s in snaps)
            {
                var items = await db.ArAgingItems.AsNoTracking().Where(i => i.SnapshotId == s.Id && i.DaysOver > 0 && i.Balance > 0 && i.DocumentType == "IN").ToListAsync(run.Ct);
                accounts.AddRange(items.GroupBy(i => (i.CustomerCode, i.CustomerName))
                    .OrderByDescending(g => g.Sum(x => x.Balance) * (decimal)Math.Sqrt(g.Average(x => (double)x.DaysOver)))
                    .Take(8).Select(g => (s.Company, s.AsOfDate, g.Key.CustomerCode, g.Key.CustomerName, g.ToList())));
            }
            run.Items = accounts.Count;
            if (accounts.Count == 0) { run.Note = "no age analysis loaded"; return; }
            await run.WarmAsync();
            var docNums = accounts.SelectMany(a => a.Items.Select(i => i.DocumentNumber)).Distinct().ToList();
            var withPod = (await db.PodDocumentInvoiceLinks.AsNoTracking().Where(l => (l.InvoiceNumber != null && docNums.Contains(l.InvoiceNumber)) || (l.Invoice != null && docNums.Contains(l.Invoice.TransactionNumber)))
                .Select(l => l.InvoiceNumber ?? l.Invoice!.TransactionNumber).ToListAsync(run.Ct)).Select(x => x.ToUpperInvariant()).ToHashSet();
            var codes = accounts.Select(a => a.Code).Distinct().ToList();
            var paid = await db.DebtorPayments.AsNoTracking().Where(p => codes.Contains(p.CustomerNumber)).GroupBy(p => p.CustomerNumber)
                .Select(g => new { g.Key, Last = g.Max(x => x.PaymentDate), Amount = g.OrderByDescending(x => x.PaymentDate).Select(x => x.Amount).FirstOrDefault() }).ToDictionaryAsync(x => x.Key, run.Ct);

            var results = await Task.WhenAll(accounts.Select(async a =>
            {
                var total = a.Items.Sum(i => i.Balance);
                var noPod = a.Items.Where(i => !withPod.Contains(i.DocumentNumber.ToUpperInvariant())).ToList();
                var last = paid.GetValueOrDefault(a.Code);
                var facts = $"Company: {a.Company}. Customer: {a.Name} ({a.Code}). Overdue: {M.Money(total)} on {a.Items.Count} invoice(s), oldest {a.Items.Max(i => i.DaysOver)} days over terms (age analysis of {a.AsOf:d MMM}).\n" +
                            $"Last payment recorded: {(last == null ? "none on file" : $"{M.Money(last.Amount)} on {last.Last:d MMM yyyy}")}.\n" +
                            $"Invoices without a POD on file: {(noPod.Count == 0 ? "none" : string.Join(", ", noPod.Take(10).Select(i => i.DocumentNumber)))}.\n" +
                            "Overdue invoices: " + string.Join("; ", a.Items.OrderByDescending(i => i.DaysOver).Take(12).Select(i => $"{i.DocumentNumber} {M.Money(i.Balance)} {i.DaysOver}d over"));
                var text = await run.AskAsync(
                    "You help a South African debtors clerk. Write: 1) CALL NOTE: three short bullets for the phone call (what to ask, what to send). 2) EMAIL: a short polite payment request with the invoice list. If invoices lack a POD, say the POD must be found before calling about them. No made-up facts.",
                    facts, 700, spread: true);
                return (a, total, noPod, facts, text);
            }));
            foreach (var (a, total, noPod, facts, text) in results)
            {
                await run.ProposeAsync($"{day}:{a.Company}:{a.Code}", $"Call {a.Name}: {M.Money(total)} overdue ({a.Company})",
                    noPod.Count > 0 ? $"{noPod.Count} overdue invoice(s) have no POD on file — find those first." : $"{a.Items.Count} overdue invoice(s), all with PODs.",
                    (text ?? "No AI model answered.") + "\n\n— Facts —\n" + facts, "brief", null, text == null ? 0.4 : 0.8, AiProposalStatus.Pending,
                    new[] { ("Customer code", (string?)a.Code, (string?)null), ("Company", a.Company, null) }, "/finance/debtors");
            }
        }
    }

    // ─── 6. Invoice pack checker (Mamo: Upload scanned pack → Confirm → Save ~40× a session; 1,597 packs FAIL) ───────
    public sealed class PackCheckerWorker : IAiWorker
    {
        public AiWorkerInfo Info { get; } = new("auto.pack_checker", "pack-checker", "Invoice pack checker: what is wrong and how to fix it", "Finance", "finance",
            "Mamo (debtors control)", "Shadow: \"Upload scanned pack\" → Confirm → Save pack ~40× a session. 2,406 of 2,694 packs fail or need review.",
            "Each weekday at 07:00, takes packs that failed validation in the last 14 days and reads Welly's page-by-page check (missing delivery note, not signed, invoice number differs, not in Sage). The model writes the fix list in plain words.",
            "Prepares", "Weekdays 07:00", M.Overseer, M.Gemma);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Daily(now, last, 7, 0);

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var since = DateTime.UtcNow.AddDays(-14);
            var seen = (await db.AiProposals.AsNoTracking().Where(p => p.AutomationKey == Info.Key && p.Status != AiProposalStatus.Expired && p.UpdatedAt > DateTime.UtcNow.AddDays(-14)).Select(p => p.ItemKey).ToListAsync(run.Ct)).ToHashSet();
            var packs = (await db.InvoicePacks.AsNoTracking().Where(p => (p.ValidationStatus == "FAIL" || p.ValidationStatus == "REVIEW") && (p.UpdatedAt ?? p.UploadedAt) > since)
                    .OrderByDescending(p => p.Id).Take(200).ToListAsync(run.Ct))
                .Where(p => !seen.Contains("pack:" + p.Id)).Take(30).ToList();
            run.Items = packs.Count;
            if (packs.Count == 0) { run.Note = "no new failing packs"; return; }
            await run.WarmAsync();
            var results = await Task.WhenAll(packs.Select(async p =>
            {
                var issues = Issues(p);
                var text = await run.AskAsync("You help a debtors controller fix invoice packs (tax invoice + signed delivery note + order). Turn the findings into a short numbered fix list: what to find or upload and where it comes from. A part delivery is real (never tell them to change the marking): it means following up the undelivered items. No made-up facts.",
                    $"Pack {p.PackNumber} for invoice {p.InvoiceNumber}, {p.CustomerName} ({p.Company}), {(p.InvoiceTotal.HasValue ? M.Money(p.InvoiceTotal.Value) : "")}.\nFindings:\n{M.Lines(issues.Select(i => "- " + i))}", 300, spread: true);
                return (p, issues, text);
            }));
            foreach (var (p, issues, text) in results)
                await run.ProposeAsync("pack:" + p.Id, $"Fix pack {p.InvoiceNumber} ({p.CustomerName}): {issues.FirstOrDefault()}", string.Join("; ", issues.Take(4)),
                    text ?? M.Lines(issues.Select(i => "• " + i)), "none", null, 0.7, AiProposalStatus.Pending,
                    new[] { ("Pack", (string?)p.PackNumber, (string?)null), ("Status", p.ValidationStatus, null) }, "/finance/debtors");
        }

        private static List<string> Issues(Models.Finance.InvoicePack p)
        {
            var list = new List<string>();
            try
            {
                if (JsonNode.Parse(p.ValidationJson ?? "{}") is JsonObject v)
                {
                    foreach (var rule in (v["rules"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(x => x["pass"]?.ToString() == "false"))
                        list.Add($"{rule["title"]}: {rule["detail"]}");
                    foreach (var w in (v["warnings"] as JsonArray ?? new JsonArray())) if (w != null) list.Add(w is JsonObject wo ? (wo["detail"] ?? wo["title"])?.ToString() ?? "" : w.ToString());
                }
            }
            catch { }
            if (!p.HasTaxInvoice) list.Add("No tax invoice page");
            if (!p.HasDeliveryNote) list.Add("No delivery note page");
            if (p.InSage == false) list.Add("Invoice not found in Sage");
            try
            {
                if (JsonNode.Parse(p.ValidationJson ?? "{}") is JsonObject o && o["pages"] is JsonArray pages)
                {
                    foreach (var pg in pages.OfType<JsonObject>())
                    {
                        var type = pg["type"]?.ToString();
                        var page = pg["page"]?.ToString();
                        if (type == "DN" && pg["signed"]?.ToString() == "false") list.Add($"Delivery note (page {page}) not signed");
                        var inv = pg["invoiceNumber"]?.ToString();
                        if (!string.IsNullOrEmpty(inv) && !string.Equals(inv, p.InvoiceNumber, StringComparison.OrdinalIgnoreCase)) list.Add($"Page {page} ({type}) shows {inv}, not {p.InvoiceNumber}");
                        if (pg["partDelivery"]?.ToString() == "true") list.Add($"Page {page} is a part delivery: check what was not delivered (back order or credit note) before the pack is complete");
                        if (pg["amended"]?.ToString() == "true") list.Add($"Page {page} amended");
                        if (pg["officialOrder"]?["orderNumber"]?["confidence"]?.ToString() == "0") list.Add($"Official order (page {page}): order number not found next to its label");
                    }
                }
            }
            catch { }
            list = list.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            if (list.Count == 0) list.Add($"Validation says {p.ValidationStatus} without a clear reason");
            return list.Distinct().ToList();
        }
    }

    // ─── 7. Reorder & transfer watch (Trishen: item search 33×, transfer, receive) ─────────────────────────────────
    public sealed class ReorderWatchWorker : IAiWorker
    {
        public AiWorkerInfo Info { get; } = new("auto.reorder_watch", "reorder-watch", "Reorder & transfer watch", "Stock", "stock_management",
            "Trishen (stock controller)", "Shadow: item search 33×, Adjust with reason, Transfer, Receive; asked Welly 13×.",
            "Each weekday at 06:30, finds stock below its reorder level and checks whether another warehouse holds more than it needs (transfer) or it must be bought. The model writes the recommendation.",
            "Prepares", "Weekdays 06:30", M.Gemma, M.Overseer);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Daily(now, last, 6, 30);

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var low = await db.WarehouseInventory.AsNoTracking().Where(w => w.ReorderLevel > 0 && w.QuantityOnHand < w.ReorderLevel)
                .Select(w => new { w.Id, w.CommodityId, w.WarehouseId, w.QuantityOnHand, w.ReorderLevel, w.MaximumLevel, Item = w.Commodity!.Name, Code = w.Commodity.Code, Wh = w.Warehouse!.Name })
                .Take(40).ToListAsync(run.Ct);
            run.Items = low.Count;
            if (low.Count == 0) { run.Note = "nothing below reorder level (set reorder levels on stock items to use this)"; return; }
            var ids = low.Select(l => l.CommodityId).Distinct().ToList();
            var elsewhere = await db.WarehouseInventory.AsNoTracking().Where(w => ids.Contains(w.CommodityId) && w.QuantityOnHand > w.ReorderLevel)
                .Select(w => new { w.CommodityId, w.WarehouseId, Spare = w.QuantityOnHand - w.ReorderLevel, Wh = w.Warehouse!.Name }).ToListAsync(run.Ct);
            await run.WarmAsync();
            var day = AiSchedule.SastNow().ToString("yyyy-MM-dd");
            var results = await Task.WhenAll(low.Select(async l =>
            {
                var spare = elsewhere.Where(e => e.CommodityId == l.CommodityId && e.WarehouseId != l.WarehouseId).OrderByDescending(e => e.Spare).ToList();
                var need = (l.MaximumLevel > 0 ? l.MaximumLevel : l.ReorderLevel * 2) - l.QuantityOnHand;
                var facts = $"{l.Item} ({l.Code}) at {l.Wh}: {l.QuantityOnHand:0} on hand, reorder level {l.ReorderLevel:0}, top-up needed about {need:0}. Spare elsewhere: {(spare.Count == 0 ? "none" : string.Join(", ", spare.Select(s => $"{s.Wh} {s.Spare:0}")))}.";
                var text = await run.AskAsync("You help a stock controller. In two short sentences: transfer (from where, how many) or buy (how many), and why.", facts, 150, spread: true);
                return (l, facts, text, transfer: spare.Count > 0);
            }));
            foreach (var (l, facts, text, transfer) in results)
                await run.ProposeAsync($"{day}:inv:{l.Id}", $"{(transfer ? "Transfer" : "Reorder")} {l.Item} for {l.Wh} ({l.QuantityOnHand:0} left, reorder at {l.ReorderLevel:0})",
                    text ?? facts, facts, "brief", null, 0.7, AiProposalStatus.Pending, null, "/stock-management");
        }
    }

    // ─── 8. Your day from Welly (every person with a blueprint, run across several models at once) ───────────────
    public sealed class MorningBriefWorker : IAiWorker
    {
        public AiWorkerInfo Info { get; } = new("auto.morning_brief", "morning-brief", "Your day from Welly: a brief for each person", "All", "dashboard",
            "Everyone with a blueprint (Peggy, Colene, Mamo, Sne, Mbali, Nduduzo, Joulene…)", "Blueprints list each person's purpose, KPIs and pain points; nobody measures them daily.",
            "Each weekday at 05:30, for every person with a blueprint: measures their work from the database (unlinked PODs in their regions, overdue debtors for their companies, failing packs, open flow tasks, Welly items waiting) and the model writes the three things to do first. Runs one person per model at a time, spread over the primary and fallback models.",
            "Briefs", "Weekdays 05:30", M.Night, M.Debs);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Daily(now, last, 5, 30);

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var people = await db.FlowDefinitions.AsNoTracking().Where(f => f.OwnerUserId != null && f.BlueprintJson != null)
                .Select(f => new { f.Id, UserId = f.OwnerUserId!.Value, f.OwnerName, f.BlueprintJson }).ToListAsync(run.Ct);
            run.Items = people.Count;
            if (people.Count == 0) { run.Note = "no person blueprints"; return; }
            await run.WarmAsync();

            // Shared numbers, measured once.
            var unlinked = await db.PodDocuments.AsNoTracking().Where(p => p.LoadId == null && p.InvoiceId == null && !db.PodDocumentInvoiceLinks.Any(l => l.PodDocumentId == p.Id))
                .GroupBy(p => p.Region).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key ?? "", x => x.N, run.Ct);
            var snaps = (await db.ArAgingSnapshots.AsNoTracking().ToListAsync(run.Ct)).GroupBy(s => s.Company).Select(g => g.OrderByDescending(s => s.AsOfDate).First()).ToList();
            var overdue = new Dictionary<string, (decimal Amount, int Accounts)>();
            foreach (var s in snaps)
            {
                var it = await db.ArAgingItems.AsNoTracking().Where(i => i.SnapshotId == s.Id && i.DaysOver > 60 && i.Balance > 0).Select(i => new { i.CustomerCode, i.Balance }).ToListAsync(run.Ct);
                overdue[s.Company] = (it.Sum(i => i.Balance), it.Select(i => i.CustomerCode).Distinct().Count());
            }
            var packsFailing = await db.InvoicePacks.AsNoTracking().CountAsync(p => p.ValidationStatus == "FAIL" && p.UploadedAt > DateTime.UtcNow.AddDays(-30), run.Ct);
            var ids = people.Select(p => p.UserId).ToList();
            var openTasks = await db.FlowTasks.AsNoTracking().Where(t => t.AssignedToUserId != null && ids.Contains(t.AssignedToUserId.Value) && (t.Status == "open" || t.Status == "pending"))
                .GroupBy(t => t.AssignedToUserId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, run.Ct);
            var waitingFinance = await db.AiProposals.AsNoTracking().CountAsync(p => p.Status == AiProposalStatus.Pending && p.Module == "finance", run.Ct);
            var day = AiSchedule.SastNow().ToString("yyyy-MM-dd");

            var results = await Task.WhenAll(people.Select(async p =>
            {
                var bp = p.BlueprintJson!.Length > 2500 ? p.BlueprintJson[..2500] : p.BlueprintJson;
                var text = bp.ToUpperInvariant();
                var facts = new List<string>();
                foreach (var (region, n) in unlinked.Where(u => u.Value > 0 && (text.Contains(u.Key) || (u.Key == "KZN" && text.Contains("KWAZULU")) || (u.Key == "CPT" && text.Contains("CAPE")))))
                    facts.Add($"{n} POD(s) in {region} not linked to an invoice yet");
                foreach (var (company, o) in overdue.Where(o => text.Contains(o.Key.ToUpperInvariant().Split(' ')[0])))
                    facts.Add($"{company}: {M.Money(o.Amount)} more than 60 days over terms across {o.Accounts} account(s)");
                if (text.Contains("PACK")) facts.Add($"{packsFailing} invoice pack(s) failed validation in the last 30 days");
                facts.Add($"{openTasks.GetValueOrDefault(p.UserId)} open flow task(s) assigned to {p.OwnerName}");
                if (text.Contains("DEBTOR") || text.Contains("POD")) facts.Add($"{waitingFinance} Finance item(s) prepared by Welly wait for approval");
                var reply = await run.AskAsync(
                    "You are Welly, the company's assistant. Write a short morning brief for one person: a greeting by first name, then exactly three numbered things to do first today, each tied to a number below and to their KPIs. Plain words, under 120 words, no invented numbers.",
                    $"Person: {p.OwnerName}\nTheir blueprint (purpose, KPIs, pain points):\n{bp}\n\nToday's numbers:\n{M.Lines(facts.Select(f => "- " + f))}", 400, spread: true);
                return (p, facts, reply);
            }));
            foreach (var (p, facts, reply) in results)
                await run.ProposeAsync($"{day}:user:{p.UserId}", $"Your day, {p.OwnerName?.Split(' ')[0]}", AiWorkerRun.Clip(facts.FirstOrDefault(), 300),
                    (reply ?? "No AI model answered this morning.") + "\n\n— Numbers —\n" + M.Lines(facts.Select(f => "• " + f)), "brief", null, reply == null ? 0.4 : 0.8,
                    AiProposalStatus.Pending, null, "/dashboard", assignedUserId: p.UserId);
        }
    }

    // ─── 9. Shadow → Welly routines (19 tasks Shadow judged repeatable; none made into a routine yet) ──────────────
    public sealed class ShadowRoutinesWorker : IAiWorker
    {
        public AiWorkerInfo Info { get; } = new("auto.shadow_routines", "shadow-routines", "Shadow → Welly routines: turn what people repeat into routines Welly runs", "All", "admin",
            "Anyone Shadow watched", "Shadow recorded 3,223 clicks from 17 people and judged 19 tasks repeatable (plus repeats merged under them); none has been made into a Welly routine yet.",
            "Each night at 01:00, ranks the tasks Shadow judged repeatable by how often people did them, and the model names each one, explains what Welly would do and the time it saves. Approve and it becomes a shared recorded task: anyone with the module presses Run and Welly clicks through it for them.",
            "Prepares", "Daily 01:00", M.Night, M.Gemma);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Daily(now, last, 1, 0, weekdaysOnly: false);

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var segs = await db.ShadowSegments.AsNoTracking().Where(s => s.RecordedTaskId == null && s.WellyJson != null && (s.Status == "suggested" || s.Status == "merged" || s.Status == "new" || s.Status == "kept"))
                .Select(s => new { s.Id, s.UserName, s.Title, s.Module, s.StepCount, s.StartedAt, s.Status, s.StepsJson, s.WellyJson }).ToListAsync(run.Ct);
            JsonObject? W(string? j) { try { return JsonNode.Parse(j ?? "") as JsonObject; } catch { return null; } }
            var parsed = segs.Select(s => (s, w: W(s.WellyJson))).Where(x => x.w != null).ToList();
            var leaders = parsed.Where(x => x.s.Status is "suggested" or "kept").OrderByDescending(x => x.s.StepCount).ToList();
            static string Norm(string? label) => Regex.Replace(label ?? "", @"[\d""“”]+", "").Trim().ToLowerInvariant();
            HashSet<string> Labels(string json) =>
                (JsonNode.Parse(json) as JsonArray ?? new JsonArray()).Select(x => Norm(x?["label"]?.ToString()))
                    .Where(x => x.Length > 2 && !x.StartsWith("open ")).ToHashSet();
            static double Jaccard(HashSet<string> a, HashSet<string> b) => a.Count + b.Count == 0 ? 0 : (double)a.Intersect(b).Count() / a.Union(b).Count();

            // One routine per kind of work: the same person doing much the same clicks is one routine, not several.
            var clusters = new List<Cluster>();
            foreach (var l in leaders)
            {
                var labels = Labels(l.s.StepsJson);
                var name = l.w!["taskName"]?.ToString() ?? l.s.Title;
                var hit = clusters.FindIndex(c => (c.People.Contains(l.s.UserName) && Jaccard(c.Labels, labels) >= 0.35)
                                                  || (c.Module == l.s.Module && Jaccard(c.Labels, labels) >= 0.6)
                                                  || string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
                if (hit >= 0) { clusters[hit].Members.Add(l.s.Id); clusters[hit].People.Add(l.s.UserName); clusters[hit].Labels.UnionWith(labels); continue; }
                clusters.Add(new Cluster(l.s.Id, l.s.Module, l.s.StepCount, l.s.StepsJson, l.w!, labels, new List<long> { l.s.Id }, new HashSet<string?> { l.s.UserName }, name));
            }
            foreach (var c in clusters)
                foreach (var x in parsed.Where(x => !c.Members.Contains(x.s.Id) && c.Members.Any(id => x.s.WellyJson!.Contains("\"duplicateOf\":" + id))))
                { c.Members.Add(x.s.Id); c.People.Add(x.s.UserName); }

            // How often people really did it: Shadow's click counts for the routine's own buttons (not just recorded sessions).
            var users = clusters.SelectMany(c => c.People).Where(u => u != null).Select(u => u!).Distinct().ToList();
            var clicks = await db.ShadowEvents.AsNoTracking().Where(e => e.UserName != null && users.Contains(e.UserName) && e.Label != null)
                .GroupBy(e => new { e.UserName, e.Label }).Select(g => new { g.Key.UserName, g.Key.Label, N = g.Count() }).ToListAsync(run.Ct);
            int TimesDone(Cluster c)
            {
                var counts = clicks.Where(k => c.People.Contains(k.UserName) && c.Labels.Contains(Norm(k.Label)))
                    .GroupBy(k => Norm(k.Label)).Select(g => g.Sum(x => x.N)).OrderBy(n => n).ToList();
                var median = counts.Count == 0 ? 0 : counts[counts.Count / 2];
                return Math.Max(c.Members.Count, median);
            }
            var groups = clusters.Select(c => (c, times: TimesDone(c))).OrderByDescending(x => x.times).Take(15).ToList();
            run.Items = groups.Count;
            if (groups.Count == 0) { run.Note = "Shadow has no repeatable tasks waiting"; return; }
            await run.WarmAsync();
            var results = await Task.WhenAll(groups.Select(async g =>
            {
                var steps = (JsonNode.Parse(g.c.StepsJson) as JsonArray ?? new JsonArray()).Take(40).Select(x => x?["label"]?.ToString()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToList();
                var people = g.c.People.Where(n => n != null).Select(n => n!).ToList();
                var reply = AiWorkerRun.Json(await run.AskAsync(
                    "You turn a recorded sequence of clicks into a routine an assistant can replay for staff. Name the WORK, never the person (no people's names in name or description). " +
                    "Reply JSON only: {\"name\":\"short verb-first name, e.g. Upload a batch of PODs\",\"description\":\"one sentence: what it does and which team uses it\",\"minutesSaved\":3,\"worthIt\":true,\"why\":\"one sentence\"}. worthIt is false for pure browsing or looking around.",
                    $"Shadow's name: {g.c.Name}\nModule: {g.c.Module}\nDone about {g.times}× (Shadow click counts) by {people.Count} person(s)\nShadow's note: {g.c.W["description"]} {g.c.W["reason"]}\nSteps:\n{M.Lines(steps.Select((x, i) => $"{i + 1}. {x}"))}", 300, spread: true)) as JsonObject;
                var money = string.Equals(g.c.Module, "finance", StringComparison.OrdinalIgnoreCase) && steps.Any(x => Regex.IsMatch(x, @"\b(pay|payment|payments|pop|proof of payment|release payment)\b", RegexOptions.IgnoreCase));
                return (g, people, reply, money);
            }));
            var produced = new HashSet<string>();
            foreach (var (g, people, reply, money) in results)
            {
                var worth = reply?["worthIt"] is JsonValue wv && wv.TryGetValue<bool>(out var b) ? b : true;
                var name = reply?["name"]?.ToString() ?? g.c.Name;
                var mins = reply?["minutesSaved"] is JsonValue mv && mv.TryGetValue<double>(out var m) ? m : 0;
                var key = "seg:" + g.c.LeadId;
                produced.Add(key);
                await run.ProposeAsync(key, $"Make a Welly routine: {name}",
                    $"Done about {g.times}× by {string.Join(", ", people)}" + (mins > 0 ? $"; about {mins:0} min saved each time" : "") + (g.c.Members.Count > 1 ? $"; {g.c.Members.Count} recordings merged" : "") +
                    (money ? " — touches payments: Welly walks the person through it, they still confirm each step" : "") + (worth ? "" : " — the model thinks this is mostly browsing"),
                    $"{reply?["description"]}\n\n{reply?["why"]}".Trim(), "shadow.make_task",
                    new { segmentId = g.c.LeadId, title = name, description = reply?["description"]?.ToString() }, worth ? (money ? 0.6 : 0.8) : 0.35,
                    worth ? AiProposalStatus.Pending : AiProposalStatus.Noted,
                    new[] { ("Module", (string?)g.c.Module, (string?)null), ("Steps", g.c.StepCount.ToString(), null), ("Recordings", g.c.Members.Count.ToString(), null) }, "/settings");
            }
            // Earlier suggestions now folded into a bigger routine are withdrawn.
            foreach (var old in await db.AiProposals.Where(p => p.AutomationKey == Info.Key && p.Status == AiProposalStatus.Pending).ToListAsync(run.Ct))
                if (!produced.Contains(old.ItemKey)) { old.Status = AiProposalStatus.Expired; old.UpdatedAt = DateTime.UtcNow; old.ResultMessage = "Merged into another routine."; }
        }

        private sealed record Cluster(long LeadId, string? Module, int StepCount, string StepsJson, JsonObject W, HashSet<string> Labels, List<long> Members, HashSet<string?> People, string Name);
    }
}
