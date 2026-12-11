using System.ComponentModel.DataAnnotations;

namespace ProjectTracker.API.Models.Archives
{
    public static class ArchiveLinkStatus
    {
        /// <summary>Overseer is sure (strong address and name agreement). Visible to the user straight away.</summary>
        public const string AutoMatched = "auto_matched";
        /// <summary>Overseer has a guess (or none) that an admin must check. Not visible to the user.</summary>
        public const string NeedsReview = "needs_review";
        /// <summary>An admin confirmed or reassigned the owner. Overseer never changes it again.</summary>
        public const string Confirmed = "confirmed";
        /// <summary>An admin said this archive belongs to nobody on the intranet. Overseer never changes it again.</summary>
        public const string Rejected = "rejected";
        /// <summary>The archive could not be opened or read.</summary>
        public const string Unreadable = "unreadable";

        public static readonly string[] All = { AutoMatched, NeedsReview, Confirmed, Rejected, Unreadable };
        /// <summary>Statuses whose owner can open the archive from My archives.</summary>
        public static readonly string[] Visible = { AutoMatched, Confirmed };
        /// <summary>Statuses a person set; a rescan must leave them alone.</summary>
        public static bool IsHumanDecision(string s) => s == Confirmed || s == Rejected;
    }

    /// <summary>
    /// One PST archive on the NAS and the intranet user it belongs to. Overseer (the AI worker) fills the
    /// evidence and its guess; an admin confirms, reassigns or unlinks. Users see their visible links on
    /// the Email Archive page. Evidence holds header metadata only (addresses, display names, folder
    /// names, counts) and never message bodies or passwords.
    /// </summary>
    public class EmailArchiveLink
    {
        public int Id { get; set; }
        /// <summary>Path relative to Archives:Path, forward slashes ("ACCESS MEDICAL/keith@access archive.pst").</summary>
        [Required, MaxLength(450)] public string RelativePath { get; set; } = string.Empty;
        [MaxLength(260)] public string FileName { get; set; } = string.Empty;
        /// <summary>Top-level folder on the NAS, usually the company.</summary>
        [MaxLength(120)] public string? Company { get; set; }
        public long SizeBytes { get; set; }
        public DateTime? FileModifiedAt { get; set; }

        [MaxLength(200)] public string? DetectedOwnerName { get; set; }
        [MaxLength(200)] public string? DetectedOwnerEmail { get; set; }

        public int? UserId { get; set; }
        public User? User { get; set; }

        /// <summary>0..1, how sure the match is.</summary>
        public double Confidence { get; set; }
        [Required, MaxLength(20)] public string Status { get; set; } = ArchiveLinkStatus.NeedsReview;
        /// <summary>One line on why, for the review screen.</summary>
        [MaxLength(500)] public string? Reason { get; set; }
        /// <summary>JSON: file-name hint, store/top folder names, top senders in Sent Items, top receivers in Inbox, candidates.</summary>
        public string? EvidenceJson { get; set; }
        /// <summary>What Overseer's model said when asked (JSON), if it was asked.</summary>
        public string? AiOpinionJson { get; set; }
        [MaxLength(500)] public string? Error { get; set; }

        public DateTime? ScannedAt { get; set; }
        [MaxLength(80)] public string? ScannedBy { get; set; }
        public DateTime? ReviewedAt { get; set; }
        [MaxLength(120)] public string? ReviewedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Append-only log of every decision on an archive link: Overseer's and people's.</summary>
    public class EmailArchiveLinkEvent
    {
        public long Id { get; set; }
        public int LinkId { get; set; }
        public DateTime At { get; set; } = DateTime.UtcNow;
        /// <summary>"Overseer" or the admin's name.</summary>
        [MaxLength(120)] public string Actor { get; set; } = "Overseer";
        /// <summary>scanned | auto_matched | needs_review | unreadable | ai_opinion | confirmed | reassigned | rejected | unlinked</summary>
        [MaxLength(40)] public string Action { get; set; } = string.Empty;
        [MaxLength(1000)] public string? Detail { get; set; }
        public int? FromUserId { get; set; }
        public int? ToUserId { get; set; }
        public double? Confidence { get; set; }
    }
}
