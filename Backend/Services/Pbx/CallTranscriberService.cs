using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models;
using ProjectTracker.API.Models.Pbx;

namespace ProjectTracker.API.Services.Pbx
{
    /// <summary>
    /// Turns recorded calls into text with Whisper (the "whisper" container on this server — audio never leaves the
    /// building). Reads only the NAS copies (the phone system's Data Sync puts them there); never asks the UCM. Newest calls first, then back through the last 30 days. Calls under 8 seconds of talk are skipped.
    /// Working hours (weekdays 07:00–18:00) take 40 calls per 10-minute run; nights and weekends run flat out.
    /// Switch: SystemSettings Pbx.Transcribe ("off" stops it). Debs' summaries are a separate AI worker.
    /// </summary>
    public sealed class CallTranscriberService : BackgroundService
    {
        public const string Setting = "Pbx.Transcribe";
        public const string Model = "Systran/faster-whisper-small";
        private readonly IServiceScopeFactory _scopes;
        private readonly UcmClient _ucm;
        private readonly SynologyClient _nas;
        private readonly IConfiguration _config;
        private readonly ILogger<CallTranscriberService> _log;
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(15) };
        private readonly SemaphoreSlim _running = new(1, 1);

        public static DateTime? LastRunAt { get; private set; }
        public static string? LastMessage { get; private set; }
        public static bool Running { get; private set; }
        /// <summary>Seconds of audio per second of work, from the last run (how fast Whisper is going).</summary>
        public static double? Speed { get; private set; }

        public CallTranscriberService(IServiceScopeFactory scopes, UcmClient ucm, SynologyClient nas, IConfiguration config, ILogger<CallTranscriberService> log)
        { _scopes = scopes; _ucm = ucm; _nas = nas; _config = config; _log = log; }

        private string WhisperUrl => (_config["Whisper:Url"] is { Length: > 0 } u ? u : "http://whisper:8000").TrimEnd('/');

