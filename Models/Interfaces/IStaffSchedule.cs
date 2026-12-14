namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IStaffSchedule
    {
        int ScheduleId { get; set; }
        int StaffId { get; set; }
        DateTime ShiftStart { get; set; }
        DateTime ShiftEnd { get; set; }
        string AssignedRole { get; set; }
        string LocationZone { get; set; }

        void AssignShift();
        void UpdateAvailability();
        void VerifyCertifications();
        void DetectConflicts();
    }
}
