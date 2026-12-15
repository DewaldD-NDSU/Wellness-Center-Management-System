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
        Refunded
    }
}
