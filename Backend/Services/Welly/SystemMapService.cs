using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProjectTracker.API.Services.Welly
{
    /// <summary>
    /// Welly's map of the intranet: every page and the buttons, fields, tabs, tick boxes and dialogs on it.
    /// The map is generated from the frontend code on every release (Frontend/scripts/build-system-map.mjs →
    /// ai-data/system-map.json); this service loads it, reloads it when the file changes, and answers three
    /// questions: where is something (search), which page/control is this (matching), and does a recorded task
    /// still point at controls that exist (health).
    /// </summary>
    public interface ISystemMapService
    {
        SystemMap? Map { get; }
        IReadOnlyList<MapHit> Find(string query, ISet<string>? allowedModules = null, int take = 8);
        MapPage? MatchPage(string? url);
        MapControl? MatchControl(string? pageKey, JsonNode? target);
        IReadOnlyList<RecordingIssue> CheckRecording(JsonArray? steps);
        string? ContextFor(string query, int take = 6);
    }

    public record MapModule(string Key, string Name, string? Description, string? Icon, string Route);
    public record MapPage(string Key, string Route, string Label, string? Summary, string? Module, string? Permission, bool? AdminOnly, string? Parent, string? Component, string? File, bool? Dynamic, string[]? Sections);
    public record MapControl(string Key, string Page, string? Dialog, string Kind, string Label, string? Icon, string? Welly, string? Guard, string? Component, string? File, int? Line);
    public record SystemMap(DateTime GeneratedAt, List<MapModule> Modules, List<MapPage> Pages, List<MapControl> Controls)
    {
        public Dictionary<string, MapPage> PageByKey { get; } = Pages.GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First());
        public Dictionary<string, MapControl> ControlByKey { get; } = Controls.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First());
        public ILookup<string, MapControl> ControlsByPage { get; } = Controls.ToLookup(c => c.Page);
        public Dictionary<string, MapControl> ByWelly { get; } = Controls.Where(c => c.Welly != null).GroupBy(c => c.Welly!).ToDictionary(g => g.Key, g => g.First());
    }
    public record MapHit(MapPage Page, MapControl? Control, MapControl? Dialog, double Score, string Path);
    public record RecordingIssue(int Step, string StepLabel, string Problem);

    public class SystemMapService : ISystemMapService
    {
        private static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
        private readonly ILogger<SystemMapService> _log;
        private readonly object _lock = new();
        private SystemMap? _map;
        private string? _path;
        private DateTime _stamp;
        private DateTime _checkedAt;

        public SystemMapService(ILogger<SystemMapService> log) { _log = log; }

        private static IEnumerable<string> Candidates() => new[]
        {
            "/app/ai-data/system-map.json",
            Path.Combine(AppContext.BaseDirectory, "ai-data", "system-map.json"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ai-data", "system-map.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "..", "ai-data", "system-map.json"),
        };

        public SystemMap? Map
        {
            get
            {
                lock (_lock)
                {
                    if (_map != null && DateTime.UtcNow - _checkedAt < TimeSpan.FromSeconds(30)) return _map;
                    _checkedAt = DateTime.UtcNow;
                    var path = _path != null && File.Exists(_path) ? _path : Candidates().FirstOrDefault(File.Exists);
                    if (path == null) { if (_map == null) _log.LogWarning("System map not found (ai-data/system-map.json). Run npm run map in Frontend."); return _map; }
                    var stamp = File.GetLastWriteTimeUtc(path);
                    if (_map != null && path == _path && stamp == _stamp) return _map;
                    try
                    {
                        var raw = JsonSerializer.Deserialize<RawMap>(File.ReadAllText(path), J);
                        if (raw != null)
                        {
                            _map = new SystemMap(raw.GeneratedAt, raw.Modules ?? new(), raw.Pages ?? new(), raw.Controls ?? new());
                            _path = path; _stamp = stamp;
                            _log.LogInformation("System map loaded: {Pages} pages, {Controls} controls from {Path}", _map.Pages.Count, _map.Controls.Count, path);
                        }
                    }
                    catch (Exception ex) { _log.LogError(ex, "Could not read the system map at {Path}", path); }
                    return _map;
                }
            }
        }
        private class RawMap { public DateTime GeneratedAt { get; set; } public List<MapModule>? Modules { get; set; } public List<MapPage>? Pages { get; set; } public List<MapControl>? Controls { get; set; } }

        // ── search ───────────────────────────────────────────────────────────────
        private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
        {
            "where","how","do","does","can","i","we","you","a","an","the","to","of","in","on","for","is","it","my","me","find","go","get","what","which","page","screen",
            "button","there","into","from","with","and","or","be","want","need","should","show","please","welly","intranet","system","at","this","that","new"
        };
        private static readonly Dictionary<string, string[]> Synonyms = new(StringComparer.OrdinalIgnoreCase)
        {
            ["upload"] = new[] { "upload", "attach", "import", "file" }, ["attach"] = new[] { "upload", "attach" },
            ["add"] = new[] { "add", "create", "new" }, ["create"] = new[] { "create", "add", "new" }, ["make"] = new[] { "create", "add", "new" },
            ["delete"] = new[] { "delete", "remove" }, ["remove"] = new[] { "remove", "delete" }, ["edit"] = new[] { "edit", "update", "change" },
            ["change"] = new[] { "edit", "change", "update" }, ["send"] = new[] { "send", "email" }, ["pay"] = new[] { "pay", "payment", "paid" },
            ["approve"] = new[] { "approve", "approval", "sign" }, ["tripsheet"] = new[] { "trip", "sheet", "tripsheet" }, ["pod"] = new[] { "pod", "pods", "delivery" },
            ["invoice"] = new[] { "invoice", "invoices" }, ["leave"] = new[] { "leave" }, ["export"] = new[] { "export", "download", "csv", "excel" },
            ["download"] = new[] { "download", "export" },
        };
        private static string[] Words(string s) => Regex.Split(s.ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 1).ToArray();
        private static string Stem(string w) => w.Length > 4 && w.EndsWith("s") ? w[..^1] : w;

        public IReadOnlyList<MapHit> Find(string query, ISet<string>? allowedModules = null, int take = 8)
        {
            var map = Map; if (map == null || string.IsNullOrWhiteSpace(query)) return Array.Empty<MapHit>();
            var terms = Words(query).Select(Stem).Where(w => !Stop.Contains(w)).Distinct().ToList();
            if (terms.Count == 0) return Array.Empty<MapHit>();
            var expanded = terms.Select(t => Synonyms.TryGetValue(t, out var s) ? s.Select(Stem).ToHashSet() : new HashSet<string> { t }).ToList();
            bool Allowed(MapPage p) => allowedModules == null || p.Permission == null || allowedModules.Contains("all") || allowedModules.Contains(p.Permission);

            double Score(IEnumerable<string> words, double weight)
            {
                var set = words.Select(Stem).ToHashSet();
                return expanded.Sum(g => g.Overlaps(set) ? weight : 0);
            }
            var hits = new List<MapHit>();
            foreach (var p in map.Pages.Where(Allowed))
            {
                var pageWords = Words(p.Label + " " + p.Route + " " + (p.Summary ?? "")).ToList();
                var ps = Score(pageWords, 1.0);
                // a page whose own name covers every word is the answer itself ("which page shows stock on hand")
                var full = ps >= expanded.Count && Score(Words(p.Label), 1.0) >= expanded.Count;
                if (ps > 0) hits.Add(new MapHit(p, null, null, ps * (full ? 1.6 : 0.9) + (p.Dynamic == true ? -0.5 : 0), PathOf(map, p, null, null)));
                foreach (var c in map.ControlsByPage[p.Key])
                {
                    var labelWords = Words(c.Label);
                    var cs = Score(labelWords.Concat(Words((c.Icon ?? "").Replace('_', ' '))), 1.3);
                    if (cs <= 0) continue;
                    // a long sentence (a tooltip used as the label) matches many words by chance: short labels win
                    cs /= 1 + Math.Max(0, labelWords.Length - 4) * 0.08;
                    var dialog = c.Dialog != null && map.ControlByKey.TryGetValue(c.Dialog, out var d) ? d : null;
                    var ctx = Score(pageWords.Concat(dialog != null ? Words(dialog.Label) : Array.Empty<string>()), 0.6);
                    var kindBoost = c.Kind is "button" or "upload" or "menu" or "dialog" or "tab" ? 0.2 : 0;
                    hits.Add(new MapHit(p, c, dialog, cs + ctx + kindBoost - (c.Guard != null ? 0.05 : 0), PathOf(map, p, dialog, c)));
                }
            }
            var need = Math.Max(1, (int)Math.Ceiling(terms.Count * 0.5));
            return hits.Where(h => h.Score >= need * 0.9)
                .OrderByDescending(h => h.Score).ThenBy(h => h.Control == null ? 1 : 0)
                .DistinctBy(h => h.Path).Take(take).ToList();
        }

        private static string PathOf(SystemMap map, MapPage p, MapControl? dialog, MapControl? c)
        {
            var mod = map.Modules.FirstOrDefault(m => m.Key == p.Module)?.Name;
            var page = p.Label.Contains('›') || mod == null || p.Label.Equals(mod, StringComparison.OrdinalIgnoreCase) ? p.Label : $"{mod} › {p.Label}";
            var parts = new List<string> { page };
            if (dialog != null && dialog != c) parts.Add($"“{dialog.Label}” dialog");
            if (c != null) parts.Add($"{c.Label} {KindWord(c.Kind)}".Trim());
            return string.Join(" › ", parts);
        }
        public static string KindWord(string kind) => kind switch
        {
            "button" => "button", "menu" => "menu item", "link" => "link", "field" => "field", "select" => "dropdown", "date" => "date field",
            "textarea" => "box", "checkbox" => "tick box", "switch" => "switch", "radio" => "option", "tab" => "tab", "upload" => "(file picker)", "dialog" => "dialog", _ => ""
        };

        public string? ContextFor(string query, int take = 6)
        {
            var hits = Find(query, null, take);
            if (hits.Count == 0) return null;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("## Where things are in the intranet (from Welly's system map)");
            sb.AppendLine("Use these when the user asks where or how to do something. Give the path and the page address; don't invent pages or buttons that aren't listed.");
            foreach (var h in hits)
            {
                var route = h.Page.Dynamic == true ? h.Page.Route + " (opened from a list)" : h.Page.Route;
                sb.Append("- ").Append(h.Path).Append(" — page ").Append(route);
                if (h.Control?.Guard != null) sb.Append(" — only shown to some people");
                if (h.Page.AdminOnly == true) sb.Append(" — admins only");
                sb.AppendLine();
            }
            return sb.ToString();
        }

        // ── matching ─────────────────────────────────────────────────────────────
        public MapPage? MatchPage(string? url)
        {
            var map = Map; if (map == null || string.IsNullOrWhiteSpace(url)) return null;
            var path = url.Split('?', '#')[0].TrimEnd('/');
            if (path.Length == 0) path = "/";
            var segs = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            MapPage? best = null; var bestScore = -1;
            foreach (var p in map.Pages)
            {
                if (p.Route == "/**") continue;
                var ps = p.Route.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (ps.Length > segs.Length) continue;
                var score = 0; var ok = true;
                for (int i = 0; i < ps.Length; i++)
                {
                    if (ps[i].StartsWith(':')) score += 1;
                    else if (string.Equals(ps[i], segs[i], StringComparison.OrdinalIgnoreCase)) score += 3;
                    else { ok = false; break; }
                }
                // a section page with one extra segment (/logistics/loads/RF-…) still counts; otherwise lengths must match
                if (!ok || (ps.Length < segs.Length && !(p.Parent != null && segs.Length == ps.Length + 1))) continue;
                if (score > bestScore) { best = p; bestScore = score; }
            }
            return best;
        }

        public MapControl? MatchControl(string? pageKey, JsonNode? target)
        {
            var map = Map; if (map == null || target == null) return null;
            var welly = target["welly"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(welly)) return map.ByWelly.TryGetValue(welly, out var w) ? w : null;
            var clues = new[] { "label", "text", "aria", "placeholder", "name" }.Select(k => target[k]?.GetValue<string>()).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => Norm(s!)).ToList();
            if (clues.Count == 0) return null;
            IEnumerable<MapControl> Scope()
            {
                if (pageKey == null) return map.Controls;
                var keys = new HashSet<string> { pageKey };
                if (map.PageByKey.TryGetValue(pageKey, out var pg) && pg.Parent != null) keys.Add(pg.Parent); // header controls of a sectioned page
                return map.Controls.Where(c => keys.Contains(c.Page));
            }
            return Scope().FirstOrDefault(c => clues.Contains(Norm(c.Label)))
                ?? Scope().FirstOrDefault(c => clues.Any(k => k.Length >= 4 && (Norm(c.Label).StartsWith(k) || k.StartsWith(Norm(c.Label)))))
                ?? map.Controls.FirstOrDefault(c => clues.Contains(Norm(c.Label)));
        }
        /// <summary>Lower case, letters and digits only, and counts dropped ("PODs 1399" = "pods").</summary>
        private static string Norm(string s) => Regex.Replace(Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]+", " "), @"(^| )\d+(?= |$)", " ").Trim();

        // ── health ───────────────────────────────────────────────────────────────
        public IReadOnlyList<RecordingIssue> CheckRecording(JsonArray? steps)
        {
            var map = Map; var issues = new List<RecordingIssue>();
            if (map == null || steps == null) return issues;
            string? page = null;
            for (int i = 0; i < steps.Count; i++)
            {
                var s = steps[i]; if (s == null) continue;
                var kind = s["kind"]?.GetValue<string>(); var label = s["label"]?.GetValue<string>() ?? $"Step {i + 1}";
                if (kind == "navigate")
                {
                    var p = MatchPage(s["url"]?.GetValue<string>());
                    if (p == null) issues.Add(new RecordingIssue(i + 1, label, "This page is no longer in the intranet."));
                    page = p?.Key;
                    continue;
                }
                var t = s["target"]; if (t == null) continue;
                var css = t["css"]?.GetValue<string>() ?? "";
                // navigation bar and sub-page tabs, and any click that just opens another page, are covered by the navigate step that follows
                var next = i + 1 < steps.Count ? steps[i + 1]?["kind"]?.GetValue<string>() : null;
                if (next == "navigate" || Regex.IsMatch(css, @"app-(navbar|sub-nav|page-header)\b") || s["sensitive"]?.GetValue<bool>() == true) continue;
                var welly = t["welly"]?.GetValue<string>();
                var c = MatchControl(page, t);
                if (c == null && !string.IsNullOrWhiteSpace(welly)) issues.Add(new RecordingIssue(i + 1, label, $"The control named “{welly}” is gone."));
                else if (c == null && page != null && kind is "click" or "check" && !string.IsNullOrWhiteSpace(t["text"]?.GetValue<string>() ?? t["label"]?.GetValue<string>()))
                    issues.Add(new RecordingIssue(i + 1, label, "Welly can't find this control on the page in the map. The label may have changed."));
            }
            return issues;
        }
    }
}
