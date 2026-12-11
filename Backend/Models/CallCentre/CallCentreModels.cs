using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ProjectTracker.API.Models.CallCentre
{
    /// <summary>A call-centre agent (a user) with the companies they sell for, their province patch and monthly target.</summary>
    [Table("CallCentreAgents")]
    public class CallCentreAgent
    {
        [Key] public int Id { get; set; }
        public int UserId { get; set; }
        /// <summary>Comma-separated company codes (PMT,ACM,PHT,SBT,LIA).</summary>
        [MaxLength(100)] public string? Companies { get; set; }
        /// <summary>Comma-separated provinces (optional patch).</summary>
        [MaxLength(300)] public string? Provinces { get; set; }
        [Column(TypeName = "decimal(18,2)")] public decimal MonthlyTarget { get; set; }
        public bool IsSupervisor { get; set; }
        public bool IsActive { get; set; } = true;
        /// <summary>The agent's salesperson number in the ERP export, for cross-checking only.</summary>
        [MaxLength(50)] public string? ErpRepCode { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }

        [ForeignKey(nameof(UserId))] public virtual User? User { get; set; }
    }

    public static class ClientStatuses
    {
        public const string Lead = "Lead", Contacted = "Contacted", Interested = "Interested", Customer = "Customer",
            NotInterested = "NotInterested", DoNotCall = "DoNotCall";
        public static readonly string[] All = { Lead, Contacted, Interested, Customer, NotInterested, DoNotCall };
    }

    /// <summary>A private lead or customer owned by one agent.</summary>
    [Table("CallCentreClients")]
    public class CallCentreClient
    {
        [Key] public int Id { get; set; }
        [Required, MaxLength(200)] public string Name { get; set; } = "";
        [MaxLength(150)] public string? ContactPerson { get; set; }
        [MaxLength(50)] public string? Phone { get; set; }
        [MaxLength(50)] public string? Mobile { get; set; }
        [MaxLength(200)] public string? Email { get; set; }
        [MaxLength(50)] public string? WhatsApp { get; set; }
        [MaxLength(30)] public string? PhoneKey { get; set; }
        [MaxLength(30)] public string? MobileKey { get; set; }
        [MaxLength(30)] public string? WhatsAppKey { get; set; }
        [MaxLength(50)] public string? Province { get; set; }
        [MaxLength(100)] public string? Town { get; set; }
        /// <summary>Group company selling to this client (PMT, ACM, PHT, SBT, LIA).</summary>
        [MaxLength(10)] public string? Company { get; set; }
        /// <summary>Pharmacy, GP practice, Clinic, Private hospital, Other.</summary>
        [MaxLength(50)] public string? Type { get; set; }
        public int OwnerUserId { get; set; }
        [MaxLength(20)] public string Status { get; set; } = ClientStatuses.Lead;
        /// <summary>ColdCall, Referral, InboundCall, WhatsApp, Import.</summary>
        [MaxLength(20)] public string? Source { get; set; }
        public string? Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }
        public DateTime? LastContactAt { get; set; }

        public virtual ICollection<CallCentreClientCode> Codes { get; set; } = new List<CallCentreClientCode>();
    }

    public static class CodeStatuses
    {
        public const string Linked = "Linked", Pending = "Pending", Rejected = "Rejected";
    }

    /// <summary>An ERP customer code (per company) linked to a client. (Company, ErpCode) is unique unless Rejected.</summary>
    [Table("CallCentreClientCodes")]
    public class CallCentreClientCode
    {
        [Key] public int Id { get; set; }
        public int ClientId { get; set; }
        [Required, MaxLength(10)] public string Company { get; set; } = "";
        [Required, MaxLength(50)] public string ErpCode { get; set; } = "";
        [MaxLength(10)] public string Status { get; set; } = CodeStatuses.Linked;
        /// <summary>Sales on or after this date credit the owner. Null while Pending.</summary>
        public DateTime? CreditFrom { get; set; }
        public int RequestedByUserId { get; set; }
        public int? ApprovedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(ClientId))] public virtual CallCentreClient? Client { get; set; }
    }

    /// <summary>Who owned a client when (To exclusive; null = current owner).</summary>
    [Table("CallCentreClientOwnerships")]
    public class CallCentreClientOwnership
    {
        [Key] public int Id { get; set; }
        public int ClientId { get; set; }
        public int AgentUserId { get; set; }
        public DateTime From { get; set; }
        public DateTime? To { get; set; }
    }

    [Table("CallCentreFollowUps")]
    public class CallCentreFollowUp
    {
        [Key] public int Id { get; set; }
        public int? ClientId { get; set; }
        public int AgentUserId { get; set; }
        public DateTime DueAt { get; set; }
        [MaxLength(1000)] public string? Note { get; set; }
        public bool Done { get; set; }
        public DateTime? DoneAt { get; set; }
        /// <summary>"manual" or "call" (created from an AI call summary).</summary>
        [MaxLength(10)] public string Source { get; set; } = "manual";
        public long? CallRecordId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>Timeline entries the module records itself (calls, invoices and WhatsApp are joined live).</summary>
    [Table("CallCentreActivities")]
    public class CallCentreActivity
    {
        [Key] public int Id { get; set; }
        public int ClientId { get; set; }
        public int? UserId { get; set; }
        [MaxLength(200)] public string? UserName { get; set; }
        /// <summary>note, status, created, reassigned, code, email.</summary>
        [MaxLength(20)] public string Kind { get; set; } = "note";
        public string? Text { get; set; }
        public DateTime At { get; set; } = DateTime.UtcNow;
    }

    [Table("CatalogueItemImages")]
    public class CatalogueItemImage
    {
        [Key] public int Id { get; set; }
        [Required, MaxLength(50)] public string ItemCode { get; set; } = "";
        /// <summary>Blank = all companies.</summary>
        [MaxLength(10)] public string? Company { get; set; }
        public byte[] Data { get; set; } = Array.Empty<byte>();
        [MaxLength(50)] public string ContentType { get; set; } = "image/jpeg";
        public bool IsMain { get; set; }
        public int UploadedByUserId { get; set; }
        public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("CatalogueItemNotes")]
    public class CatalogueItemNote
    {
        [Key] public int Id { get; set; }
        [Required, MaxLength(50)] public string ItemCode { get; set; } = "";
        [MaxLength(2000)] public string? Note { get; set; }
        public int? UpdatedByUserId { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("TrainingItems")]
    public class TrainingItem
    {
        [Key] public int Id { get; set; }
        [Required, MaxLength(200)] public string Title { get; set; } = "";
        /// <summary>Product, Process, System, Sales skills.</summary>
        [MaxLength(50)] public string? Category { get; set; }
        [MaxLength(10)] public string? Company { get; set; }
        /// <summary>file, link, video.</summary>
        [MaxLength(10)] public string Kind { get; set; } = "link";
        [MaxLength(1000)] public string? Url { get; set; }
        [MaxLength(500)] public string? FilePath { get; set; }
        [MaxLength(200)] public string? FileName { get; set; }
        public string? Description { get; set; }
        public bool Required { get; set; }
        public int CreatedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("TrainingCompletions")]
    public class TrainingCompletion
    {
        [Key] public int Id { get; set; }
        public int TrainingItemId { get; set; }
        public int UserId { get; set; }
        public DateTime CompletedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("KbArticles")]
    public class KbArticle
    {
        [Key] public int Id { get; set; }
        [Required, MaxLength(200)] public string Title { get; set; } = "";
        /// <summary>Script, Objection, Product FAQ, Process.</summary>
        [MaxLength(50)] public string? Category { get; set; }
        [MaxLength(10)] public string? Company { get; set; }
        public string Body { get; set; } = "";
        [MaxLength(300)] public string? Tags { get; set; }
        public int? KnowledgeBaseDocumentId { get; set; }
        public int? UpdatedByUserId { get; set; }
        [MaxLength(200)] public string? UpdatedByName { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("EmailSentDailies")]
    public class EmailSentDaily
    {
        [Key] public int Id { get; set; }
        public int UserId { get; set; }
        public DateTime Day { get; set; }
        public int Sent { get; set; }
        public DateTime CountedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("CallCentreSettings")]
    public class CallCentreSetting
    {
        [Key, MaxLength(100)] public string Key { get; set; } = "";
        [MaxLength(2000)] public string? Value { get; set; }
    }
}
