using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.Welly;

namespace ProjectTracker.API.Services.Welly
{
    /// <summary>Progress of the one analysis that may run at a time (Cortex › Shadow › Analyse).</summary>
    public class ShadowAnalysisState
    {
        public bool Running { get; set; }
        public int Total { get; set; }
        public int Done { get; set; }
        public int Suggested { get; set; }
        public int Skipped { get; set; }
        public int Merged { get; set; }
        public string? Error { get; set; }
        /// <summary>Which model actually answered (Claude, or the fallback).</summary>
        public string? ModelName { get; set; }
        public string? StartedBy { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
    }

    /// <summary>
    /// Welly reads every grouped Shadow task still waiting for review, next to the company's defined workflows
    /// (human flows and process flows), and decides which ones are real business workflows. For those it names
    /// the task, says which workflow it follows and why, and keeps only the steps that do the work (dropping
    /// stray clicks). Repeats of the same work are merged under one suggestion. Everything else is "skipped"
    /// with a reason, and can be restored. Raw steps are never changed: the verdict goes in WellyJson.
    /// </summary>
    public class ShadowAnalyzer
    {
        public static readonly ShadowAnalysisState State = new();
        private static readonly object Gate = new();

        private readonly ApplicationDbContext _db;
        private readonly Services.AI.IAiModelRouter _ai;
        private readonly ILogger _log;
        private const int Batch = 15;
        private const int MaxStepsShown = 40;

        public ShadowAnalyzer(ApplicationDbContext db, Services.AI.IAiModelRouter ai, ILogger log) { _db = db; _ai = ai; _log = log; }

        /// <summary>Claim the single analysis slot; false when one is already running.</summary>
        public static bool TryStart(string? who)
        {
            lock (Gate)
            {
                if (State.Running) return false;
                State.Running = true; State.Total = 0; State.Done = 0; State.Suggested = 0; State.Skipped = 0; State.Merged = 0;
                State.Error = null; State.StartedBy = who; State.StartedAt = DateTime.UtcNow; State.FinishedAt = null;
                return true;
            }
        }

        public async Task RunAsync(CancellationToken ct = default)
        {
            try
            {
                var segs = await _db.ShadowSegments
                    .Where(s => s.Status == "new" || s.Status == "kept")
                    .OrderByDescending(s => s.EndedAt).Take(300).ToListAsync(ct);
                State.Total = segs.Count;
                if (segs.Count == 0) return;

                var workflows = await WorkflowCatalogAsync(ct);
                var verdicts = new Dictionary<long, JsonObject>();

                foreach (var chunk in segs.Chunk(Batch))
                {
                    ct.ThrowIfCancellationRequested();
                    // Claude first (better at judging which recordings are real workflows); the server model if Claude is off or fails.
                    var completion = await _ai.CompleteWithFallbackAsync(Services.AI.AiTaskCatalog.ShadowAnalysis, SystemPrompt, BuildPrompt(chunk, workflows), ct);
                    var answer = completion.Text;
                    State.ModelName = completion.Model.Name;
                    foreach (var v in ParseVerdicts(answer))
                    {
                        var id = (long)Num(v["segmentId"]);
                        if (chunk.Any(s => s.Id == id)) verdicts[id] = v;
                    }
                    State.Done += chunk.Length;
                }

                Apply(segs, verdicts);
                await _db.SaveChangesAsync(ct);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Shadow analysis failed");
                var msg = (ex.InnerException ?? ex).Message;
                State.Error = msg.Contains("401") ? "The AI service refused the request (401): the Claude API key is missing or invalid, and no fallback model answered."
                    : msg.Contains("429") ? "The AI service is rate-limiting (429): try again in a few minutes." : msg;
            }
            finally
            {
                State.Running = false; State.FinishedAt = DateTime.UtcNow;
            }
        }

        // ── Applying the verdicts ──────────────────────────────────────────────────────
        private void Apply(List<ShadowSegment> segs, Dictionary<long, JsonObject> verdicts)
        {
            var now = DateTime.UtcNow;
            var suggested = new List<(ShadowSegment Seg, JsonObject V)>();
            foreach (var s in segs)
            {
                if (!verdicts.TryGetValue(s.Id, out var v)) continue;   // Welly gave no answer for it: leave it to review by hand
                v["analyzedAt"] = now.ToString("o");
                var isWorkflow = Bool(v["isWorkflow"]) && Num(v["confidence"], 1) >= 0.6;
                if (isWorkflow)
                {
                    var name = Str(v["taskName"]).Trim();
                    if (name.Length > 0) s.Title = name.Length > 150 ? name[..150] : name;
                    s.Status = "suggested";
                    suggested.Add((s, v));
                }
                else
                {
                    s.Status = "skipped"; State.Skipped++;
                }
                s.WellyJson = v.ToJsonString(); s.UpdatedAt = now;
            }

            // Repeats of the same work: one suggestion, the rest merged under it ("seen N times").
            foreach (var g in suggested.GroupBy(x => Key(x.Seg.Title)))
            {
                var ordered = g.OrderByDescending(x => Num(x.V["confidence"])).ThenByDescending(x => x.Seg.StepCount).ToList();
                var primary = ordered[0];
                primary.V["seen"] = ordered.Count;
                primary.V["seenBy"] = new JsonArray(ordered.Select(x => x.Seg.UserName ?? "").Where(n => n.Length > 0).Distinct()
                    .Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
                primary.Seg.WellyJson = primary.V.ToJsonString();
                State.Suggested++;
                foreach (var dup in ordered.Skip(1))
                {
                    dup.V["duplicateOf"] = primary.Seg.Id;
                    dup.Seg.WellyJson = dup.V.ToJsonString();
                    dup.Seg.Status = "merged"; State.Merged++;
                }
            }
        }

        // The model's JSON is usually well typed, but tolerate "0.8" / "true" strings.
        private static double Num(JsonNode? n, double fallback = 0)
        {
            if (n is not JsonValue v) return fallback;
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<long>(out var l)) return l;
            return v.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : fallback;
        }
        private static bool Bool(JsonNode? n) => n is JsonValue v && ((v.TryGetValue<bool>(out var b) && b) || (v.TryGetValue<string>(out var s) && s.Equals("true", StringComparison.OrdinalIgnoreCase)));
        private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

