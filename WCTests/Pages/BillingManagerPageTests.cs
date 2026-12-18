using Bunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services.Payments;
using WCTests.Accounts;
using WCTests.Billing;
using WCTests.Infrastructure;
using BillingManagerPage = Wellness_Center_Management_System.Components.Pages.BillingManager;

namespace WCTests.Pages;

[TestClass]
public sealed class BillingManagerPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<BillingManagerPage> Open(User? user)
    {
        if (user is null)
        {
            SignOut();
        }
        else
        {
            SignIn(user);
        }

        var cut = Ctx.Render<BillingManagerPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<BillingManagerPage> cut, string startsWith) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith(startsWith)).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void PressInRow(IRenderedComponent<BillingManagerPage> cut, string rowText, string text) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("tr").Where(r => r.TextContent.Contains(rowText))
            .SelectMany(r => r.QuerySelectorAll("button")).First(b => b.TextContent.Trim() == text).Click()).GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<BillingManagerPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void WaitForGone(IRenderedComponent<BillingManagerPage> cut, string text) =>
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains(text), $"'{text}' should be gone"), Patience);

    private FakeBillingGateway UseFakeGateway()
    {
        var fake = new FakeBillingGateway();
        Ctx.Services.AddSingleton<IPaymentGateway>(fake);
        return fake;
    }

    private async Task<(Staff Manager, MembershipPlan Plan, Member Member, BillingSchedule Schedule)> DueScheduleAsync(
        string memberName = "Sam Subscriber", decimal price = 50m, string token = "tok_visa_4242_ok",
        BillingScheduleStatus status = BillingScheduleStatus.Active, DateTime? next = null, int failures = 0)
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Gold", price);
        var member = await BillingTestData.AddMemberAsync(db, memberName, planId: plan.PlanId);
        var schedule = await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, price, status: status,
            nextBillingDate: next, failures: failures, token: token);
        return (manager, plan, member, schedule);
    }

    private async Task<BillingSchedule> ReloadAsync(int id)
    {
        await using var db = NewContext();
        return await db.BillingSchedules.AsNoTracking().SingleAsync(s => s.ScheduleId == id);
    }

    [TestMethod]
    public async Task FrontDeskStaff_IsToldOnlyManagersCanUseIt()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);

        var cut = Open(staff);

        StringAssert.Contains(cut.Markup, "Only managers can manage recurring billing.");
        Assert.AreEqual(0, cut.FindAll("button").Count);
    }

    [TestMethod]
    public void SignedOutVisitor_IsToldOnlyManagersCanUseIt()
    {
        var cut = Open(null);

        StringAssert.Contains(cut.Markup, "Only managers can manage recurring billing.");
    }

    [TestMethod]
    public async Task Manager_WithNothingSetUp_SeesEveryEmptyState()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);

        var cut = Open(manager);

        StringAssert.Contains(cut.Markup, "No schedules yet. Enroll a member below.");
        StringAssert.Contains(cut.Markup, "Every member with a plan already has a schedule.");
        StringAssert.Contains(cut.Markup, "No member owes anything.");
        StringAssert.Contains(cut.Markup, "No unacknowledged failed payments.");
        StringAssert.Contains(cut.Markup, "Run billing now (0 due)");
    }

    [TestMethod]
    public async Task RunningWithNothingDue_SaysSo_AsASuccess()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var cut = Open(manager);

        Press(cut, "Run billing now");

        WaitFor(cut, "No schedules are due.");
        StringAssert.Contains(cut.Markup, "alert-success");
    }

    [TestMethod]
    public async Task Schedules_ShowAgreementCardStatusAndWhatIsDue()
    {
        var (manager, _, _, _) = await DueScheduleAsync();

        var cut = Open(manager);

        StringAssert.Contains(cut.Markup, "Sam Subscriber");
        StringAssert.Contains(cut.Markup, AccountsTestData.Money(50m) + " monthly");
        StringAssert.Contains(cut.Markup, "Visa •••• 4242");
        StringAssert.Contains(cut.Markup, "Due");
        StringAssert.Contains(cut.Markup, "bg-success");
        StringAssert.Contains(cut.Markup, "Run billing now (1 due)");
        StringAssert.Contains(cut.Markup, "—");
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Charge now"));
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Pause"));
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Match plan"));
    }

    [TestMethod]
    public async Task Schedules_ShowFailuresBalancesAndMismatchedPlans()
    {
        var (manager, plan, member, schedule) = await DueScheduleAsync(price: 40m, failures: 1, status: BillingScheduleStatus.PastDue);
        await using (var db = NewContext())
        {
            await db.MembershipPlans.Where(p => p.PlanId == plan.PlanId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Price, 60m));
            await db.BillingSchedules.Where(s => s.ScheduleId == schedule.ScheduleId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastResult, "Failed: declined").SetProperty(x => x.LastBilledAt, DateTime.UtcNow));
            await BillingTestData.AddRecordAsync(db, member.UserId, 40m, BillingPaymentStatus.Pending);
        }

        var cut = Open(manager);

        StringAssert.Contains(cut.Markup, "Plan is now " + AccountsTestData.Money(60m) + " monthly");
        StringAssert.Contains(cut.Markup, "1 failed attempt");
        Assert.IsFalse(cut.Markup.Contains("1 failed attempts"));
        StringAssert.Contains(cut.Markup, "Owes " + AccountsTestData.Money(40m));
        StringAssert.Contains(cut.Markup, "Failed: declined");
        StringAssert.Contains(cut.Markup, "bg-danger");
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Match plan"));
        StringAssert.Contains(cut.Find("div.dashboard-cards").TextContent, "1 past due, 0 paused");
    }

    [TestMethod]
    public async Task ManyFailures_UsePluralWording_AndPausedSchedulesOfferResume()
    {
        var (manager, _, _, _) = await DueScheduleAsync(status: BillingScheduleStatus.Paused, failures: 3);

        var cut = Open(manager);

        StringAssert.Contains(cut.Markup, "3 failed attempts");
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Resume"));
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Pause"));
        StringAssert.Contains(cut.Find("div.dashboard-cards").TextContent, "0 past due, 1 paused");
    }

    [TestMethod]
    public async Task CancelledSchedules_HaveNoActions_AndSortLast()
    {
        var (manager, plan, _, _) = await DueScheduleAsync("Active Alice");
        await using (var db = NewContext())
        {
            var other = await BillingTestData.AddMemberAsync(db, "Cancelled Carl", planId: plan.PlanId);
            await BillingTestData.AddScheduleAsync(db, other.UserId, plan.PlanId, 10m, status: BillingScheduleStatus.Cancelled);
        }

        var cut = Open(manager);

        var rows = cut.FindAll("tbody tr");
        StringAssert.Contains(rows[0].TextContent, "Active Alice");
        StringAssert.Contains(rows[1].TextContent, "Cancelled Carl");
        Assert.AreEqual(0, rows[1].QuerySelectorAll("button").Length);
        Assert.IsFalse(rows[1].TextContent.Contains("Plan is now"));
    }

    [TestMethod]
    public async Task ScheduleNotYetDue_HasNoDueBadgeOrChargeButton()
    {
        var (manager, _, _, _) = await DueScheduleAsync(next: DateTime.Today.AddDays(10));

        var cut = Open(manager);

        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Charge now"));
        Assert.AreEqual(0, cut.FindAll("span.badge.bg-warning.text-dark").Count);
        StringAssert.Contains(cut.Markup, "Run billing now (0 due)");
    }

    [TestMethod]
    public async Task RunBillingNow_ChargesTheDueSchedule_AndAdvancesIt()
    {
        var (manager, _, member, schedule) = await DueScheduleAsync();
        var before = schedule.NextBillingDate;
        var cut = Open(manager);

        Press(cut, "Run billing now");

        WaitFor(cut, "Billing run finished: 1 approved");
        StringAssert.Contains(cut.Markup, "alert-success");
        StringAssert.Contains(cut.Markup, "0 failed.");
        var saved = await ReloadAsync(schedule.ScheduleId);
        Assert.IsTrue(saved.NextBillingDate > before);
        Assert.AreEqual("Paid", saved.LastResult);
        await using var db = NewContext();
        Assert.AreEqual(1, await db.BillingRecords.CountAsync(b => b.MemberId == member.UserId && b.PaymentStatus == BillingPaymentStatus.Paid));
        StringAssert.Contains(cut.Markup, "Paid");
    }

    [TestMethod]
    public async Task RunBillingNow_WithADeclinedCard_ReportsAnError_RaisesAnAlert_AndEscalatesPerRun()
    {
        var (manager, _, member, schedule) = await DueScheduleAsync(token: "tok_visa_0002_declined");
        var cut = Open(manager);

        Press(cut, "Run billing now");

        WaitFor(cut, "1 failed");
        StringAssert.Contains(cut.Markup, "alert-danger");
        WaitFor(cut, "The card was declined by the issuing bank.");
        StringAssert.Contains(cut.Markup, "1 failed attempt");
        StringAssert.Contains(cut.Markup, "Gold membership");
        StringAssert.Contains(cut.Find("div.dashboard-cards").TextContent, "1 past due");
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Acknowledge"));
        StringAssert.Contains(cut.Markup, "Across 1 member(s)");

        Press(cut, "Run billing now");
        WaitFor(cut, "2 failed attempts");
        Assert.AreEqual(2, (await ReloadAsync(schedule.ScheduleId)).ConsecutiveFailures);
    }

    [TestMethod]
    public async Task Acknowledge_RemovesTheFailedPaymentAlert()
    {
        var (manager, _, member, _) = await DueScheduleAsync();
        await using (var db = NewContext())
        {
            await BillingTestData.AddRecordAsync(db, member.UserId, 50m, BillingPaymentStatus.Failed, failureReason: null, description: null);
        }

        var cut = Open(manager);
        StringAssert.Contains(cut.Markup, "Membership charge");
        StringAssert.Contains(cut.Markup, "Payment failed");

        Press(cut, "Acknowledge");

        WaitFor(cut, "No unacknowledged failed payments.");
    }

    [TestMethod]
    public async Task ChargeNow_ChargesOnlyThatSchedule()
    {
        var (manager, plan, _, schedule) = await DueScheduleAsync("First Person");
        BillingSchedule second;
        await using (var db = NewContext())
        {
            var other = await BillingTestData.AddMemberAsync(db, "Second Person", planId: plan.PlanId);
            second = await BillingTestData.AddScheduleAsync(db, other.UserId, plan.PlanId, 50m);
        }

        var cut = Open(manager);
        PressInRow(cut, "First Person", "Charge now");

        WaitFor(cut, "Billing run finished: 1 approved");
        Assert.AreEqual("Paid", (await ReloadAsync(schedule.ScheduleId)).LastResult);
        Assert.IsNull((await ReloadAsync(second.ScheduleId)).LastResult);
    }

    [TestMethod]
    public async Task RunBillingNow_WhenTheGatewayBlowsUp_ShowsAGenericError()
    {
        var (manager, _, _, _) = await DueScheduleAsync();
        var fake = UseFakeGateway();
        fake.ChargeResponder = (_, _) => throw new InvalidOperationException("gateway offline");
        var cut = Open(manager);

        Press(cut, "Run billing now");

        WaitFor(cut, "The billing run hit an error.");
        StringAssert.Contains(cut.Markup, "alert-danger");
        Assert.IsFalse(cut.Markup.Contains("Running..."));
    }

    [TestMethod]
    public async Task RunBillingNow_AfterTheManagerLostTheirRole_IsRefused()
    {
        var (manager, _, _, _) = await DueScheduleAsync();
        var cut = Open(manager);
        await using (var db = NewContext())
        {
            await db.Staff.Where(s => s.UserId == manager.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Role, "Front Desk Associate"));
        }

        Press(cut, "Run billing now");

        WaitFor(cut, "Only a manager can run recurring billing.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task Pause_ThenResume_ChangesTheStatus()
    {
        var (manager, _, _, schedule) = await DueScheduleAsync();
        var cut = Open(manager);

        PressInRow(cut, "Sam Subscriber", "Pause");
        WaitFor(cut, "Schedule updated.");
        Assert.AreEqual(BillingScheduleStatus.Paused, (await ReloadAsync(schedule.ScheduleId)).Status);
        WaitFor(cut, "Resume");

        PressInRow(cut, "Sam Subscriber", "Resume");
        cut.WaitForAssertion(() => Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Pause")), Patience);
        Assert.AreEqual(BillingScheduleStatus.Active, (await ReloadAsync(schedule.ScheduleId)).Status);
    }

    [TestMethod]
    public async Task Cancel_StopsTheSchedule_AndRemovesItsActions()
    {
        var (manager, _, _, schedule) = await DueScheduleAsync();
        var cut = Open(manager);

        PressInRow(cut, "Sam Subscriber", "Cancel");

        cut.WaitForAssertion(() => Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Pause")), Patience);
        Assert.AreEqual(BillingScheduleStatus.Cancelled, (await ReloadAsync(schedule.ScheduleId)).Status);
        StringAssert.Contains(cut.Markup, "Choose a member...");
        StringAssert.Contains(cut.Markup, "Sam Subscriber (Gold");
    }

    [TestMethod]
    public async Task ChangingACancelledSchedule_ShowsTheServiceError()
    {
        var (manager, _, _, schedule) = await DueScheduleAsync();
        var cut = Open(manager);
        await using (var db = NewContext())
        {
            await db.BillingSchedules.Where(s => s.ScheduleId == schedule.ScheduleId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, BillingScheduleStatus.Cancelled));
        }

        PressInRow(cut, "Sam Subscriber", "Pause");

        WaitFor(cut, "A cancelled schedule can't be changed.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task MatchPlan_BringsTheScheduleInLineWithThePlan()
    {
        var (manager, plan, _, schedule) = await DueScheduleAsync(price: 40m);
        await using (var db = NewContext())
        {
            await db.MembershipPlans.Where(p => p.PlanId == plan.PlanId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Price, 65m));
        }

        var cut = Open(manager);
        PressInRow(cut, "Sam Subscriber", "Match plan");

        WaitFor(cut, "Schedule now follows the Gold plan");
        Assert.AreEqual(65m, (await ReloadAsync(schedule.ScheduleId)).Amount);
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Match plan"));
    }

    [TestMethod]
    public async Task MatchPlan_WhenTheMemberHasNoPlanAnymore_ShowsTheServiceError()
    {
        var (manager, plan, member, _) = await DueScheduleAsync(price: 40m);
        await using (var db = NewContext())
        {
            await db.MembershipPlans.Where(p => p.PlanId == plan.PlanId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Price, 65m));
        }

        var cut = Open(manager);
        await using (var db = NewContext())
        {
            await db.Members.Where(m => m.UserId == member.UserId).ExecuteUpdateAsync(s => s.SetProperty(m => m.MembershipPlanId, (int?)null));
        }

        PressInRow(cut, "Sam Subscriber", "Match plan");

        WaitFor(cut, "no longer has a membership plan");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task NewCard_OpensTheForm_AndCancelClosesIt()
    {
        var (manager, _, _, _) = await DueScheduleAsync();
        var cut = Open(manager);

        PressInRow(cut, "Sam Subscriber", "New card");
        WaitFor(cut, "Save new card");

        cut.InvokeAsync(() => cut.Find("button.btn-link").Click()).GetAwaiter().GetResult();
        WaitForGone(cut, "Save new card");
    }

    [TestMethod]
    public async Task NewCard_WithAValidCard_ReplacesThePaymentMethod()
    {
        var (manager, _, _, schedule) = await DueScheduleAsync(status: BillingScheduleStatus.PastDue, failures: 2);
        var cut = Open(manager);
        PressInRow(cut, "Sam Subscriber", "New card");
        WaitFor(cut, "Save new card");
        Press(cut, "Decline");
        cut.InvokeAsync(() => cut.FindAll("div.border.rounded input")[0].Change("Sam S")).GetAwaiter().GetResult();

        Press(cut, "Save new card");

        WaitFor(cut, "Payment method updated to Visa ending 0002.");
        WaitForGone(cut, "Save new card");
        var saved = await ReloadAsync(schedule.ScheduleId);
        Assert.AreEqual("0002", saved.CardLast4);
        Assert.AreEqual(0, saved.ConsecutiveFailures);
        Assert.AreEqual(BillingScheduleStatus.Active, saved.Status);
    }

    [TestMethod]
    public async Task NewCard_WithAnInvalidCard_KeepsTheFormOpenWithTheError()
    {
        var (manager, _, _, schedule) = await DueScheduleAsync();
        var cut = Open(manager);
        PressInRow(cut, "Sam Subscriber", "New card");
        WaitFor(cut, "Save new card");
        cut.InvokeAsync(() => cut.FindAll("div.border.rounded input")[0].Change("Sam S")).GetAwaiter().GetResult();

        Press(cut, "Save new card");

        WaitFor(cut, "The card number is not valid.");
        StringAssert.Contains(cut.Markup, "alert-danger");
        StringAssert.Contains(cut.Markup, "Save new card");
        Assert.AreEqual("4242", (await ReloadAsync(schedule.ScheduleId)).CardLast4);
    }

    [TestMethod]
    public async Task Enrollment_Lists_OnlyMembersWithAPlanAndNoLiveSchedule()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Silver", 30m);
        await BillingTestData.AddMemberAsync(db, "Eligible Eve", planId: plan.PlanId);
        await BillingTestData.AddMemberAsync(db, "Planless Pat");
        await BillingTestData.AddMemberAsync(db, "Inactive Ian", MemberMembershipStatus.Inactive, plan.PlanId);

        var cut = Open(manager);

        var options = cut.FindAll("select option").Select(o => o.TextContent).ToList();
        Assert.AreEqual(2, options.Count);
        StringAssert.Contains(options[1], "Eligible Eve");
        StringAssert.Contains(options[1], "Silver");
        Assert.IsTrue(cut.Find("button.btn-outline-primary").HasAttribute("disabled"));
    }

    [TestMethod]
    public async Task Enrollment_Continue_ThenCancel_ReturnsToTheList()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Silver", 30m);
        var member = await BillingTestData.AddMemberAsync(db, "Eligible Eve", planId: plan.PlanId);
        var cut = Open(manager);

        cut.InvokeAsync(() => cut.Find("select.form-select").Change(member.UserId.ToString())).GetAwaiter().GetResult();
        Press(cut, "Continue");

        WaitFor(cut, "Enrolling");
        StringAssert.Contains(cut.Markup, "Eligible Eve");
        StringAssert.Contains(cut.Markup, "Start recurring billing");

        cut.InvokeAsync(() => cut.Find("button.btn-link").Click()).GetAwaiter().GetResult();
        WaitFor(cut, "Choose a member...");
    }

    [TestMethod]
    public async Task Enrollment_WithAValidCard_CreatesTheSchedule()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Silver", 30m);
        var member = await BillingTestData.AddMemberAsync(db, "Eligible Eve", planId: plan.PlanId);
        var cut = Open(manager);
        cut.InvokeAsync(() => cut.Find("select.form-select").Change(member.UserId.ToString())).GetAwaiter().GetResult();
        Press(cut, "Continue");
        WaitFor(cut, "Start recurring billing");
        Press(cut, "Approve");

        Press(cut, "Start recurring billing");

        WaitFor(cut, "Eligible Eve is now billed");
        WaitFor(cut, "Every member with a plan already has a schedule.");
        var saved = await NewContext().BillingSchedules.SingleAsync(s => s.MemberId == member.UserId);
        Assert.AreEqual(30m, saved.Amount);
        Assert.AreEqual(manager.UserId, saved.CreatedByStaffId);
        Assert.AreEqual("4242", saved.CardLast4);
    }

    [TestMethod]
    public async Task Enrollment_WithAnInvalidCard_StaysOnTheCardForm()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Silver", 30m);
        var member = await BillingTestData.AddMemberAsync(db, "Eligible Eve", planId: plan.PlanId);
        var cut = Open(manager);
        cut.InvokeAsync(() => cut.Find("select.form-select").Change(member.UserId.ToString())).GetAwaiter().GetResult();
        Press(cut, "Continue");
        WaitFor(cut, "Start recurring billing");

        Press(cut, "Start recurring billing");

        WaitFor(cut, "The card number is not valid.");
        StringAssert.Contains(cut.Markup, "Enrolling");
        Assert.AreEqual(0, await NewContext().BillingSchedules.CountAsync());
    }

    [TestMethod]
    public async Task Enrollment_WhenSomeoneElseEnrolledThemFirst_ShowsTheServiceError()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Silver", 30m);
        var member = await BillingTestData.AddMemberAsync(db, "Eligible Eve", planId: plan.PlanId);
        var cut = Open(manager);
        cut.InvokeAsync(() => cut.Find("select.form-select").Change(member.UserId.ToString())).GetAwaiter().GetResult();
        Press(cut, "Continue");
        WaitFor(cut, "Start recurring billing");
        Press(cut, "Approve");
        await using (var other = NewContext())
        {
            await BillingTestData.AddScheduleAsync(other, member.UserId, plan.PlanId, 30m);
        }

        Press(cut, "Start recurring billing");

        WaitFor(cut, "already has a recurring billing schedule");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }
}
