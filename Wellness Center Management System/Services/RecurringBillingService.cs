using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services.Payments;

namespace Wellness_Center_Management_System.Services
{
    public enum ScheduleOutcome
    {
        Done,
        NotAllowed,
        NotFound,
        Invalid,
        InvalidCard,
        Conflict
    }

    public sealed record ScheduleResult(ScheduleOutcome Outcome, string Message);

    public sealed record BillingRunSummary(int Due, int Succeeded, int Failed, decimal Collected);

    public sealed record ScheduleRow(
        BillingSchedule Schedule, string MemberName, string PlanName, decimal PlanPrice, PlanBillingFrequency PlanFrequency,
        decimal OutstandingDue, bool IsDue)
    {
        // The agreement no longer matches the plan the member is on today.
        public bool DiffersFromPlan => Schedule.Amount != PlanPrice || Schedule.Frequency != PlanFrequency;
    }

    // Recurring membership billing: schedules follow the agreement they were created with, and only managers run them.
    public static class RecurringBillingService
    {
        public static async Task<List<ScheduleRow>> GetSchedulesAsync(WellnessCenterContext db)
        {
            var schedules = await db.BillingSchedules.AsNoTracking()
                .OrderBy(s => s.Status == BillingScheduleStatus.Cancelled)
                .ThenBy(s => s.NextBillingDate)
                .ToListAsync();

            var memberIds = schedules.Select(s => s.MemberId).Distinct().ToList();
            var planIds = schedules.Select(s => s.PlanId).Distinct().ToList();
            var names = await db.Members.AsNoTracking()
                .Where(m => memberIds.Contains(m.UserId))
                .ToDictionaryAsync(m => m.UserId, m => m.Name);
            var plans = await db.MembershipPlans.AsNoTracking()
                .Where(p => planIds.Contains(p.PlanId))
                .ToDictionaryAsync(p => p.PlanId);
            var owed = (await db.BillingRecords.AsNoTracking()
                .Where(b => memberIds.Contains(b.MemberId)
                    && (b.PaymentStatus == BillingPaymentStatus.Pending || b.PaymentStatus == BillingPaymentStatus.Failed))
                .ToListAsync())
                .GroupBy(b => b.MemberId)
                .ToDictionary(g => g.Key, g => g.Sum(b => b.AmountDue));

            var today = DateTime.Today;
            return schedules.Select(s =>
            {
                plans.TryGetValue(s.PlanId, out var plan);
                return new ScheduleRow(
                    s,
                    names.GetValueOrDefault(s.MemberId, "Unknown member"),
                    plan?.PlanName ?? "Removed plan",
                    plan?.Price ?? s.Amount,
                    plan?.BillingFrequency ?? s.Frequency,
                    owed.GetValueOrDefault(s.MemberId),
                    s.IsLive && s.NextBillingDate.Date <= today);
            }).ToList();
        }

        // Members who could be put on recurring billing: an active plan and no live agreement yet.
        public static async Task<List<Member>> GetEnrollableMembersAsync(WellnessCenterContext db)
        {
            var enrolled = await db.BillingSchedules.AsNoTracking()
                .Where(s => s.Status != BillingScheduleStatus.Cancelled)
                .Select(s => s.MemberId)
                .ToListAsync();

            return await db.Members.AsNoTracking()
                .Include(m => m.MembershipPlan)
                .Where(m => m.MembershipPlanId != null
                    && m.MembershipStatus != MemberMembershipStatus.Inactive
                    && !enrolled.Contains(m.UserId))
                .OrderBy(m => m.Name)
                .ToListAsync();
        }

        // Records a billing agreement from the member's current plan. The first charge falls one period from today.
        public static async Task<ScheduleResult> EnrollAsync(
            WellnessCenterContext db, IPaymentGateway gateway, int actingUserId, int memberId, CardDetails card)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return new ScheduleResult(ScheduleOutcome.NotAllowed, "Only a manager can set up recurring billing.");
            }

