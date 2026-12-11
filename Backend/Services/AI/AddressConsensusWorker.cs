using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.AI;
using ProjectTracker.API.Models.Logistics;
using ProjectTracker.API.Services.Google;

namespace ProjectTracker.API.Services.AI
{
    /// <summary>
    /// Night worker (03:00, at most 60 minutes): learns each client's real delivery address from past trip sheets.
    ///
    /// 1. Rules: every delivered trip-sheet stop is linked to a client (invoice customer name/code first, then the stop's
    ///    company name). A client's stops are grouped by GPS (150 m) or, without GPS, by the written address. The address
    ///    must come back on at least 2 different trip sheets and hold 60%+ of that client's deliveries.
    /// 2. Google geocodes that address: it must be a precise point, near where the trucks actually stopped, in the same province.
    /// 3. Two AIs work side by side, one province each (Claude and Gemini lanes; never the same province at once). The lane's
    ///    AI checks the address belongs to this client; a risky change also gets a second opinion from the other AI.
    /// 4. A confidence score from all of that decides: very sure and nothing a person verified is overwritten → Welly saves and
    ///    verifies it; fairly sure → waits in the Welly inbox; otherwise noted only. A person-verified address is never
    ///    changed without approval.
    /// </summary>
    public sealed class AddressConsensusWorker : IAiWorker
    {
        public AiWorkerInfo Info { get; } = new("auto.address_consensus", "address-consensus", "Client addresses from past trip sheets (night, 2 AIs)", "Logistics", "logistics",
            "Logistics controllers on Admin › Client Locations (correct + verify)",
            "2,317 clients, only 65 verified. 2,480 delivered trip-sheet stops since Feb, 96% with GPS: the same client delivered to the same place on several trip sheets is strong proof of the right address.",
            "Every night at 03:00 for up to 60 minutes. Finds the address each client was delivered to on several past trip sheets, checks it with Google (precise, near where the trucks stopped, same province), looks the client up on Google Maps there, and has two AI lanes (Claude and Gemini, one province each; Claude stands in when Gemini is unavailable) confirm it belongs to the client. Very sure: adds or corrects the client's address and verifies it. Fairly sure, or it would replace an address a person verified: waits for approval in the Welly inbox. Every decision carries a confidence score and the evidence.",
            "Does it + prepares", "Daily 03:00 (60 min)", AiInsightCatalog.Claude, AiInsightCatalog.Gemma);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Daily(now, last, 3, 0, weekdaysOnly: false);

        // ── Tunables ─────────────────────────────────────────────────────────────
        private const double ClusterMeters = 150, SameAsCurrentMeters = 200, GooglePreciseMeters = 500, GoogleNearMeters = 2000;
        private const int MinTrips = 2;
        private const double MinShare = 0.6, AutoApply = 0.85, NeedsApproval = 0.6;
        private static readonly TimeSpan Budget = TimeSpan.FromMinutes(60), StopStarting = TimeSpan.FromMinutes(55);
        public const string GeminiModelSetting = "AiWorkers.address-consensus.GeminiModel";
        /// <summary>"true": nothing is saved; what Welly would save waits in the inbox instead (to check the worker on real data).</summary>
        public const string DryRunSetting = "AiWorkers.address-consensus.DryRun";

        // ── Data shapes ──────────────────────────────────────────────────────────
        private sealed record Client(int Id, string Name, string? Code, string? Address, string? City, string? Province, string? Postal, double? Lat, double? Lng, bool Verified, string? VerifiedBy);
        private sealed record Stop(int LoadId, string LoadNumber, string Address, string? City, string? Province, string? Postal, double? Lat, double? Lng, DateTime When, string Link, string? Invoice, string? CompanyName);
        private sealed class Group { public List<Stop> Stops = new(); public double? Lat, Lng; public string Key = ""; public int Trips => Stops.Select(s => s.LoadId).Distinct().Count(); }
        private sealed record Judge(string Model, bool SameBusiness, string Decision, string? Address, double Confidence, string Why);
        private sealed record Plan(Client C, string Province, string Case, Group Top, int TotalTrips, double Share, string Address, string? City, string? Prov, string? Postal,
            double? Lat, double? Lng, string? PlaceId, GeocodingService.GeocodingResult? Google, double? GoogleMeters, Judge? First, Judge? Second, double Score, List<string> Reasons,
            string? PlaceNote = null, bool PlaceAgrees = false);

        public async Task RunAsync(AiWorkerRun run)
        {
            var started = DateTime.UtcNow;
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(run.Ct);
            budget.CancelAfter(Budget);
            var db = run.Db;

            // ── 1. Load everything once (the DbContext is not thread-safe; the lanes only read these lists) ──
            var clients = await db.LogisticsCustomers.AsNoTracking().Where(c => c.Status != "Deleted")
                .Select(c => new Client(c.Id, c.Name, c.CustomerCode, c.DeliveryAddress ?? c.Address ?? c.PhysicalAddress, c.DeliveryCity ?? c.City, c.DeliveryProvince ?? c.Province,
                    c.DeliveryPostalCode ?? c.PostalCode, c.Latitude, c.Longitude, c.AddressVerified == true, c.AddressVerifiedBy))
                .ToListAsync(run.Ct);
            var rawStops = await (from s in db.LoadStops.AsNoTracking()
                                  join l in db.Loads.AsNoTracking() on s.LoadId equals l.Id
                                  where s.StopType == "Delivery" && s.Address != null && s.Address != "" && l.Status != "Cancelled"
                                  select new { s.LoadId, l.LoadNumber, s.Address, s.City, s.Province, s.PostalCode, s.Latitude, s.Longitude, When = s.ActualArrival ?? s.CreatedAt, s.InvoiceNumber, s.CompanyName })
                                 .ToListAsync(run.Ct);
            var invNumbers = rawStops.Where(s => !string.IsNullOrWhiteSpace(s.InvoiceNumber)).Select(s => s.InvoiceNumber!).Distinct().ToList();
            var invoices = new Dictionary<string, (string? Num, string? Name)>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in invNumbers.Chunk(1500))
                foreach (var i in await db.ImportedInvoices.AsNoTracking().Where(i => chunk.Contains(i.TransactionNumber)).Select(i => new { i.TransactionNumber, i.CustomerNumber, i.CustomerName }).ToListAsync(run.Ct))
                    invoices.TryAdd(i.TransactionNumber, (i.CustomerNumber, i.CustomerName));

