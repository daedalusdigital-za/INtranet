using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;

namespace ProjectTracker.API.Services.Pbx
{
    /// <summary>
    /// Every 5 minutes (only when the Grandstream UCM is set up on Admin settings → Integrations):
    ///  • pulls new call records (CDR) into CallRecords, so call history no longer needs a CSV import;
    ///  • reads every extension's status and IP, kept in memory for the PBX page, and names the desk phone
    ///    at that IP on Cortex › Network ("Ext 104 · Mamo Khoza", owner from the extension's user).
    /// A PBX problem is logged once per kind and never stops the app.
    /// </summary>
    public sealed class UcmSyncService : BackgroundService
    {
        public const string CdrSyncedUntilSetting = "Pbx.CdrSyncedUntil";
        private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan Sast = TimeSpan.FromHours(2);

        private readonly IServiceScopeFactory _scopes;
        private readonly UcmClient _ucm;
        private readonly ILogger<UcmSyncService> _log;
        private string? _lastLoggedError;

        /// <summary>Last extension list read from the UCM (for the PBX page between syncs).</summary>
        public static List<UcmExtension>? Extensions { get; private set; }
        public static DateTime? ExtensionsAt { get; private set; }
        public static DateTime? LastCdrSyncAt { get; private set; }
        public static int LastCdrAdded { get; private set; }

        private bool _backfilled;
        public UcmSyncService(IServiceScopeFactory scopes, UcmClient ucm, ILogger<UcmSyncService> log) { _scopes = scopes; _ucm = ucm; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken stop)
        {
            await Task.Delay(TimeSpan.FromSeconds(45), stop);
            while (!stop.IsCancellationRequested)
            {
                if (_ucm.Configured)
                {
                    try { await SyncOnceAsync(stop); }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                    catch (Exception ex) { _log.LogWarning(ex, "UCM sync failed"); }
                    if (!_backfilled)
                    {
                        try { var m = await BackfillRecordingsAsync(stop); _backfilled = !m.StartsWith("stopped"); }
                        catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                        catch (Exception ex) { _log.LogWarning(ex, "UCM recordings back-fill failed"); }
                    }
                    if (_ucm.LastError != null && _ucm.LastError != _lastLoggedError) _log.LogWarning("Grandstream UCM: {Error}", _ucm.LastError);
                    _lastLoggedError = _ucm.LastError;
                }
                try { await Task.Delay(Every, stop); } catch (OperationCanceledException) { break; }
            }
        }

        /// <summary>One pass: extensions, then call records. Returns what happened, for the "Sync now" button.</summary>
        public async Task<(bool Ok, string Message)> SyncOnceAsync(CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var ext = await SyncExtensionsAsync(db, ct);
            if (!ext.Ok) return ext;
            var cdr = await SyncCdrAsync(db, ct);
            return (cdr.Ok, ext.Message + " " + cdr.Message);
        }

        private async Task<(bool Ok, string Message)> SyncExtensionsAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var r = await _ucm.ExtensionsAsync(ct);
            if (!r.Ok) return (false, r.Error!);
            Extensions = r.Value; ExtensionsAt = DateTime.UtcNow;

            // Name the desk phone at each registered extension's IP on Cortex › Network (people's own names are never overwritten).
            var byIp = r.Value!.Where(e => e.Ip != null).GroupBy(e => e.Ip!).ToDictionary(g => g.Key, g => g.First());
            if (byIp.Count == 0) return (true, $"{r.Value!.Count} extensions.");
            var ips = byIp.Keys.ToList();
            var devices = await db.NetworkDevices.Where(d => ips.Contains(d.Ip)).ToListAsync(ct);
            var owners = await db.Extensions.AsNoTracking().Where(e => e.UserId != null)
                .Select(e => new { e.ExtensionNumber, e.UserId, name = (e.User!.Name + " " + e.User.Surname).Trim() }).ToListAsync(ct);
            var named = 0;
            foreach (var d in devices)
            {
                var e = byIp[d.Ip];
                if (d.TypeSource != "admin" && d.DeviceType != "voip_phone") { d.DeviceType = "voip_phone"; d.TypeSource = "rule"; }
                if (string.IsNullOrWhiteSpace(d.Name)) { d.Name = Clip($"Ext {e.Extension}" + (string.IsNullOrWhiteSpace(e.Name) ? "" : $" · {e.Name}"), 120); named++; }
                if (d.OwnerUserId == null && string.IsNullOrWhiteSpace(d.OwnerName) && owners.FirstOrDefault(o => o.ExtensionNumber == e.Extension) is { } o)
                { d.OwnerUserId = o.UserId; d.OwnerName = Clip(o.name, 120); }
                d.UpdatedAt = DateTime.UtcNow;
            }
            await db.SaveChangesAsync(ct);
            return (true, $"{r.Value!.Count} extensions, {devices.Count} desk phones matched on the network ({named} newly named).");
        }

