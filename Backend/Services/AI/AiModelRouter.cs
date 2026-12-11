using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTracker.API.Data;
using ProjectTracker.API.Models.AI;
using ProjectTracker.API.Services.Integrations;

namespace ProjectTracker.API.Services.AI
{
    /// <summary>Built-in kinds of AI work an admin can point at a model. Flows add "flow:{id}" rows dynamically.</summary>
    public sealed record AiTaskInfo(string Key, string Title, string Description, string Group, string DefaultRole, bool Overnightable = true);

    public static class AiTaskCatalog
    {
        public const string Chat = "chat";
        public const string FlowAnalyze = "flow.ai_analyze";
        public const string Extract = "documents.extract";
        public const string AdHoc = "adhoc";
        public const string OpsLog = "logistics.ops_log";
        public const string PackReview = "finance.pack_review";
        public const string BankRecon = "finance.bank_recon_notes";
        public const string KbRefresh = "welly.kb_refresh";
        public const string DailyDigest = "company.daily_digest";
        public const string ShadowAnalysis = "welly.shadow_analysis";
        public const string ArchiveOwners = "archives.link_owners";
        public const string TripsheetVerify = "logistics.tripsheet_verify";

        public static readonly AiTaskInfo[] BuiltIn = new AiTaskInfo[]
        {
            new(Chat, "Welly chat", "Live conversations in the Welly panel. Needs a fast model — never put this on a CPU-only box.", "Welly", "chat", Overnightable: false),
            new(FlowAnalyze, "Flow step: Welly analyses (default)", "Every ai_analyze step in a flow that has not been pinned to its own model.", "Flows", "worker"),
            new(Extract, "Document reading (OCR → fields)", "Pulling supplier, amount, dates and account numbers out of invoices, statements and recons.", "Finance", "extract", Overnightable: false),
            new(AdHoc, "Ad-hoc jobs from Welly / widgets", "\"Welly, tonight summarise…\" requests and the Queue-a-task widget.", "Welly", "worker"),
            new(OpsLog, "Nightly ops log", "Yesterday's incidents, failed deliveries, POD exceptions and breakdowns written up as a log per region.", "Logistics", "worker"),
            new(PackReview, "Creditor pack pre-review", "Reads each open payment pack's documents and drafts the notes approvers should eyeball.", "Finance", "worker"),
            new(BankRecon, "Bank reconciliation notes", "Explains unmatched bank-statement lines and suggests the likely invoice or supplier.", "Finance", "worker"),
            new(KbRefresh, "Knowledge base & Cortex refresh", "Re-summarises what changed today so Welly's answers and the company map stay current.", "Welly", "worker"),
            new(DailyDigest, "Department morning digest", "A short digest per department of what happened yesterday and what is due today — drafted for a manager to approve.", "Company", "worker"),
            new(ArchiveOwners, "Overseer: link email archives to owners", "Second opinion on NAS email archives whose owner the rules could not settle. Gets header metadata only (addresses, names, folder names); never auto-confirms. Started from Admin › Email archive owners.", "Admin", "worker"),
            new(ShadowAnalysis, "Shadow: Analyse recordings", "The Analyse button on Welly › Shadow: reads recorded screen sessions and decides which are repeatable workflows. Best on Claude; falls back to the next model if it fails.", "Welly", "extract", Overnightable: false),
            new(TripsheetVerify, "Trip sheet check against Sales", "Every time a trip sheet is saved or imported, each line is compared with the Sales invoice (product, quantity, value, customer). Differences the rules can't settle are put to this model: same product under another name, or the wrong item? Best on Claude.", "Logistics", "extract", Overnightable: false),
        }.Concat(AiInsightCatalog.TaskInfos()).Concat(AiWorkerList.TaskInfos()).ToArray(); // AI insights: flows + Home widgets, see AiInsights.cs

        public static bool IsFlowKey(string key) => key.StartsWith("flow:", StringComparison.OrdinalIgnoreCase);
    }

    public sealed class AiCompletion
    {
        public string Text { get; init; } = string.Empty;
        public int? PromptTokens { get; init; }
        public int? CompletionTokens { get; init; }
        public int DurationMs { get; init; }
        public AiModel Model { get; init; } = null!;
    }

