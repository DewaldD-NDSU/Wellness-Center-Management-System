using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    // A waiver is signed with a typed name; a policy is just acknowledged.
    public enum PolicyKind
    {
        Waiver,
        Policy
    }

    // Who the document applies to. A dependent's documents are signed by their primary guardian.
    public enum PolicyAudience
    {
        Adults,
        Dependents,
        Everyone
    }

    public enum PolicyDocumentStatus
    {
        Draft,
        Active,
        // Replaced by a newer published version of the same document.
        Superseded,
        // Withdrawn without a replacement.
        Retired
    }

    // One version of a waiver or policy. Published versions are never edited or deleted, so what a person
    // agreed to can always be looked up; a change is made by publishing a new version.
    public class PolicyDocument
    {
        [Key]
        public int DocumentId { get; set; }

        // The name of the document, shared by all of its versions. It matches PolicyConsent.DocumentType.
        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string DocumentType { get; set; } = string.Empty;

        [Required]
        [StringLength(30, MinimumLength = 1)]
        public string Version { get; set; } = string.Empty;

        public PolicyKind Kind { get; set; } = PolicyKind.Waiver;

        public PolicyAudience Audience { get; set; } = PolicyAudience.Adults;

        [StringLength(300)]
        public string? Summary { get; set; }

        [Required]
        [StringLength(20000)]
        public string Body { get; set; } = string.Empty;

        // When set, people without a current signature cannot register for classes or book appointments.
        public bool RequiredForParticipation { get; set; }

        // How long a signature stays valid. Null means it does not expire.
        public int? ValidMonths { get; set; }

        // Whether people who signed an earlier version must sign this one again.
        public bool RequiresReacceptance { get; set; } = true;

        // Signatures made before this moment do not count for this version (see RequiresReacceptance).
        public DateTime? ValidSignaturesFrom { get; set; }

        [StringLength(500)]
        public string? ChangeSummary { get; set; }

        public PolicyDocumentStatus Status { get; set; } = PolicyDocumentStatus.Draft;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public int CreatedById { get; set; }

        [StringLength(100)]
        public string CreatedByName { get; set; } = string.Empty;

        public DateTime? PublishedAt { get; set; }

        public int? PublishedById { get; set; }

        [StringLength(100)]
        public string? PublishedByName { get; set; }

        public DateTime? EndedAt { get; set; }

        public int? SupersededByDocumentId { get; set; }

        [StringLength(300)]
        public string? RetiredReason { get; set; }

        public bool IsSignable => Status == PolicyDocumentStatus.Active;

        public string KindName => Kind == PolicyKind.Waiver ? "Waiver" : "Policy";

        public string ActionName => Kind == PolicyKind.Waiver ? "Sign" : "Acknowledge";
    }
}
