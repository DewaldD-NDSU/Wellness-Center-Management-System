using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public enum MembershipStage
    {
        Submitted,
        AutoApproved,
        Approved,
        Rejected,
        Withdrawn,
        Applied
    }

    // Turns things that happen in the app (a booking, a payment, a membership decision) into notifications.
    // The Queue methods only add to the context, so the caller saves them together with the change they describe.
    public static class NotificationEvents
    {
        public static int ReminderLeadHours => FacilityRules.Int(SettingCatalog.ReminderLeadHours);
        public static int RenewalNoticeDays => FacilityRules.Int(SettingCatalog.RenewalNoticeDays);

        // Dependents don't have a login of their own, so their notices go to the primary guardian.
        private sealed record Target(int UserId, string? Dependent);

        private static async Task<Target> ResolveAsync(WellnessCenterContext db, int memberId)
        {
            var member = await db.Members.AsNoTracking()
                .Where(m => m.UserId == memberId)
                .Select(m => new { m.Name, m.LinkedHouseholdId })
                .FirstOrDefaultAsync();

            if (member?.LinkedHouseholdId is int householdId)
            {
                var guardianId = await db.Households.AsNoTracking()
                    .Where(h => h.HouseholdId == householdId)
                    .Select(h => h.PrimaryGuardianId)
                    .FirstOrDefaultAsync();
                if (guardianId != 0 && guardianId != memberId)
                {
                    return new Target(guardianId, member.Name);
                }
            }

            return new Target(memberId, null);
        }

        private static Task<Notification?> QueueForMemberAsync(
            WellnessCenterContext db, int memberId, NotificationCategory category, string subject, string body,
            string link, string? dedupeKey = null) =>
            QueueForAsync(db, ResolveAsync(db, memberId), category, subject, body, link, dedupeKey);

        private static async Task<Notification?> QueueForAsync(
            WellnessCenterContext db, Task<Target> target, NotificationCategory category, string subject, string body,
            string link, string? dedupeKey)
        {
            var resolved = await target;
            if (resolved.Dependent is not null)
            {
                subject = $"{resolved.Dependent}: {subject}";
                body = $"This is about {resolved.Dependent}. {body}";
            }

            return await NotificationService.QueueAsync(db, resolved.UserId, category, subject, body, link, dedupeKey);
        }

        private static string When(DateTime local) => local.ToString("ddd, MMM d 'at' h:mm tt");

        private static async Task<string> ServiceNameAsync(WellnessCenterContext db, int serviceId) =>
            await db.ServiceCatalogs.AsNoTracking().Where(s => s.ServiceId == serviceId).Select(s => s.ServiceName).FirstOrDefaultAsync()
            ?? "your session";

        // ---- Reservations -----------------------------------------------------------------------------------

        public static async Task QueueReservationBookedAsync(WellnessCenterContext db, Reservation reservation, ProgramSession session)
        {
            var name = await ServiceNameAsync(db, session.ServiceId);

            if (reservation.Status == ReservationStatus.Waitlisted)
            {
                var position = await db.Reservations.CountAsync(r =>
                    r.ProgramSessionId == session.SessionId && r.Status == ReservationStatus.Waitlisted
                    && r.ReservationId <= reservation.ReservationId);
                await QueueForMemberAsync(db, reservation.MemberId, NotificationCategory.Waitlist,
                    $"Added to the waitlist: {name}",
                    $"{name} on {When(session.StartTime)} is full. You are number {position} on the waitlist, and we'll notify you if a spot opens.",
                    "/my-reservations");
                return;
            }

            await QueueForMemberAsync(db, reservation.MemberId, NotificationCategory.Reservation,
                $"Reservation confirmed: {name}",
                $"You're registered for {name} on {When(session.StartTime)} in {session.RoomLocation}.",
                "/my-reservations");
        }

        public static async Task QueueReservationCancelledAsync(
            WellnessCenterContext db, Reservation reservation, ProgramSession session, bool wasWaitlisted)
        {
            var name = await ServiceNameAsync(db, session.ServiceId);
            await QueueForMemberAsync(db, reservation.MemberId, NotificationCategory.Reservation,
                wasWaitlisted ? $"Waitlist spot cancelled: {name}" : $"Reservation cancelled: {name}",
                $"{(wasWaitlisted ? "Your waitlist spot" : "Your reservation")} for {name} on {When(session.StartTime)} was cancelled.",
                "/my-reservations");
        }

        public static async Task QueueWaitlistPromotedAsync(WellnessCenterContext db, Reservation reservation, ProgramSession session)
        {
            var name = await ServiceNameAsync(db, session.ServiceId);
            await QueueForMemberAsync(db, reservation.MemberId, NotificationCategory.Waitlist,
                $"A spot opened up: {name}",
                $"Good news! You moved off the waitlist and are now confirmed for {name} on {When(session.StartTime)} in {session.RoomLocation}.",
                "/my-reservations");
        }

        // ---- Class schedule changes -------------------------------------------------------------------------

        public static async Task QueueSessionChangedAsync(
            WellnessCenterContext db, Reservation reservation, ProgramSession session, string whatChanged)
        {
            var name = await ServiceNameAsync(db, session.ServiceId);
            await QueueForMemberAsync(db, reservation.MemberId, NotificationCategory.Reservation,
                $"Schedule change: {name}",
                $"{name} has changed. Now: {When(session.StartTime)} – {session.EndTime:h:mm tt} in {session.RoomLocation}. {whatChanged} " +
                "Your registration stays in place; cancel it from My Reservations if the new time doesn't work.",
                "/my-reservations");
        }

        public static async Task QueueSessionCancelledAsync(
            WellnessCenterContext db, Reservation reservation, ProgramSession session, string reason, bool refundFollows)
        {
            var name = await ServiceNameAsync(db, session.ServiceId);
            await QueueForMemberAsync(db, reservation.MemberId, NotificationCategory.Reservation,
                $"Class cancelled: {name}",
                $"{name} on {When(session.StartTime)} has been cancelled. Reason: {reason}." +
                (refundFollows ? " Any payment you made is being refunded." : string.Empty),
                "/classes");
        }

        // Tells a staff member about something they were scheduled for.
        public static Task QueueStaffNoticeAsync(WellnessCenterContext db, int staffId, string subject, string body, string link) =>
            NotificationService.QueueAsync(db, staffId, NotificationCategory.Reminder, subject, body, link);

        // ---- Trainer appointments ---------------------------------------------------------------------------

        public static async Task QueueAppointmentBookedAsync(WellnessCenterContext db, TrainerAppointment appointment)
        {
            var trainer = await UserNameAsync(db, appointment.TrainerId);
            var member = await UserNameAsync(db, appointment.MemberId);
            var details = $"{appointment.SessionType} on {When(appointment.DateTime)} ({appointment.DurationMinutes} min)";

            await QueueForMemberAsync(db, appointment.MemberId, NotificationCategory.Appointment,
                $"Appointment confirmed: {appointment.SessionType}",
                $"Your {details} with {trainer} is booked.",
                "/my-appointments");

            await NotificationService.QueueAsync(db, appointment.TrainerId, NotificationCategory.Appointment,
                $"New appointment: {appointment.SessionType}",
                $"{member} booked {details}.",
                "/trainer-schedule");
        }

        public static async Task QueueAppointmentRescheduledAsync(
            WellnessCenterContext db, TrainerAppointment appointment, DateTime previousStart)
        {
            var trainer = await UserNameAsync(db, appointment.TrainerId);
            var member = await UserNameAsync(db, appointment.MemberId);
            var details = $"{appointment.SessionType} moved from {When(previousStart)} to {When(appointment.DateTime)} ({appointment.DurationMinutes} min)";

            await QueueForMemberAsync(db, appointment.MemberId, NotificationCategory.Appointment,
                $"Appointment rescheduled: {appointment.SessionType}",
                $"Your {details} with {trainer}.",
                "/my-appointments");

            await NotificationService.QueueAsync(db, appointment.TrainerId, NotificationCategory.Appointment,
                $"Appointment rescheduled: {appointment.SessionType}",
                $"{member}'s {details}.",
                "/trainer-schedule");
        }

        public static async Task QueueAppointmentCancelledAsync(
            WellnessCenterContext db, TrainerAppointment appointment, int actingUserId)
        {
            var trainer = await UserNameAsync(db, appointment.TrainerId);
            var member = await UserNameAsync(db, appointment.MemberId);
            var details = $"{appointment.SessionType} on {When(appointment.DateTime)}";

            await QueueForMemberAsync(db, appointment.MemberId, NotificationCategory.Appointment,
                $"Appointment cancelled: {appointment.SessionType}",
                actingUserId == appointment.MemberId
                    ? $"Your {details} with {trainer} was cancelled."
                    : $"Your {details} with {trainer} was cancelled by the center. You can book another time under Trainers.",
                "/my-appointments");

            if (actingUserId != appointment.TrainerId)
            {
                await NotificationService.QueueAsync(db, appointment.TrainerId, NotificationCategory.Appointment,
                    $"Appointment cancelled: {appointment.SessionType}",
                    $"The {details} with {member} was cancelled. The time is open again.",
                    "/trainer-schedule");
            }
        }

        private static async Task<string> UserNameAsync(WellnessCenterContext db, int userId) =>
            await db.Users.AsNoTracking().Where(u => u.UserId == userId).Select(u => u.Name).FirstOrDefaultAsync() ?? "your trainer";

        // ---- Billing ----------------------------------------------------------------------------------------

        public static Task QueuePaymentResultAsync(WellnessCenterContext db, BillingRecord record, BillingSchedule? schedule)
        {
            var what = string.IsNullOrWhiteSpace(record.Description) ? "your charge" : record.Description;

            if (record.PaymentStatus == BillingPaymentStatus.Paid)
            {
                return QueueForMemberAsync(db, record.MemberId, NotificationCategory.Billing,
                    $"Payment received: {record.NetAmount:C}",
                    $"We received your payment of {record.NetAmount:C} for {what}. A receipt is available in your billing history.",
                    "/billing");
            }

            var paused = schedule is { Status: BillingScheduleStatus.Paused }
                ? " Automatic billing has been paused after repeated failures, so please contact the front desk."
                : string.Empty;
            return QueueForMemberAsync(db, record.MemberId, NotificationCategory.Billing,
                $"Payment failed: {record.NetAmount:C}",
                $"We couldn't process your payment of {record.NetAmount:C} for {what}: {record.FailureReason ?? "the payment was declined"}.{paused}",
                "/billing");
        }

        public static Task QueueAdjustmentAppliedAsync(WellnessCenterContext db, BillingAdjustment adjustment, BillingRecord record)
        {
            var what = string.IsNullOrWhiteSpace(record.Description) ? "a charge" : record.Description;
            var (subject, body) = adjustment.Type switch
            {
                AdjustmentType.Refund => ($"Refund approved: {adjustment.Amount:C}",
                    $"A refund of {adjustment.Amount:C} for {what} was approved and returned to your original payment method."),
                AdjustmentType.Credit => ($"Credit applied: {adjustment.Amount:C}",
                    $"A credit of {adjustment.Amount:C} was applied to {what}."),
                _ => ($"Fee added: {adjustment.Amount:C}",
                    $"A fee of {adjustment.Amount:C} was added to {what}.")
            };

            return QueueForMemberAsync(db, record.MemberId, NotificationCategory.Billing, subject, body, "/billing");
        }

        public static Task QueueScheduleChangeAsync(WellnessCenterContext db, BillingSchedule schedule, string subject, string body) =>
            QueueForMemberAsync(db, schedule.MemberId, NotificationCategory.Billing, subject, body, "/billing");

        // ---- Membership requests ----------------------------------------------------------------------------

        public static Task QueueMembershipRequestAsync(WellnessCenterContext db, MembershipRequest request, MembershipStage stage)
        {
            var kind = request.Type switch
            {
                MembershipRequestType.Hold => "hold",
                MembershipRequestType.Cancellation => "cancellation",
                _ => "plan change"
            };

            var (subject, body) = stage switch
            {
                MembershipStage.Submitted => ($"Membership {kind} request received",
                    $"Your {kind} request was sent to a manager for approval. We'll let you know the decision."),
                MembershipStage.AutoApproved => ($"Membership {kind} approved",
                    $"Your {kind} request was approved. {MembershipChangeService.DescribeProgress(request)}"),
                MembershipStage.Approved => ($"Membership {kind} approved",
                    $"A manager approved your {kind} request. {MembershipChangeService.DescribeProgress(request)}"),
                MembershipStage.Rejected => ($"Membership {kind} not approved",
                    $"A manager did not approve your {kind} request.{(string.IsNullOrWhiteSpace(request.DecisionNote) ? string.Empty : " Reason: " + request.DecisionNote)}"),
                MembershipStage.Withdrawn => ($"Membership {kind} request withdrawn",
                    $"Your {kind} request was withdrawn."),
                _ => AppliedMessage(request, kind)
            };

            return QueueForMemberAsync(db, request.MemberId, NotificationCategory.Membership, subject, body, "/my-membership");
        }

        private static (string Subject, string Body) AppliedMessage(MembershipRequest request, string kind) => request.Status switch
        {
            MembershipRequestStatus.InEffect => ("Your membership hold has started",
                $"Your membership is on hold until {request.EndDate:MMM d, yyyy}, and billing is paused."),
            MembershipRequestStatus.Completed when request.Type == MembershipRequestType.Hold => ("Your membership hold has ended",
                $"{request.ResultNote} Welcome back!"),
            MembershipRequestStatus.Completed when request.Type == MembershipRequestType.Cancellation => ("Your membership was cancelled",
                request.ResultNote ?? "Your membership was cancelled."),
            MembershipRequestStatus.Completed => ("Your membership plan was changed",
                request.ResultNote ?? "Your membership plan was changed."),
            _ => ($"Membership {kind} could not be completed", request.ResultNote ?? "The request could not be carried out.")
        };

        // ---- Reminders and renewal notices (run by the worker) ----------------------------------------------

        // Creates any reminder or renewal notice that is now due. Each is created once, however often this runs.
        public static async Task<int> GenerateScheduledAsync(WellnessCenterContext db)
        {
            var created = await GenerateSessionRemindersAsync(db)
                + await GenerateAppointmentRemindersAsync(db)
                + await GenerateRenewalNoticesAsync(db);

            if (created > 0)
            {
                await db.SaveChangesAsync();
            }

            return created;
        }

        private static async Task<HashSet<string>> ExistingKeysAsync(WellnessCenterContext db, List<string> keys) =>
            keys.Count == 0
                ? new HashSet<string>()
                : (await db.Notifications.AsNoTracking()
                    .Where(n => n.DedupeKey != null && keys.Contains(n.DedupeKey))
                    .Select(n => n.DedupeKey!)
                    .Distinct()
                    .ToListAsync()).ToHashSet();

        private static async Task<int> GenerateSessionRemindersAsync(WellnessCenterContext db)
        {
            var now = DateTime.Now;
            var due = await (
                from r in db.Reservations.AsNoTracking()
                join s in db.ProgramSessions.AsNoTracking() on r.ProgramSessionId equals s.SessionId
                join svc in db.ServiceCatalogs.AsNoTracking() on s.ServiceId equals svc.ServiceId
                where r.Status == ReservationStatus.Confirmed && s.StartTime > now && s.StartTime <= now.AddHours(ReminderLeadHours)
                select new { r.ReservationId, r.MemberId, s.StartTime, s.RoomLocation, svc.ServiceName }
            ).ToListAsync();

            var done = await ExistingKeysAsync(db, due.Select(d => $"reminder:res:{d.ReservationId}").ToList());
            var created = 0;
            foreach (var item in due.Where(d => !done.Contains($"reminder:res:{d.ReservationId}")))
            {
                var note = await QueueForMemberAsync(db, item.MemberId, NotificationCategory.Reminder,
                    $"Reminder: {item.ServiceName} {item.StartTime:ddd h:mm tt}",
                    $"{item.ServiceName} starts on {When(item.StartTime)} in {item.RoomLocation}.",
                    "/my-reservations", $"reminder:res:{item.ReservationId}");
                created += note is null ? 0 : 1;
            }

            return created;
        }

        private static async Task<int> GenerateAppointmentRemindersAsync(WellnessCenterContext db)
        {
            var now = DateTime.Now;
            var due = await (
                from a in db.TrainerAppointments.AsNoTracking()
                join t in db.Staff.AsNoTracking() on a.TrainerId equals t.UserId
                where a.Status == TrainerAppointmentStatus.Scheduled && a.DateTime > now && a.DateTime <= now.AddHours(ReminderLeadHours)
                select new { a.AppointmentId, a.MemberId, a.DateTime, a.SessionType, TrainerName = t.Name }
            ).ToListAsync();

            var done = await ExistingKeysAsync(db, due.Select(d => $"reminder:appt:{d.AppointmentId}").ToList());
            var created = 0;
            foreach (var item in due.Where(d => !done.Contains($"reminder:appt:{d.AppointmentId}")))
            {
                var note = await QueueForMemberAsync(db, item.MemberId, NotificationCategory.Reminder,
                    $"Reminder: {item.SessionType} {item.DateTime:ddd h:mm tt}",
                    $"Your {item.SessionType} with {item.TrainerName} is on {When(item.DateTime)}.",
                    "/my-appointments", $"reminder:appt:{item.AppointmentId}");
                created += note is null ? 0 : 1;
            }

            return created;
        }

        private static async Task<int> GenerateRenewalNoticesAsync(WellnessCenterContext db)
        {
            var today = DateTime.Today;
            var last = today.AddDays(RenewalNoticeDays);
            var due = await (
                from s in db.BillingSchedules.AsNoTracking()
                join p in db.MembershipPlans.AsNoTracking() on s.PlanId equals p.PlanId
                where s.Status == BillingScheduleStatus.Active && s.NextBillingDate >= today && s.NextBillingDate <= last
                    && db.Members.Any(m => m.UserId == s.MemberId && m.MembershipStatus == MemberMembershipStatus.Active)
                select new { s.ScheduleId, s.MemberId, s.NextBillingDate, s.Amount, s.CardBrand, s.CardLast4, p.PlanName }
            ).ToListAsync();

            string Key(int id, DateTime date) => $"renewal:{id}:{date:yyyyMMdd}";
            var done = await ExistingKeysAsync(db, due.Select(d => Key(d.ScheduleId, d.NextBillingDate)).ToList());
            var created = 0;
            foreach (var item in due.Where(d => !done.Contains(Key(d.ScheduleId, d.NextBillingDate))))
            {
                var card = string.IsNullOrEmpty(item.CardLast4) ? string.Empty : $" to your {item.CardBrand} card ending {item.CardLast4}";
                var note = await QueueForMemberAsync(db, item.MemberId, NotificationCategory.Billing,
                    $"Membership renewal on {item.NextBillingDate:MMM d}",
                    $"Your {item.PlanName} membership renews on {item.NextBillingDate:dddd, MMM d}. {item.Amount:C} will be charged{card}.",
                    "/billing", Key(item.ScheduleId, item.NextBillingDate));
                created += note is null ? 0 : 1;
            }

            return created;
        }
    }
}
