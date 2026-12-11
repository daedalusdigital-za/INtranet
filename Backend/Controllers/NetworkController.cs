using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Authorization;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;
using ProjectTracker.API.Services.AI;
using ProjectTracker.API.Services.Network;

namespace ProjectTracker.API.Controllers
{
    /// <summary>Cortex › Network: every device ever seen on the network, the scans, and the internet speed (admins and directors).</summary>
    [ApiController]
    [Route("api/network")]
    [Authorize(Roles = "Super Admin,Admin,Director")]
    public class NetworkController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly IAiWorkerHost _host;
        public NetworkController(ApplicationDbContext db, IAiWorkerHost host) { _db = db; _host = host; }

        private const string WorkerKey = "auto.network_scan";
        private const string ArpKeySetting = "Network.ArpKey";

        [HttpGet("devices")]
        public async Task<IActionResult> Devices(CancellationToken ct)
        {
            var devices = await _db.NetworkDevices.AsNoTracking().ToListAsync(ct);
            var scans = await _db.NetworkScans.AsNoTracking().OrderByDescending(s => s.Id).Take(1).ToListAsync(ct);
            var lastDone = await _db.NetworkScans.AsNoTracking().Where(s => s.Status == "done").OrderByDescending(s => s.Id).FirstOrDefaultAsync(ct);
            var flow = (await AiWorkerFlows.LoadAsync(_db, ct)).GetValueOrDefault(WorkerKey);
            // The very first scan finds everything; "new" means new since an earlier scan.
            var firstDoneId = await _db.NetworkScans.AsNoTracking().Where(s => s.Status == "done").MinAsync(s => (int?)s.Id, ct);
            var makers = devices.Select(d => NetworkScanner.MakerPrefix(d.Mac)).Where(p => p != null).GroupBy(p => p!).ToDictionary(g => g.Key, g => g.Count());
            var rules = await NetworkScanner.LoadMakerRulesAsync(_db, ct);
            return Ok(new
            {
                running = _host.IsRunning(WorkerKey),
                scheduled = flow?.IsEnabled == true, flowId = flow?.Id,
                lastScan = scans.FirstOrDefault(), lastDoneScan = lastDone,
                devices = devices.OrderByDescending(d => d.IsOnline).ThenBy(d => NetworkScanner.IpSortKey(d.Ip))
                    .Select(d => new
                    {
                        d.Id, d.Ip, d.Mac, d.Hostname, d.NetbiosName, d.Workgroup, d.Vendor, d.DeviceType, d.TypeSource, d.Name, d.OpenPorts, d.HttpTitle, d.AiNote, d.Notes,
                        d.IsTrusted, d.IsOnline, d.LastLatencyMs, d.TimesSeen, d.FirstSeenAt, d.LastSeenAt, d.OwnerUserId, d.OwnerName, d.Location, d.SwitchIp, d.SwitchPort, d.PortSpeed, d.PoeWatts, d.PortShared, d.SwitchSeenAt,
                        makerPrefix = NetworkScanner.MakerPrefix(d.Mac), privateMac = NetworkScanner.IsPrivateMac(d.Mac),
                        sameMaker = NetworkScanner.MakerPrefix(d.Mac) is { } mp ? makers.GetValueOrDefault(mp) : 0,
                        makerRule = NetworkScanner.MakerPrefix(d.Mac) is { } mr ? rules.GetValueOrDefault(mr) : null,
                        isNew = lastDone != null && lastDone.Id != firstDoneId && d.FirstScanId == lastDone.Id
                    })
            });
        }

