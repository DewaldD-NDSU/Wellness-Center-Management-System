using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;
using WCTests.Infrastructure;
using static WCTests.Membership.MembershipTestData;

namespace WCTests.Membership;

// The policy checks a member sees before anything is saved: holds, cancellations and plan changes.
[TestClass]
public sealed class MembershipEvaluationTests : DbTestBase
{
    private async Task<(MembershipPlan Plan, Member Member)> ActiveMemberAsync(
        int commitmentMonths = 0, DateTime? contractStart = null, decimal price = 50m,
        PlanBillingFrequency frequency = PlanBillingFrequency.Monthly, MemberMembershipStatus status = MemberMembershipStatus.Active)
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db, "Gold", price, frequency, tier: 2, commitmentMonths: commitmentMonths);
        var member = await AddMemberAsync(db, plan, status, contractStart);
        return (plan, member);
    }

    private async Task<MembershipAssessment> HoldAsync(int memberId, DateTime start, DateTime end)
    {
        await using var db = NewContext();
        return await MembershipChangeService.EvaluateHoldAsync(db, memberId, start, end);
    }

    private async Task<MembershipAssessment> CancelAsync(int memberId, DateTime effective)
    {
        await using var db = NewContext();
        return await MembershipChangeService.EvaluateCancellationAsync(db, memberId, effective);
    }

    private async Task<MembershipAssessment> ChangeAsync(int memberId, int toPlanId)
    {
        await using var db = NewContext();
        return await MembershipChangeService.EvaluatePlanChangeAsync(db, memberId, toPlanId);
    }

    private static void AssertSingleProblem(MembershipAssessment assessment, string problem)
    {
        Assert.IsFalse(assessment.Eligible);
        CollectionAssert.AreEqual(new[] { problem }, assessment.Problems);
    }

    // ---- EvaluateHold ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task EvaluateHold_ValidShortHold_IsEligibleWithoutApproval()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(3);

        var assessment = await HoldAsync(member.UserId, start, start.AddDays(10));

        Assert.IsTrue(assessment.Eligible);
        Assert.IsFalse(assessment.NeedsApproval);
        Assert.AreEqual(0, assessment.Problems.Count);
        Assert.AreEqual(0, assessment.ApprovalReasons.Count);
        Assert.AreEqual(start, assessment.EffectiveDate);
        Assert.AreEqual(start.AddDays(10), assessment.EndDate);
        Assert.AreEqual(0m, assessment.Fee);
        Assert.AreEqual(0m, assessment.Proration);
        Assert.IsNull(assessment.ToPlan);
        Assert.IsNull(assessment.Kind);
    }

    [TestMethod]
    public async Task EvaluateHold_TimesOfDay_AreDroppedFromTheDates()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(2).AddHours(15);

        var assessment = await HoldAsync(member.UserId, start, start.AddDays(10).AddHours(3));

        Assert.IsTrue(assessment.Eligible);
        Assert.AreEqual(Today.AddDays(2), assessment.EffectiveDate);
        Assert.AreEqual(Today.AddDays(12), assessment.EndDate);
    }

    [TestMethod]
    public async Task EvaluateHold_UnknownMember_ReportsNoAccount()
    {
        var start = Today.AddDays(3);

        var assessment = await HoldAsync(98765, start, start.AddDays(10));

        AssertSingleProblem(assessment, "A member account could not be found.");
        Assert.AreEqual(start, assessment.EffectiveDate);
        Assert.AreEqual(start.AddDays(10), assessment.EndDate);
    }

    [TestMethod]
    public async Task EvaluateHold_MemberWithoutAPlan_AsksThemToChooseOne()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, plan: null);
        var start = Today.AddDays(3);

        var assessment = await HoldAsync(member.UserId, start, start.AddDays(10));

        AssertSingleProblem(assessment, "You don't have a membership plan yet. Choose one first.");
    }

    [TestMethod]
    public async Task EvaluateHold_MemberAlreadyHolding_SaysSo()
    {
        var (_, member) = await ActiveMemberAsync(status: MemberMembershipStatus.Holding);
        var start = Today.AddDays(3);

        AssertSingleProblem(await HoldAsync(member.UserId, start, start.AddDays(10)), "Your membership is already on hold.");
    }

    [TestMethod]
    public async Task EvaluateHold_InactiveMember_IsNotActive()
    {
        var (_, member) = await ActiveMemberAsync(status: MemberMembershipStatus.Inactive);
        var start = Today.AddDays(3);

        AssertSingleProblem(await HoldAsync(member.UserId, start, start.AddDays(10)), "Your membership is not active.");
    }

    [TestMethod]
    [DataRow(MembershipRequestStatus.Pending, true)]
    [DataRow(MembershipRequestStatus.Approved, true)]
    [DataRow(MembershipRequestStatus.InEffect, true)]
    [DataRow(MembershipRequestStatus.Completed, false)]
    [DataRow(MembershipRequestStatus.Rejected, false)]
    [DataRow(MembershipRequestStatus.Withdrawn, false)]
    public async Task EvaluateHold_RequestInProgress_BlocksOnlyWhileOpen(MembershipRequestStatus status, bool blocks)
    {
        var (_, member) = await ActiveMemberAsync();
        await using (var db = NewContext())
        {
            await AddRequestAsync(db, member.UserId, MembershipRequestType.PlanChange, status);
        }

        var start = Today.AddDays(3);
        var assessment = await HoldAsync(member.UserId, start, start.AddDays(10));

        if (blocks)
        {
            AssertSingleProblem(assessment, "You already have a membership request in progress.");
        }
        else
        {
            Assert.IsTrue(assessment.Eligible);
        }
    }

    [TestMethod]
    public async Task EvaluateHold_StartInThePast_IsRejected()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(-1);

        AssertSingleProblem(await HoldAsync(member.UserId, start, start.AddDays(10)), "The hold can't start in the past.");
    }

    [TestMethod]
    public async Task EvaluateHold_StartingToday_IsAllowed()
    {
        var (_, member) = await ActiveMemberAsync();

        Assert.IsTrue((await HoldAsync(member.UserId, Today, Today.AddDays(10))).Eligible);
    }

    [TestMethod]
    public async Task EvaluateHold_StartExactlyAtTheFurthestAllowedDate_IsAllowed()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(60);

        Assert.IsTrue((await HoldAsync(member.UserId, start, start.AddDays(10))).Eligible);
    }

    [TestMethod]
    public async Task EvaluateHold_StartOneDayBeyondTheFurthestDate_IsRejected()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(61);

        AssertSingleProblem(await HoldAsync(member.UserId, start, start.AddDays(10)), "A hold can start at most 60 days from now.");
    }

    [TestMethod]
    public async Task EvaluateHold_ShorterThanTheMinimum_IsRejected()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(3);

        AssertSingleProblem(await HoldAsync(member.UserId, start, start.AddDays(6)), "A hold must last at least 7 days.");
    }

    [TestMethod]
    public async Task EvaluateHold_ExactlyTheMinimum_IsAllowed()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(3);

        Assert.IsTrue((await HoldAsync(member.UserId, start, start.AddDays(7))).Eligible);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-5)]
    public async Task EvaluateHold_ZeroOrNegativeLength_IsBelowTheMinimum(int days)
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(10);

        AssertSingleProblem(await HoldAsync(member.UserId, start, start.AddDays(days)), "A hold must last at least 7 days.");
    }

    [TestMethod]
    public async Task EvaluateHold_ExactlyTheMaximum_IsAllowedButNeedsApproval()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(3);

        var assessment = await HoldAsync(member.UserId, start, start.AddDays(90));

        Assert.IsTrue(assessment.Eligible);
        Assert.IsTrue(assessment.NeedsApproval);
    }

    [TestMethod]
    public async Task EvaluateHold_LongerThanTheMaximum_IsRejectedWithoutAlsoCountingTheYearlyLimit()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(3);

        AssertSingleProblem(await HoldAsync(member.UserId, start, start.AddDays(91)), "A hold can last at most 90 days.");
    }

    [TestMethod]
    public async Task EvaluateHold_BeforeTheMinimumMembershipAge_IsRejected()
    {
        var (_, member) = await ActiveMemberAsync(contractStart: Today.AddDays(-29));

        AssertSingleProblem(await HoldAsync(member.UserId, Today, Today.AddDays(10)),
            "Holds are available after your first 30 days of membership.");
    }

    [TestMethod]
    public async Task EvaluateHold_ExactlyTheMinimumMembershipAge_IsAllowed()
    {
        var (_, member) = await ActiveMemberAsync(contractStart: Today.AddDays(-30));

        Assert.IsTrue((await HoldAsync(member.UserId, Today, Today.AddDays(10))).Eligible);
    }

    [TestMethod]
    public async Task EvaluateHold_MembershipAgeIsMeasuredAtTheHoldStart_NotToday()
    {
        var (_, member) = await ActiveMemberAsync(contractStart: Today.AddDays(-20));
        var early = Today.AddDays(9);
        var late = Today.AddDays(10);

        AssertSingleProblem(await HoldAsync(member.UserId, early, early.AddDays(10)), "Holds are available after your first 30 days of membership.");
        Assert.IsTrue((await HoldAsync(member.UserId, late, late.AddDays(10))).Eligible);
    }

    [TestMethod]
    public async Task EvaluateHold_YearlyLimit_AllowsUpToTheLimitAndRejectsBeyondIt()
    {
        var (_, member) = await ActiveMemberAsync();
        await using (var db = NewContext())
        {
            await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Completed,
                effective: Today.AddDays(-100), end: Today.AddDays(-20));
        }

        var start = Today.AddDays(3);
        var atLimit = await HoldAsync(member.UserId, start, start.AddDays(10));
        var overLimit = await HoldAsync(member.UserId, start, start.AddDays(11));

        Assert.IsTrue(atLimit.Eligible);
        AssertSingleProblem(overLimit, "Holds are limited to 90 days in 12 months, and you've already used 80.");
    }

    [TestMethod]
    public async Task EvaluateHold_HoldsOlderThanAYear_DoNotCountTowardTheYearlyLimit()
    {
        var (_, member) = await ActiveMemberAsync();
        await using (var db = NewContext())
        {
            await AddRequestAsync(db, member.UserId, status: MembershipRequestStatus.Completed,
                effective: Today.AddYears(-1).AddDays(-30), end: Today.AddYears(-1).AddDays(50));
        }

        var start = Today.AddDays(3);

        Assert.IsTrue((await HoldAsync(member.UserId, start, start.AddDays(30))).Eligible);
    }

    [TestMethod]
    public async Task EvaluateHold_ThirtyDays_IsAutoApprovedButThirtyOneNeedsAManager()
    {
        var (_, member) = await ActiveMemberAsync();
        var start = Today.AddDays(3);

        var thirty = await HoldAsync(member.UserId, start, start.AddDays(30));
        var thirtyOne = await HoldAsync(member.UserId, start, start.AddDays(31));

        Assert.IsTrue(thirty.Eligible);
        Assert.IsFalse(thirty.NeedsApproval);
        Assert.IsTrue(thirtyOne.Eligible);
        Assert.IsTrue(thirtyOne.NeedsApproval);
        CollectionAssert.AreEqual(new[] { "Holds longer than 30 days need manager approval." }, thirtyOne.ApprovalReasons);
    }

    [TestMethod]
    public async Task EvaluateHold_UnpaidBalance_NeedsApprovalButStaysEligible()
    {
        var (_, member) = await ActiveMemberAsync();
        await using (var db = NewContext())
        {
            await BillingTestData.AddRecordAsync(db, member.UserId, 40m, BillingPaymentStatus.Pending);
            await BillingTestData.AddRecordAsync(db, member.UserId, 15m, BillingPaymentStatus.Failed);
        }

        var start = Today.AddDays(3);
        var assessment = await HoldAsync(member.UserId, start, start.AddDays(10));

        Assert.IsTrue(assessment.Eligible);
        Assert.IsTrue(assessment.NeedsApproval);
        CollectionAssert.AreEqual(new[] { $"There is an unpaid balance of {Money(55m)}." }, assessment.ApprovalReasons);
    }

    [TestMethod]
    public async Task EvaluateHold_LongHoldWithUnpaidBalance_ListsBothApprovalReasonsInOrder()
    {
        var (_, member) = await ActiveMemberAsync();
        await using (var db = NewContext())
        {
            await BillingTestData.AddRecordAsync(db, member.UserId, 20m, BillingPaymentStatus.Pending);
        }

        var start = Today.AddDays(3);
        var assessment = await HoldAsync(member.UserId, start, start.AddDays(45));

        CollectionAssert.AreEqual(
            new[] { "Holds longer than 30 days need manager approval.", $"There is an unpaid balance of {Money(20m)}." },
            assessment.ApprovalReasons);
    }

    [TestMethod]
    public async Task EvaluateHold_SeveralProblems_AreAllReportedInOrder()
    {
        var (_, member) = await ActiveMemberAsync(status: MemberMembershipStatus.Holding, contractStart: Today.AddDays(-5));
        await using (var db = NewContext())
        {
            await AddRequestAsync(db, member.UserId, MembershipRequestType.PlanChange, MembershipRequestStatus.Pending);
        }

        var start = Today.AddDays(-2);
        var assessment = await HoldAsync(member.UserId, start, start.AddDays(3));

        CollectionAssert.AreEqual(
            new[]
            {
                "Your membership is already on hold.",
                "You already have a membership request in progress.",
                "The hold can't start in the past.",
                "A hold must last at least 7 days.",
                "Holds are available after your first 30 days of membership."
            },
            assessment.Problems);
    }

    [TestMethod]
    public async Task EvaluateHold_RulesFollowTheAdministratorSettings()
    {
        var (_, member) = await ActiveMemberAsync(contractStart: Today.AddDays(-3));
        await using (var db = NewContext())
        {
            await SetSettingAsync(db, SettingCatalog.HoldMinDays, 2);
            await SetSettingAsync(db, SettingCatalog.HoldMaxDays, 5);
            await SetSettingAsync(db, SettingCatalog.HoldAutoApproveDays, 3);
            await SetSettingAsync(db, SettingCatalog.HoldYearlyLimitDays, 4);
            await SetSettingAsync(db, SettingCatalog.HoldMinMembershipDays, 0);
            await SetSettingAsync(db, SettingCatalog.ChangeMaxDaysAhead, 1);
        }

        var tooFar = await HoldAsync(member.UserId, Today.AddDays(2), Today.AddDays(4));
        var tooLong = await HoldAsync(member.UserId, Today, Today.AddDays(6));
        var overYear = await HoldAsync(member.UserId, Today, Today.AddDays(5));
        var fine = await HoldAsync(member.UserId, Today.AddDays(1), Today.AddDays(5));

        AssertSingleProblem(tooFar, "A hold can start at most 1 days from now.");
        AssertSingleProblem(tooLong, "A hold can last at most 5 days.");
        AssertSingleProblem(overYear, "Holds are limited to 4 days in 12 months, and you've already used 0.");
        Assert.IsTrue(fine.Eligible);
        CollectionAssert.AreEqual(new[] { "Holds longer than 3 days need manager approval." }, fine.ApprovalReasons);
    }

    // ---- EvaluateCancellation -------------------------------------------------------------------------------

    [TestMethod]
    public async Task EvaluateCancellation_NoCommitment_IsEligibleWithoutFeeOrApproval()
    {
        var (_, member) = await ActiveMemberAsync();

        var assessment = await CancelAsync(member.UserId, Today.AddDays(5).AddHours(14));

        Assert.IsTrue(assessment.Eligible);
        Assert.IsFalse(assessment.NeedsApproval);
        Assert.AreEqual(Today.AddDays(5), assessment.EffectiveDate);
        Assert.IsNull(assessment.EndDate);
        Assert.AreEqual(0m, assessment.Fee);
        Assert.AreEqual(0, assessment.Problems.Count);
    }

    [TestMethod]
    public async Task EvaluateCancellation_UnknownMember_ReportsNoAccount()
    {
        var assessment = await CancelAsync(98765, Today);

        AssertSingleProblem(assessment, "A member account could not be found.");
        Assert.AreEqual(Today, assessment.EffectiveDate);
        Assert.IsNull(assessment.EndDate);
    }

    [TestMethod]
    public async Task EvaluateCancellation_MemberWithoutAPlan_AsksThemToChooseOne()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db, plan: null);

        AssertSingleProblem(await CancelAsync(member.UserId, Today), "You don't have a membership plan yet. Choose one first.");
    }

    [TestMethod]
    public async Task EvaluateCancellation_AlreadyInactive_IsRejected()
    {
        var (_, member) = await ActiveMemberAsync(status: MemberMembershipStatus.Inactive);

        AssertSingleProblem(await CancelAsync(member.UserId, Today), "Your membership is already inactive.");
    }

    [TestMethod]
    public async Task EvaluateCancellation_MemberOnHold_CanStillCancel()
    {
        var (_, member) = await ActiveMemberAsync(status: MemberMembershipStatus.Holding);

        Assert.IsTrue((await CancelAsync(member.UserId, Today)).Eligible);
    }

    [TestMethod]
    [DataRow(MembershipRequestStatus.Pending, true)]
    [DataRow(MembershipRequestStatus.Approved, true)]
    [DataRow(MembershipRequestStatus.InEffect, false)]
    [DataRow(MembershipRequestStatus.Completed, false)]
    [DataRow(MembershipRequestStatus.Rejected, false)]
    [DataRow(MembershipRequestStatus.Withdrawn, false)]
    public async Task EvaluateCancellation_RequestInProgress_BlocksOnlyPendingAndApproved(MembershipRequestStatus status, bool blocks)
    {
        var (_, member) = await ActiveMemberAsync();
        await using (var db = NewContext())
        {
            await AddRequestAsync(db, member.UserId, MembershipRequestType.Hold, status, effective: Today, end: Today.AddDays(10));
        }

        var assessment = await CancelAsync(member.UserId, Today);

        if (blocks)
        {
            AssertSingleProblem(assessment, "You already have a membership request in progress.");
        }
        else
        {
            Assert.IsTrue(assessment.Eligible);
        }
    }

    [TestMethod]
    public async Task EvaluateCancellation_DatedYesterday_IsRejected()
    {
        var (_, member) = await ActiveMemberAsync();

        AssertSingleProblem(await CancelAsync(member.UserId, Today.AddDays(-1)), "The cancellation can't be dated in the past.");
    }

    [TestMethod]
    public async Task EvaluateCancellation_DatedAtTheFurthestAllowedDate_IsAllowed()
    {
        var (_, member) = await ActiveMemberAsync();

        Assert.IsTrue((await CancelAsync(member.UserId, Today.AddDays(60))).Eligible);
    }

    [TestMethod]
    public async Task EvaluateCancellation_DatedOneDayBeyondTheFurthestDate_IsRejected()
    {
        var (_, member) = await ActiveMemberAsync();

        AssertSingleProblem(await CancelAsync(member.UserId, Today.AddDays(61)), "A cancellation can be dated at most 60 days ahead.");
    }

    [TestMethod]
    public async Task EvaluateCancellation_InsideTheContractTerm_NeedsApprovalAndCarriesTheEarlyTerminationFee()
    {
        var start = Today.AddMonths(-2);
        var (_, member) = await ActiveMemberAsync(commitmentMonths: 12, contractStart: start);

        var assessment = await CancelAsync(member.UserId, Today);

        var end = start.AddMonths(12);
        Assert.IsTrue(assessment.Eligible);
        Assert.IsTrue(assessment.NeedsApproval);
        Assert.AreEqual(50m, assessment.Fee);
        CollectionAssert.AreEqual(
            new[] { $"Your Gold agreement runs until {D(end)}. Leaving earlier needs manager approval and an early termination fee of {Money(50m)}." },
            assessment.ApprovalReasons);
    }

    [TestMethod]
    public async Task EvaluateCancellation_Fee_IsTheMonthlyEquivalentOfTheCurrentPlan()
    {
        var (_, member) = await ActiveMemberAsync(commitmentMonths: 12, contractStart: Today.AddMonths(-1), price: 12m, frequency: PlanBillingFrequency.Weekly);

        var assessment = await CancelAsync(member.UserId, Today);

        Assert.AreEqual(52m, assessment.Fee);
    }

    [TestMethod]
    public async Task EvaluateCancellation_EffectiveOnTheContractEndDate_HasNoFee()
    {
        var start = Today.AddYears(-1).AddDays(20);
        var (_, member) = await ActiveMemberAsync(commitmentMonths: 12, contractStart: start);
        var end = start.AddMonths(12);

        var onEnd = await CancelAsync(member.UserId, end);
        var dayBefore = await CancelAsync(member.UserId, end.AddDays(-1));

        Assert.IsFalse(onEnd.NeedsApproval);
        Assert.AreEqual(0m, onEnd.Fee);
        Assert.IsTrue(dayBefore.NeedsApproval);
        Assert.AreEqual(50m, dayBefore.Fee);
    }

    [TestMethod]
    public async Task EvaluateCancellation_ContractAlreadyOver_HasNoFee()
    {
        var (_, member) = await ActiveMemberAsync(commitmentMonths: 3, contractStart: Today.AddMonths(-6));

        var assessment = await CancelAsync(member.UserId, Today);

        Assert.IsFalse(assessment.NeedsApproval);
        Assert.AreEqual(0m, assessment.Fee);
    }

    [TestMethod]
    public async Task EvaluateCancellation_UnpaidBalance_NeedsApprovalAfterTheContractReason()
    {
        var (_, member) = await ActiveMemberAsync(commitmentMonths: 12, contractStart: Today.AddMonths(-1));
        await using (var db = NewContext())
        {
            await BillingTestData.AddRecordAsync(db, member.UserId, 35m, BillingPaymentStatus.Failed);
        }

        var assessment = await CancelAsync(member.UserId, Today);

        Assert.AreEqual(2, assessment.ApprovalReasons.Count);
        StringAssert.StartsWith(assessment.ApprovalReasons[0], "Your Gold agreement runs until");
        Assert.AreEqual($"There is an unpaid balance of {Money(35m)}.", assessment.ApprovalReasons[1]);
    }

    // ---- EvaluatePlanChange ---------------------------------------------------------------------------------

    private async Task<MembershipPlan> AddTargetPlanAsync(
        string name = "Platinum", decimal price = 100m, int tier = 3, PlanBillingFrequency frequency = PlanBillingFrequency.Monthly, bool active = true)
    {
        await using var db = NewContext();
        return await AddPlanAsync(db, name, price, frequency, tier, active: active);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_UnknownMember_ReportsNoAccountButStillReturnsThePlan()
    {
        var target = await AddTargetPlanAsync();

        var assessment = await ChangeAsync(98765, target.PlanId);

        AssertSingleProblem(assessment, "A member account could not be found.");
        Assert.AreEqual(target.PlanId, assessment.ToPlan!.PlanId);
        Assert.AreEqual(Today, assessment.EffectiveDate);
        Assert.IsNull(assessment.Kind);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_MemberWithoutAPlan_AsksThemToChooseOne()
    {
        var target = await AddTargetPlanAsync();
        await using var db = NewContext();
        var member = await AddMemberAsync(db, plan: null);

        AssertSingleProblem(await ChangeAsync(member.UserId, target.PlanId), "You don't have a membership plan yet. Choose one first.");
    }

    [TestMethod]
    public async Task EvaluatePlanChange_UnknownPlan_IsNotAvailable()
    {
        var (_, member) = await ActiveMemberAsync();

        var assessment = await ChangeAsync(member.UserId, 424242);

        AssertSingleProblem(assessment, "That plan isn't available.");
        Assert.IsNull(assessment.ToPlan);
        Assert.IsNull(assessment.Kind);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_InactivePlan_IsNotAvailable()
    {
        var (_, member) = await ActiveMemberAsync();
        var hidden = await AddTargetPlanAsync("Hidden", active: false);

        var assessment = await ChangeAsync(member.UserId, hidden.PlanId);

        AssertSingleProblem(assessment, "That plan isn't available.");
        Assert.IsNull(assessment.ToPlan);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_ToTheCurrentPlan_IsRejected()
    {
        var (plan, member) = await ActiveMemberAsync();

        var assessment = await ChangeAsync(member.UserId, plan.PlanId);

        AssertSingleProblem(assessment, "That is already your plan.");
        Assert.IsNull(assessment.Kind);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_WhileHolding_AsksToEndTheHoldFirst()
    {
        var (_, member) = await ActiveMemberAsync(status: MemberMembershipStatus.Holding);
        var target = await AddTargetPlanAsync();

        AssertSingleProblem(await ChangeAsync(member.UserId, target.PlanId), "Your membership is on hold. End the hold before changing plans.");
    }

    [TestMethod]
    public async Task EvaluatePlanChange_InactiveMember_IsNotActive()
    {
        var (_, member) = await ActiveMemberAsync(status: MemberMembershipStatus.Inactive);
        var target = await AddTargetPlanAsync();

        AssertSingleProblem(await ChangeAsync(member.UserId, target.PlanId), "Your membership is not active.");
    }

    [TestMethod]
    [DataRow(MembershipRequestStatus.Pending, true)]
    [DataRow(MembershipRequestStatus.Approved, true)]
    [DataRow(MembershipRequestStatus.InEffect, false)]
    [DataRow(MembershipRequestStatus.Completed, false)]
    public async Task EvaluatePlanChange_RequestInProgress_BlocksOnlyPendingAndApproved(MembershipRequestStatus status, bool blocks)
    {
        var (_, member) = await ActiveMemberAsync();
        var target = await AddTargetPlanAsync();
        await using (var db = NewContext())
        {
            await AddRequestAsync(db, member.UserId, MembershipRequestType.Cancellation, status);
        }

        var assessment = await ChangeAsync(member.UserId, target.PlanId);

        if (blocks)
        {
            AssertSingleProblem(assessment, "You already have a membership request in progress.");
        }
        else
        {
            Assert.IsTrue(assessment.Eligible);
        }
    }

    [TestMethod]
    public async Task EvaluatePlanChange_UpgradeWithABillingSchedule_ChargesTheProratedDifferenceFromToday()
    {
        var (plan, member) = await ActiveMemberAsync();
        var target = await AddTargetPlanAsync("Platinum", 100m, tier: 3);
        await using (var db = NewContext())
        {
            await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m, nextBillingDate: Today.AddDays(10));
        }

        var assessment = await ChangeAsync(member.UserId, target.PlanId);

        Assert.IsTrue(assessment.Eligible);
        Assert.IsFalse(assessment.NeedsApproval);
        Assert.AreEqual(PlanChangeKind.Upgrade, assessment.Kind);
        Assert.AreEqual(16.44m, assessment.Proration);
        Assert.AreEqual(Today, assessment.EffectiveDate);
        Assert.AreEqual(target.PlanId, assessment.ToPlan!.PlanId);
        Assert.AreEqual(0m, assessment.Fee);
        Assert.IsNull(assessment.EndDate);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_UpgradeWithoutABillingSchedule_HasNoProration()
    {
        var (_, member) = await ActiveMemberAsync();
        var target = await AddTargetPlanAsync();

        var assessment = await ChangeAsync(member.UserId, target.PlanId);

        Assert.AreEqual(PlanChangeKind.Upgrade, assessment.Kind);
        Assert.AreEqual(0m, assessment.Proration);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_UpgradeWithOnlyAPausedSchedule_HasNoProration()
    {
        var (plan, member) = await ActiveMemberAsync();
        var target = await AddTargetPlanAsync();
        await using (var db = NewContext())
        {
            await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m, status: BillingScheduleStatus.Paused, nextBillingDate: Today.AddDays(10));
        }

        Assert.AreEqual(0m, (await ChangeAsync(member.UserId, target.PlanId)).Proration);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_SameTierSamePrice_IsASwitchWithNoProration()
    {
        var (plan, member) = await ActiveMemberAsync();
        var sibling = await AddTargetPlanAsync("Gold Annual", 600m, tier: 2, frequency: PlanBillingFrequency.Annually);
        await using (var db = NewContext())
        {
            await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m, nextBillingDate: Today.AddDays(10));
        }

        var assessment = await ChangeAsync(member.UserId, sibling.PlanId);

        Assert.IsTrue(assessment.Eligible);
        Assert.AreEqual(PlanChangeKind.Switch, assessment.Kind);
        Assert.AreEqual(0m, assessment.Proration);
        Assert.AreEqual(Today, assessment.EffectiveDate);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_DowngradeWithAFutureBillingDate_StartsWithTheNextBill()
    {
        var (plan, member) = await ActiveMemberAsync();
        var target = await AddTargetPlanAsync("Basic", 20m, tier: 1);
        var next = Today.AddDays(12);
        await using (var db = NewContext())
        {
            await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m, nextBillingDate: next.AddHours(9));
        }

        var assessment = await ChangeAsync(member.UserId, target.PlanId);

        Assert.AreEqual(PlanChangeKind.Downgrade, assessment.Kind);
        Assert.AreEqual(next, assessment.EffectiveDate);
        Assert.AreEqual(0m, assessment.Proration);
        Assert.IsFalse(assessment.NeedsApproval);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_DowngradeWithBillingDueToday_StartsToday()
    {
        var (plan, member) = await ActiveMemberAsync();
        var target = await AddTargetPlanAsync("Basic", 20m, tier: 1);
        await using (var db = NewContext())
        {
            await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m, nextBillingDate: Today.AddHours(8));
        }

        Assert.AreEqual(Today, (await ChangeAsync(member.UserId, target.PlanId)).EffectiveDate);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_DowngradeWithOverdueBilling_StartsToday()
    {
        var (plan, member) = await ActiveMemberAsync();
        var target = await AddTargetPlanAsync("Basic", 20m, tier: 1);
        await using (var db = NewContext())
        {
            await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m, status: BillingScheduleStatus.PastDue, nextBillingDate: Today.AddDays(-4));
        }

        Assert.AreEqual(Today, (await ChangeAsync(member.UserId, target.PlanId)).EffectiveDate);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_DowngradeWithoutASchedule_StartsToday()
    {
        var (_, member) = await ActiveMemberAsync();
        var target = await AddTargetPlanAsync("Basic", 20m, tier: 1);

        var assessment = await ChangeAsync(member.UserId, target.PlanId);

        Assert.AreEqual(PlanChangeKind.Downgrade, assessment.Kind);
        Assert.AreEqual(Today, assessment.EffectiveDate);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_DowngradeInsideTheContract_NeedsApproval()
    {
        var start = Today.AddMonths(-2);
        var (_, member) = await ActiveMemberAsync(commitmentMonths: 12, contractStart: start);
        var target = await AddTargetPlanAsync("Basic", 20m, tier: 1);

        var assessment = await ChangeAsync(member.UserId, target.PlanId);

        Assert.IsTrue(assessment.Eligible);
        Assert.IsTrue(assessment.NeedsApproval);
        CollectionAssert.AreEqual(
            new[] { $"Your Gold agreement runs until {D(start.AddMonths(12))}. Moving to a lower plan earlier needs manager approval." },
            assessment.ApprovalReasons);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_UpgradeInsideTheContract_NeedsNoApproval()
    {
        var (_, member) = await ActiveMemberAsync(commitmentMonths: 12, contractStart: Today.AddMonths(-2));
        var target = await AddTargetPlanAsync();

        Assert.IsFalse((await ChangeAsync(member.UserId, target.PlanId)).NeedsApproval);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_UnpaidBalance_NeedsApproval()
    {
        var (_, member) = await ActiveMemberAsync();
        var target = await AddTargetPlanAsync();
        await using (var db = NewContext())
        {
            await BillingTestData.AddRecordAsync(db, member.UserId, 80m, BillingPaymentStatus.Pending);
        }

        var assessment = await ChangeAsync(member.UserId, target.PlanId);

        Assert.IsTrue(assessment.Eligible);
        CollectionAssert.AreEqual(new[] { $"There is an unpaid balance of {Money(80m)}." }, assessment.ApprovalReasons);
    }

    [TestMethod]
    public async Task EvaluatePlanChange_UnpaidBalanceAndUnavailablePlan_ReportsBothTheProblemAndTheBalance()
    {
        var (_, member) = await ActiveMemberAsync();
        await using (var db = NewContext())
        {
            await BillingTestData.AddRecordAsync(db, member.UserId, 10m, BillingPaymentStatus.Failed);
        }

        var assessment = await ChangeAsync(member.UserId, 424242);

        CollectionAssert.AreEqual(new[] { "That plan isn't available." }, assessment.Problems);
        Assert.IsTrue(assessment.NeedsApproval);
    }
}
