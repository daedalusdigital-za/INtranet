using System.ComponentModel.DataAnnotations;

namespace ProjectTracker.API.Models.AI
{
    /// <summary>
    /// A named language model the intranet can talk to. Every model is an OpenAI-compatible chat endpoint
    /// (Ollama, llama-server, LM Studio, vLLM) or Anthropic Claude. Admins add them under
    /// Admin settings → AI models; tasks are then assigned to a model by name.
    /// </summary>
    public class AiModel
    {
        public int Id { get; set; }
        /// <summary>Friendly name shown everywhere ("Qwen Night Worker"). Welly signs its work with it.</summary>
        [Required, MaxLength(80)] public string Name { get; set; } = string.Empty;
        /// <summary>ollama | llama-server | openai | claude</summary>
        [Required, MaxLength(20)] public string Provider { get; set; } = AiProviders.Ollama;
        /// <summary>http://192.168.10.60:11434 — empty for Claude (uses Claude:ApiKey).</summary>
        [MaxLength(300)] public string BaseUrl { get; set; } = string.Empty;
        /// <summary>Model id as the server reports it: qwen2.5:14b-instruct-q4_K_M, claude-sonnet-5-5…</summary>
        [Required, MaxLength(120)] public string ModelId { get; set; } = string.Empty;
        /// <summary>Bearer token for servers started with --api-key (encrypted at rest).</summary>
        [MaxLength(500)] public string? ApiKeyEncrypted { get; set; }
        /// <summary>Comma-separated roles this model is suited for: worker,chat,extract</summary>
        [MaxLength(80)] public string Roles { get; set; } = "worker";
        /// <summary>Local time window the model may be used by the job runner, "00:00-06:00". Empty = any time.</summary>
        [MaxLength(20)] public string? Window { get; set; }
        public int MaxParallel { get; set; } = 1;
        public int ContextTokens { get; set; } = 8192;
        public int MaxOutputTokens { get; set; } = 2048;
        /// <summary>Per-request timeout in seconds (CPU boxes need 10+ minutes for long reports).</summary>
        public int TimeoutSeconds { get; set; } = 600;
        public bool IsEnabled { get; set; } = true;
        /// <summary>Built-in rows (server Gemma, Claude) are seeded from config and cannot be deleted.</summary>
        public bool IsBuiltIn { get; set; }
        [MaxLength(500)] public string? Notes { get; set; }

        // Last probe
        public DateTime? LastCheckedAt { get; set; }
        public bool? LastCheckOk { get; set; }
        [MaxLength(300)] public string? LastCheckMessage { get; set; }
        public int? LastLatencyMs { get; set; }
        public double? LastTokensPerSecond { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        [MaxLength(120)] public string? UpdatedBy { get; set; }
    }

    public static class AiProviders
    {
        public const string Ollama = "ollama";
        public const string LlamaServer = "llama-server";
        public const string OpenAI = "openai";
        public const string Claude = "claude";
        public static readonly string[] All = { Ollama, LlamaServer, OpenAI, Claude };
    }

    /// <summary>
    /// Which model does which kind of work. TaskKey is either a built-in key from <c>AiTaskCatalog</c>
    /// ("flow.ai_analyze", "chat", "finance.pack_review"…) or "flow:{flowDefinitionId}" for a specific flow.
    /// </summary>
    public class AiTaskAssignment
    {
        public int Id { get; set; }
        [Required, MaxLength(80)] public string TaskKey { get; set; } = string.Empty;
        public int? ModelId { get; set; }
        public AiModel? Model { get; set; }
        public int? FallbackModelId { get; set; }
        public AiModel? FallbackModel { get; set; }
        /// <summary>Queue the work for the model's window instead of running it immediately.</summary>
        public bool RunOvernight { get; set; }
        public bool IsEnabled { get; set; } = true;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        [MaxLength(120)] public string? UpdatedBy { get; set; }
    }

    /// <summary>
    /// One unit of background AI work. Anything (a flow step, a widget, Welly chat, a trigger) can enqueue a job;
    /// the <c>AiJobRunner</c> picks it up when the assigned model is allowed to run and stores the answer.
    /// </summary>
    public class AiJob
    {
        public int Id { get; set; }
        [Required, MaxLength(80)] public string TaskKey { get; set; } = string.Empty;
        [Required, MaxLength(200)] public string Title { get; set; } = string.Empty;
        /// <summary>queued | running | done | failed | cancelled</summary>
        [Required, MaxLength(20)] public string Status { get; set; } = AiJobStatus.Queued;
        /// <summary>now | overnight — overnight waits for the model's window.</summary>
        [MaxLength(20)] public string When { get; set; } = "overnight";
        public int Priority { get; set; } = 5;

        /// <summary>Instructions for the model (already rendered — no templating at run time).</summary>
        public string Prompt { get; set; } = string.Empty;
        /// <summary>Optional system prompt override.</summary>
        public string? SystemPrompt { get; set; }
        /// <summary>JSON blob of the data the model should look at (kept so the result can be audited).</summary>
        public string? InputJson { get; set; }
        /// <summary>JSON array of {key, description} fields when a structured answer is wanted.</summary>
        public string? FieldsJson { get; set; }

        /// <summary>Pinned model (null = resolve via the task assignment at run time).</summary>
        public int? ModelId { get; set; }
        public AiModel? Model { get; set; }
        /// <summary>Model that actually produced the result.</summary>
        public int? RanOnModelId { get; set; }
        [MaxLength(80)] public string? RanOnModelName { get; set; }

        public string? ResultText { get; set; }
        /// <summary>Parsed JSON object when FieldsJson was given.</summary>
        public string? ResultJson { get; set; }
        [MaxLength(300)] public string? Summary { get; set; }
        [MaxLength(1000)] public string? Error { get; set; }
        public int Attempts { get; set; }
        public int? PromptTokens { get; set; }
        public int? CompletionTokens { get; set; }
        public int? DurationMs { get; set; }

        // Where it came from / where the answer should go
        [MaxLength(40)] public string Source { get; set; } = "api"; // flow | widget | chat | trigger | api | schedule
        public int? FlowRunId { get; set; }
        [MaxLength(60)] public string? FlowStepId { get; set; }
        [MaxLength(60)] public string? EntityType { get; set; }
        [MaxLength(120)] public string? EntityKey { get; set; }
        /// <summary>Department this finding belongs to (filters the Overnight findings widget).</summary>
        [MaxLength(80)] public string? Department { get; set; }
        public int? RequestedByUserId { get; set; }
        [MaxLength(120)] public string? RequestedByName { get; set; }
        /// <summary>Notify this user (and the requester) when the job finishes.</summary>
        public int? NotifyUserId { get; set; }
        /// <summary>Flow event raised when done (default ai.job.completed).</summary>
        [MaxLength(60)] public string? CompletionEvent { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? NotBefore { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
        public bool Acknowledged { get; set; }
    }

    public static class AiJobStatus
    {
        public const string Queued = "queued";
        public const string Running = "running";
        public const string Done = "done";
        public const string Failed = "failed";
        public const string Cancelled = "cancelled";
    }
}
