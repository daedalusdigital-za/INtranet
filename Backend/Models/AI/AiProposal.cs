using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ProjectTracker.API.Models.AI
{
    /// <summary>
    /// Work an AI worker did or prepared (Services/AI/AiWorkers.cs). "Prepared" items wait in the Welly inbox for a person
    /// with the module to approve (the action then runs as that person) or reject; "done" items record what Welly did itself.
    /// One row per worker + item (e.g. auto.pod_reader + pod:123), so a rejected item is not proposed again.
    /// </summary>
    [Table("AiProposals")]
    public class AiProposal
    {
        public int Id { get; set; }
        [Required, MaxLength(80)] public string AutomationKey { get; set; } = string.Empty;
        [Required, MaxLength(160)] public string ItemKey { get; set; } = string.Empty;
        [Required, MaxLength(300)] public string Title { get; set; } = string.Empty;
        [MaxLength(1000)] public string? Summary { get; set; }
        /// <summary>Longer text: draft email, stop list, issues found.</summary>
        public string? Detail { get; set; }
        /// <summary>none | pod.link | invoice.set_address | invoice.mark_delivered | brief</summary>
        [Required, MaxLength(60)] public string ActionType { get; set; } = "none";
        public string? ActionJson { get; set; }
        /// <summary>JSON array of {label, value, url}.</summary>
        public string? EvidenceJson { get; set; }
        public double Confidence { get; set; } = 1;
        /// <summary>pending | approved | rejected | done (Welly did it) | noted (nothing to do) | failed | expired</summary>
        [Required, MaxLength(20)] public string Status { get; set; } = AiProposalStatus.Pending;
        /// <summary>Module a person needs to see and decide it (sidebar keys: finance, logistics, stock_management…).</summary>
        [Required, MaxLength(40)] public string Module { get; set; } = "admin";
        [MaxLength(80)] public string? Department { get; set; }
        /// <summary>Only this person (briefs), else everyone with the module.</summary>
        public int? AssignedUserId { get; set; }
        [MaxLength(80)] public string? ModelName { get; set; }
        /// <summary>In-app link to where the work lives.</summary>
        [MaxLength(300)] public string? Route { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? DecidedAt { get; set; }
        public int? DecidedByUserId { get; set; }
        [MaxLength(150)] public string? DecidedByName { get; set; }
        [MaxLength(1000)] public string? ResultMessage { get; set; }
    }

    public static class AiProposalStatus
    {
        public const string Pending = "pending";
        public const string Approved = "approved";
        public const string Rejected = "rejected";
        public const string Done = "done";
        public const string Noted = "noted";
        public const string Failed = "failed";
        public const string Expired = "expired";
        public static bool IsOpen(string s) => s == Pending;
    }
}
