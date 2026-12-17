using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class TrainerAppointment : ITrainerAppointment
    {
        [Key]
        public int AppointmentId { get; set; }

        [Range(1, int.MaxValue)]
        public int MemberId { get; set; }

        [Range(1, int.MaxValue)]
        public int TrainerId { get; set; }

        [Required]
        public DateTime DateTime { get; set; }

        [Range(1, 1440)]
        public int DurationMinutes { get; set; }

        [Required]
        [StringLength(50, MinimumLength = 2)]
        public string SessionType { get; set; } = string.Empty;

        [Required]
        public TrainerAppointmentStatus Status { get; set; } = TrainerAppointmentStatus.Scheduled;

        public void ScheduleAppointment(int memberId, int trainerId, DateTime dateTime, int durationMinutes, string sessionType)
        {
            MemberId = memberId;
            TrainerId = trainerId;
            DateTime = dateTime;
            DurationMinutes = durationMinutes;
            SessionType = sessionType;
            Status = TrainerAppointmentStatus.Scheduled;
        }

        public void Reschedule(DateTime dateTime, int durationMinutes)
        {
            DateTime = dateTime;
            DurationMinutes = durationMinutes;
        }

        public void CancelAppointment() => Status = TrainerAppointmentStatus.Cancelled;

        public void CompleteSession() => Status = TrainerAppointmentStatus.Completed;
    }

    public enum TrainerAppointmentStatus
    {
        Scheduled,
        Cancelled,
        Completed
    }
}
