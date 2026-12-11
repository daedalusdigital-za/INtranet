using System.ComponentModel.DataAnnotations;

namespace ProjectTracker.API.Models.Pbx
{
    /// <summary>
    /// A supervisor listening to (or whispering to) an agent's live call for training, with the coaching notes
    /// taken. Started from Settings → Phone system; the agent sees a "supervisor listening" light while it runs.
    /// </summary>
    /// <summary>Who played which call recording, and when (POPIA: recordings are personal information).</summary>
    public class PbxRecordingPlay
    {
        public int Id { get; set; }
        public long CallRecordId { get; set; }
        public int UserId { get; set; }
        [MaxLength(200)] public string? UserName { get; set; }
        /// <summary>play | download</summary>
        [MaxLength(10)] public string Kind { get; set; } = "play";
        public DateTime At { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// What was said on a recorded call (Whisper, on this server) and Debs' summary of it. One row per recording file.
    /// </summary>
    public class CallTranscript
    {
        public int Id { get; set; }
        [MaxLength(500)] public string RecordingFile { get; set; } = "";
        public long CallRecordId { get; set; }
        public DateTime CallStart { get; set; }
        [MaxLength(10)] public string? Language { get; set; }
        public string? Text { get; set; }
        public int DurationSec { get; set; }
        public DateTime? TranscribedAt { get; set; }
        public int TranscribeMs { get; set; }
        [MaxLength(1000)] public string? Summary { get; set; }
        /// <summary>Comma-separated: order, delivery, payment, complaint, quote, stock, returns, internal, personal, other.</summary>
        [MaxLength(300)] public string? Tags { get; set; }
        public bool FollowUp { get; set; }
        [MaxLength(20)] public string? Mood { get; set; }
        [MaxLength(100)] public string? SummaryModel { get; set; }
        public DateTime? SummarisedAt { get; set; }
        [MaxLength(500)] public string? Error { get; set; }
    }

    public class PbxCoachingSession
    {
        public int Id { get; set; }
        [MaxLength(10)] public string AgentExtension { get; set; } = "";
        [MaxLength(200)] public string? AgentName { get; set; }
        /// <summary>listen | whisper</summary>
        [MaxLength(10)] public string Mode { get; set; } = "listen";
        public int SupervisorUserId { get; set; }
        [MaxLength(200)] public string? SupervisorName { get; set; }
        /// <summary>The extension or browser phone the supervisor listened on.</summary>
        [MaxLength(10)] public string? SupervisorExtension { get; set; }
        /// <summary>The other party of the agent's call when it started (number), and the UCM call id if known.</summary>
        [MaxLength(50)] public string? OtherParty { get; set; }
        [MaxLength(100)] public string? CallId { get; set; }
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime? EndedAt { get; set; }
        public string? Notes { get; set; }
    }
}
