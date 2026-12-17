using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class BillingRecord : IBillingRecord
    {
        [Key]
        public int TransactionId { get; set; }

        [Range(1, int.MaxValue)]
        public int MemberId { get; set; }

        [Range(typeof(decimal), "0.01", "10000000")]
        [Column(TypeName = "decimal(18, 2)")]
        public decimal Amount { get; set; }

        [Required]
        [StringLength(3, MinimumLength = 3)]
        [RegularExpression("^[A-Z]{3}$")]
        public string Currency { get; set; } = "USD";

        [Required]
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        [Required]
        [StringLength(200)]
        public string PaymentToken { get; set; } = string.Empty;

        [Required]
        public BillingPaymentStatus PaymentStatus { get; set; } = BillingPaymentStatus.Pending;

        [Url]
        [StringLength(2048)]
        public string? ReceiptUrl { get; set; }

        public BillingChargeType ChargeType { get; set; } = BillingChargeType.Membership;

        [StringLength(200)]
        public string? Description { get; set; }

        // Set for a program fee, so the same registration is never charged twice.
        public int? ReservationId { get; set; }

        // Set when this charge is the fee for a guest day pass.
        public int? GuestDayPassId { get; set; }

        // Set when this charge was produced by a recurring billing schedule.
        public int? BillingScheduleId { get; set; }

        // The staff member who took the payment at the desk; null for payments taken by the system or a member.
        public int? RecordedByStaffId { get; set; }

        // Only the card brand and last four digits are ever kept. The full number, expiry and security code are never stored.
        [StringLength(20)]
        public string? CardBrand { get; set; }

        [StringLength(4)]
        public string? CardLast4 { get; set; }

        [StringLength(200)]
        public string? FailureReason { get; set; }

        // Approved refunds so far. A full refund also moves the status to Refunded.
        [Column(TypeName = "decimal(18, 2)")]
        public decimal RefundedAmount { get; set; }

        // Approved credits (negative) and fees (positive) applied to an unpaid charge.
        [Column(TypeName = "decimal(18, 2)")]
        public decimal AdjustedAmount { get; set; }

        // A failed payment raises an alert until a staff member acknowledges it.
        public DateTime? AlertAcknowledgedAt { get; set; }

        public int? AlertAcknowledgedByStaffId { get; set; }

        // Guards against two people changing the same charge (for example two refunds) at the same time.
        [Timestamp]
        public byte[]? RowVersion { get; set; }

        // The charge after approved credits and fees.
        [NotMapped]
        public decimal NetAmount => Amount + AdjustedAmount;

        [NotMapped]
        public bool IsOutstanding => PaymentStatus is BillingPaymentStatus.Pending or BillingPaymentStatus.Failed;

        // What is still owed on an unpaid charge.
        [NotMapped]
        public decimal AmountDue => IsOutstanding ? Math.Max(0m, NetAmount) : 0m;

        // What can still be refunded on a paid charge.
        [NotMapped]
        public decimal RefundableAmount =>
            PaymentStatus == BillingPaymentStatus.Paid ? Math.Max(0m, NetAmount - RefundedAmount) : 0m;

        public void ApplyAdjustment(decimal amount) => Amount += amount;

        public void RefundTransaction()
        {
            //Apply logic to process the refund and update the PaymentStatus accordingly.
        }

        public void ProcessPayment()
        {
            //Apply logic to process the payment and update the PaymentStatus accordingly.
        }

        public void GenerateReceipt()
        {
            //Apply logic to generate a receipt and set the ReceiptUrl property.
        }
    }

    public enum BillingPaymentStatus
    {
        Pending,
        Paid,
        Failed,
        Refunded,
        // Appended last so stored values don't change: an unpaid charge cleared in full by an approved credit.
        Waived
    }

    public enum BillingChargeType
    {
        Membership,
        Program,
        // Appended last so stored values don't change.
        GuestPass
    }
}