        private async Task<(bool Ok, string Message)> SyncCdrAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var nowLocal = DateTime.UtcNow + Sast;
            var setting = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == CdrSyncedUntilSetting, ct);
            var from = DateTime.TryParse(setting?.Value, out var f) ? f.AddMinutes(-10) : nowLocal.Date.AddDays(-30);
            var added = 0;
            // Walk forward in windows so a busy day never hits the per-request cap.
            for (var start = from; start < nowLocal; )
            {
                var window = TimeSpan.FromHours(6);
                var end = start + window > nowLocal ? nowLocal : start + window;
                var r = await _ucm.CdrAsync(start, end, 1000, ct);
                if (!r.Ok) return (false, $"Call records: {r.Error}");
                if (r.Value!.Count >= 1000 && window > TimeSpan.FromMinutes(30)) { _log.LogInformation("UCM CDR window {Start} has 1000+ rows; some may be missing", start); }
                added += await SaveCdrAsync(db, r.Value!, start, end, ct);
                start = end;
                if (setting == null) { setting = new SystemSetting { Key = CdrSyncedUntilSetting, Description = "Grandstream UCM: call records pulled up to (UCM local time)" }; db.SystemSettings.Add(setting); }
                setting.Value = end.ToString("s"); setting.UpdatedAt = DateTime.UtcNow; setting.UpdatedBy = "UCM sync";
                await db.SaveChangesAsync(ct);
            }
            LastCdrSyncAt = DateTime.UtcNow; LastCdrAdded = added;
            return (true, added == 0 ? "No new call records." : $"{added} new call records.");
        }

        private static async Task<int> SaveCdrAsync(ApplicationDbContext db, List<JsonObject> rows, DateTime from, DateTime to, CancellationToken ct)
        {
            if (rows.Count == 0) return 0;
            var lo = from.AddHours(-1); var hi = to.AddHours(1);
            var existing = (await db.CallRecords.AsNoTracking().Where(c => c.StartTime >= lo && c.StartTime <= hi)
                .Select(c => new { c.UniqueId, c.CalleeNumber, c.StartTime, c.DestChannel }).ToListAsync(ct))
                .Select(c => Key(c.UniqueId, c.CalleeNumber, c.StartTime, c.DestChannel)).ToHashSet();
            var n = 0;
            foreach (var o in rows)
            {
                var start = UcmClient.Time(UcmClient.S(o, "start"));
                if (start == null) continue;
                var rec = new CallRecord
                {
                    AccountCode = Clip(UcmClient.S(o, "accountcode"), 50),
                    CallerNumber = Clip(UcmClient.S(o, "src"), 50) ?? "",
                    CalleeNumber = Clip(UcmClient.S(o, "dst"), 50) ?? "",
                    Context = Clip(UcmClient.S(o, "dcontext"), 100),
                    CallerId = Clip(UcmClient.S(o, "clid"), 500),
                    SourceChannel = Clip(UcmClient.S(o, "channel"), 200),
                    DestChannel = Clip(UcmClient.S(o, "dstchannel"), 200),
                    LastApp = Clip(UcmClient.S(o, "lastapp"), 100),
                    LastData = Clip(UcmClient.S(o, "lastdata"), 500),
                    StartTime = start.Value,
                    AnswerTime = UcmClient.Time(UcmClient.S(o, "answer")),
                    EndTime = UcmClient.Time(UcmClient.S(o, "end")),
                    CallTime = Int(UcmClient.S(o, "duration")),
                    TalkTime = Int(UcmClient.S(o, "billsec")),
                    CallStatus = Clip(UcmClient.S(o, "disposition"), 20) ?? "",
                    AmaFlags = Clip(UcmClient.S(o, "amaflags"), 50),
                    UniqueId = Clip(UcmClient.S(o, "uniqueid"), 100),
                    CallType = Clip(UcmClient.S(o, "userfield"), 20) ?? "",
                    DestChannelExtension = Clip(UcmClient.S(o, "dstchannel_ext"), 100),
                    CallerName = Clip(UcmClient.S(o, "caller_name"), 200),
                    AnsweredBy = Clip(UcmClient.S(o, "dstanswer"), 200),
                    Session = Clip(UcmClient.S(o, "session"), 200),
                    PremierCaller = Clip(UcmClient.S(o, "action_owner"), 100),
                    ActionType = Clip(UcmClient.S(o, "action_type"), 50),
                    SourceTrunkName = Clip(UcmClient.S(o, "src_trunk_name"), 200),
                    DestinationTrunkName = Clip(UcmClient.S(o, "dst_trunk_name"), 200),
                    RecordingFile = Clip(UcmClient.S(o, "recordfiles"), 500) is { Length: > 0 } rf ? rf : null,
                };
                if (!existing.Add(Key(rec.UniqueId, rec.CalleeNumber, rec.StartTime, rec.DestChannel))) continue;
                db.CallRecords.Add(rec); n++;
            }
            await db.SaveChangesAsync(ct);
            return n;
        }

        /// <summary>
        /// One-off: walk the whole history again and put the recording file name on calls synced before recordings
        /// were kept. Runs in the background after start-up until done (setting Pbx.RecordingsBackfilled).
        /// </summary>
        public async Task<string> BackfillRecordingsAsync(CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var done = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == "Pbx.RecordingsBackfilled", ct);
            if (done != null) return "already done";
            var first = await db.CallRecords.MinAsync(c => (DateTime?)c.StartTime, ct);
            if (first == null) return "no calls";
            var nowLocal = DateTime.UtcNow.AddHours(2);
            var updated = 0;
            for (var start = first.Value.Date; start < nowLocal; start = start.AddHours(6))
            {
                var end = start.AddHours(6);
                var r = await _ucm.CdrAsync(start, end, 1000, ct);
                if (!r.Ok) return $"stopped: {r.Error}";
                var recs = r.Value!.Select(o => new { Key = Key(Clip(UcmClient.S(o, "uniqueid"), 100), Clip(UcmClient.S(o, "dst"), 50) ?? "", UcmClient.Time(UcmClient.S(o, "start")) ?? default, Clip(UcmClient.S(o, "dstchannel"), 200)), File = UcmClient.S(o, "recordfiles") })
                    .Where(x => !string.IsNullOrWhiteSpace(x.File)).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First().File!);
                if (recs.Count == 0) continue;
                var lo = start.AddHours(-1); var hi = end.AddHours(1);
                var rows = await db.CallRecords.Where(c => c.StartTime >= lo && c.StartTime <= hi && c.RecordingFile == null).ToListAsync(ct);
                foreach (var c in rows)
                    if (recs.TryGetValue(Key(c.UniqueId, c.CalleeNumber, c.StartTime, c.DestChannel), out var f)) { c.RecordingFile = Clip(f, 500); updated++; }
                await db.SaveChangesAsync(ct);
            }
            db.SystemSettings.Add(new SystemSetting { Key = "Pbx.RecordingsBackfilled", Value = DateTime.UtcNow.ToString("s"), Description = "Grandstream UCM: recording names added to older call records", UpdatedAt = DateTime.UtcNow, UpdatedBy = "UCM sync" });
            await db.SaveChangesAsync(ct);
            _log.LogInformation("UCM recordings back-fill: {N} calls linked", updated);
            return $"{updated} calls linked to recordings";
        }

        private static string Key(string? id, string? to, DateTime at, string? chan) => $"{id}|{to}|{at:yyyyMMddHHmmss}|{chan}";
        private static int Int(string? s) => int.TryParse(s, out var i) ? i : 0;
        private static string? Clip(string? s, int max) => s == null ? null : s.Length > max ? s[..max] : s;
    }
}
