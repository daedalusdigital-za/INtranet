using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace ProjectTracker.API.Services.AI
{
    /// <summary>
    /// Reads call transcripts (Whisper, on this server) and writes a one-line summary, topic tags, whether someone
    /// promised to follow up, and the caller's mood — shown on the call in Settings › Phone system › Call history and
    /// searchable there. Newest first; nothing is sent outside unless Claude is the only model that answers.
    /// </summary>
    public sealed class CallSummaryWorker : IAiWorker
    {
        public static readonly string[] Topics = { "order", "delivery", "payment", "complaint", "quote", "stock", "returns", "internal", "personal", "other" };

        public AiWorkerInfo Info { get; } = new("auto.call_summaries", "call-summaries", "Call notes: summarise and tag recorded calls", "Company", "call",
            "Supervisors listening back to calls; nobody notes what calls were about", "About 600 recorded calls a weekday (~14 hours of talk) with no record of what was said or promised.",
            "Every 30 minutes, takes calls Whisper has written out and the model writes one line on what the call was about, tags the topic (order, delivery, payment, complaint…), flags promised follow-ups and the caller's mood. Shown on each call in Call history and searchable there.",
            "Notes", "Every 30 min", M.Debs, M.Gemma);

        public bool IsDue(DateTime now, DateTime? last) => AiSchedule.Every(now, last, 30);

        private const string System =
            "You read transcripts of phone calls at a South African medical distributor (Whisper speech-to-text, may contain mistakes; " +
            "the agent works for the company, the other party is usually a customer, supplier or colleague). Reply JSON only: " +
            "{\"summary\":\"one plain sentence, max 30 words, what the call was about and the outcome\"," +
            "\"tags\":[\"order|delivery|payment|complaint|quote|stock|returns|internal|personal|other\"]," +
            "\"followUp\":true if someone promised to call back, send something or check something, \"mood\":\"happy|neutral|frustrated|angry\"}. " +
            "Never invent details that are not in the transcript. If nothing meaningful was said (voicemail, silence, wrong number), say so in the summary and tag other.";

        public async Task RunAsync(AiWorkerRun run)
        {
            var db = run.Db;
            var rows = await db.CallTranscripts.Where(t => t.Text != null && t.SummarisedAt == null && t.Text.Length > 30)
                .OrderByDescending(t => t.CallStart).Take(60).ToListAsync(run.Ct);
            run.Items = rows.Count;
            if (rows.Count == 0) { run.Note = "no new transcripts"; return; }
            await run.WarmAsync();
            var calls = await db.CallRecords.AsNoTracking().Where(c => rows.Select(r => r.CallRecordId).Contains(c.Id))
                .Select(c => new { c.Id, c.CallerNumber, c.CallerName, c.CalleeNumber, c.CallType }).ToListAsync(run.Ct);
            foreach (var t in rows)
            {
                run.Ct.ThrowIfCancellationRequested();
                var c = calls.FirstOrDefault(x => x.Id == t.CallRecordId);
                var text = t.Text!.Length > 6000 ? t.Text[..6000] + "\n…(cut)" : t.Text;
                var prompt = $"Call: {c?.CallType ?? "call"} from {c?.CallerNumber} {c?.CallerName} to {c?.CalleeNumber}, {t.DurationSec} s.\nTranscript:\n{text}";
                var answer = await run.AskAsync(System, prompt, 300, spread: true);
                if (answer == null) { run.Failed++; continue; }
                try
                {
                    var m = Regex.Match(answer, @"\{[\s\S]*\}");
                    var o = JsonNode.Parse(m.Success ? m.Value : answer) as JsonObject ?? throw new FormatException("no JSON");
                    var summary = o["summary"]?.GetValue<string>()?.Trim();
                    if (string.IsNullOrEmpty(summary)) throw new FormatException("no summary");
                    var tags = (o["tags"] as JsonArray)?.Select(x => x?.GetValue<string>()?.Trim().ToLowerInvariant()).Where(x => x != null && Topics.Contains(x)).Distinct().Take(4).ToList() ?? new();
                    t.Summary = summary.Length > 1000 ? summary[..1000] : summary;
                    t.Tags = tags.Count > 0 ? string.Join(",", tags) : "other";
                    t.FollowUp = o["followUp"] is JsonValue f && f.TryGetValue<bool>(out var fb) && fb;
                    var mood = o["mood"]?.GetValue<string>()?.Trim().ToLowerInvariant();
                    t.Mood = mood is "happy" or "neutral" or "frustrated" or "angry" ? mood : null;
                    t.SummaryModel = run.ModelsUsed.LastOrDefault();
                    t.SummarisedAt = DateTime.UtcNow;
                    run.Noted++;
                }
                catch (Exception ex) { run.Failed++; run.Log.LogInformation("Call summary {Id}: could not read the answer ({Msg})", t.Id, ex.Message); }
                await db.SaveChangesAsync(run.Ct);
            }
            run.Note = $"{run.Noted} calls summarised";
        }
    }
}
