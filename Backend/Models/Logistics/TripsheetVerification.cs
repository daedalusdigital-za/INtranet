using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ProjectTracker.API.Models.Logistics
{
    /// <summary>
    /// One check of a trip sheet against the Sales invoices it carries. Produced every time a trip sheet is
    /// created or edited (and on demand). Lines that disagree with Sales — product description, quantity,
    /// value, customer — are listed as findings; Claude (or the assigned model) adjudicates whether a
    /// description difference is the same product under another name or a genuinely different item.
    /// </summary>
    public class TripsheetVerification
    {
        [Key]
        public int Id { get; set; }

        public int LoadId { get; set; }

        [MaxLength(30)]
        public string LoadNumber { get; set; } = string.Empty;

        /// <summary>ok | warning | mismatch | error</summary>
        [MaxLength(20)]
        public string Status { get; set; } = "ok";

        public int LinesChecked { get; set; }
        public int LinesWithoutSales { get; set; }
        public int Mismatches { get; set; }
        public int Warnings { get; set; }

        /// <summary>Short human summary for the row / notification.</summary>
        [MaxLength(500)]
        public string? Summary { get; set; }

        /// <summary>JSON array of findings (see TripsheetVerifier.Finding).</summary>
        public string? FindingsJson { get; set; }

        /// <summary>Which model adjudicated the description/quantity differences (null = rules only).</summary>
        [MaxLength(80)]
        public string? ModelName { get; set; }

        [MaxLength(40)]
        public string Trigger { get; set; } = "save"; // save | import | manual | backfill

        public int? RequestedByUserId { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? AcknowledgedAt { get; set; }
        public int? AcknowledgedByUserId { get; set; }
        [MaxLength(500)]
        public string? AcknowledgeNote { get; set; }

        [ForeignKey(nameof(LoadId))]
        public virtual Load? Load { get; set; }
    }
}
