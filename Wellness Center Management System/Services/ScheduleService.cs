using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services.Payments;

namespace Wellness_Center_Management_System.Services
{
    public sealed record ProgramInput(
        int? ServiceId, string Name, string Description, decimal Price, int AgeMin, int AgeMax, int Tier, string? Qualifications, bool IsAvailable);

    public sealed record SessionInput(int? SessionId, int ServiceId, int InstructorId, string Room, DateTime Start, DateTime End, int Capacity);

    // Warnings never stop a save; they are shown so the manager can decide.
    public sealed record SessionScheduleResult(bool Success, string Message, IReadOnlyList<string> Warnings, int? Id = null);

    public sealed record SessionRow(
        ProgramSession Session, string ProgramName, string InstructorName, int Confirmed, int Waitlisted, IReadOnlyList<string> Warnings);

    public sealed record InstructorOption(int StaffId, string Name, string Role);

    // 6.1 and 6.3: creating and changing programs and their sessions, rejecting clashes, and telling the people affected.
    public static class ScheduleService
    {
        public const int MaxSessionHours = 8;

        private static SessionScheduleResult Fail(string message) => new(false, message, Array.Empty<string>());

        public static async Task<bool> CanManageAsync(WellnessCenterContext db, int userId)
        {
            var role = await db.Staff.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Role).FirstOrDefaultAsync();
            return role is not null && RoleCatalog.Has(role, Permissions.ManageSchedules);
        }

        private static async Task<SessionScheduleResult?> DenyUnlessManagerAsync(WellnessCenterContext db, int userId, string what)
        {
            if (await CanManageAsync(db, userId))
            {
                return null;
            }

            await AuditService.LogAsync(AuditCategory.Security, AuditActions.AccessDenied,
                $"Blocked attempt to {what} (needs permission to manage schedules).", AuditSeverity.Warning, succeeded: false);
            return Fail("You don't have permission to manage class schedules.");
        }

        private static string When(DateTime start, DateTime end) => $"{start:ddd, MMM d} {start:h:mm tt}–{end:h:mm tt}";

        public static async Task<List<InstructorOption>> GetInstructorsAsync(WellnessCenterContext db) =>
            await db.Staff.AsNoTracking()
                .Where(s => s.Status == StaffStatus.Active && (s.Role.Contains("Trainer") || s.Role.Contains("Instructor")))
                .OrderBy(s => s.Name)
                .Select(s => new InstructorOption(s.UserId, s.Name, s.Role))
                .ToListAsync();

