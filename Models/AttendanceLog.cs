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

        List<object> participantInformation = new List<object>();
        Dictionary<DateTime, List<object>> attendanceHistory = new Dictionary<DateTime, List<object>>();

        public void RecordAttendance()
        {
            participantInformation.Clear();
            participantInformation.Add(ParticipantId);
            participantInformation.Add(SessionId);
            participantInformation.Add(EntryMethod);
            participantInformation.Add(Status);

            attendanceHistory.Add(CheckInTimestamp, participantInformation);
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
