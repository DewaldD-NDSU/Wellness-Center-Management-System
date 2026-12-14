using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IAttendanceLog
    {
        int LogId { get; set; }
        int ParticipantId { get; set; }
        int SessionId { get; set; }
        DateTime CheckInTimestamp { get; set; }
        string EntryMethod { get; set; }
        AttendanceStatus Status { get; set; }

        void RecordAttendance();
        void MarkNoShow();
        void GetAttendanceHistory();
    }
}
