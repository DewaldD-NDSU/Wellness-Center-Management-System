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

        // Fills in this log for a participant in a session.
        public void RecordAttendance(int participantId, int sessionId, DateTime checkInTimestamp, string entryMethod, AttendanceStatus status)
        {
            ParticipantId = participantId;
            SessionId = sessionId;
            CheckInTimestamp = checkInTimestamp;
            EntryMethod = entryMethod;
            Status = status;
        }

        public void MarkNoShow() => Status = AttendanceStatus.NoShow;

        // This participant's entries out of the given logs, oldest first.
        public List<AttendanceLog> GetAttendanceHistory(IEnumerable<AttendanceLog> logs) =>
            logs.Where(l => l.ParticipantId == ParticipantId).OrderBy(l => l.CheckInTimestamp).ThenBy(l => l.LogId).ToList();
    }

    public enum AttendanceStatus
    {
        Present,
        Absent,
        Late,
        NoShow
    }
}
