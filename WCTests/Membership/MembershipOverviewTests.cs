using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;
using WCTests.Infrastructure;
using static WCTests.Membership.MembershipTestData;

namespace WCTests.Membership;

// What a member sees about their membership: the overview, the plan comparison and the manager's request list.
[TestClass]
public sealed class MembershipOverviewTests : DbTestBase
{
    // ---- GetOverviewAsync -----------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetOverview_UnknownMember_ReturnsNull()
    {
        await using var db = NewContext();

        Assert.IsNull(await MembershipChangeService.GetOverviewAsync(db, 98765));
    }

    [TestMethod]
    public async Task GetOverview_ReturnsMemberPlanAndContractDates()
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db, "Gold", 50m, commitmentMonths: 12);
        var start = Today.AddMonths(-2);
        var member = await AddMemberAsync(db, plan, contractStart: start);

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.IsNotNull(overview);
        Assert.AreEqual(member.UserId, overview.Member.UserId);
        Assert.AreEqual("Gold", overview.Plan!.PlanName);
        Assert.AreEqual(start, overview.ContractStart);
        Assert.AreEqual(start.AddMonths(12), overview.ContractEnd);
        Assert.IsTrue(overview.InCommitment);
        Assert.AreEqual(0m, overview.OutstandingDue);
        Assert.IsNull(overview.Schedule);
        Assert.IsNull(overview.OpenRequest);
        Assert.AreEqual(0, overview.HeldDaysLastYear);
        Assert.AreEqual(0, overview.DependentCount);
        Assert.AreEqual(0, overview.History.Count);
        Assert.AreEqual("Gold", overview.PlanNames[plan.PlanId]);
    }

    [TestMethod]
    public async Task GetOverview_ContractEndingToday_IsNoLongerInCommitment()
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db, commitmentMonths: 12);
        var member = await AddMemberAsync(db, plan, contractStart: Today.AddYears(-1));

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.AreEqual(Today, overview!.ContractEnd);
        Assert.IsFalse(overview.InCommitment);
    }

    [TestMethod]
    public async Task GetOverview_ContractEndingTomorrow_IsStillInCommitment()
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db, commitmentMonths: 12);
        var member = await AddMemberAsync(db, plan, contractStart: Today.AddYears(-1).AddDays(1));

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.AreEqual(Today.AddDays(1), overview!.ContractEnd);
        Assert.IsTrue(overview.InCommitment);
    }

    [TestMethod]
    public async Task GetOverview_PlanWithoutCommitment_HasNoContractEnd()
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db, commitmentMonths: 0);
        var member = await AddMemberAsync(db, plan);

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.IsNotNull(overview!.ContractStart);
        Assert.IsNull(overview.ContractEnd);
        Assert.IsFalse(overview.InCommitment);
    }

    [TestMethod]
    public async Task GetOverview_NoContractStartDate_FallsBackToTheLocalDateTheAccountWasCreated()
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db, commitmentMonths: 6);
        var created = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(-100), DateTimeKind.Utc);
        var member = await AddMemberAsync(db, plan, noContractStart: true, createdAtUtc: created);

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        var expectedStart = created.ToLocalTime().Date;
        Assert.AreEqual(expectedStart, overview!.ContractStart);
        Assert.AreEqual(expectedStart.AddMonths(6), overview.ContractEnd);
    }

    [TestMethod]
    public async Task GetOverview_NoPlanAndNoContractStart_HasNoContractAtAll()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, plan: null, noContractStart: true);

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.IsNull(overview!.Plan);
        Assert.IsNull(overview.ContractStart);
        Assert.IsNull(overview.ContractEnd);
        Assert.IsFalse(overview.InCommitment);
    }

    [TestMethod]
    public async Task GetOverview_NoPlanButContractStartSet_KeepsTheStartWithoutAnEnd()
    {
        await using var db = NewContext();
        var start = Today.AddDays(-45);
        var member = await AddMemberAsync(db, plan: null, contractStart: start);

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.AreEqual(start, overview!.ContractStart);
        Assert.IsNull(overview.ContractEnd);
    }

    [TestMethod]
    public async Task GetOverview_OutstandingDue_SumsPendingAndFailedChargesNetOfAdjustments()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, await AddPlanAsync(db));
        var other = await AddMemberAsync(db, await AddPlanAsync(db, "Other"));
        await BillingTestData.AddRecordAsync(db, member.UserId, 30m, BillingPaymentStatus.Pending, adjusted: 5m);
        await BillingTestData.AddRecordAsync(db, member.UserId, 20m, BillingPaymentStatus.Failed);
        await BillingTestData.AddRecordAsync(db, member.UserId, 100m, BillingPaymentStatus.Paid);
        await BillingTestData.AddRecordAsync(db, member.UserId, 40m, BillingPaymentStatus.Waived);
        await BillingTestData.AddRecordAsync(db, member.UserId, 10m, BillingPaymentStatus.Pending, adjusted: -25m);
        await BillingTestData.AddRecordAsync(db, other.UserId, 999m, BillingPaymentStatus.Pending);

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        // 35 + 20, and the credited-over charge counts as zero rather than negative.
        Assert.AreEqual(55m, overview!.OutstandingDue);
    }

    [TestMethod]
    public async Task GetOverview_Schedule_IsTheLiveOneDueFirst()
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db);
        var member = await AddMemberAsync(db, plan);
        await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, nextBillingDate: Today.AddDays(10));
        var pastDue = await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, status: BillingScheduleStatus.PastDue, nextBillingDate: Today.AddDays(5));
        await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, status: BillingScheduleStatus.Paused, nextBillingDate: Today.AddDays(1));
        await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, status: BillingScheduleStatus.Cancelled, nextBillingDate: Today.AddDays(-9));

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.AreEqual(pastDue.ScheduleId, overview!.Schedule!.ScheduleId);
    }

    [TestMethod]
    public async Task GetOverview_OnlyPausedOrCancelledSchedules_HasNoLiveSchedule()
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db);
        var member = await AddMemberAsync(db, plan);
        await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, status: BillingScheduleStatus.Paused);
        await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, status: BillingScheduleStatus.Cancelled);

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.IsNull(overview!.Schedule);
    }

    [TestMethod]
    public async Task GetOverview_History_IsTheMembersOwnRequestsNewestFirst_AndOpenRequestIsTheNewestOpenOne()
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db);
        var member = await AddMemberAsync(db, plan);
        var other = await AddMemberAsync(db, plan);
        var now = DateTime.UtcNow;
        var oldest = await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Completed, requestedAt: now.AddDays(-30));
        var olderOpen = await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Pending, requestedAt: now.AddDays(-10));
        var newestOpen = await AddRequestAsync(db, member.UserId, MembershipRequestType.Cancellation, MembershipRequestStatus.Approved, requestedAt: now.AddDays(-2));
        var newestClosed = await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Rejected, requestedAt: now.AddDays(-1));
        await AddRequestAsync(db, other.UserId, status: MembershipRequestStatus.Pending, requestedAt: now);

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        CollectionAssert.AreEqual(
            new[] { newestClosed.RequestId, newestOpen.RequestId, olderOpen.RequestId, oldest.RequestId },
            overview!.History.Select(r => r.RequestId).ToArray());
        Assert.AreEqual(newestOpen.RequestId, overview.OpenRequest!.RequestId);
    }

    [TestMethod]
    public async Task GetOverview_OnlyClosedRequests_HasNoOpenRequest()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, await AddPlanAsync(db));
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Completed);
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Withdrawn);

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.IsNull(overview!.OpenRequest);
        Assert.AreEqual(2, overview.History.Count);
    }

    [TestMethod]
    public async Task GetOverview_PlanNames_ListsEveryPlanIncludingInactiveOnes()
    {
        await using var db = NewContext();
        var gold = await AddPlanAsync(db, "Gold");
        var retired = await AddPlanAsync(db, "Retired", active: false);
        var member = await AddMemberAsync(db, gold);

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.AreEqual(2, overview!.PlanNames.Count);
        Assert.AreEqual("Retired", overview.PlanNames[retired.PlanId]);
    }

    // ---- Held days in the last year -------------------------------------------------------------------------

    [TestMethod]
    public async Task GetOverview_HeldDays_CountsApprovedInEffectAndCompletedHoldsOnly()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, await AddPlanAsync(db));
        // 10 + 15 + 10 days count.
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Approved, effective: Today.AddDays(5), end: Today.AddDays(15));
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.InEffect, effective: Today.AddDays(-10), end: Today.AddDays(5));
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Completed, effective: Today.AddDays(-100), end: Today.AddDays(-90));
        // These do not.
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Pending, effective: Today.AddDays(20), end: Today.AddDays(50));
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Rejected, effective: Today.AddDays(-50), end: Today.AddDays(-40));
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Withdrawn, effective: Today.AddDays(-50), end: Today.AddDays(-30));
        await AddRequestAsync(db, member.UserId, MembershipRequestType.Cancellation, MembershipRequestStatus.Completed, effective: Today.AddDays(-20), end: Today.AddDays(-1));

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.AreEqual(35, overview!.HeldDaysLastYear);
    }

    [TestMethod]
    public async Task GetOverview_HeldDays_HoldStartingExactlyOneYearAgoStillCounts()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, await AddPlanAsync(db));
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Completed, effective: Today.AddYears(-1), end: Today.AddYears(-1).AddDays(12));

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.AreEqual(12, overview!.HeldDaysLastYear);
    }

    [TestMethod]
    public async Task GetOverview_HeldDays_HoldStartingBeforeTheLastYearIsIgnored()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, await AddPlanAsync(db));
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Completed,
            effective: Today.AddYears(-1).AddDays(-1), end: Today.AddYears(-1).AddDays(12));

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.AreEqual(0, overview!.HeldDaysLastYear);
    }

    // ---- Dependents -----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetOverview_PrimaryGuardian_CountsTheOtherHouseholdMembers()
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db);
        var guardian = await AddMemberAsync(db, plan);
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        guardian.LinkedHouseholdId = household.HouseholdId;
        await db.SaveChangesAsync();
        await AddMemberAsync(db, plan, householdId: household.HouseholdId);
        await AddMemberAsync(db, plan, householdId: household.HouseholdId);
        await AddMemberAsync(db, plan);

        var overview = await MembershipChangeService.GetOverviewAsync(db, guardian.UserId);

        Assert.AreEqual(2, overview!.DependentCount);
    }

    [TestMethod]
    public async Task GetOverview_DependentOfAnotherGuardian_HasNoDependents()
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db);
        var guardian = await AddMemberAsync(db, plan);
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        var dependent = await AddMemberAsync(db, plan, householdId: household.HouseholdId);
        await AddMemberAsync(db, plan, householdId: household.HouseholdId);

        var overview = await MembershipChangeService.GetOverviewAsync(db, dependent.UserId);

        Assert.AreEqual(0, overview!.DependentCount);
    }

    [TestMethod]
    public async Task GetOverview_LinkedToAHouseholdThatDoesNotExist_HasNoDependents()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, await AddPlanAsync(db), householdId: 424242);

        var overview = await MembershipChangeService.GetOverviewAsync(db, member.UserId);

        Assert.AreEqual(0, overview!.DependentCount);
    }

    // ---- GetPlanOptionsAsync --------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetPlanOptions_ListsActivePlansByTierThenPrice_WithDifferencesAndKinds()
    {
        await using var db = NewContext();
        var current = await AddPlanAsync(db, "Silver", 50m, tier: 2);
        var cheaperSameTier = await AddPlanAsync(db, "Silver Lite", 40m, tier: 2);
        var lower = await AddPlanAsync(db, "Bronze", 600m, PlanBillingFrequency.Annually, tier: 1);
        var higherDear = await AddPlanAsync(db, "Platinum", 120m, tier: 3);
        var higherCheap = await AddPlanAsync(db, "Gold", 90m, tier: 3);
        await AddPlanAsync(db, "Hidden", 5m, tier: 1, active: false);
        var member = await AddMemberAsync(db, current);

        var options = await MembershipChangeService.GetPlanOptionsAsync(db, member.UserId);

        CollectionAssert.AreEqual(
            new[] { lower.PlanId, cheaperSameTier.PlanId, current.PlanId, higherCheap.PlanId, higherDear.PlanId },
            options.Select(o => o.Plan.PlanId).ToArray());
        CollectionAssert.AreEqual(
            new[] { PlanChangeKind.Downgrade, PlanChangeKind.Downgrade, PlanChangeKind.Switch, PlanChangeKind.Upgrade, PlanChangeKind.Upgrade },
            options.Select(o => o.Kind).ToArray());
        // 600 a year is 50 a month: the same money as the current plan, but in a lower tier.
        CollectionAssert.AreEqual(
            new[] { 50m, 40m, 50m, 90m, 120m },
            options.Select(o => o.MonthlyEquivalent).ToArray());
        CollectionAssert.AreEqual(
            new[] { 0m, -10m, 0m, 40m, 70m },
            options.Select(o => o.MonthlyDifference).ToArray());
    }

    [TestMethod]
    public async Task GetPlanOptions_MemberWithoutAPlan_TreatsEveryPlanAsAnUpgradeFromNothing()
    {
        await using var db = NewContext();
        await AddPlanAsync(db, "Basic", 20m, tier: 1);
        await AddPlanAsync(db, "Premium", 80m, PlanBillingFrequency.Quarterly, tier: 2);
        var member = await AddMemberAsync(db, plan: null);

        var options = await MembershipChangeService.GetPlanOptionsAsync(db, member.UserId);

        Assert.AreEqual(2, options.Count);
        Assert.IsTrue(options.All(o => o.Kind == PlanChangeKind.Upgrade));
        Assert.AreEqual(20m, options[0].MonthlyDifference);
        Assert.AreEqual(26.67m, options[1].MonthlyDifference);
    }

    [TestMethod]
    public async Task GetPlanOptions_UnknownMember_BehavesLikeAMemberWithoutAPlan()
    {
        await using var db = NewContext();
        await AddPlanAsync(db, "Basic", 20m);

        var options = await MembershipChangeService.GetPlanOptionsAsync(db, 31337);

        Assert.AreEqual(1, options.Count);
        Assert.AreEqual(PlanChangeKind.Upgrade, options[0].Kind);
        Assert.AreEqual(20m, options[0].MonthlyDifference);
    }

    [TestMethod]
    public async Task GetPlanOptions_NoActivePlans_ReturnsEmptyList()
    {
        await using var db = NewContext();
        await AddPlanAsync(db, "Hidden", active: false);

        Assert.AreEqual(0, (await MembershipChangeService.GetPlanOptionsAsync(db, 1)).Count);
    }

    // ---- DescribeProgress -----------------------------------------------------------------------------------

    [TestMethod]
    public void DescribeProgress_ApprovedRequests_SayWhenTheyTakeEffect()
    {
        var date = new DateTime(2026, 8, 5);

        Assert.AreEqual($"The hold starts on {D(date)}.", MembershipChangeService.DescribeProgress(
            new MembershipRequest { Status = MembershipRequestStatus.Approved, Type = MembershipRequestType.Hold, EffectiveDate = date }));
        Assert.AreEqual($"The cancellation takes effect on {D(date)}.", MembershipChangeService.DescribeProgress(
            new MembershipRequest { Status = MembershipRequestStatus.Approved, Type = MembershipRequestType.Cancellation, EffectiveDate = date }));
        Assert.AreEqual($"The plan change takes effect on {D(date)}.", MembershipChangeService.DescribeProgress(
            new MembershipRequest { Status = MembershipRequestStatus.Approved, Type = MembershipRequestType.PlanChange, EffectiveDate = date }));
    }

    [TestMethod]
    public void DescribeProgress_HoldInEffect_SaysWhenTheMembershipResumes()
    {
        var request = new MembershipRequest { Status = MembershipRequestStatus.InEffect, Type = MembershipRequestType.Hold, EndDate = new DateTime(2026, 9, 1) };

        Assert.AreEqual($"Your membership is on hold until {D(new DateTime(2026, 9, 1))}.", MembershipChangeService.DescribeProgress(request));
    }

    [TestMethod]
    public void DescribeProgress_OtherStatuses_UseTheResultNoteOrAGenericLine()
    {
        Assert.AreEqual("Done and dusted.", MembershipChangeService.DescribeProgress(
            new MembershipRequest { Status = MembershipRequestStatus.Completed, ResultNote = "Done and dusted." }));
        Assert.AreEqual("It has been applied.", MembershipChangeService.DescribeProgress(
            new MembershipRequest { Status = MembershipRequestStatus.Completed }));
        Assert.AreEqual("Not applied.", MembershipChangeService.DescribeProgress(
            new MembershipRequest { Status = MembershipRequestStatus.Withdrawn, ResultNote = "Not applied." }));
        Assert.AreEqual("It has been applied.", MembershipChangeService.DescribeProgress(
            new MembershipRequest { Status = MembershipRequestStatus.Pending }));
    }

    // ---- GetRequestsAsync and CountPendingAsync -------------------------------------------------------------

    [TestMethod]
    public async Task GetRequests_NoFilter_ReturnsEveryRequestNewestFirstWithNames()
    {
        await using var db = NewContext();
        var silver = await AddPlanAsync(db, "Silver");
        var gold = await AddPlanAsync(db, "Gold");
        var ann = await AddMemberAsync(db, silver, name: "Ann Archer");
        var bob = await AddMemberAsync(db, gold, name: "Bob Baker");
        var now = DateTime.UtcNow;
        var first = await AddRequestAsync(db, ann.UserId, MembershipRequestType.PlanChange, MembershipRequestStatus.Pending,
            fromPlanId: silver.PlanId, toPlanId: gold.PlanId, requestedAt: now.AddDays(-2));
        var second = await AddRequestAsync(db, bob.UserId, MembershipRequestType.Hold, MembershipRequestStatus.Completed,
            fromPlanId: gold.PlanId, requestedAt: now.AddDays(-1));

        var rows = await MembershipChangeService.GetRequestsAsync(db);

        Assert.AreEqual(2, rows.Count);
        Assert.AreEqual(second.RequestId, rows[0].Request.RequestId);
        Assert.AreEqual("Bob Baker", rows[0].MemberName);
        Assert.AreEqual("Gold", rows[0].FromPlan);
        Assert.IsNull(rows[0].ToPlan);
        Assert.AreEqual(first.RequestId, rows[1].Request.RequestId);
        Assert.AreEqual("Ann Archer", rows[1].MemberName);
        Assert.AreEqual("Silver", rows[1].FromPlan);
        Assert.AreEqual("Gold", rows[1].ToPlan);
    }

    [TestMethod]
    public async Task GetRequests_WithStatus_ReturnsOnlyThatStatus()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, await AddPlanAsync(db));
        var pending = await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Pending);
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Approved);
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Completed);

        var rows = await MembershipChangeService.GetRequestsAsync(db, MembershipRequestStatus.Pending);

        Assert.AreEqual(1, rows.Count);
        Assert.AreEqual(pending.RequestId, rows[0].Request.RequestId);
        Assert.AreEqual(0, (await MembershipChangeService.GetRequestsAsync(db, MembershipRequestStatus.Rejected)).Count);
    }

    [TestMethod]
    public async Task GetRequests_UnknownMemberAndUnknownPlans_ShowPlaceholders()
    {
        await using var db = NewContext();
        await AddRequestAsync(db, 777, MembershipRequestType.PlanChange, fromPlanId: 9001, toPlanId: 9002);

        var rows = await MembershipChangeService.GetRequestsAsync(db);

        Assert.AreEqual("Unknown member", rows.Single().MemberName);
        Assert.IsNull(rows.Single().FromPlan);
        Assert.IsNull(rows.Single().ToPlan);
    }

    [TestMethod]
    public async Task GetRequests_Empty_ReturnsEmptyList()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await MembershipChangeService.GetRequestsAsync(db)).Count);
    }

    [TestMethod]
    public async Task GetRequests_ReturnsAtMost300_KeepingTheNewest()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, await AddPlanAsync(db));
        var start = DateTime.UtcNow.AddDays(-400);
        for (var i = 0; i < 301; i++)
        {
            db.MembershipRequests.Add(new MembershipRequest
            {
                MemberId = member.UserId,
                Type = MembershipRequestType.Hold,
                Status = MembershipRequestStatus.Completed,
                EffectiveDate = Today,
                RequestedAt = start.AddHours(i)
            });
        }

        await db.SaveChangesAsync();

        var rows = await MembershipChangeService.GetRequestsAsync(db);

        Assert.AreEqual(300, rows.Count);
        Assert.AreEqual(start.AddHours(300), rows[0].Request.RequestedAt);
        Assert.AreEqual(start.AddHours(1), rows[^1].Request.RequestedAt);
    }

    [TestMethod]
    public async Task CountPending_CountsOnlyPendingRequests()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, await AddPlanAsync(db));
        Assert.AreEqual(0, await MembershipChangeService.CountPendingAsync(db));

        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Pending);
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Pending);
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Approved);
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.InEffect);
        await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Rejected);

        Assert.AreEqual(2, await MembershipChangeService.CountPendingAsync(db));
    }
}