            // ── 2. Link stops to clients ──
            var byName = clients.GroupBy(c => NormName(c.Name)).Where(g => g.Key.Length > 0).ToDictionary(g => g.Key, g => g.ToList());
            var byCode = clients.Where(c => !string.IsNullOrWhiteSpace(c.Code)).GroupBy(c => c.Code!.Trim().ToUpperInvariant()).ToDictionary(g => g.Key, g => g.ToList());
            var prefixIndex = byName.Where(kv => kv.Key.Length >= 8 && kv.Value.Count == 1).Select(kv => (kv.Key, kv.Value[0])).OrderByDescending(x => x.Key.Length).ToList();
            Client? One(List<Client>? l) => l is { Count: 1 } ? l[0] : null;
            var stopsByClient = new Dictionary<int, List<Stop>>();
            foreach (var s in rawStops)
            {
                Client? c = null; string link = "";
                if (s.InvoiceNumber != null && invoices.TryGetValue(s.InvoiceNumber, out var inv))
                {
                    if (inv.Name != null && One(byName.GetValueOrDefault(NormName(inv.Name))) is { } a) { c = a; link = "invoice"; }
                    else if (inv.Num != null && One(byCode.GetValueOrDefault(inv.Num.Trim().ToUpperInvariant())) is { } b) { c = b; link = "invoice"; }
                }
                if (c == null && s.CompanyName != null)
                {
                    var n = NormName(s.CompanyName);
                    if (One(byName.GetValueOrDefault(n)) is { } a) { c = a; link = "name"; }
                    else
                    {
                        var hits = prefixIndex.Where(p => n.StartsWith(p.Key + " ") || n == p.Key).Take(2).ToList();
                        if (hits.Count == 1) { c = hits[0].Item2; link = "prefix"; }
                    }
                }
                if (c == null) continue;
                if (!stopsByClient.TryGetValue(c.Id, out var list)) stopsByClient[c.Id] = list = new();
                list.Add(new Stop(s.LoadId, s.LoadNumber, s.Address.Trim(), s.City, s.Province, s.PostalCode, (double?)s.Latitude, (double?)s.Longitude, s.When, link, s.InvoiceNumber, s.CompanyName));
            }

            // Only clients delivered to on 2+ trip sheets, and not looked at in the last 14 days (unless new trips came in).
            var recent = await db.AiProposals.AsNoTracking().Where(p => p.AutomationKey == Info.Key && p.Status != AiProposalStatus.Expired && p.UpdatedAt > DateTime.UtcNow.AddDays(-14))
                .Select(p => new { p.ItemKey, p.UpdatedAt }).ToListAsync(run.Ct);
            var recentAt = recent.GroupBy(p => p.ItemKey).ToDictionary(g => g.Key, g => g.Max(x => x.UpdatedAt));
            var clientById = clients.ToDictionary(c => c.Id);
            var work = stopsByClient
                .Where(kv => kv.Value.Select(s => s.LoadId).Distinct().Count() >= MinTrips)
                .Where(kv => !recentAt.TryGetValue("client:" + kv.Key, out var at) || kv.Value.Max(s => s.When) > at)
                .Select(kv => (C: clientById[kv.Key], Stops: kv.Value, Prov: ProvinceOf(clientById[kv.Key], kv.Value)))
                .ToList();
            run.Note = $"{stopsByClient.Count} clients found on trip sheets, {work.Count} with 2+ trip sheets to check";
            if (work.Count == 0) return;

            // ── 3. Two lanes, one province each at a time; the biggest provinces first so both finish together ──
            var provinces = new ConcurrentQueue<IGrouping<string, (Client C, List<Stop> Stops, string Prov)>>(
                work.GroupBy(w => w.Prov).OrderByDescending(g => g.Count()));
            var models = await db.AiModels.AsNoTracking().Where(m => m.IsEnabled).ToListAsync(run.Ct);
            var claude = models.FirstOrDefault(m => m.Name == AiInsightCatalog.Claude);
            var gemini = new GeminiClient(run.Services, await db.SystemSettings.AsNoTracking().Where(s => s.Key == GeminiModelSetting).Select(s => s.Value).FirstOrDefaultAsync(run.Ct));
            await run.WarmAsync();
            var geo = run.Services.GetRequiredService<GeocodingService>();
            var places = new PlacesClient(run.Services);
            var dbLock = new SemaphoreSlim(1, 1);
            var dry = string.Equals(await db.SystemSettings.AsNoTracking().Where(s => s.Key == DryRunSetting).Select(s => s.Value).FirstOrDefaultAsync(run.Ct), "true", StringComparison.OrdinalIgnoreCase);
            var gemma = models.FirstOrDefault(m => m.Name == AiInsightCatalog.Gemma);
            // Claude lane and Gemini lane. Without a working Gemini key both lanes run on Claude, and Google Maps (Places) is the independent second check.
            var lanes = new List<Lane>
            {
                new("Claude lane", (s, p, t) => AskModelAsync(run, claude, gemma, s, p, t)),
                new("Gemini lane", async (s, p, t) => (gemini.Available ? await gemini.AskAsync(run, s, p, t) : null) ?? await AskModelAsync(run, claude, gemma, s, p, t)),
            };
            var done = new ConcurrentDictionary<string, int>();
            var timedOut = 0;

