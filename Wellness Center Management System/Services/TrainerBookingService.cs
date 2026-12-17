using System.Data;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public static class TrainerSessionTypes
    {
        public static readonly IReadOnlyList<string> All = new[]
        {
            "Personal Training",
            "Fitness Assessment",
            "Nutrition Consultation",
            "Mobility & Recovery"
        };

        public static readonly IReadOnlyList<int> Durations = new[] { 30, 45, 60 };
    }

    public enum BookingOutcome
    {
        Booked,
        NotAMember,
        MemberInactive,
        TrainerUnavailable,
        InvalidSessionType,
        InvalidDuration,
        InPast,
        OutsideAvailability,
        TrainerBusy,
        MemberBusy,
        WaiverRequired,
        OutsideOperatingHours
    }

    // Detail names the missing or expired waivers when the outcome is WaiverRequired, and the closed hours or date for OutsideOperatingHours.
    public readonly record struct BookingResult(BookingOutcome Outcome, int? AppointmentId = null, string? Detail = null);

    public enum AppointmentOutcome
    {
        Done,
        NotFound,
        NotAllowed,
        NotScheduled,
        AlreadyStarted,
        NotStarted
    }

    public enum AvailabilityOutcome
    {
        Saved,
        NotAllowed,
        NotFound,
        InvalidRange,
        InPast,
        Overlaps,
        HasAppointments
    }

    public static class TrainerBookingService
    {
        // Open slots are offered on a half-hour grid from the start of each availability window.
        private const int SlotStepMinutes = 30;
        private const int MaxWindowHours = 12;

        // Matches AuthHelper, which grants the Admin role to staff whose Role is "Administrator".
        public static Task<bool> IsAdminAsync(WellnessCenterContext db, int userId) =>
            db.Staff.AnyAsync(s => s.UserId == userId && s.Role == "Administrator");

        // A trainer manages their own availability; an administrator manages anyone's.
        public static async Task<bool> CanManageTrainerAsync(WellnessCenterContext db, int actingUserId, int trainerId)
        {
            var trainerExists = await db.Staff.AnyAsync(s => s.UserId == trainerId && s.Role.Contains("Trainer"));
            if (!trainerExists)
            {
                return false;
            }

            return actingUserId == trainerId || await IsAdminAsync(db, actingUserId);
        }

        // The slot, the trainer's other bookings, the trainer's own classes and the member's other bookings are all
        // checked and saved in one serializable transaction so two people can't take the same time.
        public static async Task<BookingResult> BookAsync(
            WellnessCenterContext db, int memberId, int trainerId, DateTime start, int durationMinutes, string sessionType)
        {
            if (!TrainerSessionTypes.All.Contains(sessionType))
            {
                return new BookingResult(BookingOutcome.InvalidSessionType);
            }

            if (!TrainerSessionTypes.Durations.Contains(durationMinutes))
            {
                return new BookingResult(BookingOutcome.InvalidDuration);
            }

            if (start <= DateTime.Now)
            {
                return new BookingResult(BookingOutcome.InPast);
            }

            var end = start.AddMinutes(durationMinutes);

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);

            var memberStatus = await db.Members
                .Where(m => m.UserId == memberId)
                .Select(m => (MemberMembershipStatus?)m.MembershipStatus)
                .FirstOrDefaultAsync();
            if (memberStatus is null)
            {
                return new BookingResult(BookingOutcome.NotAMember);
            }

            if (memberStatus != MemberMembershipStatus.Active)
            {
                return new BookingResult(BookingOutcome.MemberInactive);
            }

            var participation = await PolicyService.CheckParticipationAsync(db, memberId);
            if (!participation.Allowed)
            {
                return new BookingResult(BookingOutcome.WaiverRequired, null, participation.Describe());
            }

            var open = await FacilityService.CheckFacilityOpenForBookingAsync(db, start, end);
            if (!open.Open)
            {
                return new BookingResult(BookingOutcome.OutsideOperatingHours, null, open.Reason);
            }

            var trainerBookable = await db.Staff.AnyAsync(s =>
                s.UserId == trainerId && s.Status == StaffStatus.Active && s.Role.Contains("Trainer"));
            if (!trainerBookable)
            {
                return new BookingResult(BookingOutcome.TrainerUnavailable);
            }

            var insideWindow = await db.TrainerAvailabilities.AnyAsync(a =>
                a.TrainerId == trainerId && a.StartTime <= start && a.EndTime >= end);
            if (!insideWindow)
            {
                return new BookingResult(BookingOutcome.OutsideAvailability);
            }

            var trainerBusy =
                await OverlapsScheduledAppointmentAsync(db.TrainerAppointments.Where(a => a.TrainerId == trainerId), start, end)
                || await db.ProgramSessions.AnyAsync(s => s.InstructorId == trainerId && s.StartTime < end && s.EndTime > start);
            if (trainerBusy)
            {
                return new BookingResult(BookingOutcome.TrainerBusy);
            }

            if (await OverlapsScheduledAppointmentAsync(db.TrainerAppointments.Where(a => a.MemberId == memberId), start, end))
            {
                return new BookingResult(BookingOutcome.MemberBusy);
            }

            var appointment = new TrainerAppointment
            {
                MemberId = memberId,
                TrainerId = trainerId,
                DateTime = start,
                DurationMinutes = durationMinutes,
                SessionType = sessionType,
                Status = TrainerAppointmentStatus.Scheduled
            };
            db.TrainerAppointments.Add(appointment);
            await db.SaveChangesAsync();
            await NotificationEvents.QueueAppointmentBookedAsync(db, appointment);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return new BookingResult(BookingOutcome.Booked, appointment.AppointmentId);
        }

        // Start times (on the half-hour grid) at which a session of this length fits inside an availability window
        // without touching another booking or one of the trainer's own classes.
        public static async Task<List<DateTime>> GetOpenSlotsAsync(
            WellnessCenterContext db, int trainerId, int durationMinutes, int daysAhead = 14)
        {
            var now = DateTime.Now;
            var horizon = now.Date.AddDays(daysAhead + 1);
            var length = TimeSpan.FromMinutes(durationMinutes);

            var windows = await db.TrainerAvailabilities.AsNoTracking()
                .Where(a => a.TrainerId == trainerId && a.EndTime > now && a.StartTime < horizon)
                .OrderBy(a => a.StartTime)
                .ToListAsync();
            if (windows.Count == 0)
            {
                return new List<DateTime>();
            }

            var appointments = await db.TrainerAppointments.AsNoTracking()
                .Where(a => a.TrainerId == trainerId && a.Status == TrainerAppointmentStatus.Scheduled
                    && a.DateTime < horizon && a.DateTime > now.AddMinutes(-1440))
                .Select(a => new { a.DateTime, a.DurationMinutes })
                .ToListAsync();

            var busy = appointments
                .Select(a => (Start: a.DateTime, End: a.DateTime.AddMinutes(a.DurationMinutes)))
                .ToList();

            var classes = await db.ProgramSessions.AsNoTracking()
                .Where(s => s.InstructorId == trainerId && s.EndTime > now && s.StartTime < horizon)
                .Select(s => new { s.StartTime, s.EndTime })
                .ToListAsync();
            busy.AddRange(classes.Select(s => (Start: s.StartTime, End: s.EndTime)));

            var slots = new SortedSet<DateTime>();
            foreach (var window in windows)
            {
                for (var slot = window.StartTime; slot + length <= window.EndTime; slot = slot.AddMinutes(SlotStepMinutes))
                {
                    if (slot <= now || slot >= horizon)
                    {
                        continue;
                    }

                    var slotEnd = slot + length;
                    if (!busy.Any(b => b.Start < slotEnd && b.End > slot))
                    {
                        slots.Add(slot);
                    }
                }
            }

            return slots.ToList();
        }

        // Members cancel their own, trainers cancel theirs, and administrators can cancel any, but only before the start.
        public static async Task<AppointmentOutcome> CancelAppointmentAsync(
            WellnessCenterContext db, int appointmentId, int actingUserId)
        {
            var appointment = await db.TrainerAppointments.FirstOrDefaultAsync(a => a.AppointmentId == appointmentId);
            if (appointment is null)
            {
                return AppointmentOutcome.NotFound;
            }

            var allowed = appointment.MemberId == actingUserId
                || appointment.TrainerId == actingUserId
                || await IsAdminAsync(db, actingUserId);
            if (!allowed)
            {
                return AppointmentOutcome.NotAllowed;
            }

            if (appointment.Status != TrainerAppointmentStatus.Scheduled)
            {
                return AppointmentOutcome.NotScheduled;
            }

            if (appointment.DateTime <= DateTime.Now)
            {
                return AppointmentOutcome.AlreadyStarted;
            }

            appointment.CancelAppointment();
            await NotificationEvents.QueueAppointmentCancelledAsync(db, appointment, actingUserId);
            await db.SaveChangesAsync();
            return AppointmentOutcome.Done;
        }

        // Only the trainer (or an administrator) records a session as completed, and only once it has started.
        public static async Task<AppointmentOutcome> CompleteAppointmentAsync(
            WellnessCenterContext db, int appointmentId, int actingUserId)
        {
            var appointment = await db.TrainerAppointments.FirstOrDefaultAsync(a => a.AppointmentId == appointmentId);
            if (appointment is null)
            {
                return AppointmentOutcome.NotFound;
            }

            if (appointment.TrainerId != actingUserId && !await IsAdminAsync(db, actingUserId))
            {
                return AppointmentOutcome.NotAllowed;
            }

            if (appointment.Status != TrainerAppointmentStatus.Scheduled)
            {
                return AppointmentOutcome.NotScheduled;
            }

            if (appointment.DateTime > DateTime.Now)
            {
                return AppointmentOutcome.NotStarted;
            }

            appointment.CompleteSession();
            await db.SaveChangesAsync();
            return AppointmentOutcome.Done;
        }

        public static async Task<AvailabilityOutcome> AddAvailabilityAsync(
            WellnessCenterContext db, int actingUserId, int trainerId, DateTime start, DateTime end)
        {
            if (!await CanManageTrainerAsync(db, actingUserId, trainerId))
            {
                return AvailabilityOutcome.NotAllowed;
            }

            if (end <= start || start.Date != end.Date || end - start > TimeSpan.FromHours(MaxWindowHours))
            {
                return AvailabilityOutcome.InvalidRange;
            }

            if (end <= DateTime.Now)
            {
                return AvailabilityOutcome.InPast;
            }

            var overlaps = await db.TrainerAvailabilities.AnyAsync(a =>
                a.TrainerId == trainerId && a.StartTime < end && a.EndTime > start);
            if (overlaps)
            {
                return AvailabilityOutcome.Overlaps;
            }

            db.TrainerAvailabilities.Add(new TrainerAvailability { TrainerId = trainerId, StartTime = start, EndTime = end });
            await db.SaveChangesAsync();
            return AvailabilityOutcome.Saved;
        }

        // A window that already has a scheduled appointment inside it can't be removed; cancel the appointment first.
        public static async Task<AvailabilityOutcome> RemoveAvailabilityAsync(
            WellnessCenterContext db, int actingUserId, int availabilityId)
        {
            var window = await db.TrainerAvailabilities.FirstOrDefaultAsync(a => a.AvailabilityId == availabilityId);
            if (window is null)
            {
                return AvailabilityOutcome.NotFound;
            }

            if (!await CanManageTrainerAsync(db, actingUserId, window.TrainerId))
            {
                return AvailabilityOutcome.NotAllowed;
            }

            if (await OverlapsScheduledAppointmentAsync(
                    db.TrainerAppointments.Where(a => a.TrainerId == window.TrainerId), window.StartTime, window.EndTime))
            {
                return AvailabilityOutcome.HasAppointments;
            }

            db.TrainerAvailabilities.Remove(window);
            await db.SaveChangesAsync();
            return AvailabilityOutcome.Saved;
        }

        public static async Task<bool> UpdateTrainerInfoAsync(
            WellnessCenterContext db, int actingUserId, int trainerId, string? bio, string? specialties)
        {
            if (!await CanManageTrainerAsync(db, actingUserId, trainerId))
            {
                return false;
            }

            var trainer = await db.Staff.FirstAsync(s => s.UserId == trainerId);
            trainer.Bio = string.IsNullOrWhiteSpace(bio) ? null : bio.Trim();
            trainer.Specialties = string.IsNullOrWhiteSpace(specialties) ? null : specialties.Trim();
            await db.SaveChangesAsync();
            return true;
        }

        // Overlap is worked out in memory because an appointment's end is its start plus a per-row duration;
        // the query is narrowed first to anything that could possibly reach the range (durations are at most a day).
        private static async Task<bool> OverlapsScheduledAppointmentAsync(
            IQueryable<TrainerAppointment> appointments, DateTime start, DateTime end)
        {
            var earliest = start.AddMinutes(-1440);
            var nearby = await appointments
                .Where(a => a.Status == TrainerAppointmentStatus.Scheduled && a.DateTime < end && a.DateTime > earliest)
                .Select(a => new { a.DateTime, a.DurationMinutes })
                .ToListAsync();

            return nearby.Any(a => a.DateTime.AddMinutes(a.DurationMinutes) > start);
        }
    }
}
