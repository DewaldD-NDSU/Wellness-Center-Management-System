namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IPolicyConsent
    {
        int ConsentId { get; set; }
        int MemberId { get; set; }
        string DocumentType { get; set; }
        string Version { get; set; }
        DateTime? SignedTimestamp { get; set; }
        string? DigitalSignatureToken { get; set; }

        void RecordSignature(int signedByUserId, string signatureName, string digitalSignatureToken, DateTime signedAtUtc, DateTime? expiresAt);
        bool VerifyConsent();
        PolicyConsent? GetActiveWaiver(IEnumerable<PolicyConsent> history);
    }
}