            var member = await db.Members.Include(m => m.MembershipPlan).FirstOrDefaultAsync(m => m.UserId == memberId);
            if (member is null)
            {
                return new ScheduleResult(ScheduleOutcome.NotFound, "That member could not be found.");
            }

            if (member.MembershipPlan is not { } plan)
            {
                return new ScheduleResult(ScheduleOutcome.Invalid, "The member has no membership plan to bill.");
            }

            if (member.MembershipStatus == MemberMembershipStatus.Inactive)
            {
                return new ScheduleResult(ScheduleOutcome.Invalid, "The membership is inactive.");
            }

            if (await db.BillingSchedules.AnyAsync(s => s.MemberId == memberId && s.Status != BillingScheduleStatus.Cancelled))
            {
                return new ScheduleResult(ScheduleOutcome.Invalid, "This member already has a recurring billing schedule.");
            }

            var token = await gateway.TokenizeAsync(card);
            if (!token.Success)
            {
                return new ScheduleResult(ScheduleOutcome.InvalidCard, token.Error ?? "The card could not be read.");
            }

            var newSchedule = new BillingSchedule
            {
                MemberId = memberId,
                PlanId = plan.PlanId,
                Frequency = plan.BillingFrequency,
                Amount = plan.Price,
                StartDate = DateTime.Today,
                NextBillingDate = BillingSchedule.AddPeriod(DateTime.Today, plan.BillingFrequency),
                Status = BillingScheduleStatus.Active,
                PaymentToken = token.Token!,
                CardBrand = token.Brand,
                CardLast4 = token.Last4,
                CreatedByStaffId = actingUserId
            };
            db.BillingSchedules.Add(newSchedule);
            await NotificationEvents.QueueScheduleChangeAsync(db, newSchedule, "Recurring billing set up",
                $"Your {plan.PlanName} membership will be billed {plan.Price:C} {plan.BillingFrequency.ToString().ToLowerInvariant()} to your {token.Brand} card ending {token.Last4}. The first charge is on {newSchedule.NextBillingDate:MMM d, yyyy}.");
            await db.SaveChangesAsync();