    public sealed class AiProbeResult
    {
        public bool Ok { get; init; }
        public string Message { get; init; } = string.Empty;
        public int? LatencyMs { get; init; }
        public double? TokensPerSecond { get; init; }
        public string[] AvailableModels { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// Picks the model for a piece of work and talks to it. All OpenAI-compatible servers (Ollama, llama-server,
    /// LM Studio, vLLM) go through one HTTP path; Claude goes through <see cref="IClaudeAIService"/>.
    /// </summary>
    public interface IAiModelRouter
    {
        /// <summary>Resolve the model assigned to a task key (then its fallback, then any enabled worker). Null = nothing usable.</summary>
        Task<AiModel?> ResolveAsync(string taskKey, bool requireAvailableNow = false, CancellationToken ct = default);
        Task<AiModel?> GetAsync(int id, CancellationToken ct = default);
        Task<List<AiModel>> ModelsAsync(bool enabledOnly = true, CancellationToken ct = default);
        Task<AiCompletion> CompleteAsync(AiModel model, string systemPrompt, string userPrompt, int? maxTokens = null, float temperature = 0.3f, CancellationToken ct = default);
        /// <summary>Convenience: resolve + complete; throws when no model is usable.</summary>
        Task<AiCompletion> CompleteAsync(string taskKey, string systemPrompt, string userPrompt, CancellationToken ct = default);
        /// <summary>Like <see cref="CompleteAsync(string,string,string,CancellationToken)"/> but if the assigned model fails, retries on the task's fallback (then any other enabled model with the role).</summary>
        Task<AiCompletion> CompleteWithFallbackAsync(string taskKey, string systemPrompt, string userPrompt, CancellationToken ct = default);
        /// <summary>Text + page images (scans). Claude via its vision API; Ollama / OpenAI-compatible servers via image_url parts (needs a vision model, e.g. qwen2.5vl).</summary>
        Task<AiCompletion> CompleteVisionAsync(AiModel model, string systemPrompt, string userPrompt, IReadOnlyList<(byte[] Data, string MediaType)> images, int? maxTokens = null, CancellationToken ct = default);
        Task<AiProbeResult> ProbeAsync(AiModel model, bool fullRoundTrip, CancellationToken ct = default);
        /// <summary>Is the model allowed to run right now (enabled + inside its time window)?</summary>
        bool InWindow(AiModel model, DateTime? nowLocal = null);
        /// <summary>Seed the built-in rows (server Gemma, Claude) from configuration if the table is empty.</summary>
        Task EnsureBuiltInsAsync(CancellationToken ct = default);
        static JsonObject? ExtractJsonObject(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var start = raw.IndexOf('{'); var end = raw.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            try { return JsonNode.Parse(raw.Substring(start, end - start + 1)) as JsonObject; }
            catch { return null; }
        }
    }

    public sealed class AiModelRouter : IAiModelRouter
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly IHttpClientFactory _http;
        private readonly IConfiguration _cfg;
        private readonly ILogger<AiModelRouter> _log;
        private static readonly TimeZoneInfo Sast = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "South Africa Standard Time" : "Africa/Johannesburg");
        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

        public AiModelRouter(IServiceScopeFactory scopes, IHttpClientFactory http, IConfiguration cfg, ILogger<AiModelRouter> log)
        { _scopes = scopes; _http = http; _cfg = cfg; _log = log; }

        public static DateTime NowSast() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Sast);

        public bool InWindow(AiModel m, DateTime? nowLocal = null)
        {
            if (!m.IsEnabled) return false;
            if (string.IsNullOrWhiteSpace(m.Window)) return true;
            if (!TryParseWindow(m.Window, out var from, out var to)) return true;
            var t = (nowLocal ?? NowSast()).TimeOfDay;
            return from <= to ? t >= from && t < to : t >= from || t < to; // crosses midnight
        }

        public static bool TryParseWindow(string? w, out TimeSpan from, out TimeSpan to)
        {
            from = to = default;
            if (string.IsNullOrWhiteSpace(w)) return false;
            var parts = w.Split('-', 2, StringSplitOptions.TrimEntries);
            return parts.Length == 2 && TimeSpan.TryParse(parts[0], out from) && TimeSpan.TryParse(parts[1], out to);
        }

