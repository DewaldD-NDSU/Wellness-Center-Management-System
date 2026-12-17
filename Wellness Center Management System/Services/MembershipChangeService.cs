using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    // The facility's membership rules in one place, so the pages and the services can't drift apart.
    // The numbers are administrator settings (see SettingCatalog); these read the values in force right now.
    public static class MembershipPolicy
    {
        public static int HoldMinDays => FacilityRules.Int(SettingCatalog.HoldMinDays);
        public static int HoldMaxDays => FacilityRules.Int(SettingCatalog.HoldMaxDays);
        // Longer holds need a manager's approval.
        public static int HoldAutoApproveDays => FacilityRules.Int(SettingCatalog.HoldAutoApproveDays);
        // Total days of hold a member can use in any 12 months.
        public static int HoldYearlyLimitDays => FacilityRules.Int(SettingCatalog.HoldYearlyLimitDays);
        // Holds open up after the first stretch of a contract.
        public static int HoldMinMembershipDays => FacilityRules.Int(SettingCatalog.HoldMinMembershipDays);
        // How far ahead a hold or cancellation can be dated.
        public static int MaxDaysAhead => FacilityRules.Int(SettingCatalog.ChangeMaxDaysAhead);

        public static decimal MonthlyEquivalent(decimal price, PlanBillingFrequency frequency) => Math.Round(frequency switch
        {
            PlanBillingFrequency.Weekly => price * 52m / 12m,
            PlanBillingFrequency.Quarterly => price / 3m,
            PlanBillingFrequency.Annually => price / 12m,
            _ => price
        }, 2);

        public static decimal MonthlyEquivalent(MembershipPlan plan) => MonthlyEquivalent(plan.Price, plan.BillingFrequency);

        // Higher tier is an upgrade; within a tier the cheaper plan is the downgrade.
        public static PlanChangeKind Classify(MembershipPlan from, MembershipPlan to)
        {
            if (to.TierLevel != from.TierLevel)
            {
                return to.TierLevel > from.TierLevel ? PlanChangeKind.Upgrade : PlanChangeKind.Downgrade;
            }

            var difference = MonthlyEquivalent(to) - MonthlyEquivalent(from);
            return difference > 0 ? PlanChangeKind.Upgrade : difference < 0 ? PlanChangeKind.Downgrade : PlanChangeKind.Switch;
        }

        // The first day the member is free of the contract term; null when the plan has no commitment.
        public static DateTime? ContractEnd(DateTime? contractStart, MembershipPlan? plan) =>
            contractStart is DateTime start && plan is { MinimumCommitmentMonths: > 0 }
                ? start.Date.AddMonths(plan.MinimumCommitmentMonths)
                : null;

        // What an upgrade costs for the rest of the current billing period, worked out daily from what the member pays now.
        public static decimal Proration(BillingSchedule schedule, MembershipPlan to, DateTime today)
        {
            var remaining = (schedule.NextBillingDate.Date - today.Date).Days;
            if (remaining <= 0)
            {
                return 0m;
            }

            var oldDaily = MonthlyEquivalent(schedule.Amount, schedule.Frequency) * 12m / 365m;
            var newDaily = MonthlyEquivalent(to) * 12m / 365m;
            return Math.Max(0m, Math.Round((newDaily - oldDaily) * remaining, 2));
        }
    }

    public enum PlanChangeKind
    {
        Upgrade,
        Downgrade,
        Switch
    }

    public enum MembershipOutcome
    {
        // Sent for a manager's decision.
        Submitted,
        // Approved by policy or by a manager (it may take effect later).
        Approved,
        Rejected,
        Done,
        Invalid,
        NotAllowed,
        NotFound,
        Conflict
    }

    public sealed record MembershipResult(MembershipOutcome Outcome, string Message);

    // What the policy says about a request, worked out before anything is saved so the member sees it up front.
    public sealed record MembershipAssessment(
        bool Eligible, bool NeedsApproval, List<string> Problems, List<string> ApprovalReasons,
        DateTime EffectiveDate, DateTime? EndDate, decimal Fee, decimal Proration, MembershipPlan? ToPlan, PlanChangeKind? Kind);

    public sealed record PlanOption(MembershipPlan Plan, decimal MonthlyEquivalent, decimal MonthlyDifference, PlanChangeKind Kind);

    public sealed record MembershipOverview(
        Member Member, MembershipPlan? Plan, DateTime? ContractStart, DateTime? ContractEnd, bool InCommitment,
        decimal OutstandingDue, BillingSchedule? Schedule, MembershipRequest? OpenRequest, int HeldDaysLastYear,
        int DependentCount, List<MembershipRequest> History, Dictionary<int, string> PlanNames);

    public sealed record MembershipRequestRow(MembershipRequest Request, string MemberName, string? FromPlan, string? ToPlan);

    // Holds, cancellations and plan changes. Members ask; policy approves the straightforward ones; a manager decides the rest.
    // Approved requests update the membership status and billing when their date arrives.
    public static class MembershipChangeService
    {
        private const string AutomaticApprover = "Automatic (within policy)";

        // ---- Overview and options ---------------------------------------------------------------------------

        public static async Task<MembershipOverview?> GetOverviewAsync(WellnessCenterContext db, int memberId)
        {
            var member = await db.Members.AsNoTracking().Include(m => m.MembershipPlan)
                .FirstOrDefaultAsync(m => m.UserId == memberId);
            if (member is null)
            {
                return null;
            }

            var today = DateTime.Today;
            var contractStart = member.ContractStartDate ?? (member.MembershipPlanId is null ? null : member.CreatedAt.ToLocalTime().Date);
            var contractEnd = MembershipPolicy.ContractEnd(contractStart, member.MembershipPlan);
            var history = await db.MembershipRequests.AsNoTracking()
                .Where(r => r.MemberId == memberId)
                .OrderByDescending(r => r.RequestedAt)
                .ToListAsync();
            var planNames = await db.MembershipPlans.AsNoTracking().ToDictionaryAsync(p => p.PlanId, p => p.PlanName);

            var dependents = member.LinkedHouseholdId is int householdId
                && await db.Households.AnyAsync(h => h.HouseholdId == householdId && h.PrimaryGuardianId == memberId)
                    ? await db.Members.CountAsync(m => m.LinkedHouseholdId == householdId && m.UserId != memberId)
                    : 0;

            return new MembershipOverview(
                member, member.MembershipPlan, contractStart, contractEnd, contractEnd is DateTime end && end > today,
                await OutstandingDueAsync(db, memberId), await LiveScheduleAsync(db, memberId),
                history.FirstOrDefault(r => r.IsOpen), HeldDaysLastYear(history, today), dependents, history, planNames);
        }

        // Every active plan with what moving to it would change, for the comparison table.
        public static async Task<List<PlanOption>> GetPlanOptionsAsync(WellnessCenterContext db, int memberId)
        {
            var current = await db.Members.AsNoTracking().Where(m => m.UserId == memberId)
                .Select(m => m.MembershipPlan).FirstOrDefaultAsync();
            var plans = await db.MembershipPlans.AsNoTracking().Where(p => p.ActiveStatus).OrderBy(p => p.TierLevel).ThenBy(p => p.Price).ToListAsync();
            var currentMonthly = current is null ? 0m : MembershipPolicy.MonthlyEquivalent(current);

            return plans.Select(p => new PlanOption(
                p,
                MembershipPolicy.MonthlyEquivalent(p),
                MembershipPolicy.MonthlyEquivalent(p) - currentMonthly,
                current is null ? PlanChangeKind.Upgrade : MembershipPolicy.Classify(current, p))).ToList();
        }

        // ---- Assessments ------------------------------------------------------------------------------------

        public static async Task<MembershipAssessment> EvaluateHoldAsync(
            WellnessCenterContext db, int memberId, DateTime start, DateTime end)
        {
            var problems = new List<string>();
            var approval = new List<string>();
            var today = DateTime.Today;
            start = start.Date;
            end = end.Date;
            var days = (end - start).Days;

            var overview = await GetOverviewAsync(db, memberId);
            if (!CheckMember(overview, problems) || overview is null)
            {
                return Assessment(problems, approval, start, end);
            }

            if (overview.Member.MembershipStatus != MemberMembershipStatus.Active)
            {
                problems.Add(overview.Member.MembershipStatus == MemberMembershipStatus.Holding
                    ? "Your membership is already on hold."
                    : "Your membership is not active.");
            }

            if (overview.History.Any(r => r.Status is MembershipRequestStatus.Pending or MembershipRequestStatus.Approved or MembershipRequestStatus.InEffect))
            {
                problems.Add("You already have a membership request in progress.");
            }

            if (start < today)
            {
                problems.Add("The hold can't start in the past.");
            }
            else if (start > today.AddDays(MembershipPolicy.MaxDaysAhead))
            {
                problems.Add($"A hold can start at most {MembershipPolicy.MaxDaysAhead} days from now.");
            }

            if (days < MembershipPolicy.HoldMinDays)
            {
                problems.Add($"A hold must last at least {MembershipPolicy.HoldMinDays} days.");
            }
            else if (days > MembershipPolicy.HoldMaxDays)
            {
                problems.Add($"A hold can last at most {MembershipPolicy.HoldMaxDays} days.");
            }

            if (overview.ContractStart is DateTime contractStart && (start - contractStart.Date).Days < MembershipPolicy.HoldMinMembershipDays)
            {
                problems.Add($"Holds are available after your first {MembershipPolicy.HoldMinMembershipDays} days of membership.");
            }

            if (days <= MembershipPolicy.HoldMaxDays && overview.HeldDaysLastYear + Math.Max(days, 0) > MembershipPolicy.HoldYearlyLimitDays)
            {
                problems.Add($"Holds are limited to {MembershipPolicy.HoldYearlyLimitDays} days in 12 months, and you've already used {overview.HeldDaysLastYear}.");
            }

            if (days > MembershipPolicy.HoldAutoApproveDays)
            {
                approval.Add($"Holds longer than {MembershipPolicy.HoldAutoApproveDays} days need manager approval.");
            }

            if (overview.OutstandingDue > 0)
            {
                approval.Add($"There is an unpaid balance of {overview.OutstandingDue:C}.");
            }

            return Assessment(problems, approval, start, end);
        }

        public static async Task<MembershipAssessment> EvaluateCancellationAsync(
            WellnessCenterContext db, int memberId, DateTime effective)
        {
            var problems = new List<string>();
            var approval = new List<string>();
            var today = DateTime.Today;
            effective = effective.Date;
            var fee = 0m;

            var overview = await GetOverviewAsync(db, memberId);
            if (!CheckMember(overview, problems) || overview is null)
            {
                return Assessment(problems, approval, effective, null);
            }

            if (overview.Member.MembershipStatus == MemberMembershipStatus.Inactive)
            {
                problems.Add("Your membership is already inactive.");
            }

            if (overview.History.Any(r => r.Status is MembershipRequestStatus.Pending or MembershipRequestStatus.Approved))
            {
                problems.Add("You already have a membership request in progress.");
            }

            if (effective < today)
            {
                problems.Add("The cancellation can't be dated in the past.");
            }
            else if (effective > today.AddDays(MembershipPolicy.MaxDaysAhead))
            {
                problems.Add($"A cancellation can be dated at most {MembershipPolicy.MaxDaysAhead} days ahead.");
            }

            if (overview.ContractEnd is DateTime end && end > effective && overview.Plan is not null)
            {
                fee = MembershipPolicy.MonthlyEquivalent(overview.Plan);
                approval.Add($"Your {overview.Plan.PlanName} agreement runs until {end:MMM d, yyyy}. Leaving earlier needs manager approval and an early termination fee of {fee:C}.");
            }

            if (overview.OutstandingDue > 0)
            {
                approval.Add($"There is an unpaid balance of {overview.OutstandingDue:C}.");
            }

            return Assessment(problems, approval, effective, null, fee);
        }

        public static async Task<MembershipAssessment> EvaluatePlanChangeAsync(
            WellnessCenterContext db, int memberId, int toPlanId)
        {
            var problems = new List<string>();
            var approval = new List<string>();
            var today = DateTime.Today;
            var effective = today;
            var proration = 0m;
            PlanChangeKind? kind = null;

            var overview = await GetOverviewAsync(db, memberId);
            var toPlan = await db.MembershipPlans.AsNoTracking().FirstOrDefaultAsync(p => p.PlanId == toPlanId && p.ActiveStatus);
            if (!CheckMember(overview, problems) || overview is null)
            {
                return Assessment(problems, approval, effective, null, 0m, 0m, toPlan, kind);
            }

            if (overview.Member.MembershipStatus == MemberMembershipStatus.Holding)
            {
                problems.Add("Your membership is on hold. End the hold before changing plans.");
            }
            else if (overview.Member.MembershipStatus != MemberMembershipStatus.Active)
            {
                problems.Add("Your membership is not active.");
            }

            if (overview.History.Any(r => r.Status is MembershipRequestStatus.Pending or MembershipRequestStatus.Approved))
            {
                problems.Add("You already have a membership request in progress.");
            }

            if (toPlan is null)
            {
                problems.Add("That plan isn't available.");
            }
            else if (overview.Plan is { } current)
            {
                if (toPlan.PlanId == current.PlanId)
                {
                    problems.Add("That is already your plan.");
                }
                else
                {
                    kind = MembershipPolicy.Classify(current, toPlan);

                    if (kind == PlanChangeKind.Downgrade)
                    {
                        // A lower plan starts with the next bill, so the member keeps what they've already paid for.
                        if (overview.Schedule is { } schedule && schedule.NextBillingDate.Date > today)
                        {
                            effective = schedule.NextBillingDate.Date;
                        }

                        if (overview.InCommitment)
                        {
                            approval.Add($"Your {current.PlanName} agreement runs until {overview.ContractEnd:MMM d, yyyy}. Moving to a lower plan earlier needs manager approval.");
                        }
                    }
                    else if (overview.Schedule is { } schedule)
                    {
                        proration = MembershipPolicy.Proration(schedule, toPlan, today);
                    }
                }
            }

            if (overview.OutstandingDue > 0)
            {
                approval.Add($"There is an unpaid balance of {overview.OutstandingDue:C}.");
            }

            return Assessment(problems, approval, effective, null, 0m, proration, toPlan, kind);
        }

        // ---- Requests ---------------------------------------------------------------------------------------

        public static async Task<MembershipResult> RequestHoldAsync(
            WellnessCenterContext db, int memberId, DateTime start, DateTime end, string? reason)
        {
            var assessment = await EvaluateHoldAsync(db, memberId, start, end);
            if (!assessment.Eligible)
            {
                return Ineligible(assessment);
            }

            var member = await db.Members.AsNoTracking().FirstAsync(m => m.UserId == memberId);
            return await SubmitAsync(db, new MembershipRequest
            {
                MemberId = memberId,
                Type = MembershipRequestType.Hold,
                FromPlanId = member.MembershipPlanId
            }, assessment, reason);
        }

        public static async Task<MembershipResult> RequestCancellationAsync(
            WellnessCenterContext db, int memberId, DateTime effective, string? reason)
        {
            var assessment = await EvaluateCancellationAsync(db, memberId, effective);
            if (!assessment.Eligible)
            {
                return Ineligible(assessment);
            }

            var member = await db.Members.AsNoTracking().Include(m => m.MembershipPlan).FirstAsync(m => m.UserId == memberId);
            return await SubmitAsync(db, new MembershipRequest
            {
                MemberId = memberId,
                Type = MembershipRequestType.Cancellation,
                FromPlanId = member.MembershipPlanId,
                MonthlyPriceBefore = member.MembershipPlan is null ? 0m : MembershipPolicy.MonthlyEquivalent(member.MembershipPlan)
            }, assessment, reason);
        }

        public static async Task<MembershipResult> RequestPlanChangeAsync(
            WellnessCenterContext db, int memberId, int toPlanId, string? reason)
        {
            var assessment = await EvaluatePlanChangeAsync(db, memberId, toPlanId);
            if (!assessment.Eligible || assessment.ToPlan is null)
            {
                return Ineligible(assessment);
            }

            var member = await db.Members.AsNoTracking().Include(m => m.MembershipPlan).FirstAsync(m => m.UserId == memberId);
            return await SubmitAsync(db, new MembershipRequest
            {
                MemberId = memberId,
                Type = MembershipRequestType.PlanChange,
                FromPlanId = member.MembershipPlanId,
                ToPlanId = assessment.ToPlan.PlanId,
                MonthlyPriceBefore = member.MembershipPlan is null ? 0m : MembershipPolicy.MonthlyEquivalent(member.MembershipPlan),
                MonthlyPriceAfter = MembershipPolicy.MonthlyEquivalent(assessment.ToPlan)
            }, assessment, reason);
        }

        private static async Task<MembershipResult> SubmitAsync(
            WellnessCenterContext db, MembershipRequest request, MembershipAssessment assessment, string? reason)
        {
            reason = reason?.Trim();
            if (reason is { Length: > 500 })
            {
                return new MembershipResult(MembershipOutcome.Invalid, "Keep the reason to 500 characters or fewer.");
            }

            request.Reason = string.IsNullOrEmpty(reason) ? null : reason;
            request.EffectiveDate = assessment.EffectiveDate;
            request.EndDate = assessment.EndDate;
            request.EarlyTerminationFee = assessment.Fee;
            request.ProrationCharge = assessment.Proration;
            request.NeededApproval = assessment.NeedsApproval;
            request.ApprovalReasons = assessment.ApprovalReasons.Count == 0
                ? null
                : BillingService.Truncate(string.Join(" ", assessment.ApprovalReasons), 500);
            request.RequestedAt = DateTime.UtcNow;

            if (assessment.NeedsApproval)
            {
                request.Status = MembershipRequestStatus.Pending;
            }
            else
            {
                request.Status = MembershipRequestStatus.Approved;
                request.DecidedByName = AutomaticApprover;
                request.DecidedAt = DateTime.UtcNow;
            }

            db.MembershipRequests.Add(request);
            if (!await TrySaveAsync(db))
            {
                return Conflict();
            }

            await NotificationEvents.QueueMembershipRequestAsync(db, request,
                assessment.NeedsApproval ? MembershipStage.Submitted : MembershipStage.AutoApproved);
            await NotificationService.SaveQuietlyAsync(db);

            var id = request.RequestId;
            await ApplyDueAsync(db);

            var saved = await db.MembershipRequests.AsNoTracking().FirstAsync(r => r.RequestId == id);
            return saved.Status == MembershipRequestStatus.Pending
                ? new MembershipResult(MembershipOutcome.Submitted,
                    "Your request was sent to a manager for approval. " + string.Join(" ", assessment.ApprovalReasons))
                : new MembershipResult(MembershipOutcome.Approved, $"Your request was approved. {DescribeProgress(saved)}");
        }

        // A member can take back a request that hasn't taken effect yet.
        public static async Task<MembershipResult> WithdrawAsync(WellnessCenterContext db, int memberId, int requestId)
        {
            var request = await db.MembershipRequests.FirstOrDefaultAsync(r => r.RequestId == requestId && r.MemberId == memberId);
            if (request is null)
            {
                return new MembershipResult(MembershipOutcome.NotFound, "That request could not be found.");
            }

            if (request.Status is not (MembershipRequestStatus.Pending or MembershipRequestStatus.Approved))
            {
                return new MembershipResult(MembershipOutcome.Invalid, "This request can no longer be withdrawn.");
            }

            request.Status = MembershipRequestStatus.Withdrawn;
            request.ResultNote = "Withdrawn by the member.";
            if (!await TrySaveAsync(db))
            {
                return Conflict();
            }

            await NotificationEvents.QueueMembershipRequestAsync(db, request, MembershipStage.Withdrawn);
            await NotificationService.SaveQuietlyAsync(db);
            return new MembershipResult(MembershipOutcome.Done, "Your request was withdrawn.");
        }

        // Ends a hold that is under way, so the membership (and billing) resume today.
        public static async Task<MembershipResult> EndHoldEarlyAsync(WellnessCenterContext db, int memberId)
        {
            var hold = await db.MembershipRequests.AsNoTracking()
                .FirstOrDefaultAsync(r => r.MemberId == memberId && r.Type == MembershipRequestType.Hold && r.Status == MembershipRequestStatus.InEffect);
            if (hold is null)
            {
                return new MembershipResult(MembershipOutcome.NotFound, "You don't have a hold in progress.");
            }

            return await ApplyAsync(db, hold.RequestId, endHoldNow: true)
                ? new MembershipResult(MembershipOutcome.Done, "Your hold has ended. Your membership is active again.")
                : Conflict();
        }

        // ---- Manager decisions ------------------------------------------------------------------------------

        public static async Task<MembershipResult> DecideAsync(
            WellnessCenterContext db, int actingUserId, int requestId, bool approve, string? note)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return new MembershipResult(MembershipOutcome.NotAllowed, "Only a manager can approve or reject membership requests.");
            }

            var request = await db.MembershipRequests.FirstOrDefaultAsync(r => r.RequestId == requestId);
            if (request is null)
            {
                return new MembershipResult(MembershipOutcome.NotFound, "That request could not be found.");
            }

            if (request.Status != MembershipRequestStatus.Pending)
            {
                return new MembershipResult(MembershipOutcome.Invalid, "This request has already been decided or withdrawn.");
            }

            note = note?.Trim();
            if (!approve && (note is null || note.Length < 3))
            {
                return new MembershipResult(MembershipOutcome.Invalid, "Give a short reason for rejecting the request.");
            }

            request.DecidedById = actingUserId;
            request.DecidedByName = await db.Staff.AsNoTracking().Where(s => s.UserId == actingUserId).Select(s => s.Name).FirstAsync();
            request.DecidedAt = DateTime.UtcNow;
            request.DecisionNote = note is { Length: > 0 } ? BillingService.Truncate(note, 500) : null;

            if (!approve)
            {
                request.Status = MembershipRequestStatus.Rejected;
                if (!await TrySaveAsync(db))
                {
                    return Conflict();
                }

                await NotificationEvents.QueueMembershipRequestAsync(db, request, MembershipStage.Rejected);
                await NotificationService.SaveQuietlyAsync(db);
                return new MembershipResult(MembershipOutcome.Rejected, "Request rejected.");
            }

            // The member may have waited a while: dates in the past move to today, keeping a hold's length.
            var today = DateTime.Today;
            if (request.EffectiveDate.Date < today)
            {
                var shift = (today - request.EffectiveDate.Date).Days;
                request.EffectiveDate = today;
                request.EndDate = request.EndDate?.AddDays(shift);
            }

            request.Status = MembershipRequestStatus.Approved;
            if (!await TrySaveAsync(db))
            {
                return Conflict();
            }

            await NotificationEvents.QueueMembershipRequestAsync(db, request, MembershipStage.Approved);
            await NotificationService.SaveQuietlyAsync(db);

            await ApplyDueAsync(db);
            var saved = await db.MembershipRequests.AsNoTracking().FirstAsync(r => r.RequestId == requestId);
            return new MembershipResult(MembershipOutcome.Approved, $"Request approved. {DescribeProgress(saved)}");
        }

        public static async Task<List<MembershipRequestRow>> GetRequestsAsync(
            WellnessCenterContext db, MembershipRequestStatus? status = null)
        {
            var query = db.MembershipRequests.AsNoTracking().AsQueryable();
            if (status is not null)
            {
                query = query.Where(r => r.Status == status);
            }

            var requests = await query.OrderByDescending(r => r.RequestedAt).Take(300).ToListAsync();
            var memberIds = requests.Select(r => r.MemberId).Distinct().ToList();
            var names = await db.Members.AsNoTracking().Where(m => memberIds.Contains(m.UserId)).ToDictionaryAsync(m => m.UserId, m => m.Name);
            var plans = await db.MembershipPlans.AsNoTracking().ToDictionaryAsync(p => p.PlanId, p => p.PlanName);

            return requests.Select(r => new MembershipRequestRow(
                r,
                names.GetValueOrDefault(r.MemberId, "Unknown member"),
                r.FromPlanId is int from ? plans.GetValueOrDefault(from) : null,
                r.ToPlanId is int to ? plans.GetValueOrDefault(to) : null)).ToList();
        }

        public static Task<int> CountPendingAsync(WellnessCenterContext db) =>
            db.MembershipRequests.CountAsync(r => r.Status == MembershipRequestStatus.Pending);

        // ---- Applying approved requests ---------------------------------------------------------------------

        // Starts approved requests whose date has come and finishes holds that have run their course.
        // Safe to run from several places at once: each request carries a row version, so only one run wins.
        public static async Task<int> ApplyDueAsync(WellnessCenterContext db)
        {
            var today = DateTime.Today;
            var ids = await db.MembershipRequests.AsNoTracking()
                .Where(r => (r.Status == MembershipRequestStatus.Approved && r.EffectiveDate <= today)
                    || (r.Status == MembershipRequestStatus.InEffect && r.EndDate != null && r.EndDate <= today))
                .OrderBy(r => r.EffectiveDate)
                .Select(r => r.RequestId)
                .ToListAsync();

            var applied = 0;
            foreach (var id in ids)
            {
                if (await ApplyAsync(db, id, endHoldNow: false))
                {
                    applied++;
                }
            }

            return applied;
        }

        private static async Task<bool> ApplyAsync(WellnessCenterContext db, int requestId, bool endHoldNow)
        {
            db.ChangeTracker.Clear();
            var today = DateTime.Today;

            var request = await db.MembershipRequests.FirstOrDefaultAsync(r => r.RequestId == requestId);
            if (request is null)
            {
                return false;
            }

            var starting = request.Status == MembershipRequestStatus.Approved && request.EffectiveDate.Date <= today;
            var finishing = request.Status == MembershipRequestStatus.InEffect
                && (endHoldNow || (request.EndDate is DateTime end && end.Date <= today));
            if (!starting && !finishing)
            {
                return false;
            }

            var member = await db.Members.FirstOrDefaultAsync(m => m.UserId == request.MemberId);
            var schedules = await db.BillingSchedules
                .Where(s => s.MemberId == request.MemberId && s.Status != BillingScheduleStatus.Cancelled)
                .ToListAsync();

            if (member is null)
            {
                Fail(request, "The member no longer exists.");
            }
            else if (finishing)
            {
                FinishHold(request, member, schedules, today);
            }
            else
            {
                switch (request.Type)
                {
                    case MembershipRequestType.Hold:
                        StartHold(request, member, schedules);
                        break;
                    case MembershipRequestType.Cancellation:
                        await ApplyCancellationAsync(db, request, member, schedules, today);
                        break;
                    default:
                        await ApplyPlanChangeAsync(db, request, member, schedules, today);
                        break;
                }
            }

            if (member is not null)
            {
                await NotificationEvents.QueueMembershipRequestAsync(db, request, MembershipStage.Applied);
            }

            if (await TrySaveAsync(db))
            {
                return true;
            }

            db.ChangeTracker.Clear();
            return false;
        }

        private static void StartHold(MembershipRequest request, Member member, List<BillingSchedule> schedules)
        {
            if (member.MembershipStatus != MemberMembershipStatus.Active)
            {
                Fail(request, "The membership was not active when the hold was due to start.");
                return;
            }

            member.MembershipStatus = MemberMembershipStatus.Holding;
            foreach (var schedule in schedules.Where(s => s.IsLive))
            {
                schedule.Status = BillingScheduleStatus.Paused;
                schedule.LastResult = $"On hold until {request.EndDate:MMM d}";
            }

            request.Status = MembershipRequestStatus.InEffect;
            request.AppliedAt = DateTime.UtcNow;
            request.ResultNote = "Membership status set to Holding and billing paused.";
        }

        private static void FinishHold(MembershipRequest request, Member member, List<BillingSchedule> schedules, DateTime today)
        {
            var scheduledEnd = request.EndDate?.Date ?? today;
            var actualEnd = today < scheduledEnd ? today : scheduledEnd;
            var days = Math.Max(0, (actualEnd - request.EffectiveDate.Date).Days);

            request.EndDate = actualEnd;
            if (member.MembershipStatus == MemberMembershipStatus.Holding)
            {
                member.MembershipStatus = MemberMembershipStatus.Active;
            }

            // The contract term and the billing cycle both stand still while the membership is on hold.
            if (member.ContractStartDate is DateTime contractStart)
            {
                member.ContractStartDate = contractStart.AddDays(days);
            }

            foreach (var schedule in schedules.Where(s => s.Status == BillingScheduleStatus.Paused
                && s.LastResult != null && s.LastResult.StartsWith("On hold", StringComparison.Ordinal)))
            {
                schedule.Status = BillingScheduleStatus.Active;
                schedule.NextBillingDate = schedule.NextBillingDate.AddDays(days);
                schedule.ConsecutiveFailures = 0;
                schedule.LastResult = "Resumed after hold";
            }

            request.Status = MembershipRequestStatus.Completed;
            request.ResultNote = $"The hold lasted {days} day(s). Membership and billing resumed.";
        }

        private static async Task ApplyCancellationAsync(
            WellnessCenterContext db, MembershipRequest request, Member member, List<BillingSchedule> schedules, DateTime today)
        {
            // A hold that is still running ends first, so its pause on billing is cleared before billing is cancelled.
            var holds = await db.MembershipRequests
                .Where(r => r.MemberId == request.MemberId && r.Status == MembershipRequestStatus.InEffect && r.RequestId != request.RequestId)
                .ToListAsync();
            foreach (var hold in holds)
            {
                FinishHold(hold, member, schedules, today);
            }

            var others = await db.MembershipRequests
                .Where(r => r.MemberId == request.MemberId && r.RequestId != request.RequestId
                    && (r.Status == MembershipRequestStatus.Pending || r.Status == MembershipRequestStatus.Approved))
                .ToListAsync();
            foreach (var other in others)
            {
                other.Status = MembershipRequestStatus.Withdrawn;
                other.ResultNote = "Withdrawn because the membership was cancelled.";
            }

            member.MembershipStatus = MemberMembershipStatus.Inactive;
            foreach (var schedule in schedules)
            {
                schedule.Status = BillingScheduleStatus.Cancelled;
                schedule.LastResult = "Membership cancelled";
            }

            if (request.EarlyTerminationFee > 0)
            {
                db.BillingRecords.Add(NewCharge(member.UserId, request.EarlyTerminationFee, "Early termination fee"));
            }

            request.Status = MembershipRequestStatus.Completed;
            request.AppliedAt = DateTime.UtcNow;
            request.ResultNote = request.EarlyTerminationFee > 0
                ? $"Membership cancelled. An early termination fee of {request.EarlyTerminationFee:C} was added to the account."
                : "Membership cancelled and recurring billing stopped.";
        }

        private static async Task ApplyPlanChangeAsync(
            WellnessCenterContext db, MembershipRequest request, Member member, List<BillingSchedule> schedules, DateTime today)
        {
            if (member.MembershipStatus != MemberMembershipStatus.Active)
            {
                Fail(request, "The membership was not active when the change was due.");
                return;
            }

            var toPlan = request.ToPlanId is int toId
                ? await db.MembershipPlans.AsNoTracking().FirstOrDefaultAsync(p => p.PlanId == toId && p.ActiveStatus)
                : null;
            if (toPlan is null)
            {
                Fail(request, "The new plan is no longer available.");
                return;
            }

            var live = schedules.Where(s => s.IsLive).OrderBy(s => s.NextBillingDate).ToList();
            var proration = request.MonthlyPriceAfter > request.MonthlyPriceBefore && live.Count > 0
                ? MembershipPolicy.Proration(live[0], toPlan, today)
                : 0m;

            member.MembershipPlanId = toPlan.PlanId;
            member.ContractStartDate = today;

            // Recurring billing follows the new plan from the next bill on.
            foreach (var schedule in live)
            {
                schedule.PlanId = toPlan.PlanId;
                schedule.Amount = toPlan.Price;
                schedule.Frequency = toPlan.BillingFrequency;
            }

            if (proration > 0)
            {
                db.BillingRecords.Add(NewCharge(member.UserId, proration, $"Upgrade to {toPlan.PlanName}: prorated difference for this billing period"));
            }

            request.ProrationCharge = proration;
            request.Status = MembershipRequestStatus.Completed;
            request.AppliedAt = DateTime.UtcNow;
            request.ResultNote = live.Count == 0
                ? $"Plan changed to {toPlan.PlanName}."
                : proration > 0
                    ? $"Plan changed to {toPlan.PlanName}. Recurring billing updated and {proration:C} added for the rest of this period."
                    : $"Plan changed to {toPlan.PlanName}. Recurring billing updated.";
        }

        private static BillingRecord NewCharge(int memberId, decimal amount, string description) => new()
        {
            MemberId = memberId,
            Amount = amount,
            Currency = BillingService.Currency,
            Timestamp = DateTime.UtcNow,
            PaymentToken = "pending",
            PaymentStatus = BillingPaymentStatus.Pending,
            ChargeType = BillingChargeType.Membership,
            Description = BillingService.Truncate(description, 200)
        };

        // The request was approved but can't be carried out any more (for example the member cancelled in the meantime).
        private static void Fail(MembershipRequest request, string reason)
        {
            request.Status = MembershipRequestStatus.Withdrawn;
            request.ResultNote = $"Approved, but not applied: {reason}";
        }

        // ---- Helpers ----------------------------------------------------------------------------------------

        private static bool CheckMember(MembershipOverview? overview, List<string> problems)
        {
            if (overview is null)
            {
                problems.Add("A member account could not be found.");
                return false;
            }

            if (overview.Plan is null)
            {
                problems.Add("You don't have a membership plan yet. Choose one first.");
                return false;
            }

            return true;
        }

        private static MembershipAssessment Assessment(
            List<string> problems, List<string> approval, DateTime effective, DateTime? end,
            decimal fee = 0m, decimal proration = 0m, MembershipPlan? toPlan = null, PlanChangeKind? kind = null) =>
            new(problems.Count == 0, approval.Count > 0, problems, approval, effective, end, fee, proration, toPlan, kind);

        private static MembershipResult Ineligible(MembershipAssessment assessment) =>
            new(MembershipOutcome.Invalid, assessment.Problems.Count == 0 ? "This request can't be made." : string.Join(" ", assessment.Problems));

        private static MembershipResult Conflict() =>
            new(MembershipOutcome.Conflict, "This request was changed by someone else. Reload and check its current state.");

        private static async Task<bool> TrySaveAsync(WellnessCenterContext db)
        {
            try
            {
                await db.SaveChangesAsync();
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                return false;
            }
        }

        public static string DescribeProgress(MembershipRequest request) => request.Status switch
        {
            MembershipRequestStatus.Approved => request.Type switch
            {
                MembershipRequestType.Hold => $"The hold starts on {request.EffectiveDate:MMM d, yyyy}.",
                MembershipRequestType.Cancellation => $"The cancellation takes effect on {request.EffectiveDate:MMM d, yyyy}.",
                _ => $"The plan change takes effect on {request.EffectiveDate:MMM d, yyyy}."
            },
            MembershipRequestStatus.InEffect => $"Your membership is on hold until {request.EndDate:MMM d, yyyy}.",
            _ => request.ResultNote ?? "It has been applied."
        };

        private static async Task<decimal> OutstandingDueAsync(WellnessCenterContext db, int memberId) =>
            (await db.BillingRecords.AsNoTracking()
                .Where(b => b.MemberId == memberId
                    && (b.PaymentStatus == BillingPaymentStatus.Pending || b.PaymentStatus == BillingPaymentStatus.Failed))
                .ToListAsync())
            .Sum(b => b.AmountDue);

        private static Task<BillingSchedule?> LiveScheduleAsync(WellnessCenterContext db, int memberId) =>
            db.BillingSchedules.AsNoTracking()
                .Where(s => s.MemberId == memberId && (s.Status == BillingScheduleStatus.Active || s.Status == BillingScheduleStatus.PastDue))
                .OrderBy(s => s.NextBillingDate)
                .FirstOrDefaultAsync();

        private static int HeldDaysLastYear(List<MembershipRequest> history, DateTime today) =>
            history.Where(r => r.Type == MembershipRequestType.Hold
                    && r.Status is MembershipRequestStatus.Approved or MembershipRequestStatus.InEffect or MembershipRequestStatus.Completed
                    && r.EffectiveDate >= today.AddYears(-1))
                .Sum(r => r.HoldDays);
    }
}
