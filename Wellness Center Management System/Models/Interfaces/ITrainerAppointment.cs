using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface ITrainerAppointment
    {
        int AppointmentId { get; set; }
        int MemberId { get; set; }
        int TrainerId { get; set; }
        DateTime DateTime { get; set; }
        int DurationMinutes { get; set; }
        string SessionType { get; set; }
        TrainerAppointmentStatus Status { get; set; }

        void ScheduleAppointment(int memberId, int trainerId, DateTime dateTime, int durationMinutes, string sessionType);
        void Reschedule(DateTime dateTime, int durationMinutes);
        void CancelAppointment();
        void CompleteSession();
    }
}
