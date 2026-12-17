using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
	// One shift for one staff member. Times are local, like class sessions. Conflict and certification checks need the
	// database, so they live in StaffScheduleService; the methods here only change this shift.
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

		// Both checks need other rows, so StaffScheduleService does them.
		public void VerifyCertifications()
		{
		}

		public void DetectConflicts()
		{
		}
	}
}
