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

        // Stamps the signature: who signed, the name typed, the fingerprint of what was signed, and when it lapses.
        public void RecordSignature(int signedByUserId, string signatureName, string digitalSignatureToken, DateTime signedAtUtc, DateTime? expiresAt)
        {
            SignedByUserId = signedByUserId;
            SignatureName = signatureName;
            DigitalSignatureToken = digitalSignatureToken;
            SignedTimestamp = signedAtUtc;
            ExpiresAt = expiresAt;
        }

        // A consent only counts once it has been signed; a record without a timestamp is a blank, not a consent.
        public bool VerifyConsent() => SignedTimestamp is not null;

        // Treats this consent as the question "which signature is currently on file for this person and document type?"
        // and returns the newest verified one from the given history, or null when none was ever signed.
        public PolicyConsent? GetActiveWaiver(IEnumerable<PolicyConsent> history) =>
            history
                .Where(c => c.MemberId == MemberId
                    && string.Equals(c.DocumentType, DocumentType, StringComparison.OrdinalIgnoreCase)
                    && c.VerifyConsent())
                .OrderByDescending(c => c.SignedTimestamp)
                .ThenByDescending(c => c.ConsentId)
                .FirstOrDefault();
    }
}
