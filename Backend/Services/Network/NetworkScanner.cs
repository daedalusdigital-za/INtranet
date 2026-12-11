using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Network;

namespace ProjectTracker.API.Services.Network
{
    /// <summary>What one live address answered with.</summary>
    public sealed class HostProbe
    {
        public required string Ip { get; init; }
        public int? LatencyMs { get; set; }
        public List<int> OpenPorts { get; } = new();
        public string? Hostname { get; set; }
        public string? NetbiosName { get; set; }
        public string? Workgroup { get; set; }
        public string? Mac { get; set; }
        public string? HttpTitle { get; set; }
        /// <summary>The maker, when the device's web page or server says so (Yealink, Tiandy, Ruijie …).</summary>
        public string? Brand { get; set; }
    }

    public sealed record SpeedResult(double? DownloadMbps, double? UploadMbps, int? LatencyMs, string? PublicIp, string? Error);

    /// <summary>
    /// The company's own "Angry IP Scanner": sweeps the configured subnets from the server, in parallel — ping, a set of
    /// TCP ports (PCs, servers, printers, NAS, cameras/NVRs, network gear, iPhones), reverse DNS, NetBIOS name + MAC,
    /// and the title of any web page the device serves. Then an internet speed test from the server's line.
    /// MAC addresses: NetBIOS gives them for Windows/Samba devices; the server's ARP table can be pushed to
    /// api/network/arp (tools/network/push-arp.ps1) for the rest, since the backend runs inside Docker.
    /// </summary>
    public static class NetworkScanner
    {
        public const string SubnetsSetting = "Network.Subnets";
        public const string GatewaySetting = "Network.Gateway";
        public const string DefaultSubnets = "192.168.10.0/23";
        public const string DefaultGateway = "192.168.10.1";

        /// <summary>Ports that say what a device is. 554/8000/8899/37777/34567 = IP cameras and NVRs (RTSP, Hikvision, ONVIF, Dahua, Xiongmai); 62078 = iPhone.</summary>
        public static readonly int[] Ports = { 21, 22, 23, 53, 80, 135, 139, 443, 445, 515, 548, 554, 631, 1883, 3389, 5000, 5001, 8000, 8080, 8443, 8554, 8899, 9100, 5060, 5061, 34567, 37777, 62078 };

        /// <summary>ARP entries pushed from the Windows server (ip → mac, when).</summary>
        public static readonly ConcurrentDictionary<string, (string Mac, DateTime At)> ArpCache = new();

        public static List<IPAddress> Expand(string subnets)
        {
            var list = new List<IPAddress>();
            foreach (var part in subnets.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var bits = part.Split('/');
                if (!IPAddress.TryParse(bits[0], out var baseIp) || baseIp.AddressFamily != AddressFamily.InterNetwork) continue;
                var prefix = bits.Length > 1 && int.TryParse(bits[1], out var p) ? Math.Clamp(p, 16, 32) : 24;
                var b = baseIp.GetAddressBytes();
                uint addr = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
                uint mask = prefix == 32 ? uint.MaxValue : ~((1u << (32 - prefix)) - 1);
                uint net = addr & mask, bcast = net | ~mask;
                for (uint a = prefix >= 31 ? net : net + 1; a <= (prefix >= 31 ? bcast : bcast - 1); a++)
                    list.Add(new IPAddress(new[] { (byte)(a >> 24), (byte)(a >> 16), (byte)(a >> 8), (byte)a }));
            }
            return list.DistinctBy(i => i.ToString()).ToList();
        }

