using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class StaffSchedule : IStaffSchedule
    {
        [Key]
        public int ScheduleId { get; set; }

        [Range(1, int.MaxValue)]
        public int StaffId { get; set; }

        [Required]
        [StringLength(50, MinimumLength = 2)]
        public string AssignedRole { get; set; } = string.Empty;

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string LocationZone { get; set; } = string.Empty;

        public readonly record struct DateRange(
            DateTime ShiftStart,
            DateTime ShiftEnd
        );

        // In-memory only (a private field, not persisted by EF); the saved data is just StaffId, AssignedRole and LocationZone.
        // A named type (rather than an anonymous object) so entries can be read back with their real types.
        private readonly record struct ShiftAssignment(int StaffId, string AssignedRole, string LocationZone);

        Dictionary<DateRange, List<ShiftAssignment>> Schedule = new Dictionary<DateRange, List<ShiftAssignment>>();


        //Create a shift for a staff member with the specified role and location zone.
        public void AssignShift(int staffId, DateTime shiftStart, DateTime shiftEnd, string assignedRole, string locationZone)
        {
            var dateRange = new DateRange(shiftStart, shiftEnd);
            if (!Schedule.ContainsKey(dateRange))
            {
                Schedule[dateRange] = new List<ShiftAssignment>();
            }
            Schedule[dateRange].Add(new ShiftAssignment(staffId, assignedRole, locationZone));
        }

        // Moves the shift currently stored under `key` to the new shiftStart/shiftEnd, provided the staff member is assigned to it.
        public void UpdateAvailability(int staffId, DateTime shiftStart, DateTime shiftEnd, DateRange key)
        {
            var dateRange = new DateRange(shiftStart, shiftEnd);

            if (!Schedule.TryGetValue(key, out var assignments))
            {
                throw new KeyNotFoundException("Shift not found for the specified date range.");
            }

            if (!assignments.Any(a => a.StaffId == staffId))
            {
                throw new KeyNotFoundException("Staff member not found in the specified shift.");
            }

            if (!key.Equals(dateRange))
            {
                if (Schedule.TryGetValue(dateRange, out var existing))
                {
                    existing.AddRange(assignments);
                }
                else
                {
                    Schedule[dateRange] = assignments;
                }
                Schedule.Remove(key);
            }
        }

        public void VerifyCertifications()
        {
            // Apply logic to verify that the staff member has the necessary certifications for their assigned role.
        }

        public void DetectConflicts()
        {
            // Apply logic to detect scheduling conflicts for staff members, such as overlapping shifts or double bookings.
        }
    }
}
