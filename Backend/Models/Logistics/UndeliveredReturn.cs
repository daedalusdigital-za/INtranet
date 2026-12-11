using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ProjectTracker.API.Models.Logistics
{
    /// <summary>
    /// Stock that went out on a truck against an invoice, could not be delivered (traffic, customer closed) and
    /// came back. A stock controller books it back into a warehouse; each line posts a "Return" movement in the
    /// stock ledger. One return per invoice (unique on Company + InvoiceNumber), so the same goods can't be
    /// received back twice.
    /// </summary>
    [Table("UndeliveredReturns")]
    public class UndeliveredReturn
    {
        public int Id { get; set; }
        [Required, MaxLength(50)] public string InvoiceNumber { get; set; } = string.Empty;
        /// <summary>Sage company code (PMT / ACM / SBT / PHT), or "" when the invoice is only known from a tripsheet.</summary>
        [Required, MaxLength(10)] public string Company { get; set; } = string.Empty;
        [MaxLength(255)] public string? CustomerName { get; set; }
        public int WarehouseId { get; set; }
        /// <summary>The tripsheet load the goods went out on, when known.</summary>
        public int? LoadId { get; set; }
        [MaxLength(50)] public string? LoadNumber { get; set; }
        [Required, MaxLength(100)] public string Reason { get; set; } = string.Empty;
        [MaxLength(1000)] public string? Notes { get; set; }
        public int CreatedBy { get; set; }
        [MaxLength(150)] public string? CreatedByName { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public virtual ICollection<UndeliveredReturnLine> Lines { get; set; } = new List<UndeliveredReturnLine>();
    }

    [Table("UndeliveredReturnLines")]
    public class UndeliveredReturnLine
    {
        public int Id { get; set; }
        public int UndeliveredReturnId { get; set; }
        public int CommodityId { get; set; }
        [MaxLength(100)] public string? ProductCode { get; set; }
        [MaxLength(500)] public string? ProductDescription { get; set; }
        [Column(TypeName = "decimal(18,4)")] public decimal InvoicedQuantity { get; set; }
        [Column(TypeName = "decimal(18,4)")] public decimal ReturnedQuantity { get; set; }
        /// <summary>The "Return" ledger movement this line posted.</summary>
        public int? MovementId { get; set; }
        [ForeignKey(nameof(UndeliveredReturnId))] public virtual UndeliveredReturn Return { get; set; } = null!;
    }
}
