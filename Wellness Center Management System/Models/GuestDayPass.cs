
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Wellness_Center_Management_System.Models
{
    public class GuestDayPass
    {
        [Key]
        public int GuestDayPassId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string GuestName { get; set; } = string.Empty;

        [Required]
        [EmailAddress]
        [StringLength(254)]
        public string Email { get; set; } = string.Empty;

        [Phone]
        [StringLength(20)]
        public string? Phone { get; set; }

        [Required]
        [DataType(DataType.Date)]
        public DateTime VisitDate { get; set; }

        [Required]
        [StringLength(50)]
        public string PassCode { get; set; } =
            Guid.NewGuid().ToString("N");

        public GuestDayPassStatus PassStatus { get; set; } =
            GuestDayPassStatus.Pending;

        // Waiver information
        public bool WaiverSigned { get; set; }

        [StringLength(100)]
        public string? WaiverDocumentType { get; set; }

        [StringLength(30)]
        public string? WaiverVersion { get; set; }

        public DateTime? WaiverSignedTimestamp { get; set; }

        [StringLength(500)]
        public string? DigitalSignatureToken { get; set; }

        // Payment information
        [Range(typeof(decimal), "0", "1000000")]
        [Column(TypeName = "decimal(18, 2)")]
        public decimal Amount { get; set; }

        public BillingPaymentStatus PaymentStatus { get; set; } =
            BillingPaymentStatus.Pending;

        public void RecordWaiverSignature(string signatureToken)
        {
            if (string.IsNullOrWhiteSpace(signatureToken))
                throw new ArgumentException("A signature token is required.");

            DigitalSignatureToken = signatureToken;
            WaiverSigned = true;
            WaiverSignedTimestamp = DateTime.UtcNow;
        }

        public void ActivatePass()
        {
            if (!WaiverSigned)
                throw new InvalidOperationException(
                    "The guest must sign the waiver.");

            if (PaymentStatus != BillingPaymentStatus.Paid)
                throw new InvalidOperationException(
                    "Payment must be completed before activating the pass.");

            PassStatus = GuestDayPassStatus.Active;
        }
    }

    public enum GuestDayPassStatus
    {
        Pending,
        Active,
        Expired,
        Cancelled
    }
}
