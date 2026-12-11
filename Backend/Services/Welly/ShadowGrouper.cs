using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Welly;

namespace ProjectTracker.API.Services.Welly
{
    /// <summary>
    /// Groups Shadow's raw events into named, categorised candidate tasks (segments). Used by the "Sort new activity"
    /// button in Cortex › Shadow and, on a timer, by <see cref="ShadowRetentionService"/> so tasks appear by themselves
    /// and nothing is deleted before it has been grouped.
    /// </summary>
    public class ShadowGrouper
    {
        private readonly ApplicationDbContext _db;
        private readonly ISystemMapService _map;

        public ShadowGrouper(ApplicationDbContext db, ISystemMapService map) { _db = db; _map = map; }

        /// <summary>A gap longer than this ends a task; a run whose last step is younger than this may still be going.</summary>
        public static readonly TimeSpan Gap = TimeSpan.FromMinutes(4);
        private const int MaxSteps = 50;

        public record Cat(string Key, string Label, string[] Words);
        /// <summary>The kinds of task Welly sorts work into, strongest signal first.</summary>
        public static readonly Cat[] Categories =
        {
            new("approve", "Approve / sign off", new[] { "approve", "sign", "authorise", "authorize", "release", "confirm" }),
            new("create", "Create something new", new[] { "create", "add", "new", "schedule", "raise", "generate", "book", "register", "capture" }),
            new("upload", "Upload / attach", new[] { "upload", "attach", "choose a file", "import", "scan" }),
            new("send", "Send / notify", new[] { "send", "email", "notify", "message", "submit" }),
            new("export", "Export / download", new[] { "export", "download", "print", "csv", "excel", "pdf" }),
            new("delete", "Delete / remove", new[] { "delete", "remove", "void", "cancel" }),
            new("edit", "Edit / update", new[] { "edit", "update", "change", "save", "mark", "assign", "link", "set" }),
            new("lookup", "Look up / search", new[] { "search", "filter", "find", "look", "view", "open", "track" }),
        };

        /// <summary>
        /// Group every ungrouped event into segments. A run still in progress (last step within <see cref="Gap"/>) is
        /// left for next time, unless <paramref name="includeOpen"/>. Runs too short to be a task (fewer than two real
        /// actions) are marked as handled (SegmentId = 0) so they aren't re-read on every pass.
        /// </summary>
        public async Task<int> GroupAsync(bool includeOpen = false, CancellationToken ct = default)
        {
            var events = await _db.ShadowEvents.Where(e => e.SegmentId == null)
                .OrderBy(e => e.UserId).ThenBy(e => e.SessionKey).ThenBy(e => e.Seq).ThenBy(e => e.At).ToListAsync(ct);
            if (events.Count == 0) return 0;
            var now = DateTime.UtcNow;
            var created = 0;
            foreach (var bySession in events.GroupBy(e => (e.UserId, e.SessionKey)))
            {
                var run = new List<ShadowEvent>();
                ShadowEvent? prev = null;
                foreach (var e in bySession)
                {
                    if (prev != null && ((e.At - prev.At) > Gap || run.Count >= MaxSteps))
                    { await FlushAsync(run); run = new(); }
                    run.Add(e); prev = e;
                }
                // the last run of a session may still be going: wait until it has gone quiet
                if (includeOpen || now - run[^1].At > Gap) await FlushAsync(run);
            }
            await _db.SaveChangesAsync(ct);
            return created;

            async Task FlushAsync(List<ShadowEvent> run)
            {
                // need at least a couple of real actions, not just navigations
                var actions = run.Where(e => e.Kind != "navigate").ToList();
                if (actions.Count < 2) { foreach (var e in run) e.SegmentId = 0; return; }
                var module = run.Where(e => e.Module != null).GroupBy(e => e.Module!).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
                var moduleLabel = _map.Map?.Modules.FirstOrDefault(m => m.Key == module)?.Name ?? Title(module) ?? "Intranet";
                var (cat, keyLabel) = Classify(actions);
                var title = Clip($"{moduleLabel}: {Clean(keyLabel)}", 150);
                var steps = new JsonArray();
                foreach (var e in run)
                {
                    var step = new JsonObject { ["kind"] = e.Kind, ["label"] = e.Label };
                    if (e.Kind == "navigate") step["url"] = e.Route;
                    else if (e.TargetJson != null) { try { step["target"] = JsonNode.Parse(e.TargetJson); } catch { } }
                    steps.Add(step);
                }
                var seg = new ShadowSegment
                {
                    UserId = run[0].UserId, UserName = run[0].UserName, SessionKey = run[0].SessionKey,
                    Title = title, Category = cat, Module = module, StepsJson = steps.ToJsonString(), StepCount = run.Count,
                    StartedAt = run[0].At, EndedAt = run[^1].At, Status = "new"
                };
                _db.ShadowSegments.Add(seg);
                await _db.SaveChangesAsync(ct);   // need the id to stamp the events
                foreach (var e in run) e.SegmentId = seg.Id;
                created++;
            }
        }

        private static (string cat, string keyLabel) Classify(List<ShadowEvent> actions)
        {
            foreach (var c in Categories)
            {
                // last action naming this verb, so "… then Approve" wins over an earlier search
                var hit = actions.LastOrDefault(a => c.Words.Any(w => a.Label.Contains(w, StringComparison.OrdinalIgnoreCase)));
                if (hit != null) return (c.Key, hit.Label);
            }
            return ("other", actions[^1].Label);
        }
        private static string Clean(string label) => Regex.Replace(label, "^(Click|Choose|Type|Open|Tick|Untick|Pick)\\s+", "", RegexOptions.IgnoreCase).Trim('“', '”', '"', ' ');
        private static string? Title(string? k) => string.IsNullOrEmpty(k) ? null : char.ToUpper(k[0]) + k[1..];
        private static string Clip(string s, int n) => s.Length > n ? s[..n] : s;
    }
}
