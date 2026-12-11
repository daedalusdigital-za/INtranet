using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.AI;
using ProjectTracker.API.Models.Archives;
using ProjectTracker.API.Services.AI;
using XstReader;

namespace ProjectTracker.API.Services.Archives
{
    /// <summary>
    /// Overseer's "link email archives to owners" task. Walks every PST under Archives:Path, reads a small
    /// sample of message headers (who received the mail, who sent from the Sent folder), matches the owner
    /// against intranet users, logs each decision and saves an <see cref="EmailArchiveLink"/>. Only strong
    /// address matches are auto-matched; everything else waits for an admin in the review screen. For
    /// archives that need review, Overseer's model (AI task "archives.link_owners") gives a second opinion
    /// from the same metadata; that opinion never auto-confirms anything.
    /// </summary>
    public interface IArchiveOwnerScanner
    {
        ArchiveScanStatus Status { get; }
        /// <summary>Start a background run. mode: "new" (unscanned, changed or unreadable files) or "all". False when one is already running.</summary>
        bool Start(string mode, bool askOverseer, int? requestedByUserId, string requestedByName);
        /// <summary>Re-run one archive now (blocking). Leaves admin decisions alone unless force.</summary>
        Task<EmailArchiveLink?> RescanOneAsync(int linkId, bool askOverseer, CancellationToken ct);
        void Stop();
    }

    public sealed class ArchiveScanStatus
    {
        public bool Running { get; set; }
        public string Phase { get; set; } = "idle"; // idle | listing | scanning | overseer | done | stopped | failed
        public string? Mode { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
        public string? StartedBy { get; set; }
        public int Total { get; set; }
        public int Scanned { get; set; }
        public int Skipped { get; set; }
        public int AutoMatched { get; set; }
        public int NeedsReview { get; set; }
        public int Unreadable { get; set; }
        public int AiTotal { get; set; }
        public int AiDone { get; set; }
        public string? AiModel { get; set; }
        public string? AiNote { get; set; }
        public List<string> Current { get; set; } = new();
        public string? Error { get; set; }
        public ArchiveScanStatus Copy() => (ArchiveScanStatus)MemberwiseClone();
    }

    public sealed class ArchiveOwnerScanner : IArchiveOwnerScanner
    {
        public const string TaskKey = "archives.link_owners";
        public const string Actor = "Overseer";
        private const int Parallel = 3;
        private static readonly TimeSpan PerArchiveBudget = TimeSpan.FromSeconds(120);
        private static readonly TimeSpan PerArchiveHardLimit = TimeSpan.FromMinutes(6);

        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _cfg;
        private readonly ILogger<ArchiveOwnerScanner> _log;
        private readonly object _gate = new();
        private ArchiveScanStatus _status = new();
        private CancellationTokenSource? _cts;

        public ArchiveOwnerScanner(IServiceScopeFactory scopes, IConfiguration cfg, ILogger<ArchiveOwnerScanner> log)
        { _scopes = scopes; _cfg = cfg; _log = log; }

        private string Root => _cfg["Archives:Path"] ?? "/app/archives";

        public ArchiveScanStatus Status
        {
            get
            {
                lock (_gate)
                {
                    var s = _status.Copy();
                    s.Current = _status.Current.ToList();
                    return s;
                }
            }
        }

        public void Stop() { lock (_gate) _cts?.Cancel(); }

        public bool Start(string mode, bool askOverseer, int? requestedByUserId, string requestedByName)
        {
            lock (_gate)
            {
                if (_status.Running) return false;
                _cts = new CancellationTokenSource();
                _status = new ArchiveScanStatus { Running = true, Phase = "listing", Mode = mode == "all" ? "all" : "new", StartedAt = DateTime.UtcNow, StartedBy = requestedByName };
            }
            var ct = _cts.Token;
            _ = Task.Run(() => RunAsync(mode == "all", askOverseer, requestedByUserId, requestedByName, ct));
            return true;
        }

        // ───────────────────────── Run ─────────────────────────

