using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;
using WCTests.Infrastructure;
using static WCTests.Membership.MembershipTestData;

namespace WCTests.Membership;

// Members asking for a hold, a cancellation or a plan change, and taking a request back.
[TestClass]
public sealed class MembershipRequestTests : DbTestBase
{
    private const string ConflictMessage = "This request was changed by someone else. Reload and check its current state.";

    private async Task<(MembershipPlan Plan, Member Member)> ActiveMemberAsync(
        int commitmentMonths = 0, decimal price = 50m, MemberMembershipStatus status = MemberMembershipStatus.Active)
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db, "Gold", price, tier: 2, commitmentMonths: commitmentMonths);
        var member = await AddMemberAsync(db, plan, status);
        return (plan, member);
    }

    private async Task<List<MembershipRequest>> RequestsAsync()
    {
        await using var db = NewContext();
        return await db.MembershipRequests.AsNoTracking().OrderBy(r => r.RequestId).ToListAsync();
    }

    private async Task<Member> ReloadMemberAsync(int id)
    {
        await using var db = NewContext();
        return await db.Members.AsNoTracking().SingleAsync(m => m.UserId == id);
    }

    private async Task<BillingSchedule> ReloadScheduleAsync(int id)
    {
        await using var db = NewContext();
        return await db.BillingSchedules.AsNoTracking().SingleAsync(s => s.ScheduleId == id);
    }

    private async Task<List<Notification>> NotificationsOfAsync(int userId)
    {
        await using var db = NewContext();
        return await NotificationsAsync(db, userId);
    }

    private async Task<MembershipResult> HoldAsync(int memberId, DateTime start, DateTime end, string? reason = null)
    {
        await using var db = NewContext();
        return await MembershipChangeService.RequestHoldAsync(db, memberId, start, end, reason);
    }

    // ---- RequestHold ----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task RequestHold_NotEligible_ReturnsInvalidWithTheProblemsAndSavesNothing()
    {
        var (_, member) = await ActiveMemberAsync(status: MemberMembershipStatus.Holding);

        var result = await HoldAsync(member.UserId, Today.AddDays(-2), Today.AddDays(1));

        Assert.AreEqual(MembershipOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Your membership is already on hold. The hold can't start in the past. A hold must last at least 7 days.", result.Message);
        Assert.AreEqual(0, (await RequestsAsync()).Count);
        Assert.AreEqual(0, (await NotificationsOfAsync(member.UserId)).Count);
    }

    [TestMethod]
    public async Task RequestHold_ShortHoldInTheFuture_IsApprovedAutomaticallyAndWaitsForItsDate()
    {
        var (plan, member) = await ActiveMemberAsync();
        var start = Today.AddDays(5);
        var end = start.AddDays(10);
        var before = DateTime.UtcNow.AddMinutes(-1);

        var result = await HoldAsync(member.UserId, start, end);

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual($"Your request was approved. The hold starts on {D(start)}.", result.Message);
        var request = (await RequestsAsync()).Single();
        Assert.AreEqual(member.UserId, request.MemberId);
        Assert.AreEqual(MembershipRequestType.Hold, request.Type);
        Assert.AreEqual(MembershipRequestStatus.Approved, request.Status);
        Assert.AreEqual(plan.PlanId, request.FromPlanId);
        Assert.IsNull(request.ToPlanId);
        Assert.AreEqual(start, request.EffectiveDate);
        Assert.AreEqual(end, request.EndDate);
        Assert.IsFalse(request.NeededApproval);
        Assert.IsNull(request.ApprovalReasons);
        Assert.IsNull(request.Reason);
        Assert.AreEqual("Automatic (within policy)", request.DecidedByName);
        Assert.IsNull(request.DecidedById);
        Assert.IsNotNull(request.DecidedAt);
        Assert.IsTrue(request.RequestedAt >= before);
        Assert.IsNull(request.AppliedAt);
        Assert.AreEqual(0m, request.EarlyTerminationFee);
        Assert.AreEqual(0m, request.ProrationCharge);
        Assert.AreEqual(MemberMembershipStatus.Active, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
    }

    [TestMethod]
    public async Task RequestHold_AutoApproved_NotifiesTheMemberAndWritesAnAuditRow()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(5);

        await HoldAsync(member.UserId, start, start.AddDays(10));

        var notices = await NotificationsOfAsync(member.UserId);
        var notice = notices.Single();
        Assert.AreEqual(NotificationCategory.Membership, notice.Category);
        Assert.AreEqual("Membership hold approved", notice.Subject);
        Assert.AreEqual($"Your hold request was approved. The hold starts on {D(start)}.", notice.Body);
        Assert.AreEqual("/my-membership", notice.LinkUrl);

        await using var check = NewContext();
        var added = await check.AuditLogs.Where(a => a.Action == "MembershipRequestAdded").ToListAsync();
        Assert.AreEqual(1, added.Count);
        Assert.AreEqual(AuditCategory.Membership, added[0].Category);
        Assert.Contains("Status: Approved", added[0].Details!);
        Assert.Contains("DecidedByName: Automatic (within policy)", added[0].Details!);
    }

    [TestMethod]
    public async Task RequestHold_StartingToday_IsAppliedImmediately()
    {
        var (plan, member) = await ActiveMemberAsync();
        BillingSchedule schedule;
        await using (var db = NewContext())
        {
            schedule = await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m, nextBillingDate: Today.AddDays(10));
        }

        var end = Today.AddDays(10);

        var result = await HoldAsync(member.UserId, Today, end);

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual($"Your request was approved. Your membership is on hold until {D(end)}.", result.Message);
        var request = (await RequestsAsync()).Single();
        Assert.AreEqual(MembershipRequestStatus.InEffect, request.Status);
        Assert.IsNotNull(request.AppliedAt);
        Assert.AreEqual("Membership status set to Holding and billing paused.", request.ResultNote);
        Assert.AreEqual(MemberMembershipStatus.Holding, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
        var paused = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Paused, paused.Status);
        Assert.AreEqual($"On hold until {end:MMM d}", paused.LastResult);

        var notices = await NotificationsOfAsync(member.UserId);
        Assert.AreEqual(2, notices.Count);
        Assert.AreEqual("Membership hold approved", notices[0].Subject);
        Assert.AreEqual("Your membership hold has started", notices[1].Subject);
        Assert.AreEqual($"Your membership is on hold until {D(end)}, and billing is paused.", notices[1].Body);
    }

    [TestMethod]
    public async Task RequestHold_LongHold_IsSentToAManager()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(5);

        var result = await HoldAsync(member.UserId, start, start.AddDays(45), "Surgery");

        Assert.AreEqual(MembershipOutcome.Submitted, result.Outcome);
        Assert.AreEqual("Your request was sent to a manager for approval. Holds longer than 30 days need manager approval.", result.Message);
        var request = (await RequestsAsync()).Single();
        Assert.AreEqual(MembershipRequestStatus.Pending, request.Status);
        Assert.IsTrue(request.NeededApproval);
        Assert.AreEqual("Holds longer than 30 days need manager approval.", request.ApprovalReasons);
        Assert.AreEqual("Surgery", request.Reason);
        Assert.IsNull(request.DecidedByName);
        Assert.IsNull(request.DecidedAt);

        var notice = (await NotificationsOfAsync(member.UserId)).Single();
        Assert.AreEqual("Membership hold request received", notice.Subject);
        Assert.AreEqual("Your hold request was sent to a manager for approval. We'll let you know the decision.", notice.Body);
    }

    [TestMethod]
    public async Task RequestHold_SeveralApprovalReasons_AreJoinedInTheMessageAndTheRow()
    {
        var (_, member) = await ActiveMemberAsync();
        await using (var db = NewContext())
        {
            await BillingTestData.AddRecordAsync(db, member.UserId, 20m, BillingPaymentStatus.Pending);
        }

        var start = Today.AddDays(5);
        var result = await HoldAsync(member.UserId, start, start.AddDays(45));

        var reasons = $"Holds longer than 30 days need manager approval. There is an unpaid balance of {Money(20m)}.";
        Assert.AreEqual("Your request was sent to a manager for approval. " + reasons, result.Message);
        Assert.AreEqual(reasons, (await RequestsAsync()).Single().ApprovalReasons);
    }

    [TestMethod]
    public async Task RequestHold_Reason_IsTrimmed()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(5);

        await HoldAsync(member.UserId, start, start.AddDays(10), "  Going abroad  ");

        Assert.AreEqual("Going abroad", (await RequestsAsync()).Single().Reason);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public async Task RequestHold_BlankReason_IsStoredAsNull(string? reason)
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(5);

        var result = await HoldAsync(member.UserId, start, start.AddDays(10), reason);

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.IsNull((await RequestsAsync()).Single().Reason);
    }

    [TestMethod]
    public async Task RequestHold_ReasonOf500Characters_IsAccepted()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(5);
        var reason = new string('x', 500);

        var result = await HoldAsync(member.UserId, start, start.AddDays(10), reason);

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual(reason, (await RequestsAsync()).Single().Reason);
    }

    [TestMethod]
    public async Task RequestHold_ReasonOf500CharactersPlusPadding_IsMeasuredAfterTrimming()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(5);

        var result = await HoldAsync(member.UserId, start, start.AddDays(10), "  " + new string('x', 500) + "  ");

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual(500, (await RequestsAsync()).Single().Reason!.Length);
    }

    [TestMethod]
    public async Task RequestHold_ReasonOf501Characters_IsRejectedAndNothingIsSaved()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(5);

        var result = await HoldAsync(member.UserId, start, start.AddDays(10), new string('x', 501));

        Assert.AreEqual(MembershipOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Keep the reason to 500 characters or fewer.", result.Message);
        Assert.AreEqual(0, (await RequestsAsync()).Count);
        Assert.AreEqual(0, (await NotificationsOfAsync(member.UserId)).Count);
    }

    [TestMethod]
    public async Task RequestHold_SaveConflict_ReturnsConflictAndSavesNothing()
    {
        var (_, member) = await ActiveMemberAsync();
        await using var sample = NewContext();
        await using var db = BillingTestData.ContextWith(sample, ConflictOnFirstSave());
        var start = Today.AddDays(5);

        var result = await MembershipChangeService.RequestHoldAsync(db, member.UserId, start, start.AddDays(10), null);

        Assert.AreEqual(MembershipOutcome.Conflict, result.Outcome);
        Assert.AreEqual(ConflictMessage, result.Message);
        Assert.AreEqual(0, (await RequestsAsync()).Count);
        Assert.AreEqual(0, (await NotificationsOfAsync(member.UserId)).Count);
    }

    [TestMethod]
    public async Task RequestHold_ForADependent_SendsTheNoticeToThePrimaryGuardian()
    {
        await using var seed = NewContext();
        var plan = await AddPlanAsync(seed, "Family", 30m, tier: 2);
        var guardian = await AddMemberAsync(seed, plan, name: "Gina Guardian");
        var household = await BillingTestData.AddHouseholdAsync(seed, guardian.UserId);
        var child = await AddMemberAsync(seed, plan, householdId: household.HouseholdId, name: "Kid Kramer");
        var start = Today.AddDays(5);

        var result = await HoldAsync(child.UserId, start, start.AddDays(10));

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual(0, (await NotificationsOfAsync(child.UserId)).Count);
        var notice = (await NotificationsOfAsync(guardian.UserId)).Single();
        Assert.AreEqual("Kid Kramer: Membership hold approved", notice.Subject);
        Assert.AreEqual($"This is about Kid Kramer. Your hold request was approved. The hold starts on {D(start)}.", notice.Body);
    }

    // ---- RequestCancellation --------------------------------------------------------------------------------

    private async Task<MembershipResult> CancelAsync(int memberId, DateTime effective, string? reason = null)
    {
        await using var db = NewContext();
        return await MembershipChangeService.RequestCancellationAsync(db, memberId, effective, reason);
    }

    [TestMethod]
    public async Task RequestCancellation_NotEligible_ReturnsInvalid()
    {
        var (_, member) = await ActiveMemberAsync(status: MemberMembershipStatus.Inactive);

        var result = await CancelAsync(member.UserId, Today);

        Assert.AreEqual(MembershipOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Your membership is already inactive.", result.Message);
        Assert.AreEqual(0, (await RequestsAsync()).Count);
    }

    [TestMethod]
    public async Task RequestCancellation_TodayWithNoCommitment_CancelsImmediately()
    {
        var (plan, member) = await ActiveMemberAsync();
        BillingSchedule schedule;
        await using (var db = NewContext())
        {
            schedule = await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m);
        }

        var result = await CancelAsync(member.UserId, Today, " Moving away ");

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual("Your request was approved. Membership cancelled and recurring billing stopped.", result.Message);
        var request = (await RequestsAsync()).Single();
        Assert.AreEqual(MembershipRequestType.Cancellation, request.Type);
        Assert.AreEqual(MembershipRequestStatus.Completed, request.Status);
        Assert.AreEqual(plan.PlanId, request.FromPlanId);
        Assert.AreEqual(50m, request.MonthlyPriceBefore);
        Assert.AreEqual("Moving away", request.Reason);
        Assert.AreEqual(0m, request.EarlyTerminationFee);
        Assert.IsNull(request.EndDate);
        Assert.AreEqual(MemberMembershipStatus.Inactive, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
        var cancelled = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Cancelled, cancelled.Status);
        Assert.AreEqual("Membership cancelled", cancelled.LastResult);

        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingRecords.CountAsync());
        var notices = await NotificationsAsync(check, member.UserId);
        Assert.AreEqual(2, notices.Count);
        Assert.AreEqual("Membership cancellation approved", notices[0].Subject);
        Assert.AreEqual($"Your cancellation request was approved. The cancellation takes effect on {D(Today)}.", notices[0].Body);
        Assert.AreEqual("Your membership was cancelled", notices[1].Subject);
        Assert.AreEqual("Membership cancelled and recurring billing stopped.", notices[1].Body);
    }

    [TestMethod]
    public async Task RequestCancellation_DatedInTheFuture_WaitsForItsDate()
    {
        var (_, member) = await ActiveMemberAsync();
        var effective = Today.AddDays(10);

        var result = await CancelAsync(member.UserId, effective);

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual($"Your request was approved. The cancellation takes effect on {D(effective)}.", result.Message);
        Assert.AreEqual(MembershipRequestStatus.Approved, (await RequestsAsync()).Single().Status);
        Assert.AreEqual(MemberMembershipStatus.Active, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
    }

    [TestMethod]
    public async Task RequestCancellation_InsideTheContract_GoesToAManagerWithTheFee()
    {
        var (_, member) = await ActiveMemberAsync(commitmentMonths: 12);

        var result = await CancelAsync(member.UserId, Today);

        Assert.AreEqual(MembershipOutcome.Submitted, result.Outcome);
        Assert.StartsWith("Your request was sent to a manager for approval. Your Gold agreement runs until", result.Message);
        var request = (await RequestsAsync()).Single();
        Assert.AreEqual(MembershipRequestStatus.Pending, request.Status);
        Assert.IsTrue(request.NeededApproval);
        Assert.AreEqual(50m, request.EarlyTerminationFee);
        Assert.AreEqual(MemberMembershipStatus.Active, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
        Assert.AreEqual("Membership cancellation request received", (await NotificationsOfAsync(member.UserId)).Single().Subject);
    }

    [TestMethod]
    public async Task RequestCancellation_ReasonTooLong_IsRejected()
    {
        var (_, member) = await ActiveMemberAsync();

        var result = await CancelAsync(member.UserId, Today, new string('y', 501));

        Assert.AreEqual(MembershipOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Keep the reason to 500 characters or fewer.", result.Message);
        Assert.AreEqual(0, (await RequestsAsync()).Count);
    }

    // ---- RequestPlanChange ----------------------------------------------------------------------------------

    private async Task<MembershipResult> ChangeAsync(int memberId, int toPlanId, string? reason = null)
    {
        await using var db = NewContext();
        return await MembershipChangeService.RequestPlanChangeAsync(db, memberId, toPlanId, reason);
    }

    private async Task<MembershipPlan> AddTargetAsync(
        string name = "Platinum", decimal price = 100m, int tier = 3, PlanBillingFrequency frequency = PlanBillingFrequency.Monthly)
    {
        await using var db = NewContext();
        return await AddPlanAsync(db, name, price, frequency, tier);
    }

    [TestMethod]
    public async Task RequestPlanChange_UnavailablePlan_IsInvalid()
    {
        var (_, member) = await ActiveMemberAsync();

        var result = await ChangeAsync(member.UserId, 424242);

        Assert.AreEqual(MembershipOutcome.Invalid, result.Outcome);
        Assert.AreEqual("That plan isn't available.", result.Message);
        Assert.AreEqual(0, (await RequestsAsync()).Count);
    }

    [TestMethod]
    public async Task RequestPlanChange_UpgradeWithASchedule_IsAppliedAtOnceWithAProratedCharge()
    {
        var (plan, member) = await ActiveMemberAsync();
        var target = await AddTargetAsync();
        BillingSchedule schedule;
        await using (var db = NewContext())
        {
            schedule = await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m, nextBillingDate: Today.AddDays(10));
        }

        var result = await ChangeAsync(member.UserId, target.PlanId, "More classes");

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual(
            $"Your request was approved. Plan changed to Platinum. Recurring billing updated and {Money(16.44m)} added for the rest of this period.",
            result.Message);
        var request = (await RequestsAsync()).Single();
        Assert.AreEqual(MembershipRequestType.PlanChange, request.Type);
        Assert.AreEqual(MembershipRequestStatus.Completed, request.Status);
        Assert.AreEqual(plan.PlanId, request.FromPlanId);
        Assert.AreEqual(target.PlanId, request.ToPlanId);
        Assert.AreEqual(50m, request.MonthlyPriceBefore);
        Assert.AreEqual(100m, request.MonthlyPriceAfter);
        Assert.AreEqual(16.44m, request.ProrationCharge);
        Assert.AreEqual("More classes", request.Reason);

        var member2 = await ReloadMemberAsync(member.UserId);
        Assert.AreEqual(target.PlanId, member2.MembershipPlanId);
        Assert.AreEqual(Today, member2.ContractStartDate);
        var updated = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(target.PlanId, updated.PlanId);
        Assert.AreEqual(100m, updated.Amount);
        Assert.AreEqual(PlanBillingFrequency.Monthly, updated.Frequency);

        await using var check = NewContext();
        var charge = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(member.UserId, charge.MemberId);
        Assert.AreEqual(16.44m, charge.Amount);
        Assert.AreEqual("Upgrade to Platinum: prorated difference for this billing period", charge.Description);
        Assert.AreEqual(BillingPaymentStatus.Pending, charge.PaymentStatus);
        Assert.AreEqual(BillingChargeType.Membership, charge.ChargeType);
        Assert.AreEqual("pending", charge.PaymentToken);
        Assert.AreEqual("USD", charge.Currency);
    }

    [TestMethod]
    public async Task RequestPlanChange_ToAnAnnualPlan_RecordsMonthlyEquivalentPrices()
    {
        var (_, member) = await ActiveMemberAsync();
        var target = await AddTargetAsync("Platinum Annual", 1200m, 3, PlanBillingFrequency.Annually);

        await ChangeAsync(member.UserId, target.PlanId);

        var request = (await RequestsAsync()).Single();
        Assert.AreEqual(50m, request.MonthlyPriceBefore);
        Assert.AreEqual(100m, request.MonthlyPriceAfter);
    }

    [TestMethod]
    public async Task RequestPlanChange_UpgradeWithoutASchedule_ChangesThePlanWithoutACharge()
    {
        var (_, member) = await ActiveMemberAsync();
        var target = await AddTargetAsync();

        var result = await ChangeAsync(member.UserId, target.PlanId);

        Assert.AreEqual("Your request was approved. Plan changed to Platinum.", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingRecords.CountAsync());
        Assert.AreEqual(target.PlanId, (await ReloadMemberAsync(member.UserId)).MembershipPlanId);
    }

    [TestMethod]
    public async Task RequestPlanChange_DowngradeWithAFutureBillingDate_WaitsForTheNextBill()
    {
        var (plan, member) = await ActiveMemberAsync();
        var target = await AddTargetAsync("Basic", 20m, 1);
        var next = Today.AddDays(12);
        await using (var db = NewContext())
        {
            await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m, nextBillingDate: next);
        }

        var result = await ChangeAsync(member.UserId, target.PlanId);

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual($"Your request was approved. The plan change takes effect on {D(next)}.", result.Message);
        var request = (await RequestsAsync()).Single();
        Assert.AreEqual(MembershipRequestStatus.Approved, request.Status);
        Assert.AreEqual(next, request.EffectiveDate);
        Assert.AreEqual(plan.PlanId, (await ReloadMemberAsync(member.UserId)).MembershipPlanId);
    }

    [TestMethod]
    public async Task RequestPlanChange_DowngradeInsideTheContract_GoesToAManager()
    {
        var (_, member) = await ActiveMemberAsync(commitmentMonths: 12);
        var target = await AddTargetAsync("Basic", 20m, 1);

        var result = await ChangeAsync(member.UserId, target.PlanId);

        Assert.AreEqual(MembershipOutcome.Submitted, result.Outcome);
        Assert.StartsWith("Your request was sent to a manager for approval. Your Gold agreement runs until", result.Message);
        Assert.AreEqual(MembershipRequestStatus.Pending, (await RequestsAsync()).Single().Status);
        Assert.AreEqual("Membership plan change request received", (await NotificationsOfAsync(member.UserId)).Single().Subject);
    }

    [TestMethod]
    public async Task RequestPlanChange_ReasonTooLong_IsRejected()
    {
        var (_, member) = await ActiveMemberAsync();
        var target = await AddTargetAsync();

        var result = await ChangeAsync(member.UserId, target.PlanId, new string('z', 501));

        Assert.AreEqual(MembershipOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, (await RequestsAsync()).Count);
        Assert.AreNotEqual(target.PlanId, (await ReloadMemberAsync(member.UserId)).MembershipPlanId);
    }

    // ---- Withdraw -------------------------------------------------------------------------------------------

    private async Task<MembershipResult> WithdrawAsync(int memberId, int requestId)
    {
        await using var db = NewContext();
        return await MembershipChangeService.WithdrawAsync(db, memberId, requestId);
    }

    [TestMethod]
    public async Task Withdraw_UnknownRequest_IsNotFound()
    {
        var (_, member) = await ActiveMemberAsync();

        var result = await WithdrawAsync(member.UserId, 99999);

        Assert.AreEqual(MembershipOutcome.NotFound, result.Outcome);
        Assert.AreEqual("That request could not be found.", result.Message);
    }

    [TestMethod]
    public async Task Withdraw_SomeoneElsesRequest_IsNotFoundAndLeftAlone()
    {
        var (plan, owner) = await ActiveMemberAsync();
        MembershipRequest request;
        await using (var db = NewContext())
        {
            var other = await AddMemberAsync(db, plan);
            request = await AddRequestAsync(db, owner.UserId, status: MembershipRequestStatus.Pending);
            var result = await MembershipChangeService.WithdrawAsync(db, other.UserId, request.RequestId);
            Assert.AreEqual(MembershipOutcome.NotFound, result.Outcome);
        }

        Assert.AreEqual(MembershipRequestStatus.Pending, (await RequestsAsync()).Single().Status);
    }

    [TestMethod]
    [DataRow(MembershipRequestStatus.Pending)]
    [DataRow(MembershipRequestStatus.Approved)]
    public async Task Withdraw_PendingOrApproved_IsWithdrawnAndTheMemberIsTold(MembershipRequestStatus status)
    {
        var (_, member) = await ActiveMemberAsync();
        MembershipRequest request;
        await using (var db = NewContext())
        {
            request = await AddRequestAsync(db, member.UserId, MembershipRequestType.Cancellation, status);
        }

        var result = await WithdrawAsync(member.UserId, request.RequestId);

        Assert.AreEqual(MembershipOutcome.Done, result.Outcome);
        Assert.AreEqual("Your request was withdrawn.", result.Message);
        var saved = (await RequestsAsync()).Single();
        Assert.AreEqual(MembershipRequestStatus.Withdrawn, saved.Status);
        Assert.AreEqual("Withdrawn by the member.", saved.ResultNote);
        var notice = (await NotificationsOfAsync(member.UserId)).Single();
        Assert.AreEqual("Membership cancellation request withdrawn", notice.Subject);
        Assert.AreEqual("Your cancellation request was withdrawn.", notice.Body);
    }

    [TestMethod]
    [DataRow(MembershipRequestStatus.InEffect)]
    [DataRow(MembershipRequestStatus.Completed)]
    [DataRow(MembershipRequestStatus.Rejected)]
    [DataRow(MembershipRequestStatus.Withdrawn)]
    public async Task Withdraw_AnyOtherStatus_IsInvalidAndChangesNothing(MembershipRequestStatus status)
    {
        var (_, member) = await ActiveMemberAsync();
        MembershipRequest request;
        await using (var db = NewContext())
        {
            request = await AddRequestAsync(db, member.UserId, status: status, end: Today.AddDays(10));
        }

        var result = await WithdrawAsync(member.UserId, request.RequestId);

        Assert.AreEqual(MembershipOutcome.Invalid, result.Outcome);
        Assert.AreEqual("This request can no longer be withdrawn.", result.Message);
        var saved = (await RequestsAsync()).Single();
        Assert.AreEqual(status, saved.Status);
        Assert.IsNull(saved.ResultNote);
        Assert.AreEqual(0, (await NotificationsOfAsync(member.UserId)).Count);
    }

    [TestMethod]
    public async Task Withdraw_ChangedByAnotherUserMeanwhile_ReturnsConflict()
    {
        var (_, member) = await ActiveMemberAsync();
        MembershipRequest request;
        await using (var seed = NewContext())
        {
            request = await AddRequestAsync(seed, member.UserId, status: MembershipRequestStatus.Pending);
        }

        await using var sample = NewContext();
        await using var db = BillingTestData.ContextWith(sample, EditRequestsBeforeFirstSave(NewContext));

        var result = await MembershipChangeService.WithdrawAsync(db, member.UserId, request.RequestId);

        Assert.AreEqual(MembershipOutcome.Conflict, result.Outcome);
        Assert.AreEqual(ConflictMessage, result.Message);
        var saved = (await RequestsAsync()).Single();
        Assert.AreEqual(MembershipRequestStatus.Pending, saved.Status);
        Assert.AreEqual("edited elsewhere", saved.ResultNote);
        Assert.AreEqual(0, (await NotificationsOfAsync(member.UserId)).Count);
    }

    // ---- EndHoldEarly ---------------------------------------------------------------------------------------

    private async Task<MembershipResult> EndHoldAsync(int memberId)
    {
        await using var db = NewContext();
        return await MembershipChangeService.EndHoldEarlyAsync(db, memberId);
    }

    private async Task<(Member Member, MembershipRequest Hold, BillingSchedule Schedule, DateTime ContractStart)> HoldInProgressAsync(
        int effectiveDaysAgo = 10, int endDaysAhead = 20)
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db, "Gold", 50m, tier: 2);
        var contractStart = Today.AddDays(-100);
        var member = await AddMemberAsync(db, plan, MemberMembershipStatus.Holding, contractStart);
        var schedule = await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m,
            status: BillingScheduleStatus.Paused, nextBillingDate: Today.AddDays(5));
        schedule.LastResult = "On hold until later";
        await db.SaveChangesAsync();
        var hold = await AddRequestAsync(db, member.UserId, MembershipRequestType.Hold, MembershipRequestStatus.InEffect,
            Today.AddDays(-effectiveDaysAgo), Today.AddDays(endDaysAhead), fromPlanId: plan.PlanId);
        return (member, hold, schedule, contractStart);
    }

    [TestMethod]
    public async Task EndHoldEarly_NoHold_IsNotFound()
    {
        var (_, member) = await ActiveMemberAsync();

        var result = await EndHoldAsync(member.UserId);

        Assert.AreEqual(MembershipOutcome.NotFound, result.Outcome);
        Assert.AreEqual("You don't have a hold in progress.", result.Message);
    }

    [TestMethod]
    public async Task EndHoldEarly_HoldNotStartedYetOrNotAHold_IsNotFound()
    {
        var (_, member) = await ActiveMemberAsync();
        await using (var db = NewContext())
        {
            await AddRequestAsync(db, member.UserId, MembershipRequestType.Hold, MembershipRequestStatus.Approved, Today.AddDays(5), Today.AddDays(15));
            await AddRequestAsync(db, member.UserId, MembershipRequestType.Cancellation, MembershipRequestStatus.InEffect, Today, null);
            await AddRequestAsync(db, member.UserId, MembershipRequestType.Hold, MembershipRequestStatus.Completed, Today.AddDays(-20), Today.AddDays(-10));
        }

        Assert.AreEqual(MembershipOutcome.NotFound, (await EndHoldAsync(member.UserId)).Outcome);
    }

    [TestMethod]
    public async Task EndHoldEarly_AnotherMembersHold_IsNotFound()
    {
        var (member, _, _, _) = await HoldInProgressAsync();
        var (_, other) = await ActiveMemberAsync();

        Assert.AreEqual(MembershipOutcome.NotFound, (await EndHoldAsync(other.UserId)).Outcome);
        Assert.AreEqual(MemberMembershipStatus.Holding, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
    }

    [TestMethod]
    public async Task EndHoldEarly_ResumesTheMembershipBillingAndContractClock()
    {
        var (member, hold, schedule, contractStart) = await HoldInProgressAsync(effectiveDaysAgo: 10, endDaysAhead: 20);

        var result = await EndHoldAsync(member.UserId);

        Assert.AreEqual(MembershipOutcome.Done, result.Outcome);
        Assert.AreEqual("Your hold has ended. Your membership is active again.", result.Message);

        var saved = (await RequestsAsync()).Single();
        Assert.AreEqual(MembershipRequestStatus.Completed, saved.Status);
        Assert.AreEqual(Today, saved.EndDate);
        Assert.AreEqual("The hold lasted 10 day(s). Membership and billing resumed.", saved.ResultNote);

        var resumed = await ReloadMemberAsync(member.UserId);
        Assert.AreEqual(MemberMembershipStatus.Active, resumed.MembershipStatus);
        Assert.AreEqual(contractStart.AddDays(10), resumed.ContractStartDate);

        var billing = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Active, billing.Status);
        Assert.AreEqual(Today.AddDays(15), billing.NextBillingDate);
        Assert.AreEqual(0, billing.ConsecutiveFailures);
        Assert.AreEqual("Resumed after hold", billing.LastResult);

        var notice = (await NotificationsOfAsync(member.UserId)).Single();
        Assert.AreEqual("Your membership hold has ended", notice.Subject);
        Assert.AreEqual("The hold lasted 10 day(s). Membership and billing resumed. Welcome back!", notice.Body);
        Assert.AreEqual(hold.RequestId, saved.RequestId);
    }

    [TestMethod]
    public async Task EndHoldEarly_ChangedByAnotherUserMeanwhile_ReturnsConflictAndKeepsTheHold()
    {
        var (member, _, schedule, _) = await HoldInProgressAsync();
        await using var sample = NewContext();
        await using var db = BillingTestData.ContextWith(sample, EditRequestsBeforeFirstSave(NewContext));

        var result = await MembershipChangeService.EndHoldEarlyAsync(db, member.UserId);

        Assert.AreEqual(MembershipOutcome.Conflict, result.Outcome);
        Assert.AreEqual(ConflictMessage, result.Message);
        var saved = (await RequestsAsync()).Single();
        Assert.AreEqual(MembershipRequestStatus.InEffect, saved.Status);
        Assert.AreEqual(MemberMembershipStatus.Holding, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
        Assert.AreEqual(BillingScheduleStatus.Paused, (await ReloadScheduleAsync(schedule.ScheduleId)).Status);
        Assert.AreEqual(0, (await NotificationsOfAsync(member.UserId)).Count);
    }
}
