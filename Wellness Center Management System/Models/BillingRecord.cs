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

        // A positive amount adds a fee and a negative one is a credit. A credit that clears the whole charge waives it.
        public void ApplyAdjustment(decimal amount)
        {
            AdjustedAmount += amount;
            if (amount < 0 && NetAmount <= 0)
            {
                PaymentStatus = BillingPaymentStatus.Waived;
            }
        }

        // Adds an approved refund; refunding the whole charge moves it to Refunded.
        public void RefundTransaction(decimal amount)
        {
            RefundedAmount += amount;
            if (RefundedAmount >= NetAmount)
            {
                PaymentStatus = BillingPaymentStatus.Refunded;
            }
        }

        // Records the gateway's answer. A new result clears any earlier failure alert; a decline raises a fresh one.
        public void ProcessPayment(bool success, string? gatewayReference, string? failureReason)
        {
            AlertAcknowledgedAt = null;
            AlertAcknowledgedByStaffId = null;

            if (success)
            {
                PaymentStatus = BillingPaymentStatus.Paid;
                PaymentToken = gatewayReference ?? PaymentToken;
                FailureReason = null;
                GenerateReceipt();
            }
            else
            {
                PaymentStatus = BillingPaymentStatus.Failed;
                FailureReason = failureReason;
            }
        }

        public void GenerateReceipt() => ReceiptUrl = $"/receipts/{TransactionId}";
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