            return new ScheduleResult(ScheduleOutcome.Done,
                $"{member.Name} is now billed {plan.Price:C} {plan.BillingFrequency.ToString().ToLowerInvariant()}, starting {BillingSchedule.AddPeriod(DateTime.Today, plan.BillingFrequency):MMM d, yyyy}.");
        }

        // Charges every live schedule that has come due (or just one). Each is charged at most once per run,
        // and a schedule that is several periods behind catches up one period per run.
        public static async Task<(ScheduleResult Result, BillingRunSummary Summary)> RunDueAsync(
            WellnessCenterContext db, IPaymentGateway gateway, int actingUserId, int? onlyScheduleId = null)
        {
            var none = new BillingRunSummary(0, 0, 0, 0m);
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return (new ScheduleResult(ScheduleOutcome.NotAllowed, "Only a manager can run recurring billing."), none);
            }

            var today = DateTime.Today;
            var due = await db.BillingSchedules
                .Where(s => (s.Status == BillingScheduleStatus.Active || s.Status == BillingScheduleStatus.PastDue)
                    && s.NextBillingDate <= today
                    && db.Members.Any(m => m.UserId == s.MemberId && m.MembershipStatus == MemberMembershipStatus.Active)
                    && (onlyScheduleId == null || s.ScheduleId == onlyScheduleId))
                .OrderBy(s => s.NextBillingDate)
                .ToListAsync();

            var plans = await db.MembershipPlans.AsNoTracking().ToDictionaryAsync(p => p.PlanId, p => p.PlanName);
            int succeeded = 0, failed = 0, skipped = 0;
            var collected = 0m;

            foreach (var schedule in due)
            {
                // Claim the schedule first: if another run got to it, this save fails before any money is moved.
                schedule.LastResult = "Processing";
                try
                {
                    await db.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    skipped++;
                    db.Entry(schedule).State = EntityState.Detached;
                    continue;
                }

                var quote = new ChargeQuote(
                    schedule.Amount,
                    $"{plans.GetValueOrDefault(schedule.PlanId, "Membership")} membership ({schedule.Frequency})",
                    BillingChargeType.Membership, null, null);

                var result = await BillingService.ChargeAndRecordAsync(
                    db, gateway, schedule.MemberId, quote, schedule.PaymentToken,
                    schedule.CardBrand, schedule.CardLast4, actingUserId, schedule);

                if (result.Outcome == PaymentOutcome.Approved)
                {
                    succeeded++;
                    collected += quote.Amount;
                }
                else
                {
                    failed++;
                }
            }

            var summary = new BillingRunSummary(due.Count, succeeded, failed, collected);
            var message = due.Count == 0
                ? "No schedules are due."
                : $"Billing run finished: {succeeded} approved ({collected:C}), {failed} failed"
                    + (skipped > 0 ? $", {skipped} skipped because another run had them." : ".");
            return (new ScheduleResult(ScheduleOutcome.Done, message), summary);
        }

        // Moves a schedule on after a charge: success advances the date, failure keeps it due for the next run.
        internal static void ApplyResult(BillingSchedule schedule, bool success, string? failureReason)
        {
            schedule.LastBilledAt = DateTime.UtcNow;

            if (success)
            {
                schedule.NextBillingDate = BillingSchedule.AddPeriod(schedule.NextBillingDate.Date, schedule.Frequency);
                schedule.ConsecutiveFailures = 0;
                schedule.Status = BillingScheduleStatus.Active;
                schedule.LastResult = "Paid";
                return;
            }

            schedule.ConsecutiveFailures++;
            schedule.Status = schedule.ConsecutiveFailures >= BillingSchedule.MaxFailedAttempts
                ? BillingScheduleStatus.Paused
                : BillingScheduleStatus.PastDue;
            schedule.LastResult = BillingService.Truncate($"Failed: {failureReason}", 200);
        }

        public static async Task<ScheduleResult> SetStatusAsync(
            WellnessCenterContext db, int actingUserId, int scheduleId, BillingScheduleStatus status)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return new ScheduleResult(ScheduleOutcome.NotAllowed, "Only a manager can change a billing schedule.");
            }

            var schedule = await db.BillingSchedules.FirstOrDefaultAsync(s => s.ScheduleId == scheduleId);
            if (schedule is null)
            {
                return new ScheduleResult(ScheduleOutcome.NotFound, "That schedule could not be found.");
            }

            if (schedule.Status == BillingScheduleStatus.Cancelled)
            {
                return new ScheduleResult(ScheduleOutcome.Invalid, "A cancelled schedule can't be changed. Set up a new one instead.");
            }

            switch (status)
            {
                case BillingScheduleStatus.Paused:
                    schedule.Status = BillingScheduleStatus.Paused;
                    break;
                case BillingScheduleStatus.Cancelled:
                    schedule.Status = BillingScheduleStatus.Cancelled;
                    break;
                case BillingScheduleStatus.Active:
                    schedule.Status = BillingScheduleStatus.Active;
                    schedule.ConsecutiveFailures = 0;
                    break;
                default:
                    return new ScheduleResult(ScheduleOutcome.Invalid, "That status can't be set directly.");
            }

            var (subject, body) = status switch
            {
                BillingScheduleStatus.Paused => ("Recurring billing paused", "Automatic billing for your membership has been paused. Contact the front desk with any questions."),
                BillingScheduleStatus.Cancelled => ("Recurring billing stopped", "Automatic billing for your membership has been cancelled."),
                _ => ("Recurring billing resumed", $"Automatic billing for your membership has resumed. The next charge is on {schedule.NextBillingDate:MMM d, yyyy}.")
            };
            await NotificationEvents.QueueScheduleChangeAsync(db, schedule, subject, body);

            return await SaveAsync(db, "Schedule updated.");
        }

        // Brings the agreement in line with the plan the member is on now (price and frequency).
        public static async Task<ScheduleResult> SyncToPlanAsync(WellnessCenterContext db, int actingUserId, int scheduleId)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return new ScheduleResult(ScheduleOutcome.NotAllowed, "Only a manager can change a billing schedule.");
            }

            var schedule = await db.BillingSchedules.FirstOrDefaultAsync(s => s.ScheduleId == scheduleId);
            if (schedule is null || schedule.Status == BillingScheduleStatus.Cancelled)
            {
                return new ScheduleResult(ScheduleOutcome.NotFound, "That schedule could not be found.");
            }

            var plan = await (
                from m in db.Members.AsNoTracking()
                join p in db.MembershipPlans.AsNoTracking() on m.MembershipPlanId equals p.PlanId
                where m.UserId == schedule.MemberId
                select p
            ).FirstOrDefaultAsync();
            if (plan is null)
            {
                return new ScheduleResult(ScheduleOutcome.Invalid, "The member no longer has a membership plan.");
            }

            schedule.PlanId = plan.PlanId;
            schedule.Amount = plan.Price;
            schedule.Frequency = plan.BillingFrequency;
            await NotificationEvents.QueueScheduleChangeAsync(db, schedule, "Your billing amount changed",
                $"Your recurring billing now follows the {plan.PlanName} plan: {plan.Price:C} {plan.BillingFrequency.ToString().ToLowerInvariant()}, starting with the charge on {schedule.NextBillingDate:MMM d, yyyy}.");
            return await SaveAsync(db, $"Schedule now follows the {plan.PlanName} plan: {plan.Price:C} {plan.BillingFrequency.ToString().ToLowerInvariant()}.");
        }

        // Replaces the card on a schedule, for example after repeated failures. Clears the failure count so billing resumes.
        public static async Task<ScheduleResult> UpdatePaymentMethodAsync(
            WellnessCenterContext db, IPaymentGateway gateway, int actingUserId, int scheduleId, CardDetails card)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return new ScheduleResult(ScheduleOutcome.NotAllowed, "Only a manager can change a billing schedule.");
            }

            var schedule = await db.BillingSchedules.FirstOrDefaultAsync(s => s.ScheduleId == scheduleId);
            if (schedule is null || schedule.Status == BillingScheduleStatus.Cancelled)
            {
                return new ScheduleResult(ScheduleOutcome.NotFound, "That schedule could not be found.");
            }

            var token = await gateway.TokenizeAsync(card);
            if (!token.Success)
            {
                return new ScheduleResult(ScheduleOutcome.InvalidCard, token.Error ?? "The card could not be read.");
            }

            schedule.PaymentToken = token.Token!;
            schedule.CardBrand = token.Brand;
            schedule.CardLast4 = token.Last4;
            schedule.ConsecutiveFailures = 0;
            schedule.Status = BillingScheduleStatus.Active;
            schedule.LastResult = "Payment method updated";
            await NotificationEvents.QueueScheduleChangeAsync(db, schedule, "Payment method updated",
                $"The card used for your membership billing is now your {token.Brand} card ending {token.Last4}.");
            return await SaveAsync(db, $"Payment method updated to {token.Brand} ending {token.Last4}.");
        }

        private static async Task<ScheduleResult> SaveAsync(WellnessCenterContext db, string successMessage)
        {
            try
            {
                await db.SaveChangesAsync();
                return new ScheduleResult(ScheduleOutcome.Done, successMessage);
            }
            catch (DbUpdateConcurrencyException)
            {
                return new ScheduleResult(ScheduleOutcome.Conflict, "The schedule was changed by someone else. Reload and try again.");
            }
        }
    }
}
