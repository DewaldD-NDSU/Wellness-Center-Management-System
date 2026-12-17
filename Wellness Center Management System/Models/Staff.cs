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

        // Shown on the trainer pages. Specialties is a comma-separated list.
        [StringLength(500)]
        public string? Bio { get; set; }

        [StringLength(200)]
        public string? Specialties { get; set; }

        // Personal trainers can be booked for appointments; matches the same "Trainer" check Home.razor uses.
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public bool IsTrainer => Role.Contains("Trainer", StringComparison.OrdinalIgnoreCase);

        public void UpdateCertification(string? certification) => Certification = certification;

        public void UpdateRole(string role) => Role = role;

        public void DeactivateStaff() => Status = StaffStatus.Inactive;

        public override void DeactivateAccount() => DeactivateStaff();
    }

    public enum StaffStatus
    {
        Active,
        Inactive,
        OnLeave
    }
}
