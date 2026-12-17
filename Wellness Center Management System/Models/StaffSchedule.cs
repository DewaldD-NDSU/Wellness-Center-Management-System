using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;
using Wellness_Center_Management_System.Services;

namespace Wellness_Center_Management_System.Models
{
	// One shift for one staff member. Times are local, like class sessions. The checks here only look at the shifts and
	// certifications they are handed; StaffScheduleService loads those from the database.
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

		public DateTime ShiftStart { get; set; }

		public DateTime ShiftEnd { get; set; }

		[StringLength(200)]
		public string? Notes { get; set; }

		public bool HasTimes => ShiftEnd > ShiftStart;

		public readonly record struct DateRange(
			DateTime ShiftStart,
			DateTime ShiftEnd
		);

		public void AssignShift(int staffId, DateTime shiftStart, DateTime shiftEnd, string assignedRole, string locationZone)
		{
			StaffId = staffId;
			ShiftStart = shiftStart;
			ShiftEnd = shiftEnd;
			AssignedRole = assignedRole;
			LocationZone = locationZone;
		}

		// Moves this shift to the new times, provided it is the shift currently held under `key` for that staff member.
		public void UpdateAvailability(int staffId, DateTime shiftStart, DateTime shiftEnd, DateRange key)
		{
			if (StaffId != staffId || ShiftStart != key.ShiftStart || ShiftEnd != key.ShiftEnd)
			{
				throw new KeyNotFoundException("Shift not found for the specified staff member and date range.");
			}

			ShiftStart = shiftStart;
			ShiftEnd = shiftEnd;
		}

		// The other shifts of the same person that overlap this one in time.
		public List<StaffSchedule> DetectConflicts(IEnumerable<StaffSchedule> others) =>
			others.Where(o => o.StaffId == StaffId && !ReferenceEquals(o, this) && (o.ScheduleId == 0 || o.ScheduleId != ScheduleId)
				&& o.ShiftStart < ShiftEnd && o.ShiftEnd > ShiftStart).ToList();

		// The certifications this shift's role requires that the person doesn't hold (or that have expired) on the day of the shift.
		public IReadOnlyList<string> VerifyCertifications(IEnumerable<string> required, IEnumerable<HeldCertification> held) =>
			StaffScheduleService.Gaps(required, held, ShiftStart);
	}
}
