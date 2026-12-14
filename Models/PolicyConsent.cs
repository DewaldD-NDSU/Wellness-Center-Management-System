using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class PolicyConsent : IPolicyConsent
    {
        [Key]
        public int ConsentId { get; set; }

        [Range(1, int.MaxValue)]
        public int MemberId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string DocumentType { get; set; } = string.Empty;

        [Required]
        [StringLength(30, MinimumLength = 1)]
        public string Version { get; set; } = string.Empty;

        public DateTime? SignedTimestamp { get; set; }

        [StringLength(500)]
        public string? DigitalSignatureToken { get; set; }

        public void RecordSignature(string digitalSignatureToken)
        {
        }

        public void VerifyConsent()
        {
        }

        public void GetActiveWaiver()
        {
        }
    }
}
