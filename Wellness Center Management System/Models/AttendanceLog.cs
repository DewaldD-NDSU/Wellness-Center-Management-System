using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class AttendanceLog : IAttendanceLog
    {
        [Key]
        public int LogId { get; set; }

        [Range(1, int.MaxValue)]
        public int ParticipantId { get; set; }

        [Range(1, int.MaxValue)]
        public int SessionId { get; set; }

        [Required]
        public DateTime CheckInTimestamp { get; set; }

        [Required]
        [StringLength(30, MinimumLength = 2)]
        public string EntryMethod { get; set; } = string.Empty;

        [Required]
        public AttendanceStatus Status { get; set; }

        // True when the participant had no confirmed reservation for the session (a walk-in); set when the log is first recorded.
        public bool IsUnregistered { get; set; }

        // The staff member (organizer or administrator) who recorded this entry. Null for older records.
        public int? RecordedByStaffId { get; set; }

        // In-memory only (a private field, not persisted by EF).
        Dictionary<DateTime, List<AttendanceLog>> attendanceHistory = new Dictionary<DateTime, List<AttendanceLog>>();

        //Creates and records a new attendance log entry for a participant in a session.
        public void RecordAttendance(int participantId, int sessionId, DateTime checkInTimestamp, string entryMethod, AttendanceStatus status)
        {
            AttendanceLog log = new AttendanceLog
            {
                ParticipantId = participantId,
                SessionId = sessionId,
                CheckInTimestamp = checkInTimestamp,
                EntryMethod = entryMethod,
                Status = status
            };

            if (!attendanceHistory.ContainsKey(checkInTimestamp))
            {
                attendanceHistory[checkInTimestamp] = new List<AttendanceLog>();
            }
            attendanceHistory[checkInTimestamp].Add(log);
        }
        public void MarkNoShow() => Status = AttendanceStatus.NoShow;
        public void GetAttendanceHistory()
        {
            //Apply logic to retrieve and return the attendance history for the participant.
        }
    }

    public enum AttendanceStatus
    {
        Present,
        Absent,
        Late,
        NoShow
    }
}
