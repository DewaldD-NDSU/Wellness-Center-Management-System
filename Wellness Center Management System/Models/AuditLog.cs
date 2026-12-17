using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    public enum AuditCategory
    {
        Security,
        Permissions,
        Account,
        Financial,
        Membership,
        Policy,
        Settings,
        Facility,
        Maintenance,
        System
    }

    public enum AuditSeverity
    {
        Info,
        Warning,
        Critical
    }

    // One line of the audit trail. Rows are only ever added: the context refuses to update or delete them, and each row carries
    // a hash of the row before it, so a removed or edited row shows up when the chain is verified.
    public class AuditLog
    {
        [Key]
        public long AuditId { get; set; }

        // UTC, like every other stored time.
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        public AuditCategory Category { get; set; }

        public AuditSeverity Severity { get; set; }

        // A short machine-friendly name such as "LoginFailed" or "RoleChanged".
        [Required]
        [StringLength(60)]
        public string Action { get; set; } = string.Empty;

        // False for refused or failed attempts (a bad login, an access denial).
        public bool Succeeded { get; set; } = true;

        public int? ActorId { get; set; }

        [StringLength(100)]
        public string ActorName { get; set; } = "System";

        [StringLength(50)]
        public string? ActorRole { get; set; }

        [StringLength(60)]
        public string? TargetType { get; set; }

        [StringLength(100)]
        public string? TargetId { get; set; }

        [Required]
        [StringLength(500)]
        public string Summary { get; set; } = string.Empty;

        // What changed (old and new values). Secrets are never written here.
        public string? Details { get; set; }

        [StringLength(45)]
        public string? IpAddress { get; set; }

        [StringLength(64)]
        public string? PreviousHash { get; set; }

        [StringLength(64)]
        public string Hash { get; set; } = string.Empty;
    }
}