        private static string Key(string title) => new string(title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

        // ── What Welly is told ─────────────────────────────────────────────────────────
        private const string SystemPrompt = @"You are Welly, the assistant inside a South African pharmaceutical and logistics company's intranet.
You are given work sessions captured by 'Shadow': the pages and buttons a staff member used (never what they typed),
and the company's defined workflows. Decide for each session whether it is a REAL business workflow worth turning into a
repeatable task (it accomplishes a business outcome through a sensible sequence, e.g. approve a payment pack, upload and
link a POD, capture a stock count, create a load) or NOT (browsing, checking a page, searching around, random clicks,
navigation only, logging in, a half-done attempt).

Answer ONLY with a JSON array, one object per session, no prose:
[{""segmentId"": 123, ""isWorkflow"": true|false, ""taskName"": ""short imperative name, e.g. Approve a creditors payment pack"",
  ""workflow"": ""name of the matching defined workflow, or a short description if none matches"", ""module"": ""Finance|Logistics|Stock|Sales|People|Tenders|Support|Documents|Other"",
  ""description"": ""one sentence: what the task achieves"", ""reason"": ""one sentence: why it is or is not a workflow"",
  ""keepSteps"": [0,1,2], ""confidence"": 0.0-1.0}]
keepSteps = zero-based indexes of the steps that do the work, in order; drop stray clicks, repeated clicks and detours.
Only mark isWorkflow true when you are reasonably confident (confidence >= 0.6). Use plain English.";

        private static string BuildPrompt(IEnumerable<ShadowSegment> chunk, string workflows)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("DEFINED WORKFLOWS:").AppendLine(workflows).AppendLine().AppendLine("SESSIONS:");
            foreach (var s in chunk)
            {
                var steps = JsonNode.Parse(string.IsNullOrWhiteSpace(s.StepsJson) ? "[]" : s.StepsJson) as JsonArray ?? new JsonArray();
                sb.AppendLine($"--- segmentId {s.Id} · {s.UserName} · module {s.Module ?? "?"} · {s.StepCount} steps · grouped as \"{s.Title}\"");
                var i = 0;
                foreach (var st in steps.Take(MaxStepsShown))
                {
                    var kind = st?["kind"]?.GetValue<string>() ?? "";
                    var label = st?["label"]?.GetValue<string>() ?? "";
                    var url = st?["url"]?.GetValue<string>();
                    sb.AppendLine($"{i++}. [{kind}] {label}{(url != null ? " (" + url + ")" : "")}");
                }
                if (steps.Count > MaxStepsShown) sb.AppendLine($"… {steps.Count - MaxStepsShown} more steps");
            }
            return sb.ToString();
        }

        /// <summary>Enabled, non-template flows: name, department and step names — what "a workflow here" looks like.</summary>
        private async Task<string> WorkflowCatalogAsync(CancellationToken ct)
        {
            var defs = await _db.FlowDefinitions.AsNoTracking().Where(d => !d.IsTemplate)
                .Select(d => new { d.Name, d.DepartmentName, d.GraphJson }).ToListAsync(ct);
            var sb = new System.Text.StringBuilder();
            foreach (var d in defs)
            {
                var names = new List<string>();
                try
                {
                    if (JsonNode.Parse(d.GraphJson)?["steps"] is JsonArray st)
                        names = st.Select(x => x?["name"]?.GetValue<string>() ?? "").Where(n => n.Length > 0).Take(12).ToList();
                }
                catch { /* a broken graph just contributes its name */ }
                sb.AppendLine($"- {d.Name}{(d.DepartmentName != null ? " [" + d.DepartmentName + "]" : "")}: {string.Join(" → ", names)}");
            }
            return sb.Length == 0 ? "(none defined)" : sb.ToString();
        }

        private static IEnumerable<JsonObject> ParseVerdicts(string answer)
        {
            var a = answer.IndexOf('['); var b = answer.LastIndexOf(']');
            if (a < 0 || b <= a) yield break;
            JsonArray? arr = null;
            try { arr = JsonNode.Parse(answer[a..(b + 1)]) as JsonArray; } catch (JsonException) { }
            if (arr == null) yield break;
            foreach (var n in arr) if (n is JsonObject o && o["segmentId"] != null) yield return (JsonObject)o.DeepClone();
        }
    }
}
