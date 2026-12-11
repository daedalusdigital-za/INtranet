using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;

namespace ProjectTracker.API.Services.Network
{
    /// <summary>
    /// Builds the wired picture of the LAN from the Ruijie Easy-Smart switches (read-only), every hour while the
    /// switch password is saved (Admin settings → Integrations → Ruijie switches):
    ///  • each switch's name, model and ports (up/down, actual speed, PoE watts);
    ///  • where every known device's MAC was learned → its switch + port (a port that sees another switch or the
    ///    router is a link, not a device port);
    ///  • which switch hangs off which port of which (the switch tree).
    /// Devices get SwitchIp/SwitchPort/PortSpeed/PoeWatts/PortShared; the switch overview is stored as JSON in
    /// SystemSettings "Network.SwitchMap". A switch that cannot be read is listed with its error and skipped.
    /// </summary>
    public sealed class SwitchMapService : BackgroundService
    {
        public const string MapSetting = "Network.SwitchMap";
        private static readonly TimeSpan Every = TimeSpan.FromHours(1);
        private readonly IServiceScopeFactory _scopes;
        private readonly RuijieSwitchClient _sw;
        private readonly ILogger<SwitchMapService> _log;
        private readonly SemaphoreSlim _running = new(1, 1);

        public static DateTime? LastRunAt { get; private set; }
        public static string? LastMessage { get; private set; }
        public static bool Running { get; private set; }
        /// <summary>Progress of the run in hand: MAC lookups done and planned.</summary>
        public static int Done { get; private set; }
        public static int Planned { get; private set; }
        public const string BeyondSetting = "Network.SwitchBeyond";

