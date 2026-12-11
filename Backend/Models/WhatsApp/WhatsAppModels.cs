using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ProjectTracker.API.Models.WhatsApp
{
    /// <summary>One customer's chat with the shared WhatsApp Business number.</summary>
    [Table("WhatsAppConversations")]
    public class WhatsAppConversation
    {
        [Key] public int Id { get; set; }
        /// <summary>Customer number as Meta sends it (digits, e.g. 27821234567).</summary>
        [Required, MaxLength(30)] public string CustomerNumber { get; set; } = "";
        [MaxLength(200)] public string? CustomerName { get; set; }
        public int? ClientId { get; set; }
        /// <summary>Null = in the Unassigned pool.</summary>
        public int? AssignedUserId { get; set; }
        public DateTime? LastMessageAt { get; set; }
        /// <summary>Last message from the customer (opens Meta's 24-hour reply window).</summary>
        public DateTime? LastInboundAt { get; set; }
        [MaxLength(300)] public string? LastPreview { get; set; }
        public int UnreadCount { get; set; }
        [MaxLength(10)] public string Status { get; set; } = "open";
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("WhatsAppMessages")]
    public class WhatsAppMessage
    {
        [Key] public long Id { get; set; }
        public int ConversationId { get; set; }
        /// <summary>in / out.</summary>
        [MaxLength(3)] public string Direction { get; set; } = "in";
        [MaxLength(200)] public string? WaMessageId { get; set; }
        /// <summary>text, image, document, audio, video, template, other.</summary>
        [MaxLength(20)] public string Type { get; set; } = "text";
        public string? Body { get; set; }
        [MaxLength(200)] public string? MediaId { get; set; }
        [MaxLength(100)] public string? MediaMime { get; set; }
        [MaxLength(255)] public string? MediaFileName { get; set; }
        public byte[]? MediaData { get; set; }
        /// <summary>received, sent, delivered, read, failed.</summary>
        [MaxLength(20)] public string Status { get; set; } = "received";
        [MaxLength(500)] public string? Error { get; set; }
        public int? SentByUserId { get; set; }
        [MaxLength(200)] public string? SentByName { get; set; }
        public DateTime At { get; set; } = DateTime.UtcNow;
    }
}
