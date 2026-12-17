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
        OutsideOperatingHours,
        // Rescheduling only: the appointment is missing, already started or finished, or the user may not move it.
        NotRescheduable,
        // The start is inside an availability window but the chosen length would run past the end of it.
        ExceedsAvailability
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

        // Only the system administrator: accounts, settings and the audit log. Matches AuthHelper's "Admin" role.
        public static Task<bool> IsAdminAsync(WellnessCenterContext db, int userId) =>
            db.Staff.AnyAsync(s => s.UserId == userId && s.Role == RoleCatalog.Administrator);

        // A manager or an administrator. Matches AuthHelper's "Manager" role.
        public static Task<bool> IsManagerAsync(WellnessCenterContext db, int userId) =>
            db.Staff.AnyAsync(s => s.UserId == userId && (s.Role == RoleCatalog.Administrator || s.Role == RoleCatalog.Manager));

        // A trainer manages their own availability; a manager manages anyone's.
        public static async Task<bool> CanManageTrainerAsync(WellnessCenterContext db, int actingUserId, int trainerId)
        {
            var trainerExists = await db.Staff.AnyAsync(s => s.UserId == trainerId && s.Role.Contains("Trainer"));
            if (!trainerExists)
            {
                return false;
            }

            return actingUserId == trainerId || await IsManagerAsync(db, actingUserId);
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

            var windowProblem = await CheckAvailabilityWindowAsync(db, trainerId, start, end);
            if (windowProblem is BookingOutcome problem)
            {
                return new BookingResult(problem);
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

            var appointment = new TrainerAppointment();
            appointment.ScheduleAppointment(memberId, trainerId, start, durationMinutes, sessionType);
            db.TrainerAppointments.Add(appointment);
            await db.SaveChangesAsync();
            await NotificationEvents.QueueAppointmentBookedAsync(db, appointment);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return new BookingResult(BookingOutcome.Booked, appointment.AppointmentId);
        }

        // A session has to fit entirely inside one availability window: null when it does, otherwise why not.
        private static async Task<BookingOutcome?> CheckAvailabilityWindowAsync(
            WellnessCenterContext db, int trainerId, DateTime start, DateTime end)
        {
            if (await db.TrainerAvailabilities.AnyAsync(a => a.TrainerId == trainerId && a.StartTime <= start && a.EndTime >= end))
            {
                return null;
            }

            var startsInsideWindow = await db.TrainerAvailabilities.AnyAsync(a =>
                a.TrainerId == trainerId && a.StartTime <= start && a.EndTime > start);
            return startsInsideWindow ? BookingOutcome.ExceedsAvailability : BookingOutcome.OutsideAvailability;
        }

        // Every open start time mapped to the longest allowed session length that still fits from it, so a booking
        // page can offer only the lengths that really fit (a 30-minute window never offers 60 minutes).
        public static async Task<SortedDictionary<DateTime, int>> GetSlotLimitsAsync(
            WellnessCenterContext db, int trainerId, int daysAhead = 14)
        {
            var limits = new SortedDictionary<DateTime, int>();
            foreach (var length in TrainerSessionTypes.Durations.OrderBy(d => d))
            {
                foreach (var slot in await GetOpenSlotsAsync(db, trainerId, length, daysAhead))
                {
                    limits[slot] = length;
                }
            }

            return limits;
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
                || await IsManagerAsync(db, actingUserId);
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

        // Moves a scheduled appointment to a new time, with the same checks as a new booking. The appointment's own
        // current slot doesn't count as a conflict. Members move their own, trainers theirs, and managers any.
        public static async Task<BookingResult> RescheduleAsync(
            WellnessCenterContext db, int appointmentId, int actingUserId, DateTime newStart, int durationMinutes)
        {
            if (!TrainerSessionTypes.Durations.Contains(durationMinutes))
            {
                return new BookingResult(BookingOutcome.InvalidDuration);
            }

            if (newStart <= DateTime.Now)
            {
                return new BookingResult(BookingOutcome.InPast);
            }

            var newEnd = newStart.AddMinutes(durationMinutes);

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);

            var appointment = await db.TrainerAppointments.FirstOrDefaultAsync(a => a.AppointmentId == appointmentId);
            if (appointment is null || appointment.Status != TrainerAppointmentStatus.Scheduled || appointment.DateTime <= DateTime.Now)
            {
                return new BookingResult(BookingOutcome.NotRescheduable);
            }

            var allowed = appointment.MemberId == actingUserId
                || appointment.TrainerId == actingUserId
                || await IsManagerAsync(db, actingUserId);
            if (!allowed)
            {
                return new BookingResult(BookingOutcome.NotRescheduable);
            }

            var participation = await PolicyService.CheckParticipationAsync(db, appointment.MemberId);
            if (!participation.Allowed)
            {
                return new BookingResult(BookingOutcome.WaiverRequired, null, participation.Describe());
            }

            var open = await FacilityService.CheckFacilityOpenForBookingAsync(db, newStart, newEnd);
            if (!open.Open)
            {
                return new BookingResult(BookingOutcome.OutsideOperatingHours, null, open.Reason);
            }

            var trainerId = appointment.TrainerId;
            var windowProblem = await CheckAvailabilityWindowAsync(db, trainerId, newStart, newEnd);
            if (windowProblem is BookingOutcome problem)
            {
                return new BookingResult(problem);
            }

            var trainerBusy =
                await OverlapsScheduledAppointmentAsync(
                    db.TrainerAppointments.Where(a => a.TrainerId == trainerId && a.AppointmentId != appointmentId), newStart, newEnd)
                || await db.ProgramSessions.AnyAsync(s => s.InstructorId == trainerId && s.StartTime < newEnd && s.EndTime > newStart);
            if (trainerBusy)
            {
                return new BookingResult(BookingOutcome.TrainerBusy);
            }

            var memberId = appointment.MemberId;
            if (await OverlapsScheduledAppointmentAsync(
                    db.TrainerAppointments.Where(a => a.MemberId == memberId && a.AppointmentId != appointmentId), newStart, newEnd))
            {
                return new BookingResult(BookingOutcome.MemberBusy);
            }

            var previousStart = appointment.DateTime;
            appointment.Reschedule(newStart, durationMinutes);
            await NotificationEvents.QueueAppointmentRescheduledAsync(db, appointment, previousStart);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return new BookingResult(BookingOutcome.Booked, appointment.AppointmentId);
        }

        // Only the trainer (or a manager) records a session as completed, and only once it has started.
        public static async Task<AppointmentOutcome> CompleteAppointmentAsync(
            WellnessCenterContext db, int appointmentId, int actingUserId)
        {
            var appointment = await db.TrainerAppointments.FirstOrDefaultAsync(a => a.AppointmentId == appointmentId);
            if (appointment is null)
            {
                return AppointmentOutcome.NotFound;
            }

            if (appointment.TrainerId != actingUserId && !await IsManagerAsync(db, actingUserId))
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
            WellnessCenterContext db, int actingUserId, int trainerId, string? bio, string? specialties, string? certification = null)
        {
            if (!await CanManageTrainerAsync(db, actingUserId, trainerId))
            {
                return false;
            }

            var trainer = await db.Staff.FirstAsync(s => s.UserId == trainerId);
            trainer.Bio = string.IsNullOrWhiteSpace(bio) ? null : bio.Trim();
            trainer.Specialties = string.IsNullOrWhiteSpace(specialties) ? null : specialties.Trim();
            trainer.UpdateCertification(string.IsNullOrWhiteSpace(certification) ? null : certification.Trim());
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