        private async Task RunAsync(bool all, bool askOverseer, int? byUserId, string byName, CancellationToken ct)
        {
            var started = DateTime.UtcNow;
            string? failure = null;
            try
            {
                List<UserLite> users;
                List<FileInfo> files;
                Dictionary<string, EmailArchiveLink> existing;
                using (var scope = _scopes.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    users = await LoadUsersAsync(db, ct);
                    existing = (await db.EmailArchiveLinks.AsNoTracking().ToListAsync(ct)).ToDictionary(l => l.RelativePath, StringComparer.OrdinalIgnoreCase);
                }
                files = Directory.Exists(Root) ? PstArchiveReader.EnumeratePstFiles(Root).Select(f => new FileInfo(f)).ToList() : new();
                _log.LogInformation("Overseer archive scan started by {By}: {Count} PST files under {Root} (mode {Mode})", byName, files.Count, Root, all ? "all" : "new");

                var todo = new List<FileInfo>();
                foreach (var fi in files)
                {
                    var rel = Rel(fi.FullName);
                    if (existing.TryGetValue(rel, out var l))
                    {
                        if (ArchiveLinkStatus.IsHumanDecision(l.Status)) continue; // admins' decisions stand
                        var changed = l.SizeBytes != SafeLen(fi) || l.Status == ArchiveLinkStatus.Unreadable || l.ScannedAt == null;
                        if (!all && !changed) continue;
                    }
                    todo.Add(fi);
                }
                lock (_gate) { _status.Total = todo.Count; _status.Skipped = files.Count - todo.Count; _status.Phase = "scanning"; }

                // Biggest archives last so the quick ones land first.
                var queue = new System.Collections.Concurrent.ConcurrentQueue<FileInfo>(todo.OrderBy(SafeLen));
                var workers = Enumerable.Range(0, Parallel).Select(_ => Task.Run(async () =>
                {
                    while (!ct.IsCancellationRequested && queue.TryDequeue(out var fi))
                        await ScanAndSaveAsync(fi, users, ct);
                }, ct)).ToList();
                await Task.WhenAll(workers);
                GC.Collect(); // release the PST file handles on the NAS (they are never disposed, see PstArchiveReader.Open)

                if (askOverseer && !ct.IsCancellationRequested) await OverseerOpinionsAsync(users, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                failure = ex.Message;
                _log.LogError(ex, "Overseer archive scan failed");
            }
            finally
            {
                ArchiveScanStatus snap;
                lock (_gate)
                {
                    _status.Running = false; _status.FinishedAt = DateTime.UtcNow; _status.Current.Clear();
                    _status.Phase = failure != null ? "failed" : ct.IsCancellationRequested ? "stopped" : "done";
                    _status.Error = failure;
                    snap = _status;
                }
                await RecordJobAsync(snap, started, byUserId, byName, failure);
                _log.LogInformation("Overseer archive scan {Phase}: {Scanned}/{Total} scanned, {Auto} auto-matched, {Review} need review, {Bad} unreadable, {Ai} Overseer opinions",
                    snap.Phase, snap.Scanned, snap.Total, snap.AutoMatched, snap.NeedsReview, snap.Unreadable, snap.AiDone);
            }
        }

        private async Task ScanAndSaveAsync(FileInfo fi, List<UserLite> users, CancellationToken ct)
        {
            var rel = Rel(fi.FullName);
            lock (_gate) _status.Current.Add(rel);
            try
            {
                ArchiveEvidence ev;
                try
                {
                    ev = await Task.Run(() => ReadEvidence(fi.FullName, rel), ct).WaitAsync(PerArchiveHardLimit, ct);
                }
                catch (TimeoutException) { ev = new ArchiveEvidence { Error = $"Timed out after {PerArchiveHardLimit.TotalMinutes:0} minutes reading the archive." }; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { ev = new ArchiveEvidence { Error = Short(ex.Message) }; }
                ev.FileHint ??= FileHint.Parse(rel);

                var decision = ev.Error != null ? null : ArchiveOwnerMatcher.Decide(ev, users);
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var link = await db.EmailArchiveLinks.FirstOrDefaultAsync(l => l.RelativePath == rel, ct);
                if (link == null) { link = new EmailArchiveLink { RelativePath = rel, CreatedAt = DateTime.UtcNow }; db.EmailArchiveLinks.Add(link); }
                if (ArchiveLinkStatus.IsHumanDecision(link.Status)) return;
                Apply(link, fi, rel, ev, decision);
                await db.SaveChangesAsync(ct);
                db.EmailArchiveLinkEvents.Add(new EmailArchiveLinkEvent
                {
                    LinkId = link.Id, Actor = Actor, Action = link.Status, Detail = Short(link.Status == ArchiveLinkStatus.Unreadable ? link.Error : link.Reason, 1000),
                    ToUserId = link.UserId, Confidence = link.Confidence
                });
                await db.SaveChangesAsync(ct);
                _log.LogInformation("Overseer: {Path} -> {Status} user {UserId} confidence {Conf:0.00} ({Reason})", rel, link.Status, link.UserId, link.Confidence, link.Status == ArchiveLinkStatus.Unreadable ? link.Error : link.Reason);
                lock (_gate)
                {
                    _status.Scanned++;
                    if (link.Status == ArchiveLinkStatus.AutoMatched) _status.AutoMatched++;
                    else if (link.Status == ArchiveLinkStatus.Unreadable) _status.Unreadable++;
                    else _status.NeedsReview++;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) { _log.LogWarning(ex, "Overseer: saving {Path} failed", rel); lock (_gate) { _status.Scanned++; _status.Unreadable++; } }
            finally { lock (_gate) _status.Current.Remove(rel); }
        }

        private static void Apply(EmailArchiveLink link, FileInfo fi, string rel, ArchiveEvidence ev, MatchDecision? d)
        {
            link.FileName = fi.Name;
            link.Company = rel.Contains('/') ? rel[..rel.IndexOf('/')] : null;
            link.SizeBytes = SafeLen(fi);
            link.FileModifiedAt = SafeModified(fi);
            link.ScannedAt = DateTime.UtcNow; link.ScannedBy = Actor; link.UpdatedAt = DateTime.UtcNow;
            link.AiOpinionJson = null;
            if (d == null)
            {
                link.Status = ArchiveLinkStatus.Unreadable; link.Error = Short(ev.Error); link.Confidence = 0; link.UserId = null;
                link.Reason = "Overseer could not read this archive.";
                link.EvidenceJson = JsonSerializer.Serialize(ev, ArchiveEvidence.JsonOpts);
                return;
            }
            link.Error = null;
            link.DetectedOwnerEmail = Short(d.OwnerEmail, 200);
            link.DetectedOwnerName = Short(d.OwnerName, 200);
            link.UserId = d.UserId;
            link.Confidence = Math.Round(d.Confidence, 3);
            link.Status = d.Auto ? ArchiveLinkStatus.AutoMatched : ArchiveLinkStatus.NeedsReview;
            link.Reason = Short(d.Reason, 500);
            ev.Candidates = d.Candidates;
            link.EvidenceJson = JsonSerializer.Serialize(ev, ArchiveEvidence.JsonOpts);
        }

        public async Task<EmailArchiveLink?> RescanOneAsync(int linkId, bool askOverseer, CancellationToken ct)
        {
            string rel;
            List<UserLite> users;
            using (var scope = _scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var l = await db.EmailArchiveLinks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == linkId, ct);
                if (l == null) return null;
                rel = l.RelativePath;
                users = await LoadUsersAsync(db, ct);
            }
            var full = Path.GetFullPath(Path.Combine(Root, rel));
            if (!full.StartsWith(Path.GetFullPath(Root), StringComparison.Ordinal) || !File.Exists(full))
                throw new FileNotFoundException("The archive is no longer on the NAS.");
            await ScanAndSaveAsync(new FileInfo(full), users, ct);
            if (askOverseer) await OverseerOpinionsAsync(users, ct, onlyLinkId: linkId);
            using var s2 = _scopes.CreateScope();
            return await s2.ServiceProvider.GetRequiredService<ApplicationDbContext>().EmailArchiveLinks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == linkId, ct);
        }

        // ───────────────────────── Reading the archive (metadata only) ─────────────────────────

        private static readonly string[] SkipFolderPrefixes =
        {
            "Search Root", "IPM_COMMON_VIEWS", "IPM_VIEWS", "Freebusy Data", "Top of ", "Calendar", "Contacts", "Tasks", "Journal", "Notes",
            "Conversation Action Settings", "Quick Step Settings", "RSS Feeds", "Sync Issues", "Suggested Contacts", "News Feed", "Outbox",
            "Drafts", "Conflicts", "Local Failures", "Server Failures", "ExternalContacts", "PersonMetadata", "Yammer Root", "Files",
            "Social Activity Notifications", "Recipient Cache", "Companies", "GAL Contacts", "Organizational Contacts", "Birthdays",
        };

        private static bool IsSentFolder(string name) => name.StartsWith("Sent", StringComparison.OrdinalIgnoreCase) || name.Equals("[Gmail]/Sent Mail", StringComparison.OrdinalIgnoreCase);
        private static bool IsSkipped(string name) => string.IsNullOrWhiteSpace(name) || SkipFolderPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

        private ArchiveEvidence ReadEvidence(string fullPath, string rel)
        {
            var clock = Stopwatch.StartNew();
            var ev = new ArchiveEvidence { FileHint = FileHint.Parse(rel) };
            XstFile xst;
            List<XstFolder> folders;
            try
            {
                xst = PstArchiveReader.Open(fullPath);
                folders = PstArchiveReader.AllFolders(xst.RootFolder.Folders).ToList();
            }
            catch (Exception ex)
            {
                ev.Error = "Could not open the archive: " + Short(ex.Message, 200);
                return ev;
            }

            var counted = folders.Select(f => (Folder: f, Name: f.DisplayName ?? "", Count: SafeCount(f))).ToList();
            ev.TopFolders = counted.Where(f => !IsSkipped(f.Name) && f.Count > 0).OrderByDescending(f => f.Count).Take(12).Select(f => $"{f.Name} ({f.Count})").ToList();
            ev.TotalMessages = counted.Where(f => !IsSkipped(f.Name)).Sum(f => f.Count);
            ev.StoreName = counted.Select(f => f.Name).FirstOrDefault(n => n.Length > 0 && !IsSkipped(n) && n.Contains('@'));

            // Received mail: the receiving mailbox is the archive's owner. Smallest folders first (reading a big
            // folder's message table over the NAS takes minutes); stop at 40 messages.
            var received = new Tally();
            var receivedFolders = counted.Where(f => !IsSkipped(f.Name) && !IsSentFolder(f.Name) && f.Count > 0)
                .OrderBy(f => f.Count < 3 ? 1 : 0).ThenBy(f => f.Count).ToList();
            foreach (var f in receivedFolders)
            {
                if (ev.ReceivedSampled >= 40 || ev.FoldersSampled >= 5 || clock.Elapsed > PerArchiveBudget) break;
                if (f.Count > 40000 && ev.ReceivedSampled > 0) continue;
                ev.FoldersSampled++;
                foreach (var m in SafeMessages(f.Folder).Take(15))
                {
                    var addr = PstArchiveReader.ReceivedByAddress(m);
                    if (addr.Length == 0) continue;
                    received.Add(addr, PstArchiveReader.ReceivedByName(m));
                    ev.ReceivedSampled++;
                }
            }
            ev.Received = received.Top(3);

            // Sent mail: the sender is the owner (or someone sending on the mailbox's behalf).
            var sent = new Tally();
            var sentFolder = counted.Where(f => IsSentFolder(f.Name) && f.Count > 0).OrderBy(f => f.Count).FirstOrDefault();
            var receivedClear = ev.Received.Count > 0 && ev.Received[0].Count >= 10 && ev.Received[0].Count >= ev.ReceivedSampled * 0.8;
            if (sentFolder.Folder != null && clock.Elapsed < PerArchiveBudget && !(receivedClear && sentFolder.Count > 15000))
            {
                ev.FoldersSampled++;
                foreach (var m in SafeMessages(sentFolder.Folder).Take(25))
                {
                    var addr = PstArchiveReader.SenderAddress(m);
                    var name = PstArchiveReader.SenderName(m);
                    if (addr.Length == 0 && name.Length == 0) continue;
                    sent.Add(addr.Length > 0 ? addr : name, name);
                    ev.SentSampled++;
                }
            }
            ev.Sent = sent.Top(3);
            ev.Seconds = Math.Round(clock.Elapsed.TotalSeconds, 1);
            if (ev.TotalMessages == 0 && ev.ReceivedSampled == 0 && ev.SentSampled == 0) ev.Note = "The archive is empty.";
            return ev;
        }

        private static IEnumerable<XstMessage> SafeMessages(XstFolder f)
        {
            IEnumerator<XstMessage> e;
            try { e = f.Messages.GetEnumerator(); } catch { yield break; }
            while (true)
            {
                XstMessage m;
                try { if (!e.MoveNext()) yield break; m = e.Current; } catch { yield break; }
                yield return m;
            }
        }

        private static int SafeCount(XstFolder f) { try { return f.ContentCount; } catch { return 0; } }

        // ───────────────────────── Overseer's model: second opinion on review items ─────────────────────────

        private const string OverseerSystem =
            "You are Overseer, an assistant that works out who owns an archived Outlook mailbox (PST file). " +
            "You only get metadata: the file name, the NAS folder, which address received the sampled mail, who sent mail from the Sent folder, and a list of intranet users. " +
            "Pick the intranet user who owns the mailbox, using the CANDIDATES list only. A shared mailbox like sales1@company belongs to the user whose email is that address. " +
            "If the evidence does not clearly point to one candidate, answer userId null. Never guess. " +
            "Reply with JSON only: {\"userId\": number or null, \"ownerName\": string or null, \"ownerEmail\": string or null, \"confidence\": number between 0 and 1, \"reason\": short sentence}.";

        private async Task OverseerOpinionsAsync(List<UserLite> users, CancellationToken ct, int? onlyLinkId = null)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var router = scope.ServiceProvider.GetRequiredService<IAiModelRouter>();
            await EnsureOverseerAssignmentAsync(db, ct);
            var model = await router.ResolveAsync(TaskKey, false, ct);
            if (model == null) { lock (_gate) _status.AiNote = "No AI model is set up for this task; review items have no Overseer opinion."; return; }

            var q = db.EmailArchiveLinks.Where(l => l.Status == ArchiveLinkStatus.NeedsReview && l.AiOpinionJson == null && l.EvidenceJson != null);
            if (onlyLinkId != null) q = q.Where(l => l.Id == onlyLinkId);
            var ids = await q.OrderByDescending(l => l.Confidence).Select(l => l.Id).ToListAsync(ct);
            lock (_gate) { _status.Phase = onlyLinkId == null ? "overseer" : _status.Phase; _status.AiTotal += ids.Count; _status.AiModel = model.Name; }

            int failuresInRow = 0;
            foreach (var id in ids)
            {
                if (ct.IsCancellationRequested) break;
                var link = await db.EmailArchiveLinks.FirstAsync(l => l.Id == id, ct);
                lock (_gate) _status.Current = new List<string> { link.RelativePath };
                try
                {
                    var ev = JsonSerializer.Deserialize<ArchiveEvidence>(link.EvidenceJson!, ArchiveEvidence.JsonOpts) ?? new ArchiveEvidence();
                    var candidates = ArchiveOwnerMatcher.CandidatesForAi(ev, users);
                    var prompt = BuildPrompt(link, ev, candidates);
                    var c = await router.CompleteAsync(model, OverseerSystem, prompt, 300, 0.1f, ct);
                    var json = IAiModelRouter.ExtractJsonObject(c.Text) ?? new JsonObject { ["reason"] = Short(c.Text, 300) };
                    int? pick = null;
                    if (json["userId"] is JsonValue v && v.TryGetValue<int>(out var uid) && candidates.Any(x => x.Id == uid)) pick = uid;
                    double conf = 0; try { conf = json["confidence"]?.GetValue<double>() ?? 0; } catch { }
                    var opinion = new JsonObject
                    {
                        ["model"] = model.Name, ["at"] = DateTime.UtcNow, ["userId"] = pick, ["ownerName"] = json["ownerName"]?.ToString(),
                        ["ownerEmail"] = json["ownerEmail"]?.ToString(), ["confidence"] = Math.Clamp(conf, 0, 1), ["reason"] = Short(json["reason"]?.ToString(), 400),
                        ["agrees"] = pick != null && pick == link.UserId, ["ms"] = c.DurationMs
                    };
                    link.AiOpinionJson = opinion.ToJsonString();
                    // A suggestion for the reviewer only. The status stays needs_review whatever the model says.
                    if (link.UserId == null && pick != null) link.UserId = pick;
                    link.UpdatedAt = DateTime.UtcNow;
                    var pickedName = pick == null ? "no one" : users.FirstOrDefault(u => u.Id == pick)?.Display ?? $"user {pick}";
                    db.EmailArchiveLinkEvents.Add(new EmailArchiveLinkEvent
                    {
                        LinkId = link.Id, Actor = $"{Actor} ({model.Name})", Action = "ai_opinion", ToUserId = pick, Confidence = Math.Clamp(conf, 0, 1),
                        Detail = Short($"Suggests {pickedName}: {opinion["reason"]}", 1000)
                    });
                    await db.SaveChangesAsync(ct);
                    _log.LogInformation("Overseer opinion on {Path}: user {Pick} ({Conf:0.00}) via {Model}", link.RelativePath, pick, conf, model.Name);
                    failuresInRow = 0;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    failuresInRow++;
                    _log.LogWarning("Overseer opinion on {Path} failed on {Model}: {Msg}", link.RelativePath, model.Name, ex.Message);
                    db.ChangeTracker.Clear();
                    if (failuresInRow >= 3) { lock (_gate) _status.AiNote = $"{model.Name} failed 3 times in a row ({Short(ex.Message, 120)}); stopped asking."; break; }
                }
                lock (_gate) _status.AiDone++;
            }
        }