            async Task LaneLoop(Lane lane, Lane other)
            {
                while (provinces.TryDequeue(out var prov))
                {
                    lane.Provinces.Add(prov.Key);
                    foreach (var item in prov.OrderByDescending(x => x.Stops.Select(s => s.LoadId).Distinct().Count()))
                    {
                        if (DateTime.UtcNow - started > StopStarting || budget.IsCancellationRequested) { Interlocked.Increment(ref timedOut); continue; }
                        Interlocked.Increment(ref run.Items);
                        try
                        {
                            var plan = await PlanAsync(run, item.C, item.Stops, prov.Key, geo, lane, other, gemini.Working, places, budget.Token);
                            await dbLock.WaitAsync(run.Ct);
                            try { var outcome = await RecordAsync(run, plan, lane, dry); done.AddOrUpdate(outcome, 1, (_, n) => n + 1); }
                            finally { dbLock.Release(); }
                        }
                        catch (OperationCanceledException) when (budget.IsCancellationRequested && !run.Ct.IsCancellationRequested) { Interlocked.Increment(ref timedOut); }
                        catch (Exception ex)
                        {
                            run.Log.LogWarning(ex, "Address consensus: client {Id} failed", item.C.Id);
                            Interlocked.Increment(ref run.Failed);
                        }
                    }
                }
            }
            await Task.WhenAll(LaneLoop(lanes[0], lanes[1]), LaneLoop(lanes[1], lanes[0]));
            await db.SaveChangesAsync(run.Ct);
            run.Note = $"{string.Join(", ", done.OrderByDescending(x => x.Value).Select(x => $"{x.Value} {x.Key}"))}" +
                       $"; {lanes[0].Name}: {string.Join("/", lanes[0].Provinces)}; {lanes[1].Name}: {string.Join("/", lanes[1].Provinces)}" +
                       (gemini.LastError != null ? $"; {gemini.LastError} (Gemma stood in)" : "") + (dry ? "; DRY RUN, nothing saved" : "") + (timedOut > 0 ? $"; {timedOut} left for tomorrow (60-minute limit)" : "");
        }

        private sealed class Lane
        {
            public Lane(string name, Func<string, string, CancellationToken, Task<(string? Text, string Model)>> ask) { Name = name; Ask = ask; }
            public string Name { get; }
            public Func<string, string, CancellationToken, Task<(string? Text, string Model)>> Ask { get; }
            public ConcurrentBag<string> Provinces { get; } = new();
        }

