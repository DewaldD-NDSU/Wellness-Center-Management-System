using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    // A qualification held by a staff member. Dates are calendar dates; a certification with no expiry never lapses.
    public class StaffCertification
    {
        [Key]
        public int CertificationId { get; set; }

        [Range(1, int.MaxValue)]
        public int StaffId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string Name { get; set; } = string.Empty;

        public DateTime? IssuedOn { get; set; }

        public DateTime? ExpiresOn { get; set; }

        public bool IsExpiredOn(DateTime day) => ExpiresOn is DateTime expires && expires.Date < day.Date;
    }

    // A qualification a shift role needs. A staff member satisfies it when one of their current certifications contains this text.
    public class RoleRequirement
    {
        [Key]
        public int RequirementId { get; set; }

        [Required]
        [StringLength(50, MinimumLength = 2)]
        public string Role { get; set; } = string.Empty;

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string Certification { get; set; } = string.Empty;
    }
}