        private static string BuildPrompt(EmailArchiveLink link, ArchiveEvidence ev, List<UserLite> candidates)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"ARCHIVE FILE: {link.RelativePath}");
            if (ev.FileHint?.GuessedEmail != null) sb.AppendLine($"FILE NAME SUGGESTS: {ev.FileHint.GuessedEmail}");
            if (ev.StoreName != null) sb.AppendLine($"STORE NAME: {ev.StoreName}");
            sb.AppendLine($"MAIL RECEIVED BY (sample of {ev.ReceivedSampled}): " + (ev.Received.Count == 0 ? "none" : string.Join("; ", ev.Received.Select(r => $"{r.Address} {(r.Name is { Length: > 0 } && r.Name != r.Address ? "\"" + r.Name + "\" " : "")}x{r.Count}"))));
            sb.AppendLine($"SENT FROM THE SENT FOLDER (sample of {ev.SentSampled}): " + (ev.Sent.Count == 0 ? "none" : string.Join("; ", ev.Sent.Select(r => $"{r.Address} {(r.Name is { Length: > 0 } && r.Name != r.Address ? "\"" + r.Name + "\" " : "")}x{r.Count}"))));
            if (ev.TopFolders.Count > 0) sb.AppendLine("FOLDERS: " + string.Join(", ", ev.TopFolders.Take(8)));
            sb.AppendLine("CANDIDATES:");
            foreach (var u in candidates) sb.AppendLine($"- userId {u.Id}: {u.Display} <{u.Email}>");
            return sb.ToString();
        }

        private async Task EnsureOverseerAssignmentAsync(ApplicationDbContext db, CancellationToken ct)
        {
            if (await db.AiTaskAssignments.AnyAsync(a => a.TaskKey == TaskKey, ct)) return;
            var overseer = await db.AiModels.AsNoTracking().FirstOrDefaultAsync(m => m.Name == "Overseer" && m.IsEnabled, ct);
            if (overseer == null) return;
            db.AiTaskAssignments.Add(new AiTaskAssignment { TaskKey = TaskKey, ModelId = overseer.Id, IsEnabled = true, UpdatedAt = DateTime.UtcNow, UpdatedBy = "system" });
            await db.SaveChangesAsync(ct);
        }

        private async Task RecordJobAsync(ArchiveScanStatus s, DateTime started, int? byUserId, string byName, string? failure)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var summary = $"{s.Scanned} archives read: {s.AutoMatched} matched, {s.NeedsReview} need review, {s.Unreadable} could not be read" +
                              (s.Skipped > 0 ? $"; {s.Skipped} unchanged or already decided" : "") + (s.AiDone > 0 ? $"; {s.AiDone} Overseer opinions" : "");
                // Recorded as finished, never as running: the AI job runner pauses its whole queue while a job is "running".
                db.AiJobs.Add(new AiJob
                {
                    TaskKey = TaskKey, Title = "Link email archives to their owners", Status = failure == null ? AiJobStatus.Done : AiJobStatus.Failed, When = "now",
                    Prompt = "Overseer: read each NAS email archive's header metadata, work out its owner and match it to an intranet user.",
                    Summary = Short(summary, 300), Error = Short(failure, 1000), Source = "overseer", RanOnModelName = s.AiModel ?? Actor,
                    RequestedByUserId = byUserId, RequestedByName = byName, NotifyUserId = byUserId,
                    CreatedAt = started, StartedAt = started, FinishedAt = DateTime.UtcNow, DurationMs = (int)Math.Min(int.MaxValue, (DateTime.UtcNow - started).TotalMilliseconds),
                    EntityType = "email_archives", Attempts = 1
                });
                await db.SaveChangesAsync();
            }
            catch (Exception ex) { _log.LogWarning(ex, "Could not record the Overseer archive run in AI jobs"); }
        }

        // ───────────────────────── helpers ─────────────────────────

        internal static async Task<List<UserLite>> LoadUsersAsync(ApplicationDbContext db, CancellationToken ct) =>
            (await db.Users.AsNoTracking().Select(u => new { u.UserId, u.Name, u.Surname, u.Email, u.IsActive }).ToListAsync(ct))
                .Select(u => new UserLite(u.UserId, u.Name ?? "", u.Surname ?? "", (u.Email ?? "").Trim().ToLowerInvariant(), u.IsActive)).ToList();

        private string Rel(string full) => Path.GetRelativePath(Root, full).Replace('\\', '/');
        private static long SafeLen(FileInfo fi) { try { return fi.Length; } catch { return 0; } }
        private static DateTime? SafeModified(FileInfo fi) { try { return fi.LastWriteTimeUtc; } catch { return null; } }
        internal static string? Short(string? s, int max = 500) => s == null ? null : s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    // ───────────────────────── Evidence & matching ─────────────────────────

    public sealed record UserLite(int Id, string Name, string Surname, string Email, bool Active)
    {
        public string Display => $"{Name} {Surname}".Trim();
        public string Local => Email.Contains('@') ? Email[..Email.IndexOf('@')] : Email;
        public string Domain => Email.Contains('@') ? Email[(Email.IndexOf('@') + 1)..] : "";
    }

    public sealed class AddressCount
    {
        public string Address { get; set; } = "";
        public string? Name { get; set; }
        public int Count { get; set; }
    }

    public sealed class CandidateScore
    {
        public int UserId { get; set; }
        public string Name { get; set; } = "";
        public string Email { get; set; } = "";
        public double Score { get; set; }
        public List<string> Why { get; set; } = new();
    }

    public sealed class FileHint
    {
        /// <summary>Mailbox name taken from the file name, e.g. "sales1" from "sales1(2026)@access archive.pst".</summary>
        public string? Local { get; set; }
        public string? Domain { get; set; }
        public string? GuessedEmail { get; set; }

        private static readonly (string Token, string Domain)[] Domains =
        {
            ("accessmedical", "accessmedical.co.za"), ("access", "accessmedical.co.za"),
            ("promedtechnologies", "promedtechnologies.co.za"), ("pharmacare", "promedpharmacare.co.za"), ("promed", "promedtechnologies.co.za"),
            ("sebenzani", "sebenzanitrading.com"), ("sharpeye", "sharpeyesecurity.co.za"),
        };

        public static FileHint Parse(string relativePath)
        {
            var name = Path.GetFileNameWithoutExtension(relativePath).Trim();
            var folder = relativePath.Contains('/') ? relativePath[..relativePath.IndexOf('/')] : "";
            var hint = new FileHint();
            var at = name.IndexOf('@');
            string? domainText = null;
            if (at > 0)
            {
                hint.Local = CleanLocal(name[..at]);
                domainText = name[(at + 1)..];
                var full = Regex.Match(domainText, @"^[A-Za-z0-9.-]+\.(co\.za|com|net|org)", RegexOptions.IgnoreCase);
                if (full.Success) hint.Domain = full.Value.ToLowerInvariant();
            }
            hint.Domain ??= DomainFor(domainText) ?? DomainFor(folder);
            if (hint.Local is { Length: > 0 } && hint.Domain != null) hint.GuessedEmail = $"{hint.Local}@{hint.Domain}";
            return hint;
        }

        private static string? DomainFor(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var t = Regex.Replace(text.ToLowerInvariant(), "[^a-z]", "");
            foreach (var (token, domain) in Domains) if (t.StartsWith(token) || t.Contains(token)) return domain;
            return null;
        }

        /// <summary>"sales1(2026)pt2" → "sales1", "maggie2026" → "maggie", "Accounts6" → "accounts6".</summary>
        public static string CleanLocal(string s)
        {
            s = s.Trim().ToLowerInvariant();
            s = Regex.Replace(s, @"\(.*?\)", "");
            s = Regex.Replace(s, @"pt\d+$", "");
            s = Regex.Replace(s, @"(19|20)\d\d$", "");
            return s.Trim(' ', '.', '-', '_');
        }
    }

    public sealed class ArchiveEvidence
    {
        public static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        public FileHint? FileHint { get; set; }
        public string? StoreName { get; set; }
        public List<string> TopFolders { get; set; } = new();
        public int TotalMessages { get; set; }
        public int FoldersSampled { get; set; }
        public int ReceivedSampled { get; set; }
        public int SentSampled { get; set; }
        public List<AddressCount> Received { get; set; } = new();
        public List<AddressCount> Sent { get; set; } = new();
        public string? OwnerSource { get; set; }
        public List<CandidateScore>? Candidates { get; set; }
        public double Seconds { get; set; }
        public string? Note { get; set; }
        public string? Error { get; set; }
    }

    internal sealed class Tally
    {
        private readonly Dictionary<string, (int Count, Dictionary<string, int> Names)> _d = new(StringComparer.OrdinalIgnoreCase);
        public void Add(string address, string? name)
        {
            address = address.Trim().ToLowerInvariant();
            if (address.Length == 0) return;
            if (!_d.TryGetValue(address, out var e)) e = (0, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(name)) e.Names[name.Trim()] = e.Names.GetValueOrDefault(name.Trim()) + 1;
            _d[address] = (e.Count + 1, e.Names);
        }
        public List<AddressCount> Top(int n) => _d.OrderByDescending(kv => kv.Value.Count).Take(n)
            .Select(kv => new AddressCount { Address = kv.Key, Count = kv.Value.Count, Name = kv.Value.Names.OrderByDescending(x => x.Value).Select(x => x.Key).FirstOrDefault() }).ToList();
    }

    public sealed class MatchDecision
    {
        public string? OwnerEmail { get; set; }
        public string? OwnerName { get; set; }
        public int? UserId { get; set; }
        public double Confidence { get; set; }
        public bool Auto { get; set; }
        public string Reason { get; set; } = "";
        public List<CandidateScore> Candidates { get; set; } = new();
    }

    /// <summary>Rules that turn archive evidence into an owner guess. Only a strong address match can auto-match.</summary>
    public static class ArchiveOwnerMatcher
    {
        public const double AutoThreshold = 0.85;
        public const double SuggestThreshold = 0.3;

        private static readonly Dictionary<string, string> DomainAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["promedtechnologie.co.za"] = "promedtechnologies.co.za",
            ["accessmedical.com"] = "accessmedical.co.za",
        };

        private static string NormEmail(string? e)
        {
            e = (e ?? "").Trim().ToLowerInvariant();
            var at = e.IndexOf('@'); if (at < 0) return e;
            var dom = e[(at + 1)..];
            return e[..at] + "@" + (DomainAliases.TryGetValue(dom, out var a) ? a : dom);
        }

        private static bool LooksLikeEmail(string? s) => s != null && s.Contains('@');

        private static HashSet<string> Tokens(string? s) =>
            new(Regex.Split((s ?? "").ToLowerInvariant(), "[^a-z]+").Where(t => t.Length >= 2), StringComparer.Ordinal);

        public static MatchDecision Decide(ArchiveEvidence ev, List<UserLite> users)
        {
            var d = new MatchDecision();
            var rTop = ev.Received.FirstOrDefault();
            var sTop = ev.Sent.FirstOrDefault(s => LooksLikeEmail(s.Address));
            var sAny = ev.Sent.FirstOrDefault();

            // 1. The owner's address: the mailbox that received most sampled mail, else the usual sender.
            string? source = null;
            if (rTop != null && rTop.Count >= 3 && rTop.Count >= ev.ReceivedSampled * 0.6) { d.OwnerEmail = rTop.Address; source = "received"; }
            else if (sTop != null && sTop.Count >= 2 && sTop.Count >= ev.SentSampled * 0.6) { d.OwnerEmail = sTop.Address; source = "sent"; }
            else if (rTop != null && rTop.Count >= 1 && ev.Received.Count == 1) { d.OwnerEmail = rTop.Address; source = "received (few)"; }
            else if (ev.FileHint?.GuessedEmail != null) { d.OwnerEmail = ev.FileHint.GuessedEmail; source = "file name"; }
            ev.OwnerSource = source;

            // 2. The owner's name: the Sent folder's display name for that address, else any personal name seen.
            var sentForOwner = ev.Sent.FirstOrDefault(s => NormEmail(s.Address) == NormEmail(d.OwnerEmail));
            d.OwnerName = new[] { sentForOwner?.Name, sAny?.Name, rTop?.Name }
                .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n) && !LooksLikeEmail(n) && Tokens(n).Count >= 1);
            var nameTokens = Tokens(d.OwnerName);
            var conflictingSender = sTop != null && d.OwnerEmail != null && source == "received" && NormEmail(sTop.Address) != NormEmail(d.OwnerEmail)
                                    && sTop.Count >= Math.Max(3, ev.SentSampled * 0.6);

