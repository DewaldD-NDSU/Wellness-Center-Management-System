using Wellness_Center_Management_System.Services;
using static Wellness_Center_Management_System.Models.StaffSchedule;

namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IStaffSchedule
    {
        int ScheduleId { get; set; }
        int StaffId { get; set; }
        string AssignedRole { get; set; }
        string LocationZone { get; set; }

        void AssignShift(int staffId, DateTime shiftStart, DateTime shiftEnd, string assignedRole, string locationZone);
        void UpdateAvailability(int staffId, DateTime shiftStart, DateTime shiftEnd, DateRange key);
        List<StaffSchedule> DetectConflicts(IEnumerable<StaffSchedule> others);
        IReadOnlyList<string> VerifyCertifications(IEnumerable<string> required, IEnumerable<HeldCertification> held);
    }
}