        // ── Per client: rules → Google → lane AI → (second AI) → score ──
        private async Task<Plan> PlanAsync(AiWorkerRun run, Client c, List<Stop> stops, string province, GeocodingService geo, Lane lane, Lane other, bool twoAis, PlacesClient places, CancellationToken ct)
        {
            var reasons = new List<string>();
            var groups = Cluster(stops);
            var totalTrips = stops.Select(s => s.LoadId).Distinct().Count();
            var top = groups[0];
            var share = (double)top.Trips / totalTrips;
            var rep = Representative(top);

            // Rules first: enough trips, a clear winner, a real delivery point.
            if (top.Trips < MinTrips)
                return Skip("not on 2 trip sheets at the same place", $"Delivered to {groups.Count} different places, none twice.");
            if (share < MinShare || (groups.Count > 1 && groups[1].Trips * 2 > top.Trips))
                return Skip("several delivery places", $"Delivered to {groups.Count} places; the most used has {top.Trips} of {totalTrips} trip sheets. May be a client with more than one site: check by hand.");
            if (IsVague(rep.Address, rep.City, rep.Province, rep.Postal))
                return Skip("only a town on the trip sheets", $"Trip sheets only say \"{rep.Address}\": not a delivery point.");

            var curLat = c.Lat; var curLng = c.Lng;
            double? curDist = curLat != null && curLng != null && top.Lat != null && top.Lng != null ? Meters(curLat.Value, curLng.Value, top.Lat.Value, top.Lng.Value) : null;
            var hasCurrent = !string.IsNullOrWhiteSpace(c.Address) && !IsVague(c.Address!, c.City, c.Province, c.Postal);
            var sameText = hasCurrent && (Norm(c.Address!) == Norm(rep.Address) || Norm(c.Address!).Contains(Norm(rep.Address)) || Norm(rep.Address).Contains(Norm(c.Address!)));
            var same = hasCurrent && (curDist is <= SameAsCurrentMeters || (curDist == null && sameText));
            var kase = !hasCurrent ? "add" : same ? (c.Verified ? "ok" : "verify") : c.Verified ? "replace_verified" : "edit";
            if (kase == "ok") return new Plan(c, province, "ok", top, totalTrips, share, c.Address!, c.City, c.Province, c.Postal, c.Lat, c.Lng, null, null, null, null, null, 1, new() { "already verified and matches the trip sheets" });

            // Score from the trip sheets.
            double score = top.Trips switch { 2 => 0.45, 3 => 0.55, 4 => 0.62, < 8 => 0.68, _ => 0.72 };
            reasons.Add($"{top.Trips} trip sheets ({top.Trips * 100 / totalTrips}% of this client's deliveries) went here");
            score += Math.Min(0.1, (share - MinShare) * 0.25);
            var invShare = (double)top.Stops.Count(s => s.Link == "invoice") / top.Stops.Count;
            if (invShare >= 0.5) { score += 0.06; reasons.Add("linked by invoice"); }
            else if (top.Stops.All(s => s.Link == "prefix")) { score -= 0.12; reasons.Add("linked only by a similar name"); }
            var last = top.Stops.Max(s => s.When);
            if (last > DateTime.UtcNow.AddDays(-120)) score += 0.03; else if (last < DateTime.UtcNow.AddDays(-270)) { score -= 0.08; reasons.Add("last delivered there over 9 months ago"); }
            var gpsTrips = top.Stops.Where(s => s.Lat != null).Select(s => s.LoadId).Distinct().Count();
            if (gpsTrips >= 2) score += 0.03; else if (gpsTrips == 0) { score -= 0.05; reasons.Add("no map pin on those stops"); }

            // Google: precise, near where the trucks stopped, same province.
            GeocodingService.GeocodingResult? g = null; double? gMeters = null; var googleGood = false;
            var query = string.Join(", ", new[] { rep.Address }.Concat(new[] { rep.City, rep.Postal }.Where(x => !string.IsNullOrWhiteSpace(x) && !rep.Address.Contains(x!, StringComparison.OrdinalIgnoreCase))));
            try { g = await geo.GeocodeAddressAsync(query, "ZA"); }
            catch (Exception ex) { run.Log.LogInformation("Address consensus: Google failed ({Msg})", ex.Message); }
            if (g is { Success: true, Latitude: not null, Longitude: not null })
            {
                var precise = !g.IsApproximate && !g.PartialMatch && (g.LocationType is "ROOFTOP" or "RANGE_INTERPOLATED" || g.ResultTypes.Any(t => t is "establishment" or "premise" or "point_of_interest" or "hospital" or "street_address" or "subpremise" or "health"));
                gMeters = top.Lat != null ? Meters(g.Latitude.Value, g.Longitude.Value, top.Lat.Value, top.Lng!.Value) : null;
                var provOk = g.Province == null || NormProvince(g.Province) == province || province == "Unknown";
                if (!provOk) { score -= 0.25; reasons.Add($"Google puts it in {g.Province}, not {province}"); }
                else if (gMeters is > GoogleNearMeters) { score -= 0.3; reasons.Add($"Google's pin is {gMeters / 1000:0.#} km from the trip-sheet pin"); }
                // Trip-sheet pins were usually geocoded from the same text, so a pin-perfect match is agreement, not independent proof.
                else if (precise && gMeters is < 15) { score += 0.05; googleGood = true; reasons.Add("Google finds the exact place (the same pin the trip sheets used)"); }
                else if (precise && (gMeters == null || gMeters <= GooglePreciseMeters)) { score += 0.12; googleGood = true; reasons.Add(gMeters == null ? "Google finds the exact place" : $"Google finds the exact place, {gMeters:0} m from the trip-sheet pin"); }
                else if (gMeters is <= GoogleNearMeters) { score += 0.05; reasons.Add("Google finds it nearby but not exactly"); }
                else { score -= 0.12; reasons.Add("Google only finds the area"); }
            }
            else { score -= 0.12; reasons.Add("Google could not find it" + (g?.Error != null ? $" ({AiWorkerRun.Clip(g.Error, 60)})" : "")); }

            // Google Maps place search: is there a place with this client's name where the trucks stopped? (independent of any AI)
            string? placeNote = null; var placeAgrees = false;
            var near = (Lat: top.Lat ?? (g?.Success == true ? g.Latitude : null), Lng: top.Lng ?? (g?.Success == true ? g.Longitude : null));
            if (near.Lat != null && near.Lng != null)
            {
                var hit = await places.FindAsync(c.Name, near.Lat.Value, near.Lng.Value, ct);
                if (hit != null)
                {
                    var d = Meters(hit.Value.Lat, hit.Value.Lng, near.Lat.Value, near.Lng.Value);
                    placeNote = $"\"{hit.Value.Name}\", {hit.Value.Address} — {d:0} m from the delivery point";
                    if (d <= GooglePreciseMeters) { score += 0.1; placeAgrees = true; reasons.Add($"Google Maps has a place called \"{hit.Value.Name}\" there ({d:0} m)"); }
                    else if (d > GoogleNearMeters) { score -= 0.1; reasons.Add($"Google Maps puts \"{hit.Value.Name}\" {d / 1000:0.#} km from where the trucks delivered"); }
                }
            }

            // The lane's AI: does this address belong to this client?
            var prompt = Prompt(c, kase, rep, top, totalTrips, groups, g, gMeters);
            var a1 = await lane.Ask(System, prompt, ct);
            var first = Parse(a1.Model, a1.Text);
            Judge? second = null;
            if (first == null) { score = Math.Min(score, 0.8); reasons.Add("no AI answered, so a person must approve"); }
            else
            {
                if (!first.SameBusiness) { score = Math.Min(score, 0.35); reasons.Add($"{first.Model}: does not look like this client's place — {first.Why}"); }
                else if (first.Decision == "skip") { score = Math.Min(score, 0.45); reasons.Add($"{first.Model}: skip — {first.Why}"); }
                else { score += first.Decision == "apply" ? 0.06 : -0.05; if (first.Confidence < 0.5) score -= 0.1; reasons.Add($"{first.Model}: {first.Why}"); }

                // Second opinion from the other AI when it matters: replacing a verified address, or close to the line.
                if (twoAis && first.SameBusiness && first.Decision != "skip" && (kase is "replace_verified" or "edit" || score is >= NeedsApproval - 0.05 and < AutoApply + 0.05))
                {
                    var a2 = await other.Ask(System, prompt, ct);
                    second = Parse(a2.Model, a2.Text);
                    if (second != null)
                    {
                        if (second.SameBusiness && second.Decision != "skip") { score += 0.05; reasons.Add($"{second.Model} agrees"); }
                        else { score = Math.Min(score, 0.55); reasons.Add($"{second.Model} disagrees — {second.Why}"); }
                    }
                }
            }

            // The address to save: the AI may tidy it, but never invent numbers or words the sources do not have.
            var address = rep.Address;
            if (first?.Address is { Length: > 8 } cleaned && Grounded(cleaned, rep.Address + " " + rep.City + " " + rep.Postal + " " + g?.FormattedAddress)) address = cleaned.Trim();
            if (kase == "verify" && hasCurrent && sameText) address = c.Address!.Trim();
            var lat = top.Lat ?? (googleGood ? g!.Latitude : null);
            var lng = top.Lng ?? (googleGood ? g!.Longitude : null);
            if (googleGood && gMeters is <= 150) { lat = g!.Latitude; lng = g.Longitude; } // Google's rooftop beats an averaged truck GPS when they agree
            return new Plan(c, province, kase, top, totalTrips, share, address, rep.City ?? g?.City, NormProvince(rep.Province ?? g?.Province ?? province), rep.Postal ?? g?.PostalCode,
                lat, lng, googleGood ? g!.PlaceId : null, g, gMeters, first, second, Math.Round(Math.Clamp(score, 0, 0.97), 2), reasons, placeNote, placeAgrees);

            Plan Skip(string what, string why) => new(c, province, "skip:" + what, top, totalTrips, share, rep.Address, rep.City, rep.Province, rep.Postal, top.Lat, top.Lng, null, null, null, null, null, 0, new() { why });
        }