        /// <summary>Sweep every address; returns the live ones.</summary>
        public static async Task<List<HostProbe>> SweepAsync(IReadOnlyList<IPAddress> addresses, int parallel, CancellationToken ct)
        {
            var found = new ConcurrentBag<HostProbe>();
            using var gate = new SemaphoreSlim(parallel);
            await Task.WhenAll(addresses.Select(async ip =>
            {
                await gate.WaitAsync(ct);
                try { var h = await ProbeAsync(ip, ct); if (h != null) found.Add(h); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { }
                finally { gate.Release(); }
            }));
            return found.OrderBy(h => IpSortKey(h.Ip)).ToList();
        }

        public static long IpSortKey(string ip) => IPAddress.TryParse(ip, out var a) ? a.GetAddressBytes().Aggregate(0L, (s, b) => s * 256 + b) : 0;

        private static async Task<HostProbe?> ProbeAsync(IPAddress ip, CancellationToken ct)
        {
            var h = new HostProbe { Ip = ip.ToString() };
            var answered = false;
            var pingTask = Task.Run(async () =>
            {
                try
                {
                    using var ping = new Ping();
                    for (var i = 0; i < 2; i++)
                    {
                        var r = await ping.SendPingAsync(ip, 700);
                        if (r.Status == IPStatus.Success) return (int?)Math.Max(1, (int)r.RoundtripTime);
                    }
                }
                catch { }
                return null;
            }, ct);
            var portResults = await Task.WhenAll(Ports.Select(async port => (port, state: await TcpAsync(ip, port, 800, ct))));
            h.LatencyMs = await pingTask;
            foreach (var (port, state) in portResults) { if (state == 1) h.OpenPorts.Add(port); if (state != 0) answered = true; }
            if (h.LatencyMs == null && !answered) return null;

            // Details only for live hosts, all at once.
            var dnsTask = ReverseDnsAsync(ip);
            var nbTask = NetbiosAsync(ip, ct);
            var webPort = new[] { 80, 8080, 8000, 443, 8443, 5000, 5001 }.FirstOrDefault(p => h.OpenPorts.Contains(p));
            var titleTask = webPort == 0 ? Task.FromResult<(string? Text, string? Brand)?>(null) : HttpTitleAsync(ip, webPort, ct);
            h.Hostname = await dnsTask;
            var nb = await nbTask;
            if (nb != null) { h.NetbiosName = nb.Value.Name; h.Workgroup = nb.Value.Group; h.Mac = nb.Value.Mac; }
            var web = await titleTask;
            h.HttpTitle = web?.Text; h.Brand = web?.Brand;
            if (h.Mac == null && ArpCache.TryGetValue(h.Ip, out var arp) && DateTime.UtcNow - arp.At < TimeSpan.FromHours(6)) h.Mac = arp.Mac;
            return h;
        }

        /// <summary>1 = open, -1 = refused (host is there), 0 = no answer.</summary>
        private static async Task<int> TcpAsync(IPAddress ip, int port, int timeoutMs, CancellationToken ct)
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            try { await s.ConnectAsync(ip, port, cts.Token); return 1; }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) { return -1; }
            catch { return 0; }
        }

        private static async Task<string?> ReverseDnsAsync(IPAddress ip)
        {
            try
            {
                var t = Dns.GetHostEntryAsync(ip);
                if (await Task.WhenAny(t, Task.Delay(1500)) != t) return null;
                var name = t.Result.HostName;
                return string.IsNullOrWhiteSpace(name) || name == ip.ToString() ? null : name.TrimEnd('.');
            }
            catch { return null; }
        }

        /// <summary>NetBIOS node status (UDP 137): the computer name, its workgroup and its MAC address.</summary>
        private static async Task<(string? Name, string? Group, string? Mac)?> NetbiosAsync(IPAddress ip, CancellationToken ct)
        {
            try
            {
                var q = new byte[50];
                q[0] = 0x13; q[1] = 0x37; q[5] = 1; // id, flags 0, 1 question
                q[12] = 0x20;
                var name = new byte[16]; name[0] = (byte)'*';
                for (var i = 0; i < 16; i++) { q[13 + i * 2] = (byte)('A' + (name[i] >> 4)); q[14 + i * 2] = (byte)('A' + (name[i] & 0xF)); }
                q[45] = 0; q[46] = 0; q[47] = 0x21; q[48] = 0; q[49] = 1; // NBSTAT, IN
                using var udp = new UdpClient();
                await udp.SendAsync(q, q.Length, new IPEndPoint(ip, 137));
                var recv = udp.ReceiveAsync(ct).AsTask();
                if (await Task.WhenAny(recv, Task.Delay(1000, ct)) != recv) return null;
                var r = recv.Result.Buffer;
                if (r.Length < 57) return null;
                int count = r[56], off = 57;
                string? computer = null, group = null;
                for (var i = 0; i < count && off + 18 <= r.Length; i++, off += 18)
                {
                    var n = Encoding.ASCII.GetString(r, off, 15).Trim();
                    var suffix = r[off + 15];
                    var isGroup = (r[off + 16] & 0x80) != 0;
                    if (suffix == 0x00 && !isGroup) computer ??= n;
                    if (suffix == 0x00 && isGroup) group ??= n;
                }
                string? mac = null;
                if (off + 6 <= r.Length)
                {
                    var m = r.Skip(off).Take(6).ToArray();
                    if (m.Any(b => b != 0)) mac = string.Join(":", m.Select(b => b.ToString("X2")));
                }
                return (computer, group, mac);
            }
            catch { return null; }
        }

