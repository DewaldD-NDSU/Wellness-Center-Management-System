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

        Dictionary<DateRange, List<object>> Schedule = new Dictionary<DateRange, List<object>>();


        //Create a shift for a staff member with the specified role and location zone.
        public void AssignShift(int staffId, DateTime shiftStart, DateTime shiftEnd, string assignedRole, string locationZone)
        {
            var dateRange = new DateRange(shiftStart, shiftEnd);
            if (!Schedule.ContainsKey(dateRange))
            {
                Schedule[dateRange] = new List<object>();
            }
            Schedule[dateRange].Add(new { StaffId = staffId, AssignedRole = assignedRole, LocationZone = locationZone });
        }

        //Update the availability of a staff member for a specific shift, ensuring that the staff member is already assigned to that shift.
        public void UpdateAvailability(int staffId, DateTime shiftStart, DateTime shiftEnd, DateRange key)
        {
            bool hasFound = false;
            var dateRange = new DateRange(shiftStart, shiftEnd);

            if (!Schedule.ContainsKey(dateRange))
            {
                throw new KeyNotFoundException("Shift not found for the specified date range.");
            }

            foreach (var entry in Schedule)
            {
                object retrieve = entry.Value.First();
                int id = (int) retrieve;

                if (id == staffId)
                {
                    hasFound = true;
                    break;
                }
            }

            if (!hasFound)
            {
                throw new KeyNotFoundException("Staff member not found in the specified shift.");
            }

            List<object> old = Schedule[key];
            Schedule.Remove(key);
            Schedule[dateRange] = old;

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
