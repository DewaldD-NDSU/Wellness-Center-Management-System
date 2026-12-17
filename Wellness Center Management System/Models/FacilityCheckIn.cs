using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    public enum CredentialType
    {
        Card,
        KeyFob,
        DigitalId,
        GuestPass,
        // A front-desk employee let the person in after checking their identity.
        StaffAssisted
    }

    // One attempt to enter the facility, granted or denied. Rows are only ever added.
    public class FacilityCheckIn
    {
        [Key]
        public int FacilityCheckInId { get; set; }

        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        public CredentialType Credential { get; set; }

        public bool Granted { get; set; }

        // The member who entered, when the credential or search matched an account.
        public int? UserId { get; set; }

        // Set when a guest day pass was used.
        public int? GuestDayPassId { get; set; }

        // The credential as shown to people reading the log. Never the full card, fob or code.
        [StringLength(60)]
        public string? CredentialHint { get; set; }

        [StringLength(300)]
        public string? DenialReason { get; set; }

        // The front-desk employee for staff-assisted entries.
        public int? StaffId { get; set; }

        // Which reader or desk recorded it.
        [StringLength(60)]
        public string Station { get; set; } = "Main entrance";
    }
}
