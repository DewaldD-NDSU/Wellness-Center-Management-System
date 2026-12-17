using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    // A window of time in which a trainer can be booked. Appointments are carved out of these windows.
    public class TrainerAvailability
    {
        [Key]
        public int AvailabilityId { get; set; }

        // The trainer's UserId (a Staff member).
        [Range(1, int.MaxValue)]
        public int TrainerId { get; set; }

        [Required]
        public DateTime StartTime { get; set; }

        [Required]
        public DateTime EndTime { get; set; }
    }
}
