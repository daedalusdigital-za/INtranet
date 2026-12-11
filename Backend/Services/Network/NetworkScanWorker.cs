using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Models.AI;
using ProjectTracker.API.Models.Network;
using ProjectTracker.API.Services.AI;

namespace ProjectTracker.API.Services.Network
{
    /// <summary>
    /// AI worker: scan the network every 2 hours, add every new device to the map, let the model name what the rules
    /// cannot place, then test the internet line. Shown in Cortex › Network; the coming security flow builds on it.
    /// </summary>
    public sealed class NetworkScanWorker : IAiWorker
    {
        public AiWorkerInfo Info { get; } = new("auto.network_scan", "network-scan", "Network scan: every device on our network + internet speed", "IT", "admin",
            "IT (nobody keeps this list today)", "No inventory of what connects to the network: routers, switches, Wi-Fi points, PCs, laptops, servers/NAS, printers, IP cameras/NVRs and phones.",
            "Every 2 hours, sweeps the office network from the server (ping, ports, names, NetBIOS/MAC, web page titles), adds every device it has never seen, marks who is connected now, and the model says what each unrecognised device is. Then it tests the internet download and upload speed. See Cortex › Network.",
            "Does it", "Every 2 hours", AiInsightCatalog.Overseer, AiInsightCatalog.Gemma);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Every(now, last, 120);

        private static readonly string[] Types = { "router", "switch", "access_point", "pc", "laptop", "server", "nas", "printer", "camera", "nvr", "phone", "voip_phone", "tablet", "tv", "iot", "other", "unknown" };

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var settings = await db.SystemSettings.AsNoTracking().Where(s => s.Key.StartsWith("Network.")).ToDictionaryAsync(s => s.Key, s => s.Value, run.Ct);
            var subnets = settings.GetValueOrDefault(NetworkScanner.SubnetsSetting) is { Length: > 0 } sn ? sn : NetworkScanner.DefaultSubnets;
            var gateway = settings.GetValueOrDefault(NetworkScanner.GatewaySetting) is { Length: > 0 } gw ? gw : NetworkScanner.DefaultGateway;
            var firstEver = !await db.NetworkScans.AnyAsync(s => s.Status == "done", run.Ct);

