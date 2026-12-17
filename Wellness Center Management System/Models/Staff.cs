using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    public class Staff : User
    {
        [StringLength(100)]
        public string? Certification { get; set; }

        // Free text. Home.razor counts "active trainers" by matching "Trainer" or "Instructor" in this value.
        [Required]
        [StringLength(50, MinimumLength = 2)]
        public string Role { get; set; } = string.Empty;

        [Required]
        public StaffStatus Status { get; set; } = StaffStatus.Active;

        public void UpdateCertification(string certification) => Certification = certification;


        public void UpdateRole(string role) => Role = role;

        public void DeactivateStaff() => Status = StaffStatus.Inactive;

    }

    public enum StaffStatus
    {
        Active,
        Inactive,
        OnLeave
    }
}
