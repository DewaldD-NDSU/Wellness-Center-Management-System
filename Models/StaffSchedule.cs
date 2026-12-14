using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class StaffSchedule : IStaffSchedule
    {
        [Key]
        public int ScheduleId { get; set; }

        [Range(1, int.MaxValue)]
        public int StaffId { get; set; }

        [Required]
        public DateTime ShiftStart { get; set; }

        [Required]
        public DateTime ShiftEnd { get; set; }

        [Required]
        [StringLength(50, MinimumLength = 2)]
        public string AssignedRole { get; set; } = string.Empty;

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string LocationZone { get; set; } = string.Empty;

        public void AssignShift()
        {
        }

        public void UpdateAvailability()
        {
        }

        public void VerifyCertifications()
        {
        }

        public void DetectConflicts()
        {
        }
    }
}
