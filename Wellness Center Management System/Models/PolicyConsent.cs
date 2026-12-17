using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class PolicyConsent : IPolicyConsent
    {
        [Key]
        public int ConsentId { get; set; }

        // For a dependent, this is the dependent's id; the signature token records which guardian consented.
        [Range(1, int.MaxValue)]
        public int MemberId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string DocumentType { get; set; } = string.Empty;

        [Required]
        [StringLength(30, MinimumLength = 1)]
        public string Version { get; set; } = string.Empty;

        // A consent only counts as signed once this is set (see RecordSignature).
        public DateTime? SignedTimestamp { get; set; }

        [StringLength(500)]
        public string? DigitalSignatureToken { get; set; }

        // The document version that was signed. Null on consents recorded before documents were managed.
        public int? PolicyDocumentId { get; set; }

        // Who actually signed: the member, or the guardian signing for a dependent.
        public int? SignedByUserId { get; set; }

        // The name typed as the signature.
        [StringLength(100)]
        public string? SignatureName { get; set; }

        // When this signature stops counting. Null means it does not expire.
        public DateTime? ExpiresAt { get; set; }

        public void RecordSignature(string digitalSignatureToken)
        {
            DigitalSignatureToken = digitalSignatureToken;
            SignedTimestamp = DateTime.UtcNow;
        }

        public void VerifyConsent()
        {
            if (SignedTimestamp != null && !string.IsNullOrEmpty(DigitalSignatureToken))
            {
                // Logic to verify the digital signature and ensure the consent is valid.
            }

            else
            {
                throw new InvalidOperationException("Consent has not been signed or verified.");
            }


        }

        public void GetActiveWaiver()
        {
            // Logic to retrieve the most recent active waiver for the member, if applicable.
        }
    }
}