            var scan = new NetworkScan { Subnets = subnets, Trigger = "ai-worker", StartedAt = DateTime.UtcNow };
            db.NetworkScans.Add(scan);
            await db.SaveChangesAsync(run.Ct);
            try
            {
                var addresses = NetworkScanner.Expand(subnets);
                scan.AddressesScanned = addresses.Count;
                var hosts = await NetworkScanner.SweepAsync(addresses, 48, run.Ct);
                var (seen, added, offline) = await NetworkScanner.MergeAsync(db, scan, hosts, gateway, run.Ct);
                scan.DevicesFound = seen.Count; scan.NewDevices = added; scan.WentOffline = offline;
                run.Items = seen.Count;

                // The model places what the rules could not (and gives every new device a short description).
                var ask = seen.Where(d => d.TypeSource != "admin" && (d.DeviceType == "unknown" || d.FirstScanId == scan.Id && d.AiNote == null)).Take(120).ToList();
                if (ask.Count > 0)
                {
                    await run.WarmAsync();
                    var batches = ask.Chunk(20).ToList();
                    var replies = await Task.WhenAll(batches.Select(async b =>
                    {
                        var lines = b.Select(d => $"{d.Id} | ip {d.Ip} | host {d.Hostname ?? "-"} | netbios {d.NetbiosName ?? "-"} | mac {d.Mac ?? "-"} | maker {d.Vendor ?? "-"} | ports {d.OpenPorts ?? "-"} | web {d.HttpTitle ?? "-"} | rules say {d.DeviceType}");
                        var text = await run.AskAsync(
                            "You identify devices on a South African company's office network from scan evidence. Types: " + string.Join(", ", Types) +
                            ". Hints: 554/8000/8899/37777/34567 or Hikvision/Dahua = camera or nvr; 9100/515/631 = printer; 62078 = iPhone; 3389/445 = Windows pc/laptop/server; 5000/5001 = Synology NAS; Tiandy = camera; Yealink/Grandstream/Fanvil or 5060 = voip_phone (desk phone); phone means a mobile phone; a private MAC (second hex digit 2/6/A/E) with nothing open is usually a mobile phone. " +
                            "Reply JSON array only: [{\"id\":1,\"type\":\"printer\",\"what\":\"short description, e.g. HP LaserJet in reception\",\"sure\":0.8}]. Use unknown when the evidence is too thin.",
                            "id | evidence\n" + string.Join("\n", lines), 1500, spread: true);
                        return AiWorkerRun.Json(text) as JsonArray;
                    }));
                    foreach (var item in replies.Where(r => r != null).SelectMany(r => r!).OfType<JsonObject>())
                    {
                        var id = item["id"] is JsonValue iv && iv.TryGetValue<int>(out var i) ? i : 0;
                        var d = ask.FirstOrDefault(x => x.Id == id);
                        if (d == null) continue;
                        var type = item["type"]?.ToString()?.ToLowerInvariant().Replace(" ", "_");
                        var sure = item["sure"] is JsonValue sv && sv.TryGetValue<double>(out var s) ? s : 0.5;
                        if (type != null && Types.Contains(type) && type != "unknown" && d.DeviceType == "unknown" && sure >= 0.5) { d.DeviceType = type; d.TypeSource = "ai"; }
                        d.AiNote = AiWorkerRun.Clip(item["what"]?.ToString(), 500);
                    }
                    scan.ModelName = AiWorkerRun.Clip(string.Join(", ", run.ModelsUsed.Distinct()), 80);
                }

                // New devices after the first scan go to the Welly inbox, so IT sees who joined the network.
                if (!firstEver)
                    foreach (var d in seen.Where(x => x.FirstScanId == scan.Id))
                        await run.ProposeAsync("dev:" + d.Id, $"New device on the network: {d.AiNote ?? d.NetbiosName ?? d.Hostname ?? d.Ip}",
                            $"{Label(d.DeviceType)} at {d.Ip}" + (d.Mac != null ? $", MAC {d.Mac}" : "") + ". First seen " + AiSchedule.SastNow().ToString("d MMM HH:mm") + ".",
                            null, "none", null, 0.7, AiProposalStatus.Pending,
                            new[] { ("IP", (string?)d.Ip, (string?)null), ("Open ports", d.OpenPorts, null), ("Web page", d.HttpTitle, null) }, "/cortex/network");
                await db.SaveChangesAsync(run.Ct);

                // Internet line, straight after the sweep.
                var speed = await NetworkScanner.SpeedTestAsync(run.Ct);
                scan.DownloadMbps = speed.DownloadMbps; scan.UploadMbps = speed.UploadMbps; scan.InternetLatencyMs = speed.LatencyMs;
                scan.PublicIp = speed.PublicIp; scan.SpeedTestError = AiWorkerRun.Clip(speed.Error, 300);
                scan.Status = "done"; scan.FinishedAt = DateTime.UtcNow;
                run.Note = $"{seen.Count} devices connected, {added} new, {offline} went offline; internet ↓{speed.DownloadMbps?.ToString("0.#") ?? "?"} ↑{speed.UploadMbps?.ToString("0.#") ?? "?"} Mbit/s";
                await db.SaveChangesAsync(run.Ct);
            }
            catch (Exception ex)
            {
                scan.Status = "failed"; scan.Error = AiWorkerRun.Clip(ex.Message, 1000); scan.FinishedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(CancellationToken.None);
                throw;
            }
        }

        public static string Label(string t) => t switch
        {
            "access_point" => "Wi-Fi point", "pc" => "PC", "nas" => "NAS", "nvr" => "NVR / camera recorder", "iot" => "Smart device", "phone" => "Mobile phone", "voip_phone" => "Desk phone (VoIP)", "tablet" => "Tablet", "tv" => "TV / screen", "other" => "Other",
            _ => char.ToUpperInvariant(t[0]) + t[1..]
        };
    }
}
