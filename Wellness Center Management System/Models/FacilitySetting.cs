using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    // One configurable rule, stored as text and read through FacilityRules. The list of rules and their limits lives in SettingCatalog.
    public class FacilitySetting
    {
        [Key]
        [StringLength(80)]
        public string Key { get; set; } = string.Empty;

        [Required]
        [StringLength(500)]
        public string Value { get; set; } = string.Empty;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public int? UpdatedById { get; set; }

        [StringLength(100)]
        public string? UpdatedByName { get; set; }
    }

    // A weekly opening time. AmenityId is null for the facility as a whole.
    public class OperatingHours
    {
        [Key]
        public int OperatingHoursId { get; set; }

        public int? AmenityId { get; set; }

        public DayOfWeek Day { get; set; }

        public bool IsClosed { get; set; }

        public TimeSpan OpensAt { get; set; }

        public TimeSpan ClosesAt { get; set; }
    }

    // A date the facility, or one amenity, is closed (a holiday, a repair day).
    public class FacilityClosure
    {
        [Key]
        public int ClosureId { get; set; }

        [DataType(DataType.Date)]
        public DateTime Date { get; set; }

        [Required]
        [StringLength(200)]
        public string Reason { get; set; } = string.Empty;

        public int? AmenityId { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [StringLength(100)]
        public string? CreatedByName { get; set; }
    }

    // A part of the facility with its own schedule and entry rules (the pool, the sauna, the courts).
    public class Amenity
    {
        [Key]
        public int AmenityId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string Name { get; set; } = string.Empty;

        [StringLength(500)]
        public string? Description { get; set; }

        // Turned off while it is out of use; nobody can enter it.
        public bool IsActive { get; set; } = true;

        // Follows the facility's weekly hours unless it has its own.
        public bool UsesFacilityHours { get; set; } = true;

        [Range(0, 120)]
        public int MinAge { get; set; }

        // Minimum MembershipPlan.TierLevel; 0 means any plan.
        [Range(0, 100)]
        public int MinTier { get; set; }

        public bool RequiresActiveMembership { get; set; } = true;

        public bool GuestsAllowed { get; set; } = true;

        // Needs every required waiver to be current.
        public bool RequiresWaiver { get; set; } = true;

        [Range(0, 100000)]
        public int Capacity { get; set; }
    }
}