        public async Task<AiModel?> GetAsync(int id, CancellationToken ct = default)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            return await db.AiModels.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);
        }

        public async Task<List<AiModel>> ModelsAsync(bool enabledOnly = true, CancellationToken ct = default)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var q = db.AiModels.AsNoTracking();
            if (enabledOnly) q = q.Where(m => m.IsEnabled);
            return await q.OrderBy(m => m.Name).ToListAsync(ct);
        }

        public async Task<AiModel?> ResolveAsync(string taskKey, bool requireAvailableNow = false, CancellationToken ct = default)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var a = await db.AiTaskAssignments.AsNoTracking().Include(x => x.Model).Include(x => x.FallbackModel)
                .FirstOrDefaultAsync(x => x.TaskKey == taskKey && x.IsEnabled, ct);
            // Flow-specific key falls back to the generic flow step assignment
            if (a == null && AiTaskCatalog.IsFlowKey(taskKey))
                a = await db.AiTaskAssignments.AsNoTracking().Include(x => x.Model).Include(x => x.FallbackModel)
                    .FirstOrDefaultAsync(x => x.TaskKey == AiTaskCatalog.FlowAnalyze && x.IsEnabled, ct);

            bool Usable(AiModel? m) => m != null && m.IsEnabled && (!requireAvailableNow || InWindow(m));
            if (Usable(a?.Model)) return a!.Model;
            if (Usable(a?.FallbackModel)) return a!.FallbackModel;

            // Nothing assigned: any enabled model tagged for the job, built-ins first (they're on the server / Claude).
            var role = AiTaskCatalog.BuiltIn.FirstOrDefault(t => t.Key == taskKey)?.DefaultRole ?? "worker";
            var candidates = await db.AiModels.AsNoTracking().Where(m => m.IsEnabled).OrderByDescending(m => m.IsBuiltIn).ThenBy(m => m.Name).ToListAsync(ct);
            return candidates.FirstOrDefault(m => m.Roles.Contains(role, StringComparison.OrdinalIgnoreCase) && (!requireAvailableNow || InWindow(m)))
                ?? candidates.FirstOrDefault(m => !requireAvailableNow || InWindow(m));
        }

        public async Task<AiCompletion> CompleteAsync(string taskKey, string systemPrompt, string userPrompt, CancellationToken ct = default)
        {
            var m = await ResolveAsync(taskKey, requireAvailableNow: false, ct) ?? throw new InvalidOperationException("No AI model is configured for this task. Add one under Admin settings → AI models.");
            return await CompleteAsync(m, systemPrompt, userPrompt, null, 0.3f, ct);
        }

        public async Task<AiCompletion> CompleteWithFallbackAsync(string taskKey, string systemPrompt, string userPrompt, CancellationToken ct = default)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var a = await db.AiTaskAssignments.AsNoTracking().Include(x => x.Model).Include(x => x.FallbackModel).FirstOrDefaultAsync(x => x.TaskKey == taskKey && x.IsEnabled, ct);
            var role = AiTaskCatalog.BuiltIn.FirstOrDefault(t => t.Key == taskKey)?.DefaultRole ?? "worker";
            var others = await db.AiModels.AsNoTracking().Where(m => m.IsEnabled && m.Roles.Contains(role)).OrderByDescending(m => m.IsBuiltIn).ThenBy(m => m.Name).ToListAsync(ct);
            var chain = new List<AiModel>();
            if (a?.Model is { IsEnabled: true } p) chain.Add(p);
            if (a?.FallbackModel is { IsEnabled: true } f && chain.All(x => x.Id != f.Id)) chain.Add(f);
            foreach (var o in others) if (chain.All(x => x.Id != o.Id)) chain.Add(o);
            if (chain.Count == 0) throw new InvalidOperationException("No AI model is configured for this task. Add one under Admin settings → AI models & tasks.");

            Exception? last = null;
            foreach (var m in chain)
            {
                ct.ThrowIfCancellationRequested();
                try { return await CompleteAsync(m, systemPrompt, userPrompt, null, 0.3f, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { last = ex; _log.LogWarning(ex, "{Task}: {Model} failed, trying the next model", taskKey, m.Name); }
            }
            throw new InvalidOperationException($"Every model failed for {taskKey}. Last error: {(last?.InnerException ?? last)?.Message}", last);
        }

        public async Task<AiCompletion> CompleteAsync(AiModel m, string systemPrompt, string userPrompt, int? maxTokens = null, float temperature = 0.3f, CancellationToken ct = default)
        {
            var sw = Stopwatch.StartNew();
            if (m.Provider == AiProviders.Claude)
            {
                using var scope = _scopes.CreateScope();
                var claude = scope.ServiceProvider.GetRequiredService<IClaudeAIService>();
                var text = await claude.AnalyzeDocumentAsync(systemPrompt, userPrompt, ct);
                return new AiCompletion { Text = text, DurationMs = (int)sw.ElapsedMilliseconds, Model = m };
            }

            var client = MakeClient(m);
            var body = new
            {
                model = m.ModelId,
                messages = new object[] { new { role = "system", content = systemPrompt }, new { role = "user", content = userPrompt } },
                max_tokens = maxTokens ?? m.MaxOutputTokens,
                temperature,
                stream = false
            };
            using var res = await client.PostAsync("/v1/chat/completions", new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json"), ct);
            var raw = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{m.Name} answered {(int)res.StatusCode}: {Truncate(raw, 300)}");
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var content = root.TryGetProperty("choices", out var ch) && ch.GetArrayLength() > 0 && ch[0].TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
            int? pt = null, ctk = null;
            if (root.TryGetProperty("usage", out var u))
            {
                if (u.TryGetProperty("prompt_tokens", out var p)) pt = p.GetInt32();
                if (u.TryGetProperty("completion_tokens", out var q)) ctk = q.GetInt32();
            }
            return new AiCompletion { Text = StripThinking(content), PromptTokens = pt, CompletionTokens = ctk, DurationMs = (int)sw.ElapsedMilliseconds, Model = m };
        }

        public async Task<AiCompletion> CompleteVisionAsync(AiModel m, string systemPrompt, string userPrompt, IReadOnlyList<(byte[] Data, string MediaType)> images, int? maxTokens = null, CancellationToken ct = default)
        {
            var sw = Stopwatch.StartNew();
            if (m.Provider == AiProviders.Claude)
            {
                using var scope = _scopes.CreateScope();
                var claude = scope.ServiceProvider.GetRequiredService<IClaudeAIService>();
                var text = await claude.AnalyzeImagesAsync(systemPrompt, userPrompt, images, ct);
                return new AiCompletion { Text = text, DurationMs = (int)sw.ElapsedMilliseconds, Model = m };
            }
            var parts = new List<object> { new { type = "text", text = userPrompt } };
            foreach (var (data, mediaType) in images)
                parts.Add(new { type = "image_url", image_url = new { url = $"data:{mediaType};base64,{Convert.ToBase64String(data)}" } });
            var body = new
            {
                model = m.ModelId,
                messages = new object[] { new { role = "system", content = systemPrompt }, new { role = "user", content = parts } },
                max_tokens = maxTokens ?? m.MaxOutputTokens,
                temperature = 0.1f,
                stream = false
            };
            var client = MakeClient(m);
            using var res = await client.PostAsync("/v1/chat/completions", new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json"), ct);
            var raw = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{m.Name} answered {(int)res.StatusCode}: {Truncate(raw, 300)}");
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var content = root.TryGetProperty("choices", out var ch) && ch.GetArrayLength() > 0 && ch[0].TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
            int? pt = null, ctk = null;
            if (root.TryGetProperty("usage", out var u))
            {
                if (u.TryGetProperty("prompt_tokens", out var p)) pt = p.GetInt32();
                if (u.TryGetProperty("completion_tokens", out var q)) ctk = q.GetInt32();
            }
            return new AiCompletion { Text = StripThinking(content), PromptTokens = pt, CompletionTokens = ctk, DurationMs = (int)sw.ElapsedMilliseconds, Model = m };
        }

        public async Task<AiProbeResult> ProbeAsync(AiModel m, bool fullRoundTrip, CancellationToken ct = default)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (m.Provider == AiProviders.Claude)
                {
                    using var scope = _scopes.CreateScope();
                    var claude = scope.ServiceProvider.GetRequiredService<IClaudeAIService>();
                    var ok = await claude.IsAvailableAsync();
                    return new AiProbeResult { Ok = ok, Message = ok ? "Claude reachable." : "Claude rejected the request — check the API key under Integrations.", LatencyMs = (int)sw.ElapsedMilliseconds };
                }
                var client = MakeClient(m, TimeSpan.FromSeconds(fullRoundTrip ? Math.Min(m.TimeoutSeconds, 180) : 10));
                using var res = await client.GetAsync("/v1/models", ct);
                if (!res.IsSuccessStatusCode) return new AiProbeResult { Ok = false, Message = $"Server answered {(int)res.StatusCode} on /v1/models.", LatencyMs = (int)sw.ElapsedMilliseconds };
                var models = new List<string>();
                try
                {
                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("data", out var data))
                        foreach (var e in data.EnumerateArray()) if (e.TryGetProperty("id", out var id)) models.Add(id.GetString() ?? "");
                }
                catch { /* non-standard list; fine */ }
                var latency = (int)sw.ElapsedMilliseconds;
                var known = models.Count == 0 || models.Any(x => string.Equals(x, m.ModelId, StringComparison.OrdinalIgnoreCase) || x.StartsWith(m.ModelId, StringComparison.OrdinalIgnoreCase));
                if (!known) return new AiProbeResult { Ok = false, Message = $"Reachable, but the server does not list \"{m.ModelId}\". It has: {string.Join(", ", models.Take(6))}.", LatencyMs = latency, AvailableModels = models.ToArray() };
                if (!fullRoundTrip) return new AiProbeResult { Ok = true, Message = $"Reachable in {latency} ms; model listed.", LatencyMs = latency, AvailableModels = models.ToArray() };

                var gen = Stopwatch.StartNew();
                var c = await CompleteAsync(m, "You are a terse assistant.", "Reply with exactly: OK " + DateTime.UtcNow.Ticks % 1000, 64, 0f, ct);
                gen.Stop();
                var tps = c.CompletionTokens is > 0 ? Math.Round(c.CompletionTokens.Value / Math.Max(0.001, gen.Elapsed.TotalSeconds), 1) : (double?)null;
                var okText = c.Text.Contains("OK", StringComparison.OrdinalIgnoreCase);
                return new AiProbeResult { Ok = okText, Message = okText ? $"Generated a reply in {gen.ElapsedMilliseconds / 1000.0:0.0}s{(tps != null ? $" (~{tps} tok/s)" : "")}." : $"Model answered but not as expected: \"{Truncate(c.Text, 80)}\".", LatencyMs = latency, TokensPerSecond = tps, AvailableModels = models.ToArray() };
            }
            catch (TaskCanceledException) { return new AiProbeResult { Ok = false, Message = "Timed out — is the PC on, is the model loaded, is port open on its firewall?", LatencyMs = (int)sw.ElapsedMilliseconds }; }
            catch (HttpRequestException ex) { return new AiProbeResult { Ok = false, Message = $"Cannot connect: {ex.Message}", LatencyMs = (int)sw.ElapsedMilliseconds }; }
            catch (Exception ex) { return new AiProbeResult { Ok = false, Message = ex.Message, LatencyMs = (int)sw.ElapsedMilliseconds }; }
        }

        public async Task EnsureBuiltInsAsync(CancellationToken ct = default)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            if (await db.AiModels.AnyAsync(m => m.IsBuiltIn, ct))
            {
                // Assignments added after the first seed: Shadow analysis prefers Claude, falls back to the server model.
                if (!await db.AiTaskAssignments.AnyAsync(x => x.TaskKey == AiTaskCatalog.ShadowAnalysis, ct))
                {
                    var c = await db.AiModels.FirstOrDefaultAsync(m => m.IsBuiltIn && m.Provider == AiProviders.Claude, ct);
                    var l = await db.AiModels.FirstOrDefaultAsync(m => m.IsBuiltIn && m.Provider != AiProviders.Claude, ct);
                    if (c != null || l != null)
                    {
                        db.AiTaskAssignments.Add(new AiTaskAssignment { TaskKey = AiTaskCatalog.ShadowAnalysis, ModelId = (c ?? l)!.Id, FallbackModelId = c != null ? l?.Id : null, UpdatedBy = "system" });
                        await db.SaveChangesAsync(ct);
                    }
                }
                return;
            }
            var now = DateTime.UtcNow;
            var local = new AiModel
            {
                Name = "Server model (Gemma)", Provider = AiProviders.LlamaServer, IsBuiltIn = true,
                BaseUrl = _cfg["LocalLlm:BaseUrl"] ?? "http://host.docker.internal:8090", ModelId = _cfg["LocalLlm:Model"] ?? "gemma-4-27b-it",
                ApiKeyEncrypted = string.IsNullOrWhiteSpace(_cfg["LocalLlm:ApiKey"]) ? null : SecretProtector.Protect(_cfg["LocalLlm:ApiKey"]!),
                Roles = "chat,worker,extract", ContextTokens = 8192, MaxOutputTokens = 2048, TimeoutSeconds = 300,
                IsEnabled = _cfg.GetValue("LocalLlm:Enabled", true), Notes = "The llama-server on the intranet host. Seeded from LocalLlm:* config.", CreatedAt = now, UpdatedAt = now, UpdatedBy = "system"
            };
            var claude = new AiModel
            {
                Name = "Claude (Anthropic)", Provider = AiProviders.Claude, IsBuiltIn = true, BaseUrl = "", ModelId = _cfg["Claude:Model"] ?? "claude-sonnet-5-5",
                Roles = "chat,extract,worker", ContextTokens = 100000, MaxOutputTokens = 4096, TimeoutSeconds = 180,
                IsEnabled = _cfg.GetValue("Claude:Enabled", false), Notes = "Uses the Claude API key under Integrations. Paid per token — keep it off bulk overnight work.", CreatedAt = now, UpdatedAt = now, UpdatedBy = "system"
            };
            db.AiModels.AddRange(local, claude);
            await db.SaveChangesAsync(ct);
            // Sensible defaults: chat + extract on Claude when it is on, everything else on the server model.
            db.AiTaskAssignments.AddRange(
                new AiTaskAssignment { TaskKey = AiTaskCatalog.Chat, ModelId = claude.IsEnabled ? claude.Id : local.Id, FallbackModelId = local.Id, UpdatedBy = "system" },
                new AiTaskAssignment { TaskKey = AiTaskCatalog.Extract, ModelId = claude.IsEnabled ? claude.Id : local.Id, FallbackModelId = local.Id, UpdatedBy = "system" },
                new AiTaskAssignment { TaskKey = AiTaskCatalog.FlowAnalyze, ModelId = local.Id, FallbackModelId = claude.IsEnabled ? claude.Id : null, UpdatedBy = "system" },
                new AiTaskAssignment { TaskKey = AiTaskCatalog.AdHoc, ModelId = local.Id, UpdatedBy = "system" },
                new AiTaskAssignment { TaskKey = AiTaskCatalog.ShadowAnalysis, ModelId = claude.Id, FallbackModelId = local.Id, UpdatedBy = "system" });
            await db.SaveChangesAsync(ct);
        }

        private HttpClient MakeClient(AiModel m, TimeSpan? timeout = null)
        {
            var c = _http.CreateClient("ai-model");
            c.BaseAddress = new Uri(m.BaseUrl.TrimEnd('/') + "/");
            c.Timeout = timeout ?? TimeSpan.FromSeconds(Math.Max(30, m.TimeoutSeconds));
            if (!string.IsNullOrWhiteSpace(m.ApiKeyEncrypted))
            {
                var key = SecretProtector.Unprotect(m.ApiKeyEncrypted);
                if (!string.IsNullOrWhiteSpace(key)) c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
            }
            return c;
        }

        /// <summary>Qwen/DeepSeek style models may wrap reasoning in &lt;think&gt; tags — drop it.</summary>
        private static string StripThinking(string s)
        {
            if (string.IsNullOrEmpty(s) || !s.Contains("<think>")) return s;
            var i = s.IndexOf("<think>", StringComparison.Ordinal); var j = s.IndexOf("</think>", StringComparison.Ordinal);
            return j > i ? (s[..i] + s[(j + 8)..]).Trim() : s;
        }

        private static string Truncate(string? s, int n) => string.IsNullOrEmpty(s) ? "" : s.Length <= n ? s : s[..n] + "…";
    }
}