        private const string System = "You check client delivery addresses for a South African medical-supplies distributor (clients are mostly hospitals, clinics, pharmacies, government health offices, SAPS and correctional services). " +
            "You are given where trucks actually delivered this client on past trip sheets, Google's match for that address, and what is saved now. Decide if that place is this client's delivery point. " +
            "A place name that matches the client (e.g. client 'GREYS HOSPITAL' and 'Greys Hospital, Town Bush Road') is strong proof; a different business name at the address is a warning. Never invent street numbers or names. " +
            "For the address, use the main place name and street: drop map sub-points such as Helipad, ER, Emergency, Parking or 'Dept of …' (keep Stores, Pharmacy or a gate number when the trip sheets deliver there). " +
            "Reply JSON only: {\"sameBusiness\":true,\"decision\":\"apply|review|skip\",\"address\":\"the full delivery address, tidied, using only words from the sources\",\"confidence\":0.0-1.0,\"why\":\"one short sentence\"}";

        private static string Prompt(Client c, string kase, (string Address, string? City, string? Province, string? Postal) rep, Group top, int totalTrips, List<Group> groups, GeocodingService.GeocodingResult? g, double? gMeters)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Client: {c.Name}" + (c.Code != null ? $" ({c.Code})" : ""));
            sb.AppendLine($"Saved now: {(string.IsNullOrWhiteSpace(c.Address) ? "(nothing)" : $"{c.Address}, {c.City}, {c.Province}")} — {(c.Verified ? $"VERIFIED by {c.VerifiedBy ?? "a person"}" : "not verified")}");
            sb.AppendLine($"Proposed ({kase switch { "add" => "add it", "verify" => "matches what is saved: verify it", "replace_verified" => "REPLACES a verified address", _ => "correct the saved one" }}): {rep.Address}, {rep.City}, {rep.Province} {rep.Postal}");
            sb.AppendLine($"Trip sheets: {top.Trips} of {totalTrips} trip sheets for this client delivered here ({string.Join(", ", top.Stops.Select(s => s.LoadNumber).Distinct().Take(6))}), last on {top.Stops.Max(s => s.When):d MMM yyyy}.");
            var names = top.Stops.Select(s => s.CompanyName).Where(n => n != null).Distinct().Take(3).ToList();
            if (names.Count > 0) sb.AppendLine($"Name on those stops: {string.Join(" | ", names)}");
            var variants = top.Stops.GroupBy(s => s.Address).OrderByDescending(x => x.Count()).Take(3).Select(x => $"\"{x.Key}\" ×{x.Count()}");
            sb.AppendLine($"How it was written: {string.Join("; ", variants)}");
            if (groups.Count > 1) sb.AppendLine($"Other places for this client: {string.Join("; ", groups.Skip(1).Take(3).Select(x => $"{Representative(x).Address} ({x.Trips} trip sheet(s))"))}");
            sb.AppendLine(g is { Success: true }
                ? $"Google: \"{g.FormattedAddress}\" — {g.LocationType}, types {string.Join("/", g.ResultTypes.Take(4))}{(gMeters != null ? $", {gMeters:0} m from the trip-sheet pin" : "")}{(g.PartialMatch ? ", partial match" : "")}"
                : "Google: no match");
            return sb.ToString();
        }

        private static Judge? Parse(string model, string? raw)
        {
            if (AiWorkerRun.Json(raw) is not JsonObject o) return null;
            var d = o["decision"]?.ToString()?.Trim().ToLowerInvariant();
            if (d is not ("apply" or "review" or "skip")) d = "review";
            var conf = o["confidence"] is JsonValue v && v.TryGetValue<double>(out var x) ? Math.Clamp(x, 0, 1) : 0.5;
            var same = o["sameBusiness"] is JsonValue sv && sv.TryGetValue<bool>(out var b) ? b : !(o["sameBusiness"]?.ToString()?.StartsWith("f", StringComparison.OrdinalIgnoreCase) ?? false);
            return new Judge(model, same, d, o["address"]?.ToString(), conf, AiWorkerRun.Clip(o["why"]?.ToString(), 200) ?? "");
        }

        // ── Write the result (under the lane lock) ──
        private async Task<string> RecordAsync(AiWorkerRun run, Plan p, Lane lane, bool dry)
        {
            var key = "client:" + p.C.Id;
            if (p.Case == "ok") return "already right";
            var models = string.Join(" + ", new[] { p.First?.Model, p.Second?.Model }.Where(m => m != null));
            var evidence = new List<(string, string?, string?)>
            {
                ("Client", $"{p.C.Name}{(p.C.Code != null ? $" ({p.C.Code})" : "")}", null),
                ("Saved now", string.IsNullOrWhiteSpace(p.C.Address) ? "(nothing)" : $"{p.C.Address}{(p.C.Verified ? " — verified" : " — not verified")}", null),
                ("Trip sheets", $"{p.Top.Trips} of {p.TotalTrips} delivered here: {string.Join(", ", p.Top.Stops.Select(s => s.LoadNumber).Distinct().Take(8))}", null),
                ("Google", p.Google is { Success: true } ? $"{p.Google.FormattedAddress} ({p.Google.LocationType}{(p.GoogleMeters != null ? $", {p.GoogleMeters:0} m from the trip-sheet pin" : "")})" : "no match", null),
                ("Google Maps place", p.PlaceNote ?? "no place with this name found nearby", null),
                ("Province lane", $"{p.Province} — {lane.Name}", null),
                ("Confidence", $"{p.Score:0.00}: {string.Join("; ", p.Reasons)}", null),
            };
            if (p.Lat != null) evidence.Add(("Map", $"{p.Lat:0.00000}, {p.Lng:0.00000}", $"https://www.google.com/maps?q={p.Lat.Value.ToString(CultureInfo.InvariantCulture)},{p.Lng!.Value.ToString(CultureInfo.InvariantCulture)}"));

            if (p.Case.StartsWith("skip:"))
            {
                await run.ProposeAsync(key, $"{p.C.Name}: address not changed ({p.Case[5..]})", p.Reasons.FirstOrDefault(), null, "none", null, 0.2, AiProposalStatus.Noted, evidence, "/admin/client-locations", quietDays: 14);
                return "skipped";
            }
            var action = new ClientAddressWriter.Change(p.C.Id, p.Address, p.City, p.Prov, p.Postal, p.Lat, p.Lng, p.PlaceId, p.C.Address, p.C.Verified, p.Score);
            var verb = p.Case switch { "add" => "Add", "verify" => "Verify", "replace_verified" => "Replace the verified", _ => "Correct" };
            var title = $"{verb} address for {p.C.Name}: {AiWorkerRun.Clip(p.Address, 90)}";
            var summary = $"{p.Top.Trips} trip sheets delivered here. Confidence {p.Score:0.00}." + (p.C.Verified && p.Case != "verify" ? $" Replaces the verified \"{AiWorkerRun.Clip(p.C.Address, 80)}\"." : "");
            var canAuto = p.Score >= AutoApply && p.Case != "replace_verified" && !(p.C.Verified && p.Case != "verify") && p.First is { SameBusiness: true, Decision: "apply" } && (p.Second == null || p.Second.SameBusiness)
                          && p.Reasons.Any(r => r.StartsWith("Google finds the exact place"))
                          && (p.Second is { SameBusiness: true } || p.PlaceAgrees)
                          && !OddPoint.IsMatch(p.Address);
            if (canAuto && dry)
            {
                await run.ProposeAsync(key, title, summary + " Dry run: Welly would have saved and verified this by itself.", null, "client.set_address", action, p.Score, AiProposalStatus.Pending, evidence, "/admin/client-locations", model: models);
                await run.Db.SaveChangesAsync(run.Ct);
                return "would save (dry run)";
            }
            if (canAuto)
            {
                var result = await ClientAddressWriter.ApplyAsync(run.Db, action, "Welly (trip-sheet consensus)", run.Ct);
                var prop = await run.ProposeAsync(key, title, summary + " Saved and verified by Welly.", null, "client.set_address", action, p.Score, AiProposalStatus.Done, evidence, "/admin/client-locations", model: models);
                if (prop != null) prop.ResultMessage = result;
                await run.Db.SaveChangesAsync(run.Ct);
                return p.Case == "add" ? "added" : p.Case == "verify" ? "verified" : "corrected";
            }
            if (p.Score >= NeedsApproval || p.C.Verified && p.Score >= 0.5)
            {
                await run.ProposeAsync(key, title, summary, null, "client.set_address", action, p.Score, AiProposalStatus.Pending, evidence, "/admin/client-locations", model: models);
                await run.Db.SaveChangesAsync(run.Ct);
                return "waiting for approval";
            }
            await run.ProposeAsync(key, $"{p.C.Name}: not sure enough to change the address", summary, null, "none", null, p.Score, AiProposalStatus.Noted, evidence, "/admin/client-locations", model: models, quietDays: 14);
            await run.Db.SaveChangesAsync(run.Ct);
            return "not sure";
        }

        /// <summary>A map sub-point a dispatcher picked by accident; never saved without a person looking.</summary>
        private static readonly Regex OddPoint = new(@"\b(helipad|heliport|parking|car ?park|emergency|casualty|er|dept\.? of|department of|ward \d+|maternity|obs|gynae)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // ── Helpers ──
        /// <summary>Ask one model (then its fallback); returns the answer and the name of the model that gave it.</summary>
        private static async Task<(string? Text, string Model)> AskModelAsync(AiWorkerRun run, AiModel? m, AiModel? fallback, string system, string prompt, CancellationToken ct)
        {
            foreach (var model in new[] { m, fallback }.Where(x => x != null).Select(x => x!))
            {
                if (!run.Router.InWindow(model)) continue;
                Interlocked.Increment(ref run.AiCalls);
                var gate = AiModelGate.For(model);
                await gate.WaitAsync(ct);
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(model.TimeoutSeconds, 30, 240)));
                    var c = await run.Router.CompleteAsync(model, system, prompt, 900, 0.1f, cts.Token);
                    run.ModelsUsed.Add(model.Name);
                    if (!string.IsNullOrWhiteSpace(c.Text)) return (c.Text, model.Name);
                    run.Log.LogInformation("Address consensus: {Model} gave an empty answer", model.Name);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { run.Log.LogInformation("Address consensus: {Model} failed ({Msg})", model.Name, ex.Message); }
                finally { gate.Release(); }
                Interlocked.Increment(ref run.AiFailures);
            }
            return (null, m?.Name ?? "no model");
        }

        private static List<Group> Cluster(List<Stop> stops)
        {
            var groups = new List<Group>();
            foreach (var s in stops.Where(s => s.Lat is not null and not 0 && s.Lng is not null and not 0).OrderBy(s => s.When))
            {
                var g = groups.Where(x => x.Lat != null).Select(x => (x, d: Meters(x.Lat!.Value, x.Lng!.Value, s.Lat!.Value, s.Lng!.Value))).Where(x => x.d <= ClusterMeters).OrderBy(x => x.d).Select(x => x.x).FirstOrDefault();
                if (g == null) { g = new Group(); groups.Add(g); }
                g.Stops.Add(s);
                var pts = g.Stops.Where(x => x.Lat != null).ToList();
                g.Lat = Median(pts.Select(x => x.Lat!.Value)); g.Lng = Median(pts.Select(x => x.Lng!.Value));
            }
            foreach (var g in groups) g.Key = Norm(Representative(g).Address);
            foreach (var s in stops.Where(s => s.Lat is null or 0 || s.Lng is null or 0))
            {
                var k = Norm(s.Address);
                var g = groups.FirstOrDefault(x => x.Key == k);
                if (g == null) { g = new Group { Key = k }; groups.Add(g); }
                g.Stops.Add(s);
            }
            return groups.OrderByDescending(g => g.Trips).ThenByDescending(g => g.Stops.Max(s => s.When)).ToList();
        }

        private static (string Address, string? City, string? Province, string? Postal) Representative(Group g)
        {
            var best = g.Stops.GroupBy(s => s.Address.Trim()).OrderByDescending(x => x.Select(s => s.LoadId).Distinct().Count()).ThenByDescending(x => x.Key.Length).ThenByDescending(x => x.Max(s => s.When)).First();
            string? Most(Func<Stop, string?> f) => g.Stops.Select(f).Where(v => !string.IsNullOrWhiteSpace(v)).GroupBy(v => v!.Trim()).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault();
            return (best.Key, Most(s => s.City), Most(s => s.Province), Most(s => s.Postal));
        }

        private static string ProvinceOf(Client c, List<Stop> stops)
        {
            var p = stops.Select(s => NormProvince(s.Province)).Where(p => p != "Unknown").GroupBy(p => p).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            return p ?? NormProvince(c.Province);
        }

        public static string NormProvince(string? p)
        {
            var k = Regex.Replace((p ?? "").ToLowerInvariant(), "[^a-z]", "");
            return k switch
            {
                "kzn" or "kwazulunatal" or "natal" => "KwaZulu-Natal",
                "gp" or "gauteng" => "Gauteng",
                "ec" or "easterncape" => "Eastern Cape",
                "wc" or "westerncape" => "Western Cape",
                "nc" or "northerncape" => "Northern Cape",
                "fs" or "freestate" => "Free State",
                "nw" or "northwest" => "North West",
                "mp" or "mpumalanga" => "Mpumalanga",
                "lp" or "limpopo" => "Limpopo",
                _ => "Unknown"
            };
        }

        private static string NormName(string? s) => Regex.Replace(Regex.Replace((s ?? "").ToUpperInvariant(), @"\b(PTY|LTD|CC|THE)\b|[^A-Z0-9 ]", " "), @"\s+", " ").Trim();
        private static string Norm(string? s) => Regex.Replace(Regex.Replace((s ?? "").ToLowerInvariant().Replace("south africa", ""), @"[^a-z0-9 ]", " "), @"\s+", " ").Trim();

        /// <summary>"Middelburg, 1055" or "Xamdeboo, 6270, South Africa" is a town, not a delivery point.</summary>
        public static bool IsVague(string address, string? city, string? province, string? postal)
        {
            var rest = Norm(address);
            foreach (var x in new[] { city, province, postal, NormProvince(province) }) if (!string.IsNullOrWhiteSpace(x)) rest = rest.Replace(Norm(x), " ");
            rest = Regex.Replace(rest, @"\b\d{4}\b", " ");
            var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1).ToList();
            return words.Count < 2;
        }

        /// <summary>Every number and nearly every word in the AI's version must appear in the sources.</summary>
        private static bool Grounded(string candidate, string sources)
        {
            var src = Norm(sources).Split(' ').ToHashSet();
            var words = Norm(candidate).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (words.Count == 0) return false;
            if (words.Where(w => w.Any(char.IsDigit)).Any(w => !src.Contains(w))) return false;
            return words.Count(w => src.Contains(w)) >= words.Count * 0.85;
        }

        private static double Median(IEnumerable<double> xs) { var a = xs.OrderBy(x => x).ToArray(); return a.Length == 0 ? 0 : a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2; }

        public static double Meters(double lat1, double lng1, double lat2, double lng2)
        {
            const double R = 6371000; double rad(double d) => d * Math.PI / 180;
            var dLat = rad(lat2 - lat1); var dLng = rad(lng2 - lng1);
            var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(rad(lat1)) * Math.Cos(rad(lat2)) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
            return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
        }
    }

    /// <summary>Google Places text search with the Google Maps key: finds a place named like the client near a point.</summary>
    public sealed class PlacesClient
    {
        private readonly IHttpClientFactory _http;
        private static readonly SemaphoreSlim Gate = new(3, 3);
        public PlacesClient(IServiceProvider sp) => _http = sp.GetRequiredService<IHttpClientFactory>();

        private static readonly HashSet<string> Filler = new(StringComparer.OrdinalIgnoreCase)
        { "THE", "OF", "AND", "PTY", "LTD", "CC", "DEPT", "DEPARTMENT", "DISTRICT", "OFFICE", "SOUTH", "AFRICA", "SA", "EC", "KZN", "GP", "HEALTH", "PROVINCIAL", "SERVICES", "SERVICE" };
        private static List<string> Words(string s) => Regex.Replace(s.ToUpperInvariant(), "[^A-Z0-9 ]", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2 && !Filler.Contains(w)).Distinct().ToList();

        public async Task<(string Name, string Address, double Lat, double Lng)?> FindAsync(string clientName, double lat, double lng, CancellationToken ct)
        {
            var key = GoogleMapsConfig.ApiKey;
            if (string.IsNullOrWhiteSpace(key)) return null;
            var want = Words(clientName);
            if (want.Count == 0) return null;
            await Gate.WaitAsync(ct);
            try
            {
                using var client = _http.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(20);
                var url = "https://maps.googleapis.com/maps/api/place/textsearch/json" +
                          $"?query={Uri.EscapeDataString(clientName)}&location={lat.ToString(CultureInfo.InvariantCulture)},{lng.ToString(CultureInfo.InvariantCulture)}&radius=3000&region=za&key={key}";
                var root = JsonNode.Parse(await client.GetStringAsync(url, ct));
                if (root?["results"] is not JsonArray results) return null;
                (string, string, double, double)? best = null; var bestScore = 0.0;
                foreach (var r in results.OfType<JsonObject>().Take(8))
                {
                    var name = r["name"]?.ToString() ?? "";
                    var got = Words(name);
                    var overlap = want.Count(w => got.Contains(w)) / (double)want.Count;
                    var plat = r["geometry"]?["location"]?["lat"]?.GetValue<double>(); var plng = r["geometry"]?["location"]?["lng"]?.GetValue<double>();
                    if (plat == null || plng == null || overlap < 0.6) continue;
                    var sc = overlap - AddressConsensusWorker.Meters(plat.Value, plng.Value, lat, lng) / 100000;
                    if (sc > bestScore) { bestScore = sc; best = (name, r["formatted_address"]?.ToString() ?? "", plat.Value, plng.Value); }
                }
                return best;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { return null; }
            finally { Gate.Release(); }
        }
    }

    /// <summary>Google Gemini (generateContent) for the second lane; fails soft to the worker's own model chain.</summary>
    public sealed class GeminiClient
    {
        private readonly string? _key;
        private readonly IHttpClientFactory _http;
        private string _model;
        private static readonly SemaphoreSlim Gate = new(2, 2);
        public GeminiClient(IServiceProvider sp, string? model)
        {
            _key = sp.GetRequiredService<IConfiguration>()["GeminiSettings:ApiKey"];
            _http = sp.GetRequiredService<IHttpClientFactory>();
            _model = string.IsNullOrWhiteSpace(model) ? "gemini-2.5-flash" : model.Trim();
        }
        public bool Available => !string.IsNullOrWhiteSpace(_key) && !_key.StartsWith("<");

        /// <summary>Null when Gemini cannot answer (the lane then asks Gemma). A rejected key switches Gemini off for the rest of the run.</summary>
        public async Task<(string? Text, string Model)?> AskAsync(AiWorkerRun run, string system, string prompt, CancellationToken ct)
        {
            if (_dead) return null;
            Interlocked.Increment(ref run.AiCalls);
            await Gate.WaitAsync(ct);
            try
            {
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    using var client = _http.CreateClient();
                    client.Timeout = TimeSpan.FromSeconds(60);
                    var body = new
                    {
                        systemInstruction = new { parts = new[] { new { text = system } } },
                        contents = new[] { new { role = "user", parts = new[] { new { text = prompt } } } },
                        generationConfig = new { temperature = 0.1, maxOutputTokens = 1200, responseMimeType = "application/json" }
                    };
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{_model}:generateContent")
                    { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
                    req.Headers.Add("x-goog-api-key", _key);
                    using var res = await client.SendAsync(req, ct);
                    var text = await res.Content.ReadAsStringAsync(ct);
                    if ((int)res.StatusCode == 404 && _model != "gemini-2.0-flash") { _model = "gemini-2.0-flash"; continue; }
                    if ((int)res.StatusCode is 429 or 503) { await Task.Delay(TimeSpan.FromSeconds(5 * (attempt + 1)), ct); continue; }
                    if ((int)res.StatusCode is 400 or 401 or 403 && text.Contains("API key", StringComparison.OrdinalIgnoreCase))
                    { _dead = true; LastError = "Gemini API key not valid"; run.Log.LogWarning("Address consensus: Gemini key rejected; the Gemini lane uses Claude for the rest of the run"); break; }
                    if (!res.IsSuccessStatusCode) { LastError = $"Gemini {(int)res.StatusCode}"; run.Log.LogInformation("Gemini {Status}: {Body}", (int)res.StatusCode, AiWorkerRun.Clip(text, 200)); break; }
                    var answer = JsonNode.Parse(text)?["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.ToString();
                    if (answer != null) { run.ModelsUsed.Add("Gemini"); return (answer, "Gemini " + _model); }
                    break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { LastError = ex.Message; run.Log.LogInformation("Gemini failed ({Msg}); the lane uses Gemma", ex.Message); }
            finally { Gate.Release(); }
            Interlocked.Increment(ref run.AiFailures);
            return null;
        }
        private volatile bool _dead;
        public string? LastError { get; private set; }
        public bool Working => Available && !_dead;
    }

    /// <summary>
    /// Saves and verifies a client's delivery address the same way Admin › Client Locations › Verify does: the client
    /// record, plus the default saved delivery address the trip-sheet dialog reads (flagged verified).
    /// </summary>
    public static class ClientAddressWriter
    {
        public sealed record Change(int CustomerId, string Address, string? City, string? Province, string? PostalCode, double? Latitude, double? Longitude, string? PlaceId,
            string? PreviousAddress, bool PreviousVerified, double Confidence);

        public static async Task<string> ApplyAsync(ApplicationDbContext db, Change a, string who, CancellationToken ct, DateTime? proposedAt = null)
        {
            var c = await db.LogisticsCustomers.Include(x => x.DeliveryAddresses).FirstOrDefaultAsync(x => x.Id == a.CustomerId, ct)
                    ?? throw new InvalidOperationException("The client no longer exists.");
            if (proposedAt != null && c.AddressVerifiedAt > proposedAt && !string.Equals(c.DeliveryAddress?.Trim(), a.Address.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{c.AddressVerifiedBy ?? "Someone"} verified a different address for {c.Name} after Welly prepared this. Nothing was changed.");
            var now = DateTime.UtcNow;
            c.DeliveryAddress = a.Address; c.DeliveryCity = a.City ?? c.DeliveryCity; c.DeliveryProvince = a.Province ?? c.DeliveryProvince; c.DeliveryPostalCode = a.PostalCode ?? c.DeliveryPostalCode;
            if (string.IsNullOrWhiteSpace(c.PhysicalAddress)) c.PhysicalAddress = a.Address;
            if (string.IsNullOrWhiteSpace(c.City)) c.City = a.City;
            if (string.IsNullOrWhiteSpace(c.Province)) c.Province = a.Province;
            if (a.Latitude != null && a.Longitude != null) { c.Latitude = a.Latitude; c.Longitude = a.Longitude; }
            c.GooglePlaceId = a.PlaceId ?? c.GooglePlaceId;
            c.AddressVerified = true; c.AddressVerifiedAt = now; c.AddressVerifiedBy = who; c.UpdatedAt = now;

            string N(string? s) => Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
            var norm = N(a.Address);
            var saved = c.DeliveryAddresses.FirstOrDefault(x => x.IsActive && (N(x.Address) == norm || N(x.FormattedAddress) == norm));
            foreach (var x in c.DeliveryAddresses) x.IsDefault = false;
            if (saved == null)
            {
                saved = new CustomerDeliveryAddress { CustomerId = c.Id, AddressLabel = "Verified delivery address (from trip sheets)", Address = a.Address, CreatedAt = now };
                db.CustomerDeliveryAddresses.Add(saved);
            }
            saved.Address = a.Address; saved.FormattedAddress = a.Address; saved.City = a.City; saved.Province = a.Province; saved.PostalCode = a.PostalCode;
            if (a.Latitude != null && a.Longitude != null) { saved.Latitude = a.Latitude; saved.Longitude = a.Longitude; }
            saved.GooglePlaceId = a.PlaceId ?? saved.GooglePlaceId;
            saved.IsDefault = true; saved.IsActive = true; saved.IsVerified = true; saved.VerifiedAt = now; saved.VerifiedBy = who; saved.UpdatedAt = now;
            foreach (var x in c.DeliveryAddresses.Where(x => x != saved && x.IsVerified)) { x.IsVerified = false; x.UpdatedAt = now; }
            await db.SaveChangesAsync(ct);
            return $"{c.Name}: address saved and verified.";
        }
    }
}