        protected override async Task ExecuteAsync(CancellationToken stop)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(3), stop); } catch (OperationCanceledException) { return; }
            while (!stop.IsCancellationRequested)
            {
                var more = false;
                try { more = await RunOnceAsync(stop); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                catch (Exception ex) { _log.LogWarning(ex, "Call transcription failed"); LastMessage = "Failed: " + ex.Message; }
                try { await Task.Delay(more && !WorkingHours() ? TimeSpan.FromSeconds(5) : TimeSpan.FromMinutes(10), stop); } catch (OperationCanceledException) { break; }
            }
        }

        private static bool WorkingHours()
        {
            var now = DateTime.UtcNow.AddHours(2);
            return now.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && now.Hour is >= 7 and < 18;
        }

        public static async Task<bool> EnabledAsync(ApplicationDbContext db, CancellationToken ct) =>
            !string.Equals((await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == Setting, ct))?.Value, "off", StringComparison.OrdinalIgnoreCase);

        /// <summary>Transcribe the next batch. True when there is more waiting.</summary>
        public async Task<bool> RunOnceAsync(CancellationToken ct)
        {
            if (!_nas.Configured) return false;
            if (!await _running.WaitAsync(0, ct)) return false;
            Running = true;
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                if (!await EnabledAsync(db, ct)) { LastMessage = "Switched off."; return false; }

                var since = DateTime.UtcNow.AddHours(2).AddDays(-30);
                var cutoff = DateTime.UtcNow.AddHours(2).AddMinutes(-3);
                var take = WorkingHours() ? 40 : 200;
                // One row per recording file: the leg with the longest talk.
                var candidates = await db.CallRecords.AsNoTracking()
                    .Where(c => c.RecordingFile != null && c.RecordingNasPath != null && c.RecordingNasPath != "-" && c.StartTime >= since && c.StartTime < cutoff && c.TalkTime >= 8
                                && !db.CallTranscripts.Any(t => t.RecordingFile == c.RecordingFile))
                    .OrderByDescending(c => c.StartTime)
                    .Select(c => new { c.Id, c.RecordingFile, c.StartTime, c.TalkTime, c.RecordingNasPath })
                    .Take(take * 3).ToListAsync(ct);
                var batch = candidates.GroupBy(c => c.RecordingFile!).Select(g => g.OrderByDescending(x => x.TalkTime).First()).Take(take).ToList();
                if (batch.Count == 0) { LastRunAt = DateTime.UtcNow; LastMessage = "Every recorded call of the last 30 days is transcribed."; return false; }

                int done = 0, failed = 0; double audio = 0, work = 0; string? lastErr = null;
                foreach (var c in batch)
                {
                    ct.ThrowIfCancellationRequested();
                    byte[]? bytes = null; string name = "call.wav";
                    if (c.RecordingNasPath is { Length: > 1 })
                    {
                        var d = await _nas.DownloadAsync(c.RecordingNasPath, ct);
                        if (d.Ok) { bytes = d.Bytes; name = Path.GetFileName(c.RecordingNasPath); }
                    }
                    if (bytes == null) { failed++; lastErr = "NAS copy could not be read"; continue; } // NAS only — never the UCM

                    var sw = Stopwatch.StartNew();
                    var (ok, text, lang, secs, err) = await TranscribeAsync(bytes, name, ct);
                    sw.Stop();
                    var row = new CallTranscript
                    {
                        RecordingFile = Clip(c.RecordingFile!, 500)!, CallRecordId = c.Id, CallStart = c.StartTime,
                        DurationSec = secs > 0 ? (int)Math.Round(secs) : c.TalkTime, TranscribeMs = (int)sw.ElapsedMilliseconds,
                    };
                    if (ok) { row.Text = text; row.Language = Clip(lang, 10); row.TranscribedAt = DateTime.UtcNow; done++; audio += secs > 0 ? secs : c.TalkTime; work += sw.Elapsed.TotalSeconds; }
                    else
                    {
                        failed++; lastErr = err;
                        if (err?.Contains("reach") == true) break; // Whisper is down: try again next run, nothing saved
                        row.Error = Clip(err, 500);
                    }
                    db.CallTranscripts.Add(row);
                    await db.SaveChangesAsync(ct);
                }
                if (work > 0) Speed = Math.Round(audio / work, 1);
                LastRunAt = DateTime.UtcNow;
                LastMessage = $"Transcribed {done} calls" + (Speed is { } sp ? $" ({sp}× real time)" : "") + (failed > 0 ? $", {failed} failed ({lastErr})" : "") + ".";
                _log.LogInformation("Call transcripts: {Message}", LastMessage);
                return batch.Count == take && failed < batch.Count;
            }
            finally { Running = false; _running.Release(); }
        }

        /// <summary>Send one recording to Whisper. Never throws.</summary>
        public async Task<(bool Ok, string? Text, string? Language, double Seconds, string? Error)> TranscribeAsync(byte[] audio, string fileName, CancellationToken ct)
        {
            try
            {
                using var form = new MultipartFormDataContent();
                var file = new ByteArrayContent(audio);
                file.Headers.ContentType = new MediaTypeHeaderValue(fileName.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? "audio/mpeg" : "audio/wav");
                form.Add(file, "file", fileName);
                form.Add(new StringContent(Model), "model");
                form.Add(new StringContent("verbose_json"), "response_format");
                form.Add(new StringContent("0"), "temperature");
                // No prompt: on quiet audio Whisper repeats a prompt back. VAD skips silence (hold music, ringing).
                form.Add(new StringContent("true"), "vad_filter");
                using var res = await _http.PostAsync(WhisperUrl + "/v1/audio/transcriptions", form, ct);
                var body = await res.Content.ReadAsStringAsync(ct);
                if (!res.IsSuccessStatusCode) return (false, null, null, 0, $"Whisper answered HTTP {(int)res.StatusCode}: {Clip(body, 200)}");
                var o = JsonNode.Parse(body) as JsonObject;
                var text = o?["text"]?.GetValue<string>()?.Trim();
                var lang = o?["language"]?.GetValue<string>();
                double secs = 0; try { secs = o?["duration"]?.GetValue<double>() ?? 0; } catch { }
                // Turn segments into lines (one per pause), easier to read than one block.
                if (o?["segments"] is JsonArray segs && segs.Count > 0)
                    text = string.Join("\n", segs.Select(s => s?["text"]?.GetValue<string>()?.Trim()).Where(s => !string.IsNullOrEmpty(s)));
                return (true, string.IsNullOrWhiteSpace(text) ? "(nothing said)" : text, lang, secs, null);
            }
            catch (HttpRequestException ex) { return (false, null, null, 0, "Could not reach Whisper: " + ex.Message); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return (false, null, null, 0, "Whisper took too long."); }
            catch (Exception ex) { return (false, null, null, 0, "Whisper: " + ex.Message); }
        }

        private static string? Clip(string? s, int max) => s == null ? null : s.Length > max ? s[..max] : s;
    }
}