        [HttpGet("scans")]
        public async Task<IActionResult> Scans([FromQuery] int take = 48, CancellationToken ct = default) =>
            Ok(await _db.NetworkScans.AsNoTracking().OrderByDescending(s => s.Id).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct));

        /// <summary>Scan now (whether or not the 2-hourly schedule is on).</summary>
        [HttpPost("scan")]
        public IActionResult ScanNow()
        {
            var w = _host.Find(WorkerKey);
            if (w == null) return NotFound();
            return _host.Start(w, User.GetUserId(), "manual") ? Accepted(new { started = true }) : Conflict(new { message = "A scan is already running." });
        }

        public class DeviceIn
        {
            public string? Name { get; set; } public string? DeviceType { get; set; } public string? Notes { get; set; } public bool? IsTrusted { get; set; }
            public string? Location { get; set; }
            /// <summary>Owner: an intranet user (0 clears), or free text in OwnerName for someone without a login. Leave both null to keep.</summary>
            public int? OwnerUserId { get; set; } public string? OwnerName { get; set; }
            /// <summary>Also give every other device with the same maker prefix this type, and remember it for new ones.</summary>
            public bool ApplyToSameMaker { get; set; }
        }

        /// <summary>People to pick as a device's owner.</summary>
        /// <summary>Admins: read one page from a switch (read-only, switches only) — used to map what each model exposes.</summary>
        [HttpGet("switches/page")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> SwitchPage([FromQuery] string ip, [FromQuery] string path, [FromServices] Services.Network.RuijieSwitchClient sw, CancellationToken ct)
        {
            var isSwitch = sw.ConfiguredHosts.Contains(ip) || await _db.NetworkDevices.AnyAsync(d => d.Ip == ip && d.DeviceType == "switch", ct);
            if (!isSwitch) return BadRequest(new { error = "Not a known switch." });
            var r = await sw.GetAsync(ip, path ?? "", ct);
            return Ok(new { r.Ok, r.Status, r.Error, length = r.Text?.Length ?? 0, text = r.Text is { Length: > 60000 } t ? t[..60000] : r.Text });
        }

        /// <summary>The switch tree and ports last read from the Ruijie switches.</summary>
        [HttpGet("switches")]
        public async Task<IActionResult> Switches([FromServices] Services.Network.RuijieSwitchClient sw, CancellationToken ct)
        {
            var json = await _db.SystemSettings.AsNoTracking().Where(x => x.Key == Services.Network.SwitchMapService.MapSetting).Select(x => x.Value).FirstOrDefaultAsync(ct);
            var map = string.IsNullOrEmpty(json) ? null : System.Text.Json.JsonSerializer.Deserialize<Services.Network.SwitchMapService.SwitchMap>(json);
            var names = await _db.NetworkDevices.AsNoTracking().Where(d => d.SwitchIp != null)
                .Select(d => new { d.Id, d.Ip, d.Name, d.Hostname, d.DeviceType, d.OwnerName, d.SwitchIp, d.SwitchPort, d.IsOnline }).ToListAsync(ct);
            return Ok(new
            {
                configured = sw.Configured, running = Services.Network.SwitchMapService.Running,
                lastMessage = Services.Network.SwitchMapService.LastMessage, map,
                progress = new { done = Services.Network.SwitchMapService.Done, planned = Services.Network.SwitchMapService.Planned },
                devices = names
            });
        }

        /// <summary>Admins: read the switches now (takes a few minutes; one run at a time).</summary>
        [HttpPost("switches/read")]
        [Authorize(Roles = "Super Admin,Admin")]
        public IActionResult ReadSwitches([FromServices] Services.Network.SwitchMapService map, [FromServices] Services.Network.RuijieSwitchClient sw)
        {
            if (!sw.Configured) return Ok(new { started = false, message = "Save the switch password first (Admin settings → Integrations → Ruijie switches)." });
            if (Services.Network.SwitchMapService.Running) return Ok(new { started = false, message = "Already reading the switches." });
            _ = Task.Run(() => map.RunAsync(CancellationToken.None));
            return Ok(new { started = true, message = "Reading the switches — this takes a few minutes." });
        }

        [HttpGet("switches/find-mac")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> SwitchFindMac([FromQuery] string ip, [FromQuery] string mac, [FromServices] Services.Network.RuijieSwitchClient sw, CancellationToken ct)
        {
            var isSwitch = sw.ConfiguredHosts.Contains(ip) || await _db.NetworkDevices.AnyAsync(d => d.Ip == ip && d.DeviceType == "switch", ct);
            if (!isSwitch) return BadRequest(new { error = "Not a known switch." });
            var r = await sw.SearchMacAsync(ip, mac, ct);
            return Ok(new { r.Ok, r.Status, r.Error, text = r.Text });
        }

        [HttpGet("people")]
        public async Task<IActionResult> People(CancellationToken ct) =>
            Ok(await _db.Users.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.Name).ThenBy(u => u.Surname)
                .Select(u => new { id = u.UserId, name = (u.Name + " " + u.Surname).Trim(), u.Title }).ToListAsync(ct));

        [HttpPut("devices/{id:int}")]
        public async Task<IActionResult> Update(int id, [FromBody] DeviceIn req, CancellationToken ct)
        {
            var d = await _db.NetworkDevices.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d == null) return NotFound();
            if (req.Name != null) d.Name = string.IsNullOrWhiteSpace(req.Name) ? null : AiWorkerRun.Clip(req.Name.Trim(), 120);
            if (!string.IsNullOrWhiteSpace(req.DeviceType)) { d.DeviceType = AiWorkerRun.Clip(req.DeviceType.Trim(), 30)!; d.TypeSource = "admin"; }
            if (req.Notes != null) d.Notes = AiWorkerRun.Clip(req.Notes, 1000);
            if (req.IsTrusted != null) d.IsTrusted = req.IsTrusted.Value;
            if (req.Location != null) d.Location = string.IsNullOrWhiteSpace(req.Location) ? null : AiWorkerRun.Clip(req.Location.Trim(), 120);
            if (req.OwnerUserId is > 0)
            {
                var u = await _db.Users.AsNoTracking().Where(x => x.UserId == req.OwnerUserId).Select(x => new { Id = x.UserId, name = (x.Name + " " + x.Surname).Trim() }).FirstOrDefaultAsync(ct);
                if (u == null) return BadRequest(new { message = "That person was not found." });
                d.OwnerUserId = u.Id; d.OwnerName = u.name;
            }
            else if (req.OwnerUserId == 0 || req.OwnerName != null)
            {
                d.OwnerUserId = null;
                d.OwnerName = string.IsNullOrWhiteSpace(req.OwnerName) ? null : AiWorkerRun.Clip(req.OwnerName.Trim(), 120);
            }
            d.UpdatedAt = DateTime.UtcNow;
            var alsoChanged = 0;
            if (req.ApplyToSameMaker && !string.IsNullOrWhiteSpace(req.DeviceType) && NetworkScanner.MakerPrefix(d.Mac) is { } prefix)
            {
                // Same maker prefix → same kind of device (all the Yealink phones at once). Admin choices on other devices are left alone.
                foreach (var o in await _db.NetworkDevices.Where(x => x.Id != d.Id && x.Mac != null && x.Mac.StartsWith(prefix) && x.TypeSource != "admin").ToListAsync(ct))
                { o.DeviceType = d.DeviceType; o.TypeSource = "rule"; o.UpdatedAt = d.UpdatedAt; alsoChanged++; }
                var rules = await NetworkScanner.LoadMakerRulesAsync(_db, ct);
                rules[prefix] = d.DeviceType;
                await SetAsync(NetworkScanner.MakerRulesSetting, System.Text.Json.JsonSerializer.Serialize(rules), ct);
            }
            await _db.SaveChangesAsync(ct);
            return Ok(new { device = d, alsoChanged });
        }

        public class SettingsIn { public string? Subnets { get; set; } public string? Gateway { get; set; } }

        [HttpGet("settings")]
        public async Task<IActionResult> GetSettings(CancellationToken ct)
        {
            var s = await _db.SystemSettings.AsNoTracking().Where(x => x.Key.StartsWith("Network.")).ToDictionaryAsync(x => x.Key, x => x.Value, ct);
            return Ok(new
            {
                subnets = s.GetValueOrDefault(NetworkScanner.SubnetsSetting) ?? NetworkScanner.DefaultSubnets,
                gateway = s.GetValueOrDefault(NetworkScanner.GatewaySetting) ?? NetworkScanner.DefaultGateway,
                arpKey = await ArpKeyAsync(ct)
            });
        }

        [HttpPut("settings")]
        [Authorize(Roles = "Super Admin,Admin")]
        public async Task<IActionResult> PutSettings([FromBody] SettingsIn req, CancellationToken ct)
        {
            if (req.Subnets != null)
            {
                if (NetworkScanner.Expand(req.Subnets).Count is 0 or > 4096) return BadRequest(new { message = "Give one or more IPv4 ranges like 192.168.10.0/23 (up to 4,096 addresses)." });
                await SetAsync(NetworkScanner.SubnetsSetting, req.Subnets.Trim(), ct);
            }
            if (req.Gateway != null) await SetAsync(NetworkScanner.GatewaySetting, req.Gateway.Trim(), ct);
            await _db.SaveChangesAsync(ct);
            return Ok();
        }

        /// <summary>
        /// MAC addresses from the Windows server's ARP table (the backend runs in Docker and cannot see them itself).
        /// Body: the text of `arp -a`. Header X-Network-Key: the key shown on Cortex › Network. See tools/network/push-arp.ps1.
        /// </summary>
        [HttpPost("arp")]
        [AllowAnonymous]
        [Consumes("text/plain", "application/json", "application/octet-stream")]
        public async Task<IActionResult> Arp(CancellationToken ct)
        {
            var key = await ArpKeyAsync(ct);
            if (!Request.Headers.TryGetValue("X-Network-Key", out var given) || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(given.ToString()), System.Text.Encoding.UTF8.GetBytes(key)))
                return Unauthorized();
            using var reader = new StreamReader(Request.Body);
            var text = await reader.ReadToEndAsync(ct);
            var now = DateTime.UtcNow; var n = 0;
            foreach (Match m in Regex.Matches(text, @"(\d{1,3}(?:\.\d{1,3}){3})\s+([0-9a-fA-F]{2}(?:[-:][0-9a-fA-F]{2}){5})\s+dynamic", RegexOptions.IgnoreCase))
            {
                var mac = m.Groups[2].Value.Replace('-', ':').ToUpperInvariant();
                if (mac.StartsWith("FF:FF") || mac.StartsWith("01:00:5E")) continue;
                NetworkScanner.ArpCache[m.Groups[1].Value] = (mac, now);
                n++;
            }
            // Fill in MACs on devices online at those addresses now.
            var ips = NetworkScanner.ArpCache.Where(x => x.Value.At == now).Select(x => x.Key).ToList();
            foreach (var d in await _db.NetworkDevices.Where(d => d.Mac == null && d.IsOnline && ips.Contains(d.Ip)).ToListAsync(ct))
            { d.Mac = NetworkScanner.ArpCache[d.Ip].Mac; d.UpdatedAt = now; }
            await _db.SaveChangesAsync(ct);
            return Ok(new { received = n });
        }

        private async Task<string> ArpKeyAsync(CancellationToken ct)
        {
            var s = await _db.SystemSettings.FirstOrDefaultAsync(x => x.Key == ArpKeySetting, ct);
            if (s?.Value is { Length: > 20 } k) return k;
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            await SetAsync(ArpKeySetting, key, ct);
            await _db.SaveChangesAsync(ct);
            return key;
        }

        private async Task SetAsync(string key, string value, CancellationToken ct)
        {
            var s = await _db.SystemSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
            if (s == null) { s = new SystemSetting { Key = key, Description = "Cortex › Network scan" }; _db.SystemSettings.Add(s); }
            s.Value = value; s.UpdatedAt = DateTime.UtcNow; s.UpdatedBy = User.Identity?.Name;
        }
    }
}