            var owner = NormEmail(d.OwnerEmail);
            var ownerLocal = owner.Contains('@') ? owner[..owner.IndexOf('@')] : owner;
            var ownerDomain = owner.Contains('@') ? owner[(owner.IndexOf('@') + 1)..] : "";
            var strongSource = source is "received" or "sent";
            var fileLocal = ev.FileHint?.Local;

            var scores = new List<(UserLite U, CandidateScore C, bool NameConflict)>();
            foreach (var u in users)
            {
                var c = new CandidateScore { UserId = u.Id, Name = u.Display, Email = u.Email };
                var ue = NormEmail(u.Email);
                var exact = owner.Length > 0 && ue == owner;
                if (exact) { c.Score += strongSource ? 0.75 : source == "file name" ? 0.45 : 0.6; c.Why.Add($"owner address {owner} is this user's email ({source})"); }
                else if (ownerLocal.Length > 2 && ue.StartsWith(ownerLocal + "@") && ownerDomain != u.Domain) { c.Score += 0.2; c.Why.Add($"same mailbox name {ownerLocal}, different company domain"); }

                var first = Tokens(u.Name); var last = Tokens(u.Surname);
                var nameMatch = "none";
                if (nameTokens.Count > 0 && first.Count > 0)
                {
                    var firstHit = first.Any(nameTokens.Contains);
                    var lastHit = last.Count > 0 && last.All(nameTokens.Contains);
                    if (firstHit && lastHit) { c.Score += 0.25; nameMatch = "full"; c.Why.Add($"name \"{d.OwnerName}\" matches"); }
                    else if (firstHit && first.Max(t => t.Length) >= 3) { c.Score += 0.1; nameMatch = "first"; c.Why.Add($"first name in \"{d.OwnerName}\""); }
                    else if (lastHit) { c.Score += 0.05; nameMatch = "last"; c.Why.Add($"surname in \"{d.OwnerName}\""); }
                }

                if (fileLocal is { Length: > 1 })
                {
                    var fileDomainOk = ev.FileHint!.Domain == null || NormEmail("x@" + ev.FileHint.Domain) == NormEmail("x@" + u.Domain);
                    if (u.Local == fileLocal && fileDomainOk) { c.Score += 0.1; c.Why.Add($"file name says {fileLocal}"); }
                    else if (first.Contains(fileLocal)) { c.Score += 0.15; c.Why.Add($"file name {fileLocal} is this user's first name"); }
                }
                if (!u.Active) { c.Score -= 0.1; c.Why.Add("user is inactive"); }

                var nameConflict = exact && nameTokens.Count >= 2 && nameMatch == "none";
                if (nameConflict) c.Why.Add($"but the mail is signed \"{d.OwnerName}\"");
                c.Score = Math.Round(Math.Clamp(c.Score, 0, 0.99), 3);
                if (c.Score > 0) scores.Add((u, c, nameConflict));
            }