        // Rooms already in use plus the places equipment is kept, so managers pick consistent names.
        public static async Task<List<string>> GetRoomsAsync(WellnessCenterContext db)
        {
            var sessionRooms = await db.ProgramSessions.IgnoreQueryFilters().AsNoTracking().Select(s => s.RoomLocation).Distinct().ToListAsync();
            var equipmentRooms = await db.EquipmentItems.AsNoTracking().Select(e => e.Location).Distinct().ToListAsync();
            return sessionRooms.Concat(equipmentRooms).Where(r => !string.IsNullOrWhiteSpace(r))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r).ToList();
        }

        // ---- Programs ---------------------------------------------------------------------------------------

        public static async Task<SessionScheduleResult> SaveProgramAsync(WellnessCenterContext db, int actingUserId, ProgramInput input)
        {
            var denied = await DenyUnlessManagerAsync(db, actingUserId, "change a program");
            if (denied is not null)
            {
                return denied;
            }

            var name = input.Name?.Trim() ?? string.Empty;
            var description = input.Description?.Trim() ?? string.Empty;
            var qualifications = string.IsNullOrWhiteSpace(input.Qualifications) ? null : input.Qualifications.Trim();

            if (name.Length < 2 || name.Length > 100)
            {
                return Fail("The program name must be 2–100 characters.");
            }

            if (description.Length < 2 || description.Length > 500)
            {
                return Fail("The description must be 2–500 characters.");
            }

            if (input.AgeMin < 0 || input.AgeMax > 120 || input.AgeMin > input.AgeMax)
            {
                return Fail("Enter a valid age range.");
            }

            if (input.Tier < 0 || input.Price < 0 || input.Price > 1000000)
            {
                return Fail("The membership tier and price can't be negative.");
            }

            if (qualifications?.Length > 500)
            {
                return Fail("Instructor qualifications can be at most 500 characters.");
            }

            if (await db.ServiceCatalogs.AnyAsync(s => s.ServiceName == name && s.ServiceId != (input.ServiceId ?? 0)))
            {
                return Fail($"A program named \"{name}\" already exists.");
            }

            ServiceCatalog program;
            string verb;
            if (input.ServiceId is int id)
            {
                var existing = await db.ServiceCatalogs.FirstOrDefaultAsync(s => s.ServiceId == id);
                if (existing is null)
                {
                    return Fail("That program no longer exists.");
                }

                program = existing;
                verb = "updated";
            }
            else
            {
                program = new ServiceCatalog { Price = input.Price };
                db.ServiceCatalogs.Add(program);
                verb = "created";
            }

            // Prices are owned by the pricing page; here a price is only set when a program is first created.
            program.ServiceName = name;
            program.Description = description;
            program.AgeMin = input.AgeMin;
            program.AgeMax = input.AgeMax;
            program.PrerequisiteTier = input.Tier;
            program.ProviderQualifications = qualifications;
            program.IsAvailable = input.IsAvailable;

            await db.SaveChangesAsync();
            await AuditService.LogAsync(AuditCategory.Facility, verb == "created" ? "ProgramCreated" : "ProgramUpdated",
                $"Program \"{name}\" {verb}.", AuditSeverity.Info, "ServiceCatalog", program.ServiceId.ToString());
            return new SessionScheduleResult(true, $"Program \"{name}\" {verb}.", Array.Empty<string>(), program.ServiceId);
        }

        // ---- Checking a session -----------------------------------------------------------------------------

        private static async Task<(List<string> Errors, List<string> Warnings)> CheckSessionAsync(
            WellnessCenterContext db, SessionInput input, ProgramSession? existing)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            var room = input.Room?.Trim() ?? string.Empty;
            if (room.Length < 2 || room.Length > 100)
            {
                errors.Add("Choose a location of 2–100 characters.");
            }

            if (input.Capacity < 1 || input.Capacity > 1000)
            {
                errors.Add("Capacity must be between 1 and 1000.");
            }
            else if (existing is not null && input.Capacity < existing.ReservedCount)
            {
                errors.Add($"Capacity can't be below the {existing.ReservedCount} people already registered. Cancel some registrations first.");
            }

            var program = await db.ServiceCatalogs.AsNoTracking().FirstOrDefaultAsync(s => s.ServiceId == input.ServiceId);
            if (program is null)
            {
                errors.Add("Choose a program.");
            }
            else if (!program.IsAvailable)
            {
                errors.Add($"{program.ServiceName} is marked unavailable. Make it available before scheduling sessions.");
            }

            if (input.End <= input.Start)
            {
                errors.Add("The session must end after it starts.");
                return (errors, warnings);
            }

            if ((input.End - input.Start).TotalHours > MaxSessionHours)
            {
                errors.Add($"A session can't be longer than {MaxSessionHours} hours.");
            }

            var timeChanged = existing is null || existing.StartTime != input.Start || existing.EndTime != input.End;
            if (timeChanged && input.Start <= DateTime.Now)
            {
                errors.Add("The session must start in the future.");
            }

            var open = await FacilityService.CheckRoomOpenForBookingAsync(db, room, input.Start, input.End);
            if (!open.Open)
            {
                errors.Add($"{(room.Length >= 2 ? room : "The facility")} isn't open then. {open.Reason}");
            }

            if (room.Length >= 2 && await MaintenanceService.IsLocationClosedAsync(db, room))
            {
                errors.Add($"{room} is closed because equipment there is out of order.");
            }

            var instructor = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == input.InstructorId);
            if (instructor is null)
            {
                errors.Add("Choose an instructor.");
            }
            else
            {
                if (instructor.Status != StaffStatus.Active)
                {
                    errors.Add($"{instructor.Name} is {(instructor.Status == StaffStatus.OnLeave ? "on leave" : "inactive")} and can't lead a session.");
                }

                if (!instructor.Role.Contains("Trainer", StringComparison.OrdinalIgnoreCase)
                    && !instructor.Role.Contains("Instructor", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"{instructor.Name} is a {instructor.Role}, not a trainer or instructor.");
                }
            }

            var selfId = existing?.SessionId ?? 0;
            var clashes = await db.ProgramSessions.AsNoTracking()
                .Where(s => s.SessionId != selfId && s.StartTime < input.End && s.EndTime > input.Start
                    && (s.InstructorId == input.InstructorId || s.RoomLocation == room))
                .ToListAsync();
            if (clashes.Count > 0)
            {
                var names = await db.ServiceCatalogs.AsNoTracking().ToDictionaryAsync(s => s.ServiceId, s => s.ServiceName);
                foreach (var clash in clashes)
                {
                    var label = $"{names.GetValueOrDefault(clash.ServiceId, "another session")} ({When(clash.StartTime, clash.EndTime)})";
                    if (clash.RoomLocation.Equals(room, StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add($"{room} is already booked for {label}.");
                    }

                    if (clash.InstructorId == input.InstructorId && instructor is not null)
                    {
                        errors.Add($"{instructor.Name} is already leading {label}.");
                    }
                }
            }

            if (instructor is not null)
            {
                var appointments = await db.TrainerAppointments.AsNoTracking()
                    .Where(a => a.TrainerId == input.InstructorId && a.Status == TrainerAppointmentStatus.Scheduled
                        && a.DateTime < input.End && a.DateTime > input.Start.AddDays(-1))
                    .ToListAsync();
                foreach (var appointment in appointments.Where(a => a.DateTime.AddMinutes(a.DurationMinutes) > input.Start))
                {
                    errors.Add($"{instructor.Name} has a training appointment then ({When(appointment.DateTime, appointment.DateTime.AddMinutes(appointment.DurationMinutes))}).");
                }

                var shiftClash = await db.StaffSchedules.AsNoTracking().AnyAsync(s =>
                    s.StaffId == input.InstructorId && s.ShiftStart < input.End && s.ShiftEnd > input.Start);
                if (!shiftClash && await db.StaffSchedules.AsNoTracking().AnyAsync(s => s.StaffId == input.InstructorId && s.ShiftEnd > s.ShiftStart))
                {
                    warnings.Add($"{instructor.Name} has shifts on the schedule but none that covers this session.");
                }

                var required = StaffScheduleService.SplitRequirements(program?.ProviderQualifications);
                if (required.Count > 0)
                {
                    var held = await StaffScheduleService.LoadHeldAsync(db, new[] { instructor.UserId });
                    var gaps = StaffScheduleService.Gaps(required, held[instructor.UserId], input.Start);
                    if (gaps.Count > 0)
                    {
                        warnings.Add($"{instructor.Name} doesn't meet the instructor qualifications for {program!.ServiceName}: missing {string.Join(", ", gaps)}.");
                    }
                }
            }

            return (errors, warnings);
        }

        // Lets the page show problems while the form is being filled in, before anything is saved.
        public static async Task<SessionScheduleResult> PreviewAsync(WellnessCenterContext db, SessionInput input)
        {
            var existing = input.SessionId is int id ? await db.ProgramSessions.AsNoTracking().FirstOrDefaultAsync(s => s.SessionId == id) : null;
            var (errors, warnings) = await CheckSessionAsync(db, input, existing);
            return errors.Count > 0 ? new SessionScheduleResult(false, string.Join(" ", errors), warnings) : new SessionScheduleResult(true, "No conflicts.", warnings);
        }

        // ---- Saving a session -------------------------------------------------------------------------------

        // The clash checks and the save happen in one serializable transaction so two managers can't take the same room or instructor.
        public static async Task<SessionScheduleResult> SaveSessionAsync(WellnessCenterContext db, int actingUserId, SessionInput input)
        {
            var denied = await DenyUnlessManagerAsync(db, actingUserId, input.SessionId is null ? "schedule a session" : "change a session");
            if (denied is not null)
            {
                return denied;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);

            ProgramSession? existing = null;
            if (input.SessionId is int id)
            {
                existing = await db.ProgramSessions.FirstOrDefaultAsync(s => s.SessionId == id);
                if (existing is null)
                {
                    return Fail("That session no longer exists or was cancelled.");
                }

                if (existing.StartTime <= DateTime.Now)
                {
                    return Fail("That session has already started, so it can't be changed.");
                }
            }

            var (errors, warnings) = await CheckSessionAsync(db, input, existing);
            if (errors.Count > 0)
            {
                return new SessionScheduleResult(false, string.Join(" ", errors), warnings);
            }

            var room = input.Room.Trim();
            var programName = await db.ServiceCatalogs.AsNoTracking().Where(s => s.ServiceId == input.ServiceId).Select(s => s.ServiceName).FirstAsync();

            if (existing is null)
            {
                var created = new ProgramSession();
                created.CreateSession(input.Start, input.End, room, input.Capacity);
                created.ServiceId = input.ServiceId;
                created.InstructorId = input.InstructorId;
                db.ProgramSessions.Add(created);

                await NotificationEvents.QueueStaffNoticeAsync(db, input.InstructorId, "New class assigned",
                    $"You're leading {programName} in {room}: {When(input.Start, input.End)}.", "/attendance");
                await db.SaveChangesAsync();
                await transaction.CommitAsync();

                await AuditService.LogAsync(AuditCategory.Facility, "SessionScheduled",
                    $"{programName} scheduled in {room}: {When(input.Start, input.End)}.",
                    warnings.Count > 0 ? AuditSeverity.Warning : AuditSeverity.Info, "ProgramSession", created.SessionId.ToString(),
                    warnings.Count > 0 ? string.Join(" ", warnings) : null);
                return new SessionScheduleResult(true, $"{programName} scheduled for {When(input.Start, input.End)}.", warnings, created.SessionId);
            }

            var changes = new List<string>();
            var timeOrRoomChanged = false;
            if (existing.StartTime != input.Start || existing.EndTime != input.End)
            {
                changes.Add($"time {When(existing.StartTime, existing.EndTime)} → {When(input.Start, input.End)}");
                timeOrRoomChanged = true;
            }

            if (!existing.RoomLocation.Equals(room, StringComparison.OrdinalIgnoreCase))
            {
                changes.Add($"room {existing.RoomLocation} → {room}");
                timeOrRoomChanged = true;
            }

            var previousInstructor = existing.InstructorId;
            if (existing.InstructorId != input.InstructorId)
            {
                changes.Add("instructor changed");
            }

            var capacityRaised = input.Capacity > existing.MaxCapacity;
            if (existing.MaxCapacity != input.Capacity)
            {
                changes.Add($"capacity {existing.MaxCapacity} → {input.Capacity}");
            }

            if (existing.ServiceId != input.ServiceId)
            {
                return Fail("A session's program can't be changed. Cancel it and schedule a new one instead.");
            }

            if (changes.Count == 0)
            {
                return new SessionScheduleResult(true, "Nothing changed.", warnings, existing.SessionId);
            }

            existing.UpdateSchedule(input.Start, input.End, room);
            existing.InstructorId = input.InstructorId;
            existing.MaxCapacity = input.Capacity;

            var notified = 0;
            if (timeOrRoomChanged)
            {
                var registrants = await db.Reservations
                    .Where(r => r.ProgramSessionId == existing.SessionId
                        && (r.Status == ReservationStatus.Confirmed || r.Status == ReservationStatus.Waitlisted))
                    .ToListAsync();
                foreach (var reservation in registrants)
                {
                    await NotificationEvents.QueueSessionChangedAsync(db, reservation, existing, $"Changed: {string.Join("; ", changes.Where(c => c.StartsWith("time") || c.StartsWith("room")))}.");
                    notified++;
                }
            }

            if (previousInstructor != input.InstructorId)
            {
                await NotificationEvents.QueueStaffNoticeAsync(db, previousInstructor, "Class reassigned",
                    $"You're no longer leading {programName} on {When(existing.StartTime, existing.EndTime)}.", "/attendance");
                await NotificationEvents.QueueStaffNoticeAsync(db, input.InstructorId, "New class assigned",
                    $"You're leading {programName} in {room}: {When(existing.StartTime, existing.EndTime)}.", "/attendance");
            }
            else if (timeOrRoomChanged)
            {
                await NotificationEvents.QueueStaffNoticeAsync(db, input.InstructorId, "Class schedule changed",
                    $"{programName} is now in {room}: {When(existing.StartTime, existing.EndTime)}.", "/attendance");
            }

            // Extra seats go to the waitlist first.
            var promoted = 0;
            if (capacityRaised)
            {
                Reservation? next;
                while (existing.CheckCapacity() && (next = await ReservationService.PromoteNextOnWaitlistAsync(db, existing)) is not null)
                {
                    await NotificationEvents.QueueWaitlistPromotedAsync(db, next, existing);
                    promoted++;
                }
            }

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            await AuditService.LogAsync(AuditCategory.Facility, "SessionUpdated",
                $"{programName} session #{existing.SessionId} updated: {string.Join("; ", changes)}.",
                warnings.Count > 0 ? AuditSeverity.Warning : AuditSeverity.Info, "ProgramSession", existing.SessionId.ToString(),
                warnings.Count > 0 ? string.Join(" ", warnings) : null);

            var extra = new List<string>();
            if (notified > 0)
            {
                extra.Add($"{notified} registered member{(notified == 1 ? "" : "s")} notified");
            }

            if (promoted > 0)
            {
                extra.Add($"{promoted} moved off the waitlist");
            }

            return new SessionScheduleResult(true, $"{programName} updated ({string.Join("; ", changes)})." + (extra.Count > 0 ? $" {string.Join(", ", extra)}." : string.Empty),
                warnings, existing.SessionId);
        }

        // ---- Cancelling a session ---------------------------------------------------------------------------

        // Everyone registered or waitlisted is notified, unpaid charges are cleared and paid charges are refunded through the
        // payment gateway, all recorded as approved adjustments. The session stays in the table, flagged as cancelled.
        public static async Task<SessionScheduleResult> CancelSessionAsync(
            WellnessCenterContext db, IPaymentGateway gateway, int actingUserId, int sessionId, string reason)
        {
            var denied = await DenyUnlessManagerAsync(db, actingUserId, "cancel a session");
            if (denied is not null)
            {
                return denied;
            }

            reason = (reason ?? string.Empty).Trim();
            if (reason.Length < 5 || reason.Length > 300)
            {
                return Fail("Give a reason of 5–300 characters; it is sent to everyone registered.");
            }

            var session = await db.ProgramSessions.FirstOrDefaultAsync(s => s.SessionId == sessionId);
            if (session is null)
            {
                return Fail("That session no longer exists or was already cancelled.");
            }

            if (session.StartTime <= DateTime.Now)
            {
                return Fail("That session has already started, so it can't be cancelled.");
            }

            var programName = await db.ServiceCatalogs.AsNoTracking().Where(s => s.ServiceId == session.ServiceId).Select(s => s.ServiceName).FirstOrDefaultAsync() ?? "Session";
            var canRefund = await BillingAccess.IsManagerAsync(db, actingUserId);

            var registrants = await db.Reservations
                .Where(r => r.ProgramSessionId == sessionId
                    && (r.Status == ReservationStatus.Confirmed || r.Status == ReservationStatus.Waitlisted))
                .ToListAsync();
            var reservationIds = registrants.Select(r => (int?)r.ReservationId).ToList();
            var charges = await db.BillingRecords
                .Where(b => b.ReservationId != null && reservationIds.Contains(b.ReservationId))
                .ToListAsync();

            var toRefund = charges.Where(c => c.RefundableAmount > 0).ToList();
            foreach (var charge in charges.Where(c => c.IsOutstanding))
            {
                // An unpaid charge for a class that won't happen is cleared rather than left as a balance.
                charge.AdjustedAmount = -charge.Amount;
                charge.PaymentStatus = BillingPaymentStatus.Waived;
            }

            foreach (var reservation in registrants)
            {
                var paid = toRefund.Any(c => c.ReservationId == reservation.ReservationId);
                reservation.CancelReservation();
                await NotificationEvents.QueueSessionCancelledAsync(db, reservation, session, reason, paid && canRefund);
            }

            session.ReservedCount = 0;
            session.IsCancelled = true;
            session.CancellationReason = reason;
            session.CancelledAt = DateTime.UtcNow;

            await NotificationEvents.QueueStaffNoticeAsync(db, session.InstructorId, "Class cancelled",
                $"{programName} on {When(session.StartTime, session.EndTime)} was cancelled. Reason: {reason}.", "/attendance");
            await db.SaveChangesAsync();

            var refunded = 0;
            var notRefunded = 0;
            foreach (var charge in toRefund)
            {
                if (!canRefund)
                {
                    notRefunded++;
                    continue;
                }

                var result = await BillingAdjustmentService.RequestAsync(db, gateway, actingUserId, charge.TransactionId,
                    AdjustmentType.Refund, charge.RefundableAmount, $"{programName} on {session.StartTime:MMM d} was cancelled: {reason}");
                if (result.Outcome == AdjustmentOutcome.Applied)
                {
                    refunded++;
                }
                else
                {
                    notRefunded++;
                }
            }

            await AuditService.LogAsync(AuditCategory.Facility, "SessionCancelled",
                $"{programName} session #{sessionId} ({When(session.StartTime, session.EndTime)}) cancelled: {reason}. {registrants.Count} registration(s) cancelled, {refunded} refunded, {notRefunded} refund(s) outstanding.",
                AuditSeverity.Warning, "ProgramSession", sessionId.ToString());

            var message = $"{programName} cancelled. {registrants.Count} registration{(registrants.Count == 1 ? "" : "s")} cancelled and notified.";
            if (refunded > 0)
            {
                message += $" {refunded} payment{(refunded == 1 ? "" : "s")} refunded.";
            }

            if (notRefunded > 0)
            {
                message += $" {notRefunded} paid registration{(notRefunded == 1 ? "" : "s")} still need{(notRefunded == 1 ? "s" : "")} a refund. Raise it from Refunds & Adjustments.";
            }

            return new SessionScheduleResult(true, message, Array.Empty<string>(), sessionId);
        }

        // ---- Reading ----------------------------------------------------------------------------------------

        public static async Task<List<SessionRow>> GetSessionsAsync(WellnessCenterContext db, DateTime from, DateTime? to, bool includeCancelled)
        {
            var query = db.ProgramSessions.IgnoreQueryFilters().AsNoTracking().Where(s => s.EndTime >= from);
            if (to is DateTime end)
            {
                query = query.Where(s => s.StartTime < end);
            }

            if (!includeCancelled)
            {
                query = query.Where(s => !s.IsCancelled);
            }

            var sessions = await query.OrderBy(s => s.StartTime).ToListAsync();
            if (sessions.Count == 0)
            {
                return new List<SessionRow>();
            }

            var sessionIds = sessions.Select(s => s.SessionId).ToList();
            var counts = await db.Reservations.AsNoTracking()
                .Where(r => sessionIds.Contains(r.ProgramSessionId)
                    && (r.Status == ReservationStatus.Confirmed || r.Status == ReservationStatus.Waitlisted))
                .GroupBy(r => new { r.ProgramSessionId, r.Status })
                .Select(g => new { g.Key.ProgramSessionId, g.Key.Status, Count = g.Count() })
                .ToListAsync();

            var programs = await db.ServiceCatalogs.AsNoTracking().ToDictionaryAsync(s => s.ServiceId);
            var instructorIds = sessions.Select(s => s.InstructorId).Distinct().ToList();
            var instructors = await db.Staff.AsNoTracking().Where(s => instructorIds.Contains(s.UserId)).ToDictionaryAsync(s => s.UserId);
            var held = await StaffScheduleService.LoadHeldAsync(db, instructorIds);

            var rows = new List<SessionRow>();
            foreach (var session in sessions)
            {
                programs.TryGetValue(session.ServiceId, out var program);
                instructors.TryGetValue(session.InstructorId, out var instructor);
                var warnings = new List<string>();

                if (!session.IsCancelled && instructor is not null)
                {
                    if (instructor.Status != StaffStatus.Active)
                    {
                        warnings.Add($"{instructor.Name} is {(instructor.Status == StaffStatus.OnLeave ? "on leave" : "inactive")}; reassign this session.");
                    }

                    var gaps = StaffScheduleService.Gaps(StaffScheduleService.SplitRequirements(program?.ProviderQualifications), held[instructor.UserId], session.StartTime);
                    if (gaps.Count > 0)
                    {
                        warnings.Add($"Instructor missing: {string.Join(", ", gaps)}.");
                    }
                }

                rows.Add(new SessionRow(session, program?.ServiceName ?? "Unknown program", instructor?.Name ?? "Unassigned",
                    counts.Where(c => c.ProgramSessionId == session.SessionId && c.Status == ReservationStatus.Confirmed).Sum(c => c.Count),
                    counts.Where(c => c.ProgramSessionId == session.SessionId && c.Status == ReservationStatus.Waitlisted).Sum(c => c.Count),
                    warnings));
            }

            return rows;
        }
    }
}
