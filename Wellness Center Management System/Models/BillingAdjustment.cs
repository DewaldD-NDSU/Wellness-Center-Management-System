using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Wellness_Center_Management_System.Models
{
    // A request to refund or adjust a charge. Rows are never edited or deleted after a decision, so the table is the audit log.
    public class BillingAdjustment
    {
        [Key]
        public int AdjustmentId { get; set; }

        [Range(1, int.MaxValue)]
        public int TransactionId { get; set; }

        // The member the charge belongs to, kept here so the log still reads clearly on its own.
        [Range(1, int.MaxValue)]
        public int MemberId { get; set; }

        [Required]
        public AdjustmentType Type { get; set; }

        [Range(typeof(decimal), "0.01", "10000000")]
        [Column(TypeName = "decimal(18, 2)")]
        public decimal Amount { get; set; }

        [Required]
        [StringLength(500, MinimumLength = 5)]
        public string Reason { get; set; } = string.Empty;

        [Required]
        public AdjustmentStatus Status { get; set; } = AdjustmentStatus.Pending;

        public int RequestedById { get; set; }

        // Name and role are copied at the time of the request so the log stays accurate if the person changes later.
        [Required]
        [StringLength(100)]
        public string RequestedByName { get; set; } = string.Empty;

        [Required]
        [StringLength(50)]
        public string RequestedByRole { get; set; } = string.Empty;

        public DateTime RequestedAt { get; set; } = DateTime.UtcNow;

        public int? DecidedById { get; set; }

        [StringLength(100)]
        public string? DecidedByName { get; set; }

        public DateTime? DecidedAt { get; set; }

        [StringLength(500)]
        public string? DecisionNote { get; set; }

        // The gateway's reference for an approved refund.
        [StringLength(100)]
        public string? GatewayReference { get; set; }

        [Timestamp]
        public byte[]? RowVersion { get; set; }
    }

    public enum AdjustmentType
    {
        // Money returned to the member's card for a paid charge.
        Refund,
        // Reduces an unpaid charge.
        Credit,
        // Increases an unpaid charge.
        Fee
    }

    public enum AdjustmentStatus
    {
        Pending,
        Approved,
        Rejected
    }
}