        public SwitchMapService(IServiceScopeFactory scopes, RuijieSwitchClient sw, ILogger<SwitchMapService> log) { _scopes = scopes; _sw = sw; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken stop)
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stop);
            while (!stop.IsCancellationRequested)
            {
                if (_sw.Configured)
                {
                    try { await RunAsync(stop); }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                    catch (Exception ex) { _log.LogWarning(ex, "Switch map failed"); LastMessage = "Failed: " + ex.Message; }
                }
                try { await Task.Delay(Every, stop); } catch (OperationCanceledException) { break; }
            }
        }

        // ── what we store ──

        public sealed class PortInfo
        {
            public int Port { get; set; }
            public bool Up { get; set; }
            public string? Speed { get; set; }
            public double? PoeWatts { get; set; }
            public int Devices { get; set; }
            /// <summary>IP of the switch (or "router") reached through this port, when it is a link.</summary>
            public string? LinkTo { get; set; }
        }
        public sealed class SwitchInfo
        {
            public string Ip { get; set; } = "";
            public string? Name { get; set; }
            public string? Model { get; set; }
            public string? Mac { get; set; }
            public string? Gateway { get; set; }
            public string? Error { get; set; }
            public double? PoeTotalWatts { get; set; }
            public double? PoeUsedWatts { get; set; }
            /// <summary>Switch IP (or "router") this switch hangs off, and that switch's port.</summary>
            public string? Parent { get; set; }
            public int? ParentPort { get; set; }
            public List<PortInfo> Ports { get; set; } = new();
        }
        public sealed class BeyondList { public DateTime At { get; set; } public List<string> Macs { get; set; } = new(); public List<string> Switches { get; set; } = new(); }
        public sealed class SwitchMap
        {
            public DateTime At { get; set; }
            public int DevicesPlaced { get; set; }
            public int DevicesSearched { get; set; }
            public List<SwitchInfo> Switches { get; set; } = new();
        }

        /// <summary>One full pass. Safe to call from the "Read switches now" button (only one runs at a time).</summary>
        public async Task<(bool Ok, string Message)> RunAsync(CancellationToken ct)
        {
            if (!_sw.Configured) return (false, "The switch password is not saved yet (Admin settings → Integrations → Ruijie switches).");
            if (!await _running.WaitAsync(0, ct)) return (false, "The switches are being read already — try again in a few minutes.");
            Running = true;
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var hosts = _sw.ConfiguredHosts.Count > 0 ? _sw.ConfiguredHosts.ToList()
                    : await db.NetworkDevices.AsNoTracking().Where(d => d.DeviceType == "switch" || (d.HttpTitle != null && d.HttpTitle.Contains("Easy-Smart")))
                        .Select(d => d.Ip).Distinct().ToListAsync(ct);
                if (hosts.Count == 0) return (false, "No switches known yet.");

                // 1. Each switch's own pages.
                var switches = new List<SwitchInfo>();
                foreach (var h in hosts) switches.Add(await ReadSwitchAsync(h, ct));
                var readable = switches.Where(s => s.Error == null).ToList();
                if (readable.Count == 0) { LastMessage = "No switch could be read: " + switches.First().Error; return (false, LastMessage); }

                // 2. Ask every switch where each known MAC was learned (one switch per task, devices one by one).
                var since = DateTime.UtcNow.AddDays(-7);
                var devices = await db.NetworkDevices.Where(d => d.Mac != null && d.LastSeenAt >= since).ToListAsync(ct);
                var macs = devices.Select(d => d.Mac!.ToUpperInvariant()).Distinct().ToList();
                var switchMacs = readable.Where(s => s.Mac != null).ToDictionary(s => s.Mac!.ToUpperInvariant(), s => s.Ip);
                var gateway = readable.Select(x => x.Gateway).FirstOrDefault(g => !string.IsNullOrWhiteSpace(g));
                var routerMac = gateway == null ? null : (await db.NetworkDevices.AsNoTracking().Where(d => d.Ip == gateway).Select(d => d.Mac).FirstOrDefaultAsync(ct))?.ToUpperInvariant();
                var infra = switchMacs.Keys.Concat(routerMac != null ? new[] { routerMac } : Array.Empty<string>()).Distinct().ToList();

                // sightings[switchIp][mac] = port. A MAC lookup takes the switch a few seconds, so: start from the switch's
                // own list (first 100 MACs, one page), look up the switches and router first, then only devices not placed yet.
                var sightings = readable.ToDictionary(x => x.Ip, _ => new Dictionary<string, int>());
                var lookups = 0;
                await Task.WhenAll(readable.Select(async s =>
                {
                    var page = await _sw.GetAsync(s.Ip, "mac.cgi?page=fwd_tbl", ct);
                    if (page.Ok)
                        foreach (Match row in Regex.Matches(StripScripts(page.Text), @"<tr>(.*?)</tr>", RegexOptions.Singleline))
                        {
                            var c = Cells(row.Groups[1].Value);
                            if (c.Count >= 3 && Regex.IsMatch(c[1], "^([0-9A-F]{2}:){5}[0-9A-F]{2}$", RegexOptions.IgnoreCase) && PortNo(c[^1]) is int pn)
                                lock (sightings) sightings[s.Ip][c[1].ToUpperInvariant()] = pn;
                        }
                    foreach (var mac in infra)
                    {
                        if (sightings[s.Ip].ContainsKey(mac) || switchMacs.GetValueOrDefault(mac) == s.Ip) continue;
                        var r = await _sw.SearchMacAsync(s.Ip, mac, ct); Interlocked.Increment(ref lookups);
                        if (r.Ok && ParseSearchPort(r.Text, mac) is int port) lock (sightings) sightings[s.Ip][mac] = port;
                    }
                }));

                // 3. Links: a port that sees another switch or the router.
                foreach (var s in readable)
                {
                    var seen = sightings.GetValueOrDefault(s.Ip) ?? new();
                    foreach (var (mac, other) in switchMacs)
                        if (other != s.Ip && seen.TryGetValue(mac, out var p)) Port(s, p).LinkTo ??= other;
                    if (routerMac != null && seen.TryGetValue(routerMac, out var rp)) { Port(s, rp).LinkTo = "router"; s.Parent = "router"; s.ParentPort = null; }
                }
                // Parent switch: of the switches between us and the router (seen on our router-side port and seeing us on
                // one of their other ports), the nearest — the one the others in that set see on their router side.
                int? UpPort(SwitchInfo x) => x.Ports.FirstOrDefault(p => p.LinkTo == "router")?.Port;
                foreach (var s in readable.Where(x => x.Mac != null))
                {
                    var up = UpPort(s);
                    if (up == null) continue;
                    var between = readable.Where(o => o.Ip != s.Ip && o.Mac != null
                        && sightings[s.Ip].TryGetValue(o.Mac!.ToUpperInvariant(), out var p) && p == up
                        && sightings[o.Ip].TryGetValue(s.Mac!.ToUpperInvariant(), out var tp) && tp != UpPort(o)).ToList();
                    if (between.Count == 0) continue; // straight to the router
                    var nearest = between.OrderByDescending(o => between.Count(b => b != o && sightings[b.Ip].TryGetValue(o.Mac!.ToUpperInvariant(), out var bp) && bp != UpPort(b))).First();
                    s.Parent = nearest.Ip; s.ParentPort = sightings[nearest.Ip][s.Mac!.ToUpperInvariant()];
                }

                // Devices that are online now, not yet seen on a device port: every switch searches the list in parallel
                // and skips a MAC as soon as any switch has it on a device port.
                bool OnEdge(string mac) { lock (sightings) return readable.Any(x => sightings[x.Ip].TryGetValue(mac, out var p) && Port(x, p).LinkTo == null); }
                // MACs the last full pass found on no switch's device port are looked up again only once a day.
                var beyondRow = await db.SystemSettings.FirstOrDefaultAsync(x => x.Key == BeyondSetting, ct);
                var beyond = new HashSet<string>(); DateTime? beyondAt = null;
                try { if (beyondRow?.Value is { Length: > 0 } bv) { var b = JsonSerializer.Deserialize<BeyondList>(bv); if (b != null && b.Switches.OrderBy(x => x).SequenceEqual(readable.Select(x => x.Ip).OrderBy(x => x))) { beyond = b.Macs.ToHashSet(); beyondAt = b.At; } } } catch { }
                var fullPass = beyondAt == null || beyondAt < DateTime.UtcNow.AddHours(-24);
                var online = devices.Where(d => d.IsOnline).Select(d => d.Mac!.ToUpperInvariant()).Distinct()
                    .Where(m => fullPass || !beyond.Contains(m)).ToList();
                var lastPlace = devices.Where(d => d.SwitchIp != null).GroupBy(d => d.Mac!.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First().SwitchIp!);
                Done = 0; Planned = online.Count * readable.Count;
                await Task.WhenAll(readable.Select(async s =>
                {
                    // MACs last seen on this switch first, those last seen on another switch last (that switch will
                    // usually have found them by then, so this one skips them).
                    var order = online.OrderBy(m => lastPlace.TryGetValue(m, out var ip) ? (ip == s.Ip ? 0 : 2) : 1).ToList();
                    foreach (var mac in order)
                    {
                        Done++;
                        ct.ThrowIfCancellationRequested();
                        bool known; lock (sightings) known = sightings[s.Ip].ContainsKey(mac);
                        if (known || OnEdge(mac)) continue;
                        var r = await _sw.SearchMacAsync(s.Ip, mac, ct); Interlocked.Increment(ref lookups);
                        if (r.Ok && ParseSearchPort(r.Text, mac) is int port) lock (sightings) sightings[s.Ip][mac] = port;
                    }
                }));
                _log.LogInformation("Switch map: {Lookups} MAC lookups", lookups);
                var notOnEdge = online.Where(m => !OnEdge(m)).ToList();
                if (fullPass || beyondRow == null)
                {
                    if (beyondRow == null) { beyondRow = new SystemSetting { Key = BeyondSetting, Description = "Cortex › Network: devices on no managed switch port (behind an unmanaged switch, Wi-Fi or the router)" }; db.SystemSettings.Add(beyondRow); }
                    beyondRow.Value = JsonSerializer.Serialize(new BeyondList { At = DateTime.UtcNow, Macs = notOnEdge, Switches = readable.Select(x => x.Ip).ToList() }); beyondRow.UpdatedAt = DateTime.UtcNow; beyondRow.UpdatedBy = "Switch map";
                }

                // 4. Place each device: the switch port that is not a link (the "edge"). Several switches can see it on
                //    links; only one sees it on a device port.
                var placed = 0;
                var perPort = new Dictionary<(string, int), int>();
                var place = new Dictionary<string, (SwitchInfo S, int Port)>();
                foreach (var mac in macs)
                {
                    foreach (var s in readable)
                    {
                        if (!sightings[s.Ip].TryGetValue(mac, out var p)) continue;
                        if (Port(s, p).LinkTo != null) continue;
                        place[mac] = (s, p); perPort[(s.Ip, p)] = perPort.GetValueOrDefault((s.Ip, p)) + 1;
                        break;
                    }
                }
                foreach (var s in readable) foreach (var p in s.Ports) p.Devices = perPort.GetValueOrDefault((s.Ip, p.Port));
                var now = DateTime.UtcNow;
                foreach (var d in devices)
                {
                    if (place.TryGetValue(d.Mac!.ToUpperInvariant(), out var at))
                    {
                        var port = Port(at.S, at.Port);
                        d.SwitchIp = at.S.Ip; d.SwitchPort = at.Port; d.PortSpeed = port.Speed; d.PoeWatts = port.PoeWatts is > 0 ? port.PoeWatts : null;
                        d.PortShared = port.Devices; d.SwitchSeenAt = now; placed++;
                    }
                    else if (d.SwitchSeenAt != null && d.SwitchSeenAt < now.AddDays(-2)) { d.SwitchIp = null; d.SwitchPort = null; d.PortSpeed = null; d.PoeWatts = null; d.PortShared = null; }
                }
                // The switches' own names on the network list (people's names are never overwritten).
                var switchRows = await db.NetworkDevices.Where(d => hosts.Contains(d.Ip)).ToListAsync(ct);
                foreach (var row in switchRows)
                {
                    var s = switches.First(x => x.Ip == row.Ip);
                    if (string.IsNullOrWhiteSpace(row.Name) && s.Name is { Length: > 0 } n && !n.Equals("ruijie", StringComparison.OrdinalIgnoreCase)) row.Name = Clip($"{n} ({s.Model})", 120);
                    else if (string.IsNullOrWhiteSpace(row.Name) && s.Model != null) row.Name = Clip($"Switch {s.Model} ({row.Ip.Split('.').Last()})", 120);
                    if (s.Model != null && string.IsNullOrWhiteSpace(row.Vendor)) row.Vendor = "Ruijie";
                }

                var map = new SwitchMap { At = now, DevicesPlaced = placed, DevicesSearched = macs.Count, Switches = switches };
                var setting = await db.SystemSettings.FirstOrDefaultAsync(x => x.Key == MapSetting, ct);
                if (setting == null) { setting = new SystemSetting { Key = MapSetting, Description = "Cortex › Network: switch ports and links read from the Ruijie switches" }; db.SystemSettings.Add(setting); }
                setting.Value = JsonSerializer.Serialize(map); setting.UpdatedAt = now; setting.UpdatedBy = "Switch map";
                await db.SaveChangesAsync(ct);

                LastRunAt = now;
                var failed = switches.Where(s => s.Error != null).ToList();
                LastMessage = $"Read {readable.Count} of {switches.Count} switches; placed {placed} of {macs.Count} devices on a switch port."
                              + (failed.Count > 0 ? " Not read: " + string.Join("; ", failed.Select(f => $"{f.Ip} ({f.Error})")) : "");
                return (true, LastMessage);
            }
            finally { Running = false; Done = Planned; _running.Release(); }
        }

        private static PortInfo Port(SwitchInfo s, int port)
        {
            var p = s.Ports.FirstOrDefault(x => x.Port == port);
            if (p == null) { p = new PortInfo { Port = port }; s.Ports.Add(p); s.Ports.Sort((a, b) => a.Port.CompareTo(b.Port)); }
            return p;
        }

        private async Task<SwitchInfo> ReadSwitchAsync(string ip, CancellationToken ct)
        {
            var s = new SwitchInfo { Ip = ip };
            var info = await _sw.GetAsync(ip, "info.cgi", ct);
            if (!info.Ok) { s.Error = info.Error; return s; }
            // Only the visible table — the page also carries scripts we never keep.
            var cells = Cells(StripScripts(info.Text));
            s.Name = After(cells, "Hostname"); s.Model = After(cells, "Model"); s.Mac = After(cells, "MAC Address")?.ToUpperInvariant(); s.Gateway = After(cells, "Gateway");

            var ports = await _sw.GetAsync(ip, "port.cgi", ct);
            if (ports.Ok)
            {
                // Port List rows: Port N | Enabled | Auto/Auto | <actual> | …
                var html = StripScripts(ports.Text);
                var list = html.IndexOf("Port List", StringComparison.Ordinal);
                foreach (Match row in Regex.Matches(list >= 0 ? html[list..] : html, @"<tr>(.*?)</tr>", RegexOptions.Singleline))
                {
                    var c = Cells(row.Groups[1].Value);
                    if (c.Count < 4 || PortNo(c[0]) is not int n) continue;
                    var actual = c[3];
                    var up = !string.IsNullOrWhiteSpace(actual) && !Regex.IsMatch(actual, "disconnect|down|--", RegexOptions.IgnoreCase);
                    var p = Port(s, n); p.Up = up; p.Speed = up ? Clip(actual, 40) : null;
                }
            }
            var poe = await _sw.GetAsync(ip, "poe.cgi", ct);
            if (poe.Ok)
            {
                var html = StripScripts(poe.Text);
                var boxes = Regex.Matches(html, @"box-item__title"">([^<]+)</h3>\s*<div[^>]*>\s*<i data-d=""(\d+)""");
                foreach (Match b in boxes)
                {
                    var w = double.Parse(b.Groups[2].Value, CultureInfo.InvariantCulture) / 1000.0;
                    if (b.Groups[1].Value.Contains("Total")) s.PoeTotalWatts = w; else if (b.Groups[1].Value.Contains("Used")) s.PoeUsedWatts = w;
                }
                foreach (Match row in Regex.Matches(html, @"<td>Port (\d+)</td>\s*<td><span data-d=""(\d+)""", RegexOptions.Singleline))
                {
                    var w = double.Parse(row.Groups[2].Value, CultureInfo.InvariantCulture) / 1000.0;
                    Port(s, int.Parse(row.Groups[1].Value)).PoeWatts = Math.Round(w, 1);
                }
            }
            return s;
        }

        /// <summary>MAC Search result: the row for that MAC, last cell "Port N".</summary>
        public static int? ParseSearchPort(string? html, string mac)
        {
            if (string.IsNullOrEmpty(html)) return null;
            var i = html.LastIndexOf("</form></div>", StringComparison.Ordinal);
            var tail = i >= 0 ? html[i..] : html;
            foreach (Match row in Regex.Matches(tail, @"<tr>(.*?)</tr>", RegexOptions.Singleline))
            {
                var c = Cells(row.Groups[1].Value);
                if (c.Count >= 2 && c[0].Equals(mac, StringComparison.OrdinalIgnoreCase)) return PortNo(c[^1]);
            }
            return null;
        }

        private static string StripScripts(string? html) => Regex.Replace(html ?? "", @"<rj>.*?</rj>|<script.*?</script>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        private static List<string> Cells(string html) => Regex.Matches(html, @"<td[^>]*>(.*?)</td>", RegexOptions.Singleline)
            .Select(m => System.Net.WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]+>", " ")).Trim()).Select(x => Regex.Replace(x, @"\s+", " ")).ToList();
        private static string? After(List<string> cells, string label) { var i = cells.FindIndex(c => c.Equals(label, StringComparison.OrdinalIgnoreCase)); return i >= 0 && i + 1 < cells.Count ? cells[i + 1] : null; }
        private static int? PortNo(string s) => Regex.Match(s, @"(\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;
        private static string? Clip(string? s, int max) => s == null ? null : s.Length > max ? s[..max] : s;
    }
}