            var ranked = scores.OrderByDescending(s => s.C.Score).ToList();
            d.Candidates = ranked.Take(5).Select(s => s.C).ToList();
            var best = ranked.FirstOrDefault();
            var second = ranked.Skip(1).FirstOrDefault();

            if (best.U == null || best.C.Score < SuggestThreshold)
            {
                d.Confidence = best.U == null ? 0 : best.C.Score;
                d.Reason = d.OwnerEmail == null
                    ? "No owner address found in the archive or its file name."
                    : $"Owner looks like {d.OwnerEmail}{(d.OwnerName != null ? $" ({d.OwnerName})" : "")} from {source}, but no intranet user matches.";
                if (best.U != null) d.Reason += $" Weak hint: {best.C.Name}.";
                if (best.U != null && best.C.Score >= 0.15) d.UserId = best.U.Id;
                return d;
            }

            d.UserId = best.U.Id;
            d.Confidence = best.C.Score;
            var gap = second.U == null ? 1 : best.C.Score - second.C.Score;
            var problems = new List<string>();
            if (!strongSource) problems.Add($"owner address only from {source ?? "nothing"}");
            if (best.NameConflict) problems.Add($"mail is signed \"{d.OwnerName}\", not {best.U.Display}");
            if (conflictingSender) problems.Add($"Sent folder is mostly {sTop!.Address}");
            if (gap < 0.25 && second.U != null) problems.Add($"close to {second.C.Name} ({second.C.Score:0.00})");
            if (best.C.Score < AutoThreshold) problems.Add($"confidence {best.C.Score:0.00} is below {AutoThreshold:0.00}");

