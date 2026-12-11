using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;

namespace ProjectTracker.API.Services.Pbx
{
    /// <summary>
    /// Finds call recordings on the Synology NAS and links them to their calls. The phone system copies its
    /// recordings to the NAS itself (UCM Data Sync over SFTP); the intranet never downloads them from the UCM — doing
    /// that through the UCM API overloaded it on 2026-12-10. Every 30 minutes this walks the recordings shared folder
    /// (only folders that changed since the last look), matches files by name (auto-1796900131-0821234567-300.wav, as
    /// in the call record) and sets CallRecords.RecordingNasPath. Call history, Whisper and Debs then use the NAS copy.
    /// </summary>
    public sealed class RecordingFilerService : BackgroundService
    {
        private static readonly TimeSpan Every = TimeSpan.FromMinutes(30);
        private const int MaxFolders = 3000;
        private readonly IServiceScopeFactory _scopes;
        private readonly SynologyClient _nas;
        private readonly ILogger<RecordingFilerService> _log;
        private readonly SemaphoreSlim _running = new(1, 1);
        /// <summary>Folder path → modified time when last read in full; unchanged folders are skipped.</summary>
        private readonly Dictionary<string, long> _seen = new(StringComparer.OrdinalIgnoreCase);

        public static DateTime? LastRunAt { get; private set; }
        public static string? LastMessage { get; private set; }
        public static bool Running { get; private set; }

        public RecordingFilerService(IServiceScopeFactory scopes, SynologyClient nas, ILogger<RecordingFilerService> log)
        { _scopes = scopes; _nas = nas; _log = log; }

        protected override async Task ExecuteAsync(CancellationToken stop)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(2), stop); } catch (OperationCanceledException) { return; }
            while (!stop.IsCancellationRequested)
            {
                if (_nas.Configured)
                {
                    try { await RunOnceAsync(stop); }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                    catch (Exception ex) { _log.LogWarning(ex, "Finding recordings on the NAS failed"); LastMessage = "Failed: " + ex.Message; }
                }
                try { await Task.Delay(Every, stop); } catch (OperationCanceledException) { break; }
            }
        }

        private static string Key(string fileName) => Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();

        public async Task<string> RunOnceAsync(CancellationToken ct)
        {
            if (!_nas.Configured) return LastMessage = "The NAS is not set up.";
            if (!await _running.WaitAsync(0, ct)) return "Already looking.";
            Running = true;
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                // Calls whose recording is not linked yet, by file name (a call can list several files).
                var pending = await db.CallRecords.AsNoTracking().Where(c => c.RecordingFile != null && c.RecordingNasPath == null)
                    .Select(c => new { c.Id, c.RecordingFile }).ToListAsync(ct);
                var byName = new Dictionary<string, List<long>>();
                foreach (var c in pending)
                    foreach (var f in c.RecordingFile!.Split('@', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var k = Key(f.Replace('\\', '/').Split('/').Last());
                        if (!byName.TryGetValue(k, out var l)) byName[k] = l = new();
                        l.Add(c.Id);
                    }
                if (byName.Count == 0) { LastRunAt = DateTime.UtcNow; return LastMessage = "Every recording is linked."; }

                var root = _nas.Folder;
                var queue = new Queue<(string Path, long MTime)>(); queue.Enqueue((root, 0));
                var found = new Dictionary<long, string>();
                int folders = 0, files = 0, skipped = 0;
                while (queue.Count > 0 && folders < MaxFolders)
                {
                    ct.ThrowIfCancellationRequested();
                    var (dir, mtime) = queue.Dequeue();
                    if (dir != root && mtime > 0 && _seen.TryGetValue(dir, out var was) && was == mtime) { skipped++; continue; }
                    folders++;
                    var subdirs = new List<(string, long)>();
                    var ok = true;
                    for (var offset = 0; ; offset += 1000)
                    {
                        var page = await _nas.ListAsync(dir, offset, 1000, ct);
                        if (!page.Ok) { if (dir == root) return LastMessage = page.Error!; ok = false; break; }
                        foreach (var e in page.Items)
                        {
                            if (e.IsDir) { if (!e.Name.StartsWith("#") && !e.Name.StartsWith("@")) subdirs.Add((e.Path, e.MTime)); continue; }
                            files++;
                            if (!byName.TryGetValue(Key(e.Name), out var ids)) continue;
                            var rel = e.Path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase) ? e.Path[(root.Length + 1)..] : e.Path.TrimStart('/');
                            foreach (var id in ids) found.TryAdd(id, rel);
                        }
                        if (page.Items.Count < 1000 || offset + 1000 >= page.Total) break;
                    }
                    foreach (var sd in subdirs) queue.Enqueue(sd);
                    if (ok && dir != root && mtime > 0) _seen[dir] = mtime;
                }

                if (found.Count > 0)
                {
                    foreach (var chunk in found.Chunk(500))
                    {
                        var ids = chunk.Select(x => x.Key).ToList();
                        var rows = await db.CallRecords.Where(c => ids.Contains(c.Id)).ToListAsync(ct);
                        foreach (var r in rows) r.RecordingNasPath = found[r.Id].Length > 500 ? found[r.Id][..500] : found[r.Id];
                        await db.SaveChangesAsync(ct);
                    }
                }
                LastRunAt = DateTime.UtcNow;
                LastMessage = found.Count > 0
                    ? $"Linked {found.Count} calls to recordings on the NAS ({folders} folders read, {skipped} unchanged)."
                    : files == 0 ? $"No recordings in {root} yet — set the phone system's Data Sync to copy recordings there."
                    : $"Nothing new ({files} files in {folders} folders read, {skipped} unchanged).";
                _log.LogInformation("Call recordings on the NAS: {Message}", LastMessage);
                return LastMessage;
            }
            finally { Running = false; _running.Release(); }
        }
    }
}
