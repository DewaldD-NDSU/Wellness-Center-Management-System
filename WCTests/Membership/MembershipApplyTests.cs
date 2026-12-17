using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;
using WCTests.Infrastructure;
using static WCTests.Membership.MembershipTestData;

namespace WCTests.Membership;

// Carrying out approved requests when their date arrives, and ending holds that have run their course.
[TestClass]
public sealed class MembershipApplyTests : DbTestBase
{
    private async Task<int> ApplyDueAsync()
    {
        await using var db = NewContext();
        return await MembershipChangeService.ApplyDueAsync(db);
    }

    private async Task<MembershipRequest> ReloadAsync(int id)
    {
        await using var db = NewContext();
        return await db.MembershipRequests.AsNoTracking().SingleAsync(r => r.RequestId == id);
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

    private async Task<List<Notification>> NoticesAsync(int userId)
    {
        await using var db = NewContext();
        return await NotificationsAsync(db, userId);
    }

    private async Task<List<BillingRecord>> ChargesAsync()
    {
        await using var db = NewContext();
        return await db.BillingRecords.AsNoTracking().OrderBy(b => b.TransactionId).ToListAsync();
    }

    private async Task<(MembershipPlan Plan, Member Member)> SeedAsync(
        MemberMembershipStatus status = MemberMembershipStatus.Active, DateTime? contractStart = null, bool noContractStart = false)
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db, "Gold", 50m, tier: 2);
        var member = await AddMemberAsync(db, plan, status, contractStart, noContractStart);
        return (plan, member);
    }

    private async Task<BillingSchedule> ScheduleAsync(
        Member member, MembershipPlan plan, BillingScheduleStatus status = BillingScheduleStatus.Active, int nextInDays = 10,
        string? lastResult = null, decimal amount = 50m, PlanBillingFrequency frequency = PlanBillingFrequency.Monthly)
    {
        await using var db = NewContext();
        var schedule = await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, amount, frequency, status, Today.AddDays(nextInDays), failures: 2);
        schedule.LastResult = lastResult;
        await db.SaveChangesAsync();
        return schedule;
    }

    private async Task<MembershipRequest> RequestAsync(
        Member member, MembershipRequestType type, MembershipRequestStatus status, int effectiveInDays, int? endInDays = null,
        int? fromPlanId = null, int? toPlanId = null, decimal before = 0m, decimal after = 0m, decimal fee = 0m)
    {
        await using var db = NewContext();
        return await AddRequestAsync(db, member.UserId, type, status, Today.AddDays(effectiveInDays),
            endInDays is int e ? Today.AddDays(e) : null, fromPlanId, toPlanId, before, after, fee);
    }

    private static MethodInfo Private(string name) =>
        typeof(MembershipChangeService).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;

    // ---- Which requests are picked up -----------------------------------------------------------------------

    [TestMethod]
    public async Task ApplyDue_NothingIsDue_ReturnsZeroAndChangesNothing()
    {
        var (plan, member) = await SeedAsync();
        var future = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Approved, 1, 15, plan.PlanId);
        var pastPending = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Pending, -3, 15, plan.PlanId);
        var holdOngoing = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.InEffect, -5, 1, plan.PlanId);
        var holdWithoutEnd = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.InEffect, -5, null, plan.PlanId);
        var withdrawn = await RequestAsync(member, MembershipRequestType.Cancellation, MembershipRequestStatus.Withdrawn, -3);
        var rejected = await RequestAsync(member, MembershipRequestType.Cancellation, MembershipRequestStatus.Rejected, -3);
        var completed = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Completed, -30, -20, plan.PlanId);

        var applied = await ApplyDueAsync();

        Assert.AreEqual(0, applied);
        Assert.AreEqual(MembershipRequestStatus.Approved, (await ReloadAsync(future.RequestId)).Status);
        Assert.AreEqual(MembershipRequestStatus.Pending, (await ReloadAsync(pastPending.RequestId)).Status);
        Assert.AreEqual(MembershipRequestStatus.InEffect, (await ReloadAsync(holdOngoing.RequestId)).Status);
        Assert.AreEqual(MembershipRequestStatus.InEffect, (await ReloadAsync(holdWithoutEnd.RequestId)).Status);
        Assert.AreEqual(MembershipRequestStatus.Withdrawn, (await ReloadAsync(withdrawn.RequestId)).Status);
        Assert.AreEqual(MembershipRequestStatus.Rejected, (await ReloadAsync(rejected.RequestId)).Status);
        Assert.AreEqual(MembershipRequestStatus.Completed, (await ReloadAsync(completed.RequestId)).Status);
        Assert.AreEqual(MemberMembershipStatus.Active, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
        Assert.AreEqual(0, (await NoticesAsync(member.UserId)).Count);
    }

    [TestMethod]
    public async Task ApplyDue_EmptyDatabase_ReturnsZero()
    {
        Assert.AreEqual(0, await ApplyDueAsync());
    }

    // ---- Starting a hold ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ApplyDue_HoldDueToday_StartsTheHoldAndPausesOnlyLiveBilling()
    {
        var (plan, member) = await SeedAsync();
        var live = await ScheduleAsync(member, plan, BillingScheduleStatus.Active);
        var pastDue = await ScheduleAsync(member, plan, BillingScheduleStatus.PastDue);
        var alreadyPaused = await ScheduleAsync(member, plan, BillingScheduleStatus.Paused, lastResult: "Card declined");
        var cancelled = await ScheduleAsync(member, plan, BillingScheduleStatus.Cancelled, lastResult: "Membership cancelled");
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Approved, 0, 12, plan.PlanId);
        var before = DateTime.UtcNow.AddMinutes(-1);

        var applied = await ApplyDueAsync();

        Assert.AreEqual(1, applied);
        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.InEffect, saved.Status);
        Assert.AreEqual("Membership status set to Holding and billing paused.", saved.ResultNote);
        Assert.IsTrue(saved.AppliedAt >= before);
        Assert.AreEqual(MemberMembershipStatus.Holding, (await ReloadMemberAsync(member.UserId)).MembershipStatus);

        var expectedNote = $"On hold until {Today.AddDays(12):MMM d}";
        var pausedLive = await ReloadScheduleAsync(live.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Paused, pausedLive.Status);
        Assert.AreEqual(expectedNote, pausedLive.LastResult);
        Assert.AreEqual(Today.AddDays(10), pausedLive.NextBillingDate);
        var pausedPastDue = await ReloadScheduleAsync(pastDue.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Paused, pausedPastDue.Status);
        Assert.AreEqual(expectedNote, pausedPastDue.LastResult);
        var untouchedPaused = await ReloadScheduleAsync(alreadyPaused.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Paused, untouchedPaused.Status);
        Assert.AreEqual("Card declined", untouchedPaused.LastResult);
        var untouchedCancelled = await ReloadScheduleAsync(cancelled.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Cancelled, untouchedCancelled.Status);
        Assert.AreEqual("Membership cancelled", untouchedCancelled.LastResult);

        var notice = (await NoticesAsync(member.UserId)).Single();
        Assert.AreEqual(NotificationCategory.Membership, notice.Category);
        Assert.AreEqual("Your membership hold has started", notice.Subject);
        Assert.AreEqual($"Your membership is on hold until {D(Today.AddDays(12))}, and billing is paused.", notice.Body);
        Assert.AreEqual("/my-membership", notice.LinkUrl);
    }

    [TestMethod]
    public async Task ApplyDue_HoldDueSinceThePast_IsStartedWithoutBilling()
    {
        var (plan, member) = await SeedAsync();
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Approved, -4, 10, plan.PlanId);

        Assert.AreEqual(1, await ApplyDueAsync());

        Assert.AreEqual(MembershipRequestStatus.InEffect, (await ReloadAsync(request.RequestId)).Status);
        Assert.AreEqual(MemberMembershipStatus.Holding, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
    }

    [TestMethod]
    [DataRow(MemberMembershipStatus.Holding)]
    [DataRow(MemberMembershipStatus.Inactive)]
    public async Task ApplyDue_HoldWhenTheMembershipIsNotActive_IsWithdrawnAndTheMemberIsTold(MemberMembershipStatus status)
    {
        var (plan, member) = await SeedAsync(status);
        var schedule = await ScheduleAsync(member, plan);
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Approved, 0, 10, plan.PlanId);

        Assert.AreEqual(1, await ApplyDueAsync());

        const string note = "Approved, but not applied: The membership was not active when the hold was due to start.";
        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Withdrawn, saved.Status);
        Assert.AreEqual(note, saved.ResultNote);
        Assert.IsNull(saved.AppliedAt);
        Assert.AreEqual(status, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
        Assert.AreEqual(BillingScheduleStatus.Active, (await ReloadScheduleAsync(schedule.ScheduleId)).Status);
        var notice = (await NoticesAsync(member.UserId)).Single();
        Assert.AreEqual("Membership hold could not be completed", notice.Subject);
        Assert.AreEqual(note, notice.Body);
    }

    // ---- Finishing a hold -----------------------------------------------------------------------------------

    [TestMethod]
    public async Task ApplyDue_HoldEndingToday_ResumesTheMembershipAndShiftsContractAndBilling()
    {
        var contractStart = Today.AddDays(-100);
        var (plan, member) = await SeedAsync(MemberMembershipStatus.Holding, contractStart);
        var resumed = await ScheduleAsync(member, plan, BillingScheduleStatus.Paused, 4, "On hold until Jan 1");
        var otherPause = await ScheduleAsync(member, plan, BillingScheduleStatus.Paused, 4, "Card declined");
        var unlabelledPause = await ScheduleAsync(member, plan, BillingScheduleStatus.Paused, 4, null);
        var active = await ScheduleAsync(member, plan, BillingScheduleStatus.Active, 4, "Paid");
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.InEffect, -14, 0, plan.PlanId);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Completed, saved.Status);
        Assert.AreEqual(Today, saved.EndDate);
        Assert.AreEqual("The hold lasted 14 day(s). Membership and billing resumed.", saved.ResultNote);
        var savedMember = await ReloadMemberAsync(member.UserId);
        Assert.AreEqual(MemberMembershipStatus.Active, savedMember.MembershipStatus);
        Assert.AreEqual(contractStart.AddDays(14), savedMember.ContractStartDate);

        var schedule = await ReloadScheduleAsync(resumed.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Active, schedule.Status);
        Assert.AreEqual(Today.AddDays(18), schedule.NextBillingDate);
        Assert.AreEqual(0, schedule.ConsecutiveFailures);
        Assert.AreEqual("Resumed after hold", schedule.LastResult);
        var declined = await ReloadScheduleAsync(otherPause.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Paused, declined.Status);
        Assert.AreEqual(Today.AddDays(4), declined.NextBillingDate);
        Assert.AreEqual(2, declined.ConsecutiveFailures);
        Assert.AreEqual(BillingScheduleStatus.Paused, (await ReloadScheduleAsync(unlabelledPause.ScheduleId)).Status);
        var untouchedActive = await ReloadScheduleAsync(active.ScheduleId);
        Assert.AreEqual(Today.AddDays(4), untouchedActive.NextBillingDate);
        Assert.AreEqual("Paid", untouchedActive.LastResult);

        var notice = (await NoticesAsync(member.UserId)).Single();
        Assert.AreEqual("Your membership hold has ended", notice.Subject);
        Assert.AreEqual("The hold lasted 14 day(s). Membership and billing resumed. Welcome back!", notice.Body);
    }

    [TestMethod]
    public async Task ApplyDue_HoldThatEndedInThePast_CountsOnlyItsScheduledDays()
    {
        var contractStart = Today.AddDays(-200);
        var (plan, member) = await SeedAsync(MemberMembershipStatus.Holding, contractStart);
        var schedule = await ScheduleAsync(member, plan, BillingScheduleStatus.Paused, 3, "On hold until later");
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.InEffect, -20, -5, plan.PlanId);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(Today.AddDays(-5), saved.EndDate);
        Assert.AreEqual("The hold lasted 15 day(s). Membership and billing resumed.", saved.ResultNote);
        Assert.AreEqual(contractStart.AddDays(15), (await ReloadMemberAsync(member.UserId)).ContractStartDate);
        Assert.AreEqual(Today.AddDays(18), (await ReloadScheduleAsync(schedule.ScheduleId)).NextBillingDate);
    }

    [TestMethod]
    public async Task ApplyDue_HoldThatStartedAndEndsToday_LastedZeroDaysAndShiftsNothing()
    {
        var contractStart = Today.AddDays(-100);
        var (plan, member) = await SeedAsync(MemberMembershipStatus.Holding, contractStart);
        var schedule = await ScheduleAsync(member, plan, BillingScheduleStatus.Paused, 3, "On hold until today");
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.InEffect, 0, 0, plan.PlanId);

        Assert.AreEqual(1, await ApplyDueAsync());

        Assert.AreEqual("The hold lasted 0 day(s). Membership and billing resumed.", (await ReloadAsync(request.RequestId)).ResultNote);
        Assert.AreEqual(contractStart, (await ReloadMemberAsync(member.UserId)).ContractStartDate);
        var resumed = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Active, resumed.Status);
        Assert.AreEqual(Today.AddDays(3), resumed.NextBillingDate);
    }

    [TestMethod]
    [DataRow(MemberMembershipStatus.Active)]
    [DataRow(MemberMembershipStatus.Inactive)]
    public async Task ApplyDue_HoldEndingForAMemberWhoIsNoLongerHolding_KeepsTheirStatus(MemberMembershipStatus status)
    {
        var (plan, member) = await SeedAsync(status);
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.InEffect, -10, 0, plan.PlanId);

        Assert.AreEqual(1, await ApplyDueAsync());

        Assert.AreEqual(MembershipRequestStatus.Completed, (await ReloadAsync(request.RequestId)).Status);
        Assert.AreEqual(status, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
    }

    [TestMethod]
    public async Task ApplyDue_HoldEndingForAMemberWithoutAContractStart_LeavesTheContractStartEmpty()
    {
        var (plan, member) = await SeedAsync(MemberMembershipStatus.Holding, noContractStart: true);
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.InEffect, -10, 0, plan.PlanId);

        Assert.AreEqual(1, await ApplyDueAsync());

        Assert.AreEqual(MembershipRequestStatus.Completed, (await ReloadAsync(request.RequestId)).Status);
        var saved = await ReloadMemberAsync(member.UserId);
        Assert.IsNull(saved.ContractStartDate);
        Assert.AreEqual(MemberMembershipStatus.Active, saved.MembershipStatus);
    }

    // ---- Cancellations --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ApplyDue_CancellationWithoutAFee_DeactivatesTheMemberAndStopsBilling()
    {
        var (plan, member) = await SeedAsync();
        var active = await ScheduleAsync(member, plan, BillingScheduleStatus.Active);
        var paused = await ScheduleAsync(member, plan, BillingScheduleStatus.Paused, lastResult: "Card declined");
        var pastDue = await ScheduleAsync(member, plan, BillingScheduleStatus.PastDue);
        var alreadyCancelled = await ScheduleAsync(member, plan, BillingScheduleStatus.Cancelled, lastResult: "Replaced");
        var request = await RequestAsync(member, MembershipRequestType.Cancellation, MembershipRequestStatus.Approved, 0, null, plan.PlanId);
        var before = DateTime.UtcNow.AddMinutes(-1);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Completed, saved.Status);
        Assert.AreEqual("Membership cancelled and recurring billing stopped.", saved.ResultNote);
        Assert.IsTrue(saved.AppliedAt >= before);
        Assert.AreEqual(MemberMembershipStatus.Inactive, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
        foreach (var id in new[] { active.ScheduleId, paused.ScheduleId, pastDue.ScheduleId })
        {
            var schedule = await ReloadScheduleAsync(id);
            Assert.AreEqual(BillingScheduleStatus.Cancelled, schedule.Status);
            Assert.AreEqual("Membership cancelled", schedule.LastResult);
        }

        Assert.AreEqual("Replaced", (await ReloadScheduleAsync(alreadyCancelled.ScheduleId)).LastResult);
        Assert.AreEqual(0, (await ChargesAsync()).Count);
        var notice = (await NoticesAsync(member.UserId)).Single();
        Assert.AreEqual("Your membership was cancelled", notice.Subject);
        Assert.AreEqual("Membership cancelled and recurring billing stopped.", notice.Body);
    }

    [TestMethod]
    public async Task ApplyDue_CancellationWithAFee_AddsAPendingEarlyTerminationCharge()
    {
        var (plan, member) = await SeedAsync();
        var request = await RequestAsync(member, MembershipRequestType.Cancellation, MembershipRequestStatus.Approved, -1, null, plan.PlanId, fee: 49.5m);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Completed, saved.Status);
        Assert.AreEqual($"Membership cancelled. An early termination fee of {Money(49.5m)} was added to the account.", saved.ResultNote);
        var charge = (await ChargesAsync()).Single();
        Assert.AreEqual(member.UserId, charge.MemberId);
        Assert.AreEqual(49.5m, charge.Amount);
        Assert.AreEqual(BillingService.Currency, charge.Currency);
        Assert.AreEqual("pending", charge.PaymentToken);
        Assert.AreEqual(BillingPaymentStatus.Pending, charge.PaymentStatus);
        Assert.AreEqual(BillingChargeType.Membership, charge.ChargeType);
        Assert.AreEqual("Early termination fee", charge.Description);
        Assert.IsTrue(charge.Timestamp > DateTime.UtcNow.AddMinutes(-1));
        Assert.AreEqual(saved.ResultNote, (await NoticesAsync(member.UserId)).Single().Body);
    }

    [TestMethod]
    public async Task ApplyDue_Cancellation_EndsARunningHoldAndWithdrawsOtherOpenRequests()
    {
        var contractStart = Today.AddDays(-100);
        var (plan, member) = await SeedAsync(MemberMembershipStatus.Holding, contractStart);
        var schedule = await ScheduleAsync(member, plan, BillingScheduleStatus.Paused, 4, "On hold until later");
        var hold = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.InEffect, -10, 20, plan.PlanId);
        var pending = await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Pending, 2);
        var approved = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Approved, 60, 70, plan.PlanId);
        var completed = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Completed, -50, -40, plan.PlanId);
        var rejected = await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Rejected, -3);
        var cancellation = await RequestAsync(member, MembershipRequestType.Cancellation, MembershipRequestStatus.Approved, 0, null, plan.PlanId);
        var (_, other) = await SeedAsync();
        var othersPending = await RequestAsync(other, MembershipRequestType.Hold, MembershipRequestStatus.Pending, 5, 15);

        Assert.AreEqual(1, await ApplyDueAsync());

        Assert.AreEqual(MembershipRequestStatus.Completed, (await ReloadAsync(cancellation.RequestId)).Status);
        var endedHold = await ReloadAsync(hold.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Completed, endedHold.Status);
        Assert.AreEqual(Today, endedHold.EndDate);
        Assert.AreEqual("The hold lasted 10 day(s). Membership and billing resumed.", endedHold.ResultNote);
        foreach (var id in new[] { pending.RequestId, approved.RequestId })
        {
            var withdrawn = await ReloadAsync(id);
            Assert.AreEqual(MembershipRequestStatus.Withdrawn, withdrawn.Status);
            Assert.AreEqual("Withdrawn because the membership was cancelled.", withdrawn.ResultNote);
        }

        Assert.AreEqual(MembershipRequestStatus.Completed, (await ReloadAsync(completed.RequestId)).Status);
        Assert.IsNull((await ReloadAsync(completed.RequestId)).ResultNote);
        Assert.AreEqual(MembershipRequestStatus.Rejected, (await ReloadAsync(rejected.RequestId)).Status);
        Assert.AreEqual(MembershipRequestStatus.Pending, (await ReloadAsync(othersPending.RequestId)).Status);

        var savedMember = await ReloadMemberAsync(member.UserId);
        Assert.AreEqual(MemberMembershipStatus.Inactive, savedMember.MembershipStatus);
        Assert.AreEqual(contractStart.AddDays(10), savedMember.ContractStartDate);
        var cancelled = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Cancelled, cancelled.Status);
        Assert.AreEqual("Membership cancelled", cancelled.LastResult);
    }

    // ---- Plan changes ---------------------------------------------------------------------------------------

    private async Task<MembershipPlan> PlanAsync(string name, decimal price, int tier, bool active = true,
        PlanBillingFrequency frequency = PlanBillingFrequency.Monthly)
    {
        await using var db = NewContext();
        return await AddPlanAsync(db, name, price, frequency, tier, active: active);
    }

    [TestMethod]
    public async Task ApplyDue_UpgradeWithLiveBilling_ChargesTheProratedDifferenceAndFollowsTheNewPlan()
    {
        var (plan, member) = await SeedAsync();
        var target = await PlanAsync("Platinum", 80m, 3, frequency: PlanBillingFrequency.Monthly);
        var soonest = await ScheduleAsync(member, plan, BillingScheduleStatus.Active, 10);
        var later = await ScheduleAsync(member, plan, BillingScheduleStatus.PastDue, 20);
        var paused = await ScheduleAsync(member, plan, BillingScheduleStatus.Paused, 5, "Card declined");
        var request = await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Approved, 0, null,
            plan.PlanId, target.PlanId, 50m, 80m);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Completed, saved.Status);
        Assert.AreEqual(9.86m, saved.ProrationCharge);
        Assert.AreEqual($"Plan changed to Platinum. Recurring billing updated and {Money(9.86m)} added for the rest of this period.", saved.ResultNote);
        Assert.IsNotNull(saved.AppliedAt);

        var savedMember = await ReloadMemberAsync(member.UserId);
        Assert.AreEqual(target.PlanId, savedMember.MembershipPlanId);
        Assert.AreEqual(Today, savedMember.ContractStartDate);

        foreach (var id in new[] { soonest.ScheduleId, later.ScheduleId })
        {
            var schedule = await ReloadScheduleAsync(id);
            Assert.AreEqual(target.PlanId, schedule.PlanId);
            Assert.AreEqual(80m, schedule.Amount);
            Assert.AreEqual(PlanBillingFrequency.Monthly, schedule.Frequency);
        }

        var untouched = await ReloadScheduleAsync(paused.ScheduleId);
        Assert.AreEqual(plan.PlanId, untouched.PlanId);
        Assert.AreEqual(50m, untouched.Amount);

        var charge = (await ChargesAsync()).Single();
        Assert.AreEqual(9.86m, charge.Amount);
        Assert.AreEqual("Upgrade to Platinum: prorated difference for this billing period", charge.Description);
        Assert.AreEqual(BillingPaymentStatus.Pending, charge.PaymentStatus);
        var notice = (await NoticesAsync(member.UserId)).Single();
        Assert.AreEqual("Your membership plan was changed", notice.Subject);
        Assert.AreEqual(saved.ResultNote, notice.Body);
    }

    [TestMethod]
    public async Task ApplyDue_UpgradeToAnAnnualPlan_SwitchesTheScheduleToTheNewFrequencyAndPrice()
    {
        var (plan, member) = await SeedAsync();
        var target = await PlanAsync("Platinum Annual", 960m, 3, frequency: PlanBillingFrequency.Annually);
        var schedule = await ScheduleAsync(member, plan, BillingScheduleStatus.Active, 10);
        await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Approved, 0, null,
            plan.PlanId, target.PlanId, 50m, 80m);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(960m, saved.Amount);
        Assert.AreEqual(PlanBillingFrequency.Annually, saved.Frequency);
        Assert.AreEqual(target.PlanId, saved.PlanId);
        Assert.AreEqual(9.86m, (await ChargesAsync()).Single().Amount);
    }

    [TestMethod]
    public async Task ApplyDue_UpgradeWhenTheBillIsDueToday_UpdatesBillingWithoutACharge()
    {
        var (plan, member) = await SeedAsync();
        var target = await PlanAsync("Platinum", 80m, 3);
        var schedule = await ScheduleAsync(member, plan, BillingScheduleStatus.Active, 0);
        var request = await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Approved, 0, null,
            plan.PlanId, target.PlanId, 50m, 80m);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(0m, saved.ProrationCharge);
        Assert.AreEqual("Plan changed to Platinum. Recurring billing updated.", saved.ResultNote);
        Assert.AreEqual(80m, (await ReloadScheduleAsync(schedule.ScheduleId)).Amount);
        Assert.AreEqual(0, (await ChargesAsync()).Count);
    }

    [TestMethod]
    public async Task ApplyDue_UpgradeWithoutBilling_OnlyChangesThePlan()
    {
        var (plan, member) = await SeedAsync();
        var target = await PlanAsync("Platinum", 80m, 3);
        var paused = await ScheduleAsync(member, plan, BillingScheduleStatus.Paused, 10, "Card declined");
        var request = await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Approved, -1, null,
            plan.PlanId, target.PlanId, 50m, 80m);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Completed, saved.Status);
        Assert.AreEqual(0m, saved.ProrationCharge);
        Assert.AreEqual("Plan changed to Platinum.", saved.ResultNote);
        Assert.AreEqual(target.PlanId, (await ReloadMemberAsync(member.UserId)).MembershipPlanId);
        Assert.AreEqual(plan.PlanId, (await ReloadScheduleAsync(paused.ScheduleId)).PlanId);
        Assert.AreEqual(0, (await ChargesAsync()).Count);
    }

    [TestMethod]
    public async Task ApplyDue_DowngradeWithLiveBilling_UpdatesBillingAndNeverCharges()
    {
        var (plan, member) = await SeedAsync();
        var target = await PlanAsync("Silver", 20m, 1);
        var schedule = await ScheduleAsync(member, plan, BillingScheduleStatus.Active, 10);
        var request = await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Approved, 0, null,
            plan.PlanId, target.PlanId, 50m, 20m);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(0m, saved.ProrationCharge);
        Assert.AreEqual("Plan changed to Silver. Recurring billing updated.", saved.ResultNote);
        var billing = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(20m, billing.Amount);
        Assert.AreEqual(target.PlanId, billing.PlanId);
        Assert.AreEqual(0, (await ChargesAsync()).Count);
    }

    [TestMethod]
    public async Task ApplyDue_PlanChangeToTheSamePrice_UpdatesBillingWithoutACharge()
    {
        var (plan, member) = await SeedAsync();
        var target = await PlanAsync("Gold Plus", 50m, 2);
        await ScheduleAsync(member, plan, BillingScheduleStatus.Active, 10);
        var request = await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Approved, 0, null,
            plan.PlanId, target.PlanId, 50m, 50m);

        Assert.AreEqual(1, await ApplyDueAsync());

        Assert.AreEqual("Plan changed to Gold Plus. Recurring billing updated.", (await ReloadAsync(request.RequestId)).ResultNote);
        Assert.AreEqual(0, (await ChargesAsync()).Count);
    }

    [TestMethod]
    [DataRow(MemberMembershipStatus.Holding)]
    [DataRow(MemberMembershipStatus.Inactive)]
    public async Task ApplyDue_PlanChangeWhenTheMembershipIsNotActive_IsWithdrawn(MemberMembershipStatus status)
    {
        var (plan, member) = await SeedAsync(status);
        var target = await PlanAsync("Platinum", 80m, 3);
        var request = await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Approved, 0, null,
            plan.PlanId, target.PlanId, 50m, 80m);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Withdrawn, saved.Status);
        Assert.AreEqual("Approved, but not applied: The membership was not active when the change was due.", saved.ResultNote);
        Assert.AreEqual(plan.PlanId, (await ReloadMemberAsync(member.UserId)).MembershipPlanId);
        var notice = (await NoticesAsync(member.UserId)).Single();
        Assert.AreEqual("Membership plan change could not be completed", notice.Subject);
        Assert.AreEqual(saved.ResultNote, notice.Body);
    }

    [TestMethod]
    public async Task ApplyDue_PlanChangeToAPlanThatIsNoLongerOffered_IsWithdrawn()
    {
        var (plan, member) = await SeedAsync();
        var retired = await PlanAsync("Retired", 80m, 3, active: false);
        var schedule = await ScheduleAsync(member, plan, BillingScheduleStatus.Active, 10);
        var request = await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Approved, 0, null,
            plan.PlanId, retired.PlanId, 50m, 80m);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Withdrawn, saved.Status);
        Assert.AreEqual("Approved, but not applied: The new plan is no longer available.", saved.ResultNote);
        Assert.AreEqual(plan.PlanId, (await ReloadMemberAsync(member.UserId)).MembershipPlanId);
        Assert.AreEqual(50m, (await ReloadScheduleAsync(schedule.ScheduleId)).Amount);
        Assert.AreEqual(0, (await ChargesAsync()).Count);
    }

    [TestMethod]
    public async Task ApplyDue_PlanChangeWithoutATargetPlan_IsWithdrawn()
    {
        var (plan, member) = await SeedAsync();
        var request = await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Approved, 0, null, plan.PlanId);

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Withdrawn, saved.Status);
        Assert.AreEqual("Approved, but not applied: The new plan is no longer available.", saved.ResultNote);
    }

    [TestMethod]
    public async Task ApplyDue_PlanChangeToAPlanThatWasDeleted_IsWithdrawn()
    {
        var (plan, member) = await SeedAsync();
        var request = await RequestAsync(member, MembershipRequestType.PlanChange, MembershipRequestStatus.Approved, 0, null,
            plan.PlanId, 987654, 50m, 80m);

        Assert.AreEqual(1, await ApplyDueAsync());

        Assert.AreEqual("Approved, but not applied: The new plan is no longer available.", (await ReloadAsync(request.RequestId)).ResultNote);
    }

    // ---- Members who are gone -------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(MembershipRequestType.Hold)]
    [DataRow(MembershipRequestType.Cancellation)]
    [DataRow(MembershipRequestType.PlanChange)]
    public async Task ApplyDue_WhenTheMemberNoLongerExists_WithdrawsTheRequestWithoutANotice(MembershipRequestType type)
    {
        int ghostId;
        await using (var db = NewContext())
        {
            var request = await AddRequestAsync(db, 987123, type, MembershipRequestStatus.Approved, Today, Today.AddDays(10));
            ghostId = request.RequestId;
        }

        Assert.AreEqual(1, await ApplyDueAsync());

        var saved = await ReloadAsync(ghostId);
        Assert.AreEqual(MembershipRequestStatus.Withdrawn, saved.Status);
        Assert.AreEqual("Approved, but not applied: The member no longer exists.", saved.ResultNote);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task ApplyDue_OneRequestIsAppliedPerMemberAndTheCountSumsThem()
    {
        var (plan, first) = await SeedAsync();
        var (_, second) = await SeedAsync();
        var a = await RequestAsync(first, MembershipRequestType.Hold, MembershipRequestStatus.Approved, 0, 10, plan.PlanId);
        var b = await RequestAsync(second, MembershipRequestType.Cancellation, MembershipRequestStatus.Approved, -1, null, plan.PlanId);

        Assert.AreEqual(2, await ApplyDueAsync());

        Assert.AreEqual(MembershipRequestStatus.InEffect, (await ReloadAsync(a.RequestId)).Status);
        Assert.AreEqual(MembershipRequestStatus.Completed, (await ReloadAsync(b.RequestId)).Status);

        // Running again finds nothing more to do.
        Assert.AreEqual(0, await ApplyDueAsync());
    }

    // ---- Several requests for one member ----------------------------------------------------------------------

    [TestMethod]
    public async Task ApplyDue_HoldAndCancellationBothDue_AreAppliedInDateOrder()
    {
        var contractStart = Today.AddDays(-100);
        var (plan, member) = await SeedAsync(contractStart: contractStart);
        var hold = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Approved, -2, 10, plan.PlanId);
        var cancellation = await RequestAsync(member, MembershipRequestType.Cancellation, MembershipRequestStatus.Approved, 0, null, plan.PlanId);

        Assert.AreEqual(2, await ApplyDueAsync());

        var endedHold = await ReloadAsync(hold.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Completed, endedHold.Status);
        Assert.AreEqual("The hold lasted 2 day(s). Membership and billing resumed.", endedHold.ResultNote);
        Assert.AreEqual(MembershipRequestStatus.Completed, (await ReloadAsync(cancellation.RequestId)).Status);
        var savedMember = await ReloadMemberAsync(member.UserId);
        Assert.AreEqual(MemberMembershipStatus.Inactive, savedMember.MembershipStatus);
        Assert.AreEqual(contractStart.AddDays(2), savedMember.ContractStartDate);
    }

    [TestMethod]
    public async Task ApplyDue_CancellationFirstWithdrawsALaterHoldBeforeItStarts()
    {
        var (plan, member) = await SeedAsync();
        var cancellation = await RequestAsync(member, MembershipRequestType.Cancellation, MembershipRequestStatus.Approved, -2, null, plan.PlanId);
        var hold = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Approved, 0, 10, plan.PlanId);

        Assert.AreEqual(1, await ApplyDueAsync());

        Assert.AreEqual(MembershipRequestStatus.Completed, (await ReloadAsync(cancellation.RequestId)).Status);
        var withdrawn = await ReloadAsync(hold.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Withdrawn, withdrawn.Status);
        Assert.AreEqual("Withdrawn because the membership was cancelled.", withdrawn.ResultNote);
        Assert.AreEqual(MemberMembershipStatus.Inactive, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
    }

    // ---- Concurrency ------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ApplyDue_RequestChangedElsewhereMeanwhile_IsSkippedAndTheNextOneStillRuns()
    {
        var (plan, first) = await SeedAsync();
        var (_, second) = await SeedAsync();
        var raced = await RequestAsync(first, MembershipRequestType.Hold, MembershipRequestStatus.Approved, -2, 10, plan.PlanId);
        var fine = await RequestAsync(second, MembershipRequestType.Hold, MembershipRequestStatus.Approved, -1, 10, plan.PlanId);
        await using var sample = NewContext();
        await using var db = BillingTestData.ContextWith(sample, new BillingSaveHook
        {
            Before = async (call, _) =>
            {
                if (call == 1)
                {
                    await using var other = NewContext();
                    await other.MembershipRequests.Where(r => r.RequestId == raced.RequestId)
                        .ExecuteUpdateAsync(s => s.SetProperty(r => r.ResultNote, "edited elsewhere"));
                }
            }
        });

        var applied = await MembershipChangeService.ApplyDueAsync(db);

        Assert.AreEqual(1, applied);
        var skipped = await ReloadAsync(raced.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Approved, skipped.Status);
        Assert.AreEqual("edited elsewhere", skipped.ResultNote);
        Assert.AreEqual(MemberMembershipStatus.Active, (await ReloadMemberAsync(first.UserId)).MembershipStatus);
        Assert.AreEqual(0, (await NoticesAsync(first.UserId)).Count);
        Assert.AreEqual(MembershipRequestStatus.InEffect, (await ReloadAsync(fine.RequestId)).Status);
        Assert.AreEqual(MemberMembershipStatus.Holding, (await ReloadMemberAsync(second.UserId)).MembershipStatus);
    }

    [TestMethod]
    public async Task ApplyDue_CompetingRunsApplyEachRequestOnlyOnce()
    {
        var (plan, member) = await SeedAsync();
        await ScheduleAsync(member, plan);
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Approved, 0, 10, plan.PlanId);

        var counts = new[] { await ApplyDueAsync(), await ApplyDueAsync() };

        Assert.AreEqual(1, counts.Sum());
        Assert.AreEqual(MembershipRequestStatus.InEffect, (await ReloadAsync(request.RequestId)).Status);
        Assert.AreEqual(1, (await NoticesAsync(member.UserId)).Count);
    }

    // ---- The per-request step ---------------------------------------------------------------------------------

    [TestMethod]
    public async Task Apply_UnknownRequest_ReturnsFalse()
    {
        await using var db = NewContext();

        Assert.IsFalse(await InvokeApplyAsync(db, 424242, endHoldNow: false));
        Assert.IsFalse(await InvokeApplyAsync(db, 424242, endHoldNow: true));
    }

    [TestMethod]
    [DataRow(MembershipRequestStatus.Pending, 0, 10, false)]
    [DataRow(MembershipRequestStatus.Approved, 1, 10, false)]
    [DataRow(MembershipRequestStatus.Approved, 1, 10, true)]
    [DataRow(MembershipRequestStatus.Completed, -10, 0, false)]
    [DataRow(MembershipRequestStatus.Completed, -10, 0, true)]
    [DataRow(MembershipRequestStatus.Withdrawn, -10, 0, true)]
    [DataRow(MembershipRequestStatus.InEffect, -2, 5, false)]
    public async Task Apply_RequestThatIsNotDue_ReturnsFalseAndChangesNothing(
        MembershipRequestStatus status, int effectiveInDays, int endInDays, bool endHoldNow)
    {
        var (plan, member) = await SeedAsync();
        var request = await RequestAsync(member, MembershipRequestType.Hold, status, effectiveInDays, endInDays, plan.PlanId);
        await using var db = NewContext();

        Assert.IsFalse(await InvokeApplyAsync(db, request.RequestId, endHoldNow));

        Assert.AreEqual(status, (await ReloadAsync(request.RequestId)).Status);
        Assert.AreEqual(MemberMembershipStatus.Active, (await ReloadMemberAsync(member.UserId)).MembershipStatus);
        Assert.AreEqual(0, (await NoticesAsync(member.UserId)).Count);
    }

    [TestMethod]
    public async Task Apply_EndNowForAHoldWithoutAnEndDate_EndsItToday()
    {
        var contractStart = Today.AddDays(-100);
        var (plan, member) = await SeedAsync(MemberMembershipStatus.Holding, contractStart);
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.InEffect, -6, null, plan.PlanId);
        await using var db = NewContext();

        Assert.IsTrue(await InvokeApplyAsync(db, request.RequestId, endHoldNow: true));

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Completed, saved.Status);
        Assert.AreEqual(Today, saved.EndDate);
        Assert.AreEqual("The hold lasted 6 day(s). Membership and billing resumed.", saved.ResultNote);
        Assert.AreEqual(contractStart.AddDays(6), (await ReloadMemberAsync(member.UserId)).ContractStartDate);
    }

    [TestMethod]
    public async Task Apply_EndNowForAHoldThatHasNotStartedByItsDate_LastedZeroDays()
    {
        var contractStart = Today.AddDays(-100);
        var (plan, member) = await SeedAsync(MemberMembershipStatus.Holding, contractStart);
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.InEffect, 3, 13, plan.PlanId);
        await using var db = NewContext();

        Assert.IsTrue(await InvokeApplyAsync(db, request.RequestId, endHoldNow: true));

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual("The hold lasted 0 day(s). Membership and billing resumed.", saved.ResultNote);
        Assert.AreEqual(Today, saved.EndDate);
        Assert.AreEqual(contractStart, (await ReloadMemberAsync(member.UserId)).ContractStartDate);
    }

    [TestMethod]
    public async Task Apply_EndNowForAnApprovedRequest_DoesNotEndAnything()
    {
        var (plan, member) = await SeedAsync();
        var request = await RequestAsync(member, MembershipRequestType.Hold, MembershipRequestStatus.Approved, 5, 15, plan.PlanId);
        await using var db = NewContext();

        Assert.IsFalse(await InvokeApplyAsync(db, request.RequestId, endHoldNow: true));

        Assert.AreEqual(MembershipRequestStatus.Approved, (await ReloadAsync(request.RequestId)).Status);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------

    [TestMethod]
    public void Ineligible_WithNoProblemsListed_GivesAGenericMessage()
    {
        var assessment = new MembershipAssessment(true, false, new List<string>(), new List<string>(), Today, null, 0m, 0m, null, null);

        var result = (MembershipResult)Private("Ineligible").Invoke(null, new object[] { assessment })!;

        Assert.AreEqual(MembershipOutcome.Invalid, result.Outcome);
        Assert.AreEqual("This request can't be made.", result.Message);
    }

    [TestMethod]
    public void Ineligible_WithProblems_JoinsThemWithSpaces()
    {
        var assessment = new MembershipAssessment(false, false, new List<string> { "One.", "Two." }, new List<string>(), Today, null, 0m, 0m, null, null);

        var result = (MembershipResult)Private("Ineligible").Invoke(null, new object[] { assessment })!;

        Assert.AreEqual(MembershipOutcome.Invalid, result.Outcome);
        Assert.AreEqual("One. Two.", result.Message);
    }

    [TestMethod]
    public void DescribeProgress_ForEveryStatus_ExplainsWhatHappensNext()
    {
        var effective = Today.AddDays(3);
        var end = Today.AddDays(20);

        string Describe(MembershipRequestType type, MembershipRequestStatus status, string? note = null) =>
            MembershipChangeService.DescribeProgress(new MembershipRequest { Type = type, Status = status, EffectiveDate = effective, EndDate = end, ResultNote = note });

        Assert.AreEqual($"The hold starts on {D(effective)}.", Describe(MembershipRequestType.Hold, MembershipRequestStatus.Approved));
        Assert.AreEqual($"The cancellation takes effect on {D(effective)}.", Describe(MembershipRequestType.Cancellation, MembershipRequestStatus.Approved));
        Assert.AreEqual($"The plan change takes effect on {D(effective)}.", Describe(MembershipRequestType.PlanChange, MembershipRequestStatus.Approved));
        Assert.AreEqual($"Your membership is on hold until {D(end)}.", Describe(MembershipRequestType.Hold, MembershipRequestStatus.InEffect));
        Assert.AreEqual("Done and dusted.", Describe(MembershipRequestType.Hold, MembershipRequestStatus.Completed, "Done and dusted."));
        Assert.AreEqual("It has been applied.", Describe(MembershipRequestType.Hold, MembershipRequestStatus.Completed));

    }
}