            d.Auto = problems.Count == 0;
            if (!d.Auto) d.Confidence = Math.Min(d.Confidence, AutoThreshold - 0.01);
            d.Reason = (d.Auto ? $"Matched {best.U.Display}: " : $"Suggest {best.U.Display}: ") + string.Join("; ", best.C.Why)
                       + (d.Auto ? "." : $". Needs review: {string.Join("; ", problems)}.");
            return d;
        }

        /// <summary>Who to show Overseer's model: scored candidates plus users whose name or mailbox resembles the evidence.</summary>
        public static List<UserLite> CandidatesForAi(ArchiveEvidence ev, List<UserLite> users)
        {
            var ids = (ev.Candidates ?? new()).Select(c => c.UserId).ToList();
            var words = new HashSet<string>(StringComparer.Ordinal);
            void AddWords(string? s) { foreach (var t in Tokens(s)) if (t.Length >= 3) words.Add(t); }
            AddWords(ev.FileHint?.Local);
            foreach (var a in ev.Received.Concat(ev.Sent)) { AddWords(a.Name); AddWords(a.Address.Split('@')[0]); }
            foreach (var u in users)
                if (Tokens(u.Name).Concat(Tokens(u.Surname)).Any(words.Contains) || words.Contains(u.Local)) ids.Add(u.Id);
            return ids.Distinct().Select(id => users.FirstOrDefault(u => u.Id == id)).Where(u => u != null).Take(12).ToList()!;
        }
    }
}
