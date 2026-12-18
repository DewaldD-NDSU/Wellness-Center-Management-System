using Bunit;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using WCTests.Accounts;
using WCTests.Billing;
using WCTests.Infrastructure;
using WCTests.Membership;
using MembershipPage = Wellness_Center_Management_System.Components.Pages.CustomerPages.MyMembership;

namespace WCTests.Pages;

[TestClass]
public sealed class MyMembershipPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<MembershipPage> Open(User user)
    {
        SignIn(user);
        var cut = Ctx.Render<MembershipPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading your membership"), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<MembershipPage> cut, params string[] texts) =>
        cut.FindAll("button").First(b => texts.Any(t => b.TextContent.Trim().StartsWith(t))).Click();

    private static void WaitFor(IRenderedComponent<MembershipPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void SetField(IRenderedComponent<MembershipPage> cut, string selector, string value) =>
        cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult();

    private static void AskToConfirm(IRenderedComponent<MembershipPage> cut) =>
        cut.WaitForAssertion(() =>
        {
            var ask = cut.FindAll("button").FirstOrDefault(b => b.TextContent.Trim() == "Cancel my membership" && !b.HasAttribute("disabled"));
            if (ask is not null)
            {
                ask.Click();
            }

            StringAssert.Contains(cut.Markup, "Are you sure?");
        }, Patience);

    private static void WaitUntilEnabled(IRenderedComponent<MembershipPage> cut, params string[] texts) =>
        cut.WaitForAssertion(() => Assert.IsTrue(cut.FindAll("button")
            .Any(b => texts.Any(t => b.TextContent.Trim().StartsWith(t)) && !b.HasAttribute("disabled"))), Patience);

    [TestMethod]
    public void Page_ForAnAnonymousVisitor_CannotIdentifyTheAccount()
    {
        SignOut();
        var cut = Ctx.Render<MembershipPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading your membership"), Patience);

        StringAssert.Contains(cut.Markup, "Unable to identify your account.");
    }

    [TestMethod]
    public async Task Page_ForAStaffAccount_SaysNoMemberWasFound()
    {
        await using var db = NewContext();
        var staff = await AccountsTestData.AddManagerAsync(db);

        var cut = Open(staff);

        StringAssert.Contains(cut.Markup, "A member account could not be found.");
    }

    [TestMethod]
    public async Task NoPlan_AndNoActivePlans_ExplainsThereIsNothingToPick()
    {
        await using var db = NewContext();
        var member = await MembershipTestData.AddMemberAsync(db);

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Choose a membership plan");
        StringAssert.Contains(cut.Markup, "no available membership plans");
    }

    [TestMethod]
    public async Task NoPlan_PickingAPlan_AssignsItAndStartsTheContract()
    {
        await using var db = NewContext();
        var member = await MembershipTestData.AddMemberAsync(db);
        await MembershipTestData.AddPlanAsync(db, "Silver", 30m, tier: 1);
        var gold = await MembershipTestData.AddPlanAsync(db, "Gold", 50m, tier: 2);
        await MembershipTestData.AddPlanAsync(db, "Retired", 10m, tier: 3, active: false);

        var cut = Open(member);
        Assert.IsTrue(cut.Find("button.btn-primary.mt-3").HasAttribute("disabled"));
        Assert.IsFalse(cut.Markup.Contains("Retired"));
        cut.FindAll("button").Where(b => b.TextContent.Contains("Select this plan")).Last().Click();
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Selected"));
        cut.Find("button.btn-primary.mt-3").Click();

        WaitFor(cut, "You selected the Gold membership plan.");
        await using var verify = NewContext();
        var saved = await verify.Members.AsNoTracking().FirstAsync(m => m.UserId == member.UserId);
        Assert.AreEqual(gold.PlanId, saved.MembershipPlanId);
        Assert.AreEqual(DateTime.Today, saved.ContractStartDate);
    }

    [TestMethod]
    public async Task NoPlan_WhenAPlanWasAssignedMeanwhile_RefusesToOverwriteIt()
    {
        await using var db = NewContext();
        var member = await MembershipTestData.AddMemberAsync(db);
        var plan = await MembershipTestData.AddPlanAsync(db, "Silver");
        var other = await MembershipTestData.AddPlanAsync(db, "Gold", tier: 2);
        var cut = Open(member);
        cut.FindAll("button").First(b => b.TextContent.Contains("Select this plan")).Click();
        (await db.Members.FirstAsync(m => m.UserId == member.UserId)).MembershipPlanId = other.PlanId;
        await db.SaveChangesAsync();

        cut.Find("button.btn-primary.mt-3").Click();

        WaitFor(cut, "You already have a membership plan.");
        Assert.AreEqual(other.PlanId, (await NewContext().Members.AsNoTracking().FirstAsync(m => m.UserId == member.UserId)).MembershipPlanId);
        Assert.AreEqual(plan.PlanName, "Silver");
    }

    [TestMethod]
    public async Task NoPlan_WhenThePlanWasRetiredMeanwhile_RefusesTheSelection()
    {
        await using var db = NewContext();
        var member = await MembershipTestData.AddMemberAsync(db);
        var plan = await MembershipTestData.AddPlanAsync(db, "Silver");
        var cut = Open(member);
        cut.FindAll("button").First(b => b.TextContent.Contains("Select this plan")).Click();
        (await db.MembershipPlans.FirstAsync(p => p.PlanId == plan.PlanId)).ActiveStatus = false;
        await db.SaveChangesAsync();

        cut.Find("button.btn-primary.mt-3").Click();

        WaitFor(cut, "no longer available");
    }

    [TestMethod]
    public async Task Dashboard_ForAMonthToMonthMemberWithABillingSchedule_ShowsPlanStatusAndNextBill()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db, "Gold", 50m);
        var member = await MembershipTestData.AddMemberAsync(db, plan);
        await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, nextBillingDate: DateTime.Today.AddDays(10));
        await BillingTestData.AddRecordAsync(db, member.UserId, 25m, BillingPaymentStatus.Pending);

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Gold");
        StringAssert.Contains(cut.Markup, "Month-to-month");
        StringAssert.Contains(cut.Markup, "No minimum term");
        StringAssert.Contains(cut.Markup, "In good standing");
        StringAssert.Contains(cut.Markup, "Next bill");
    }

    [TestMethod]
    public async Task Dashboard_ForAMemberOnAContract_ShowsTheTermAndNoRecurringBilling()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db, "Annual", 40m, commitmentMonths: 12);
        var member = await MembershipTestData.AddMemberAsync(db, plan, contractStart: DateTime.Today.AddMonths(-2));

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Contract runs until");
        StringAssert.Contains(cut.Markup, "12 month term");
        StringAssert.Contains(cut.Markup, "No recurring billing");
    }

    [TestMethod]
    public async Task Dashboard_ForAMemberWhoseContractFinished_SaysTheTermIsCompleted()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db, "Annual", 40m, commitmentMonths: 3);
        var member = await MembershipTestData.AddMemberAsync(db, plan, contractStart: DateTime.Today.AddMonths(-8));

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Minimum term completed");
    }

    [TestMethod]
    public async Task InactiveMember_IsToldToSeeTheFrontDesk()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db);
        var member = await MembershipTestData.AddMemberAsync(db, plan, MemberMembershipStatus.Inactive);

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Your membership is inactive.");
        StringAssert.Contains(cut.Markup, "Not active");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Contains("Put on hold")));
    }

    [TestMethod]
    public async Task Hold_AssessmentThenStart_CreatesTheHoldRequest()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db);
        var member = await MembershipTestData.AddMemberAsync(db, plan, contractStart: DateTime.Today.AddDays(-400));
        var cut = Open(member);

        Press(cut, "Put on hold");
        WaitFor(cut, "Request a membership hold");
        SetField(cut, "#holdStart", DateTime.Today.AddDays(5).ToString("yyyy-MM-dd"));
        SetField(cut, "#holdEnd", DateTime.Today.AddDays(25).ToString("yyyy-MM-dd"));
        WaitFor(cut, "20 days");
        WaitFor(cut, "holdReason");
        SetField(cut, "#holdReason", "Travelling");
        WaitUntilEnabled(cut, "Start hold", "Send for approval");
        Press(cut, "Start hold", "Send for approval");

        cut.WaitForAssertion(() => Assert.AreEqual(1, NewContext().MembershipRequests.Count()), Patience);
        WaitFor(cut, "Hold request");
        var request = await NewContext().MembershipRequests.AsNoTracking().FirstAsync();
        Assert.AreEqual("Travelling", request.Reason);
        Assert.AreEqual(0, cut.FindAll("#holdStart").Count);
    }

    [TestMethod]
    public async Task Hold_WithADateRangeThatIsTooShort_CannotBeSubmitted()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db);
        var member = await MembershipTestData.AddMemberAsync(db, plan, contractStart: DateTime.Today.AddDays(-400));
        var cut = Open(member);

        Press(cut, "Put on hold");
        SetField(cut, "#holdStart", DateTime.Today.AddDays(5).ToString("yyyy-MM-dd"));
        SetField(cut, "#holdEnd", DateTime.Today.AddDays(6).ToString("yyyy-MM-dd"));

        WaitFor(cut, "1 days");
        cut.WaitForAssertion(() => Assert.IsTrue(cut.FindAll("button")
            .First(b => b.TextContent.Trim().StartsWith("Start hold") || b.TextContent.Trim().StartsWith("Send for approval"))
            .HasAttribute("disabled")), Patience);
    }

    [TestMethod]
    public async Task Hold_ThatStartsTodayAndIsApproved_CanBeEndedEarly()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db);
        var member = await MembershipTestData.AddMemberAsync(db, plan, MemberMembershipStatus.Holding);
        await MembershipTestData.AddRequestAsync(db, member.UserId, MembershipRequestType.Hold, MembershipRequestStatus.InEffect,
            DateTime.Today.AddDays(-3), DateTime.Today.AddDays(20));

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "On hold until");
        StringAssert.Contains(cut.Markup, "In progress");
        Press(cut, "End hold now");

        cut.WaitForAssertion(() => Assert.AreEqual(MemberMembershipStatus.Active,
            NewContext().Members.AsNoTracking().First(m => m.UserId == member.UserId).MembershipStatus), Patience);
    }

    [TestMethod]
    public async Task HoldingMember_WhoseHoldHasNoRequest_ShowsOnHold()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db);
        var member = await MembershipTestData.AddMemberAsync(db, plan, MemberMembershipStatus.Holding);

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "On hold");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Contains("Put on hold")));
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Contains("Cancel membership")));
    }

    [TestMethod]
    public async Task PendingRequest_CanBeWithdrawn()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db);
        var member = await MembershipTestData.AddMemberAsync(db, plan);
        var request = await MembershipTestData.AddRequestAsync(db, member.UserId, MembershipRequestType.Cancellation, effective: DateTime.Today.AddDays(10));

        var cut = Open(member);
        StringAssert.Contains(cut.Markup, "Awaiting approval");
        StringAssert.Contains(cut.Markup, "You can start another request once this one is finished or withdrawn.");
        Press(cut, "Withdraw request");

        cut.WaitForAssertion(() => Assert.AreEqual(MembershipRequestStatus.Withdrawn,
            NewContext().MembershipRequests.AsNoTracking().First(r => r.RequestId == request.RequestId).Status), Patience);
    }

    [TestMethod]
    public async Task ApprovedRequest_NotYetStarted_ShowsItsState()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db);
        var member = await MembershipTestData.AddMemberAsync(db, plan);
        await MembershipTestData.AddRequestAsync(db, member.UserId, MembershipRequestType.Hold, MembershipRequestStatus.Approved,
            DateTime.Today.AddDays(5), DateTime.Today.AddDays(30));

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Approved, not started");
    }

    [TestMethod]
    public async Task ChangePlan_ChoosingAnUpgrade_ShowsTheProrationAndSubmits()
    {
        await using var db = NewContext();
        var silver = await MembershipTestData.AddPlanAsync(db, "Silver", 30m, tier: 1);
        var gold = await MembershipTestData.AddPlanAsync(db, "Gold", 60m, tier: 2);
        var member = await MembershipTestData.AddMemberAsync(db, silver);
        await BillingTestData.AddScheduleAsync(db, member.UserId, silver.PlanId, 30m, nextBillingDate: DateTime.Today.AddDays(15));
        var cut = Open(member);

        Press(cut, "Change plan");
        WaitFor(cut, "Change your plan");
        StringAssert.Contains(cut.Markup, "Current plan");
        Press(cut, "Choose this plan");
        WaitFor(cut, "Silver to Gold");
        cut.Find("#changeReason").Change("More classes");
        WaitUntilEnabled(cut, "Confirm change", "Send for approval");
        Press(cut, "Confirm change", "Send for approval");

        cut.WaitForAssertion(() => Assert.AreEqual(1, NewContext().MembershipRequests.Count()), Patience);
        Assert.AreEqual(gold.PlanId, (await NewContext().MembershipRequests.AsNoTracking().FirstAsync()).ToPlanId);
    }

    [TestMethod]
    public async Task ChangePlan_ChoosingADowngrade_StartsWithTheNextBill()
    {
        await using var db = NewContext();
        var gold = await MembershipTestData.AddPlanAsync(db, "Gold", 60m, tier: 2);
        var silver = await MembershipTestData.AddPlanAsync(db, "Silver", 30m, tier: 1);
        var member = await MembershipTestData.AddMemberAsync(db, gold);
        await BillingTestData.AddScheduleAsync(db, member.UserId, gold.PlanId, 60m, nextBillingDate: DateTime.Today.AddDays(15));
        var cut = Open(member);

        Press(cut, "Change plan");
        WaitFor(cut, "Change your plan");
        Press(cut, "Choose this plan");

        WaitFor(cut, "Gold to Silver");
        StringAssert.Contains(cut.Markup, "your next bill");
        StringAssert.Contains(cut.Markup, "Your recurring bill changes to");
    }

    [TestMethod]
    public async Task Cancel_AskForConfirmation_ThenSubmit()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db);
        var member = await MembershipTestData.AddMemberAsync(db, plan);
        var cut = Open(member);

        Press(cut, "Cancel membership");
        WaitFor(cut, "Request cancellation");
        SetField(cut, "#cancelDate", DateTime.Today.AddDays(14).ToString("yyyy-MM-dd"));
        SetField(cut, "#cancelReason", "Moving");
        // An in-flight assessment resets the confirmation, so keep asking until it sticks.
        AskToConfirm(cut);
        cut.InvokeAsync(() => cut.Find("button.btn-link").Click()).GetAwaiter().GetResult();
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Contains("Keep my membership")));
        AskToConfirm(cut);
        Press(cut, "Yes,");

        cut.WaitForAssertion(() => Assert.AreEqual(1, NewContext().MembershipRequests.Count()), Patience);
        Assert.AreEqual(MembershipRequestType.Cancellation, (await NewContext().MembershipRequests.AsNoTracking().FirstAsync()).Type);
    }

    [TestMethod]
    public async Task Cancel_ForAGuardianWithDependents_WarnsTheyLoseAccess()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db);
        var guardian = await MembershipTestData.AddMemberAsync(db, plan);
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        guardian.LinkedHouseholdId = household.HouseholdId;
        var child = await MembershipTestData.AddMemberAsync(db, householdId: household.HouseholdId);
        household.DependentMemberIds = new List<int> { child.UserId };
        await db.SaveChangesAsync();
        var cut = Open(guardian);

        Press(cut, "Cancel membership");

        WaitFor(cut, "dependents use your membership");
    }

    [TestMethod]
    public async Task ChoosingADifferentModeResetsTheForm()
    {
        await using var db = NewContext();
        var plan = await MembershipTestData.AddPlanAsync(db);
        var member = await MembershipTestData.AddMemberAsync(db, plan);
        var cut = Open(member);

        Press(cut, "Put on hold");
        WaitFor(cut, "Request a membership hold");
        Press(cut, "Cancel membership");

        WaitFor(cut, "Request cancellation");
        Assert.AreEqual(0, cut.FindAll("#holdStart").Count);
    }

    [TestMethod]
    public async Task History_ListsEveryKindOfRequestWithItsOutcome()
    {
        await using var db = NewContext();
        var silver = await MembershipTestData.AddPlanAsync(db, "Silver", 30m, tier: 1);
        var gold = await MembershipTestData.AddPlanAsync(db, "Gold", 60m, tier: 2);
        var member = await MembershipTestData.AddMemberAsync(db, silver);
        await MembershipTestData.AddRequestAsync(db, member.UserId, MembershipRequestType.Hold, MembershipRequestStatus.Completed,
            DateTime.Today.AddDays(-60), DateTime.Today.AddDays(-30), resultNote: "Hold ran its course");
        await MembershipTestData.AddRequestAsync(db, member.UserId, MembershipRequestType.Cancellation, MembershipRequestStatus.Rejected,
            DateTime.Today.AddDays(-20), fee: 75m);
        await MembershipTestData.AddRequestAsync(db, member.UserId, MembershipRequestType.PlanChange, MembershipRequestStatus.Completed,
            DateTime.Today.AddDays(-10), fromPlanId: silver.PlanId, toPlanId: gold.PlanId, before: 30m, after: 60m);
        await MembershipTestData.AddRequestAsync(db, member.UserId, MembershipRequestType.PlanChange, MembershipRequestStatus.Withdrawn,
            DateTime.Today.AddDays(-9), fromPlanId: gold.PlanId, toPlanId: silver.PlanId, before: 60m, after: 30m);
        await MembershipTestData.AddRequestAsync(db, member.UserId, MembershipRequestType.PlanChange, MembershipRequestStatus.Completed,
            DateTime.Today.AddDays(-8), fromPlanId: null, toPlanId: 9999, before: 30m, after: 30m);
        var rejected = await db.MembershipRequests.FirstAsync(r => r.Status == MembershipRequestStatus.Rejected);
        rejected.DecidedByName = "Mia Manager";
        rejected.DecisionNote = "Contract still running";
        await db.SaveChangesAsync();

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Request history");
        StringAssert.Contains(cut.Markup, "Hold ran its course");
        StringAssert.Contains(cut.Markup, "early termination fee");
        StringAssert.Contains(cut.Markup, "Mia Manager");
        StringAssert.Contains(cut.Markup, "Contract still running");
        StringAssert.Contains(cut.Markup, "Silver to Gold");
        StringAssert.Contains(cut.Markup, "/month)");
        StringAssert.Contains(cut.Markup, "Removed plan");
        StringAssert.Contains(cut.Markup, "No plan to");
        StringAssert.Contains(cut.Markup, "bg-danger");
        StringAssert.Contains(cut.Markup, "bg-success");
        StringAssert.Contains(cut.Markup, "bg-secondary");
    }
}