        private static readonly HttpClient Web = new(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, AllowAutoRedirect = true, MaxAutomaticRedirections = 3 })
        { Timeout = TimeSpan.FromSeconds(3) };

        private static readonly HttpClient WebFirst = new(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(3) };

        /// <summary>Makers we can tell from a device's web page, server header or login redirect.</summary>
        private static readonly (string Pattern, string Brand)[] Brands =
        {
            (@"yealink|servlet\?m=mod_listener", "Yealink"), (@"tiandy", "Tiandy"), (@"grandstream", "Grandstream"), (@"fanvil", "Fanvil"),
            (@"polycom", "Poly"), (@"\bsnom\b", "Snom"), (@"ruijie|reyee", "Ruijie"), (@"hikvision", "Hikvision"), (@"dahua", "Dahua"),
            (@"ubiquiti|unifi", "Ubiquiti"), (@"mikrotik|routeros", "MikroTik"), (@"tp-?link", "TP-Link"), (@"ricoh|web image monitor", "Ricoh"), (@"synology", "Synology"), (@"qnap", "QNAP"),
        };

        /// <summary>The page title, server header and maker of whatever answers on a web port (follows one login redirect).</summary>
        private static async Task<(string? Text, string? Brand)?> HttpTitleAsync(IPAddress ip, int port, CancellationToken ct)
        {
            var scheme = port is 443 or 8443 or 5001 ? "https" : "http";
            var url = new Uri($"{scheme}://{ip}:{port}/");
            string server = "", location = "", html = "";
            try
            {
                using var first = await WebFirst.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                server = first.Headers.Server.ToString();
                location = first.Headers.Location?.ToString() ?? "";
                var final = first;
                HttpResponseMessage? followed = null;
                if ((int)first.StatusCode is >= 300 and < 400 && location.Length > 0)
                {
                    try { followed = await Web.GetAsync(new Uri(url, location), HttpCompletionOption.ResponseHeadersRead, ct); final = followed; if (server.Length == 0) server = followed.Headers.Server.ToString(); }
                    catch { /* the redirect alone may name the maker */ }
                }
                try
                {
                    var buf = new byte[32768];
                    await using var st = await final.Content.ReadAsStreamAsync(ct);
                    var n = 0; int r;
                    while (n < buf.Length && (r = await st.ReadAsync(buf.AsMemory(n), ct)) > 0) n += r;
                    html = Encoding.UTF8.GetString(buf, 0, n);
                }
                catch { }
                followed?.Dispose();
            }
            catch { if (server.Length == 0 && location.Length == 0) return null; }
            var t = Regex.Match(html, @"<title[^>]*>\s*([^<]{1,120})", RegexOptions.IgnoreCase).Groups[1].Value.Trim();
            var evidence = $"{t} {server} {location} {html}";
            var brand = Brands.FirstOrDefault(b => Regex.IsMatch(evidence, b.Pattern, RegexOptions.IgnoreCase)).Brand;
            var parts = new[] { WebUtility.HtmlDecode(t), server, brand }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct();
            var s = string.Join(" | ", parts);
            return (s.Length == 0 ? null : s.Length > 290 ? s[..290] : s, brand);
        }

        /// <summary>What kind of device this is, from the evidence alone (the AI model settles the rest).</summary>
        public static string Classify(HostProbe h, string gateway)
        {
            var p = h.OpenPorts.ToHashSet();
            var text = $"{h.HttpTitle} {h.Hostname} {h.NetbiosName}".ToLowerInvariant();
            bool T(string pattern) => Regex.IsMatch(text, pattern);
            if (h.Ip == gateway) return "router";
            if (T(@"\b(nvr|dvr|xvr)\b")) return "nvr";
            if (T(@"hikvision|dahua|tiandy|net video browser|ipc\b|ip ?cam|network camera|webcam|axis|uniview|reolink|ezviz|imou|hik-?connect|camera") || p.Contains(37777) || p.Contains(34567)
                || (p.Contains(554) && (p.Contains(8000) || p.Contains(8899) || p.Contains(80)) && !p.Contains(445))) return "camera";
            // Desk (VoIP) phones: Yealink and friends, or anything answering SIP.
            if (T(@"yealink|grandstream|fanvil|polycom|\bpoly\b|\bsnom\b|cisco spa|voip|sip ?phone") || p.Contains(5060) || p.Contains(5061)) return "voip_phone";
            if (p.Contains(9100) || p.Contains(515) || T(@"printer|laserjet|officejet|kyocera|ricoh|web image monitor|\brnp[0-9a-f]{12}\b|canon|brother|epson|xerox|konica|bizhub|sharp mx|lexmark")) return "printer";
            if (T(@"synology|diskstation|qnap|truenas|freenas|readynas|\bnas\b|terramaster|asustor")) return "nas";
            if (T(@"unifi|access point|\bap\b|ruckus|aruba|omada|\beap\d|airos|cambium|wi-?fi")) return "access_point";
            if (T(@"switch|procurve|prosafe|jetstream|\bsg\d{3}|catalyst|comware|smart managed")) return "switch";
            if (T(@"router|mikrotik|routeros|fortigate|pfsense|opnsense|sophos|draytek|sonicwall|meraki|firewall")) return "router";
            if (T(@"ipad|galaxy-?tab|\btab\b|tablet")) return "tablet";
            if (T(@"smart ?tv|bravia|webos|tizen|roku|chromecast|android ?tv|hisense|\btv\b")) return "tv";
            if (p.Contains(62078) || T(@"iphone|android|galaxy|samsung-?sm|huawei|redmi|xiaomi|oppo|vivo|pixel|honor")) return "phone";
            if (T(@"\b(srv|server|dc\d*|sql|exch|hyper-?v|esxi|vcenter|proxmox)") || (p.Contains(22) && !p.Contains(445) && !p.Contains(3389))) return "server";
            if (p.Contains(3389) || p.Contains(445) || p.Contains(135) || h.NetbiosName != null)
                return T(@"\b(lt|laptop|nb|book|lap)[-\d]|laptop|notebook|book\b") ? "laptop" : "pc";
            if (p.Contains(1883)) return "iot";
            return "unknown";
        }

        /// <summary>Internet speed from the server's line (Cloudflare's public speed test endpoints; nothing of ours is sent).</summary>
        public static async Task<SpeedResult> SpeedTestAsync(CancellationToken ct)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("intranet-network-scan/1.0");
            int? latency = null; string? ip = null; double? down = null, up = null; var errors = new List<string>();
            try
            {
                var best = int.MaxValue;
                for (var i = 0; i < 5; i++)
                {
                    var sw = Stopwatch.StartNew();
                    using var r = await http.GetAsync("https://speed.cloudflare.com/__down?bytes=0", ct);
                    best = Math.Min(best, (int)sw.ElapsedMilliseconds);
                }
                latency = best;
                var trace = await http.GetStringAsync("https://speed.cloudflare.com/cdn-cgi/trace", ct);
                ip = Regex.Match(trace, @"^ip=(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
            }
            catch (Exception ex) { errors.Add("latency: " + ex.Message); }
            try
            {
                const int bytes = 25_000_000;
                var sw = Stopwatch.StartNew();
                using var r = await http.GetAsync($"https://speed.cloudflare.com/__down?bytes={bytes}", HttpCompletionOption.ResponseHeadersRead, ct);
                await using var st = await r.Content.ReadAsStreamAsync(ct);
                var buf = new byte[81920]; long total = 0; int n;
                while ((n = await st.ReadAsync(buf, ct)) > 0) total += n;
                down = Math.Round(total * 8 / sw.Elapsed.TotalSeconds / 1_000_000, 1);
            }
            catch (Exception ex) { errors.Add("download: " + ex.Message); }
            try
            {
                var payload = new byte[10_000_000];
                Random.Shared.NextBytes(payload);
                var sw = Stopwatch.StartNew();
                using var r = await http.PostAsync("https://speed.cloudflare.com/__up", new ByteArrayContent(payload), ct);
                r.EnsureSuccessStatusCode();
                up = Math.Round(payload.Length * 8 / sw.Elapsed.TotalSeconds / 1_000_000, 1);
            }
            catch (Exception ex) { errors.Add("upload: " + ex.Message); }
            return new SpeedResult(down, up, latency, string.IsNullOrEmpty(ip) ? null : ip, errors.Count == 0 ? null : string.Join("; ", errors));
        }

        public const string MakerRulesSetting = "Network.MakerRules";

        /// <summary>First three bytes of a MAC (the maker's prefix), or null for a private (randomised) MAC.</summary>
        public static string? MakerPrefix(string? mac)
        {
            if (string.IsNullOrEmpty(mac) || mac.Length < 8 || IsPrivateMac(mac)) return null;
            return mac[..8].ToUpperInvariant();
        }

        /// <summary>Phones and laptops hide their real MAC behind a random one (second hex digit 2, 6, A or E).</summary>
        public static bool IsPrivateMac(string? mac) => mac != null && mac.Length >= 2 && "26AEae".Contains(mac[1]);

        /// <summary>Type from the MAC: a maker prefix an admin taught us, else a private MAC on a device with nothing open is almost always a mobile phone.</summary>
        public static string? ByMac(string? mac, IReadOnlyDictionary<string, string> rules)
        {
            var prefix = MakerPrefix(mac);
            if (prefix != null && rules.TryGetValue(prefix, out var t)) return t;
            return IsPrivateMac(mac) ? "phone" : null;
        }

        public static async Task<Dictionary<string, string>> LoadMakerRulesAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var json = await db.SystemSettings.AsNoTracking().Where(x => x.Key == MakerRulesSetting).Select(x => x.Value).FirstOrDefaultAsync(ct);
            try { return string.IsNullOrWhiteSpace(json) ? new() : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(); }
            catch { return new(); }
        }

        /// <summary>
        /// Merge one sweep into the device list: match by MAC, then NetBIOS name, then host name, then IP (only for a
        /// device that has no stronger identity). Returns the devices touched and how many are new.
        /// </summary>
        public static async Task<(List<NetworkDevice> Seen, int New, int WentOffline)> MergeAsync(ApplicationDbContext db, NetworkScan scan, List<HostProbe> hosts, string gateway, CancellationToken ct)
        {
            var devices = await db.NetworkDevices.ToListAsync(ct);
            var makerRules = await LoadMakerRulesAsync(db, ct);
            var seen = new List<NetworkDevice>();
            var newCount = 0;
            var now = DateTime.UtcNow;
            foreach (var h in hosts)
            {
                NetworkDevice? d = null;
                if (h.Mac != null) d = devices.FirstOrDefault(x => string.Equals(x.Mac, h.Mac, StringComparison.OrdinalIgnoreCase));
                if (d == null && h.NetbiosName != null) d = devices.FirstOrDefault(x => string.Equals(x.NetbiosName, h.NetbiosName, StringComparison.OrdinalIgnoreCase) && (x.Mac == null || h.Mac == null));
                if (d == null && h.Hostname != null) d = devices.FirstOrDefault(x => string.Equals(x.Hostname, h.Hostname, StringComparison.OrdinalIgnoreCase) && (x.Mac == null || h.Mac == null));
                if (d == null) d = devices.FirstOrDefault(x => x.Ip == h.Ip && (x.Mac == null || h.Mac == null) && (x.NetbiosName == null || h.NetbiosName == null || x.NetbiosName == h.NetbiosName));
                if (d != null && seen.Contains(d)) d = null; // two live hosts never collapse into one device
                if (d == null)
                {
                    d = new NetworkDevice { FirstSeenAt = now, FirstScanId = scan.Id, Ip = h.Ip };
                    db.NetworkDevices.Add(d); devices.Add(d); newCount++;
                }
                d.Ip = h.Ip; d.Mac = h.Mac ?? d.Mac; d.Hostname = h.Hostname ?? d.Hostname; d.NetbiosName = h.NetbiosName ?? d.NetbiosName;
                d.Workgroup = h.Workgroup ?? d.Workgroup; d.HttpTitle = h.HttpTitle ?? d.HttpTitle; d.Vendor = h.Brand ?? d.Vendor;
                d.OpenPorts = h.OpenPorts.Count == 0 ? d.OpenPorts : string.Join(",", h.OpenPorts);
                d.LastLatencyMs = h.LatencyMs; d.IsOnline = true; d.LastSeenAt = now; d.LastScanId = scan.Id; d.TimesSeen++; d.UpdatedAt = now;
                if (d.TypeSource != "admin")
                {
                    // Rules win when they recognise it; otherwise keep what the AI model decided earlier.
                    var t = Classify(h, gateway);
                    if (t == "unknown") t = ByMac(d.Mac, makerRules) ?? "unknown";
                    if (t != "unknown") { d.DeviceType = t; d.TypeSource = "rule"; }
                    else if (d.TypeSource != "ai") d.DeviceType = "unknown";
                }
                seen.Add(d);
            }
            var offline = 0;
            foreach (var d in devices.Where(x => x.IsOnline && !seen.Contains(x))) { d.IsOnline = false; d.UpdatedAt = now; offline++; }
            await db.SaveChangesAsync(ct);
            foreach (var d in seen) db.NetworkSightings.Add(new NetworkSighting { DeviceId = d.Id, ScanId = scan.Id, Ip = d.Ip, SeenAt = now });
            await db.SaveChangesAsync(ct);
            return (seen, newCount, offline);
        }
    }
}
