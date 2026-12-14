using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class ProgramSession : IProgramSession
    {
        [Key]
        public int SessionId { get; set; }

        [Range(1, int.MaxValue)]
        public int ServiceId { get; set; }

        [Range(1, int.MaxValue)]
        public int InstructorId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string RoomLocation { get; set; } = string.Empty;

        [Required]
        public DateTime StartTime { get; set; }

        [Required]
        public DateTime EndTime { get; set; }

        [Range(1, 1000)]
        public int MaxCapacity { get; set; }

        [Range(0, 1000)]
        public int ReservedCount { get; set; }

        public void CreateSession()
        {
        }

        public void UpdateSchedule(DateTime startTime, DateTime endTime, string roomLocation)
        {
            StartTime = startTime;
            EndTime = endTime;
            RoomLocation = roomLocation;
        }

        public bool CheckCapacity()
        {
            return ReservedCount < MaxCapacity;
        }

        public void GetRoster()
        {
        }
    }
}
