using Bunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using Wellness_Center_Management_System.Services.Payments;
using WCTests.Accounts;
using WCTests.Billing;
using WCTests.Infrastructure;
using PaymentsPage = Wellness_Center_Management_System.Components.Pages.Payments;

namespace WCTests.Pages;

[TestClass]
public sealed class PaymentsPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<PaymentsPage> Open(User user)
    {
        SignIn(user);
        var cut = Ctx.Render<PaymentsPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<PaymentsPage> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith(text)).Click();

    private static void PressInRow(IRenderedComponent<PaymentsPage> cut, string rowText, string text) =>
        cut.FindAll("tr").Where(r => r.TextContent.Contains(rowText))
            .SelectMany(r => r.QuerySelectorAll("button")).First(b => b.TextContent.Trim().StartsWith(text)).Click();

    private static void WaitFor(IRenderedComponent<PaymentsPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void WaitForGone(IRenderedComponent<PaymentsPage> cut, string text) =>
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains(text), $"'{text}' should be gone"), Patience);

    private FakeBillingGateway UseFakeGateway()
    {
        var fake = new FakeBillingGateway();
        Ctx.Services.AddSingleton<IPaymentGateway>(fake);
        return fake;
    }

    [TestMethod]
    public async Task Page_ForAMember_ShowsTheNotAllowedMessage()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Only front-desk staff and managers can take payments.");
        Assert.AreEqual(0, cut.FindAll("#member-filter").Count);
    }

    [TestMethod]
    public void Page_ForAnAnonymousVisitor_ShowsTheNotAllowedMessage()
    {
        SignOut();
        var cut = Ctx.Render<PaymentsPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);

        StringAssert.Contains(cut.Markup, "Only front-desk staff and managers can take payments.");
    }

    [TestMethod]
    public async Task Page_ForAnInactiveFrontDeskUser_ShowsTheNotAllowedMessage()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddStaffAsync(db, "Front Desk Associate", StaffStatus.Inactive);

        var cut = Open(staff);

        StringAssert.Contains(cut.Markup, "Only front-desk staff and managers can take payments.");
    }

    [TestMethod]
    public async Task Page_WithNoMembers_ShowsTheEmptyDirectory()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);

        var cut = Open(staff);

        StringAssert.Contains(cut.Markup, "No members match that filter.");
        Assert.AreEqual(0, cut.FindAll("div.alert-danger").Count);
    }

    [TestMethod]
    public async Task Directory_ListsMembersWithPlanStatusAndWhatTheyOwe()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Platinum Plan", 80m);
        var owing = await BillingTestData.AddMemberAsync(db, "Olivia Owes", MemberMembershipStatus.Active, plan.PlanId);
        await BillingTestData.AddMemberAsync(db, "Harold Holding", MemberMembershipStatus.Holding);
        await BillingTestData.AddRecordAsync(db, owing.UserId, 35m, BillingPaymentStatus.Pending);

        var cut = Open(staff);

        StringAssert.Contains(cut.Markup, "Olivia Owes");
        StringAssert.Contains(cut.Markup, "Harold Holding");
        StringAssert.Contains(cut.Markup, "Platinum Plan");
        StringAssert.Contains(cut.Markup, "No plan");
        StringAssert.Contains(cut.Markup, AccountsTestData.Money(35m));
        Assert.AreEqual(1, cut.FindAll("span.badge.bg-secondary").Count);
        Assert.AreEqual(2, cut.FindAll("button").Count(b => b.TextContent.Contains("Take payment")));
    }

    [TestMethod]
    public async Task Filter_NarrowsTheDirectoryByNameEmailAndPlan()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Zenith Plan");
        await BillingTestData.AddMemberAsync(db, "Alice Anders", planId: plan.PlanId);
        var bob = await BillingTestData.AddMemberAsync(db, "Bob Brown");

        var cut = Open(staff);

        cut.Find("#member-filter").Input("alice");
        Assert.IsFalse(cut.Markup.Contains("Bob Brown"));
        StringAssert.Contains(cut.Markup, "Alice Anders");

        cut.Find("#member-filter").Input(bob.Email);
        StringAssert.Contains(cut.Markup, "Bob Brown");
        Assert.IsFalse(cut.Markup.Contains("Alice Anders"));

        cut.Find("#member-filter").Input("zenith");
        StringAssert.Contains(cut.Markup, "Alice Anders");
        Assert.IsFalse(cut.Markup.Contains("Bob Brown"));

        cut.Find("#member-filter").Input("nobody at all");
        StringAssert.Contains(cut.Markup, "No members match that filter.");

        cut.Find("#member-filter").Input("   ");
        StringAssert.Contains(cut.Markup, "Alice Anders");
        StringAssert.Contains(cut.Markup, "Bob Brown");
    }

    [TestMethod]
    public async Task FailedAlerts_ListEachFailureAndPluralizeTheHeading()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Fiona Failed");
        await BillingTestData.AddRecordAsync(db, member.UserId, 20m, BillingPaymentStatus.Failed, description: null, failureReason: "Card declined by bank");
        await BillingTestData.AddRecordAsync(db, member.UserId, 30m, BillingPaymentStatus.Failed, description: "Yoga fee", failureReason: null);

        var cut = Open(staff);

        StringAssert.Contains(cut.Markup, "2 failed payments need attention");
        StringAssert.Contains(cut.Markup, "Card declined by bank");
        StringAssert.Contains(cut.Markup, "Payment failed");
        StringAssert.Contains(cut.Markup, "Membership charge");
        StringAssert.Contains(cut.Markup, "Yoga fee");
    }

    [TestMethod]
    public async Task FailedAlerts_WithOneFailure_UseTheSingularHeading()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db);
        await BillingTestData.AddRecordAsync(db, member.UserId, 20m, BillingPaymentStatus.Failed);

        var cut = Open(staff);

        StringAssert.Contains(cut.Markup, "1 failed payment need attention");
    }

    [TestMethod]
    public async Task Acknowledge_RemovesTheAlertAndMarksTheRecord()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 20m, BillingPaymentStatus.Failed);

        var cut = Open(staff);
        Press(cut, "Acknowledge");

        WaitForGone(cut, "need attention");
        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync(b => b.TransactionId == record.TransactionId);
        Assert.IsNotNull(saved.AlertAcknowledgedAt);
        Assert.AreEqual(staff.UserId, saved.AlertAcknowledgedByStaffId);
    }

    [TestMethod]
    public async Task Collect_OpensTheMemberWithTheFailedChargeSelectedAndQuoted()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Colin Collect");
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 45m, BillingPaymentStatus.Failed, description: "Late fee");

        var cut = Open(staff);
        Press(cut, "Collect");

        WaitFor(cut, "Amount to charge");
        StringAssert.Contains(cut.Markup, "Colin Collect");
        StringAssert.Contains(cut.Markup, "Outstanding: Late fee");
        StringAssert.Contains(cut.Markup, $"Charge {AccountsTestData.Money(45m)}");
        Assert.IsNotNull(cut.Find($"#item-{record.TransactionId}").GetAttribute("checked"));
    }

    [TestMethod]
    public async Task TakePayment_ForAMemberWithAPlan_QuotesTheMembershipDues()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Gold", 50m);
        var member = await BillingTestData.AddMemberAsync(db, "Paula Plan", planId: plan.PlanId);
        await BillingTestData.AddRecordAsync(db, member.UserId, 50m, BillingPaymentStatus.Paid, timestamp: DateTime.UtcNow.AddDays(-30));

        var cut = Open(staff);
        PressInRow(cut, "Paula Plan", "Take payment");

        WaitFor(cut, "Amount to charge");
        StringAssert.Contains(cut.Markup, "Gold plan");
        StringAssert.Contains(cut.Markup, "monthly");
        StringAssert.Contains(cut.Markup, "Membership dues: Gold");
        StringAssert.Contains(cut.Markup, "The last membership payment");
        StringAssert.Contains(cut.Markup, "Recent transactions");
        Assert.IsNotNull(cut.Find("#item-membership").GetAttribute("checked"));
    }

    [TestMethod]
    public async Task TakePayment_ForAMemberWithoutAPlan_ShowsNoPlanAndNoCardForm()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        await BillingTestData.AddMemberAsync(db, "Nora NoPlan");

        var cut = Open(staff);
        PressInRow(cut, "Nora NoPlan", "Take payment");

        WaitFor(cut, "No membership plan.");
        Assert.AreEqual(0, cut.FindAll("#item-membership").Count);
        Assert.AreEqual(0, cut.FindAll("#number").Count);
        StringAssert.Contains(cut.Markup, "No transactions yet.");
    }

    [TestMethod]
    public async Task TakePayment_ForAnInactiveMember_OffersNoMembershipDues()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db);
        await BillingTestData.AddMemberAsync(db, "Ivan Inactive", MemberMembershipStatus.Inactive, plan.PlanId);

        var cut = Open(staff);
        PressInRow(cut, "Ivan Inactive", "Take payment");

        WaitFor(cut, "Recent transactions");
        Assert.AreEqual(0, cut.FindAll("#item-membership").Count);
        Assert.AreEqual(0, cut.FindAll("#number").Count);
    }

    [TestMethod]
    public async Task TakePayment_ForAMemberOnHold_ShowsTheHoldMessage()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db);
        await BillingTestData.AddMemberAsync(db, "Hank Hold", MemberMembershipStatus.Holding, plan.PlanId);

        var cut = Open(staff);
        PressInRow(cut, "Hank Hold", "Take payment");

        WaitFor(cut, "on hold");
        Assert.IsNotNull(cut.Find("div.alert.alert-danger[role=alert]"));
        Assert.AreEqual(0, cut.FindAll("#number").Count);
    }

    [TestMethod]
    public async Task SelectingAnotherItem_ReplacesTheQuote()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Gold", 50m);
        var member = await BillingTestData.AddMemberAsync(db, "Sam Select", planId: plan.PlanId);
        var outstanding = await BillingTestData.AddRecordAsync(db, member.UserId, 12m, BillingPaymentStatus.Pending, description: "Towel fee");
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId, 25m, "Pilates");

        var cut = Open(staff);
        PressInRow(cut, "Sam Select", "Take payment");
        WaitFor(cut, "Gold membership");

        cut.Find($"#item-{outstanding.TransactionId}").Change(true);
        WaitFor(cut, "Amount to charge: " + AccountsTestData.Money(12m));
        StringAssert.Contains(cut.Find("p strong").TextContent, AccountsTestData.Money(12m));

        cut.Find($"#program-{reservation.ReservationId}").Change(true);
        WaitFor(cut, "Amount to charge: " + AccountsTestData.Money(25m));
        StringAssert.Contains(cut.Markup, "Program: Pilates");
        StringAssert.Contains(cut.Find("p strong").TextContent, AccountsTestData.Money(25m));

        cut.Find("#item-membership").Change(true);
        WaitFor(cut, "Gold membership (");
    }

    [TestMethod]
    public async Task Programs_ForAHouseholdGuardian_IncludeDependentsAndNameThem()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var guardian = await BillingTestData.AddMemberAsync(db, "Gina Guardian");
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        var child = await BillingTestData.AddMemberAsync(db, "Charlie Child", householdId: household.HouseholdId);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, child.UserId, 30m, "Swim Lessons");

        var cut = Open(staff);
        PressInRow(cut, "Gina Guardian", "Take payment");

        WaitFor(cut, "Swim Lessons");
        StringAssert.Contains(cut.Markup, "for Charlie Child");
        cut.Find($"#program-{reservation.ReservationId}").Change(true);
        WaitFor(cut, "Amount to charge");
        StringAssert.Contains(cut.Markup, "Swim Lessons on");
    }

    [TestMethod]
    public async Task Fill_TestCardButtons_FillTheFormAndKeepAnExistingHolder()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db);
        await BillingTestData.AddMemberAsync(db, "Fran Fill", planId: plan.PlanId);

        var cut = Open(staff);
        PressInRow(cut, "Fran Fill", "Take payment");
        WaitFor(cut, "Card (card reader entry)");

        Press(cut, "Approve");
        Assert.AreEqual("4242 4242 4242 4242", cut.Find("#number").GetAttribute("value"));
        Assert.AreEqual("Fran Fill", cut.Find("#holder").GetAttribute("value"));
        Assert.AreEqual("123", cut.Find("#cvc").GetAttribute("value"));
        Assert.AreEqual("12", cut.Find("#month").GetAttribute("value"));

        cut.Find("#holder").Change("Custom Holder");
        Press(cut, "Decline");
        Assert.AreEqual("4000 0000 0000 0002", cut.Find("#number").GetAttribute("value"));
        Assert.AreEqual("Custom Holder", cut.Find("#holder").GetAttribute("value"));

        Press(cut, "No funds");
        Assert.AreEqual("4000 0000 0000 9995", cut.Find("#number").GetAttribute("value"));
        Press(cut, "Gateway error");
        Assert.AreEqual("4000 0000 0000 0119", cut.Find("#number").GetAttribute("value"));
    }

    [TestMethod]
    public async Task Pay_WithAnApprovedCard_RecordsAPaidChargeAndOffersTheReceipt()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Gold", 50m);
        var member = await BillingTestData.AddMemberAsync(db, "Pam Payer", planId: plan.PlanId);

        var cut = Open(staff);
        PressInRow(cut, "Pam Payer", "Take payment");
        WaitFor(cut, "Card (card reader entry)");
        Press(cut, "Approve");
        Press(cut, "Charge");

        WaitFor(cut, "approved");
        StringAssert.Contains(cut.Markup, "Open receipt");
        Assert.AreEqual(1, cut.FindAll("div.alert-success").Count);
        Assert.IsTrue(cut.FindAll("#number").All(n => string.IsNullOrEmpty(n.GetAttribute("value"))));
        Assert.IsTrue(cut.FindAll("#cvc").All(n => string.IsNullOrEmpty(n.GetAttribute("value"))));

        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync(b => b.MemberId == member.UserId);
        Assert.AreEqual(BillingPaymentStatus.Paid, saved.PaymentStatus);
        Assert.AreEqual("4242", saved.CardLast4);
        Assert.AreEqual(staff.UserId, saved.RecordedByStaffId);
        Assert.AreEqual(50m, saved.Amount);
        Assert.AreEqual(1, cut.FindAll("a[href^='/receipts/']").Count(a => a.TextContent.Contains("Open receipt")));
    }

    [TestMethod]
    public async Task Pay_WithManuallyTypedCardDetails_UsesThem()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Gold", 50m);
        var member = await BillingTestData.AddMemberAsync(db, "Manny Manual", planId: plan.PlanId);

        var cut = Open(staff);
        PressInRow(cut, "Manny Manual", "Take payment");
        WaitFor(cut, "Card (card reader entry)");
        cut.Find("#holder").Change("Manny M");
        cut.Find("#number").Change("5555 5555 5555 4444");
        cut.Find("#month").Change("11");
        cut.Find("#year").Change((DateTime.Today.Year + 3).ToString());
        cut.Find("#cvc").Change("456");
        Press(cut, "Charge");

        WaitFor(cut, "approved");
        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync(b => b.MemberId == member.UserId);
        Assert.AreEqual("4444", saved.CardLast4);
        Assert.AreEqual("Mastercard", saved.CardBrand);
    }

    [TestMethod]
    public async Task Pay_WithADeclinedCard_ShowsTheReasonAndRaisesAnAlert()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Gold", 50m);
        var member = await BillingTestData.AddMemberAsync(db, "Dan Declined", planId: plan.PlanId);

        var cut = Open(staff);
        PressInRow(cut, "Dan Declined", "Take payment");
        WaitFor(cut, "Card (card reader entry)");
        Press(cut, "Decline");
        Press(cut, "Charge");

        WaitFor(cut, "The card was declined by the issuing bank.");
        Assert.IsTrue(cut.FindAll("div.alert-danger").Count >= 2, "the result and the failed-payment alert both show");
        StringAssert.Contains(cut.Markup, "1 failed payment need attention");
        Assert.AreEqual(0, cut.FindAll("a").Count(a => a.TextContent.Contains("Open receipt")));

        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync(b => b.MemberId == member.UserId);
        Assert.AreEqual(BillingPaymentStatus.Failed, saved.PaymentStatus);
    }

    [TestMethod]
    public async Task Pay_WithAnInvalidCard_ShowsTheCardProblemAndRecordsNothing()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Ida Invalid", planId: plan.PlanId);

        var cut = Open(staff);
        PressInRow(cut, "Ida Invalid", "Take payment");
        WaitFor(cut, "Card (card reader entry)");
        Press(cut, "Charge");

        WaitFor(cut, "Enter the name on the card.");

        cut.Find("#holder").Change("Ida I");
        cut.Find("#number").Change("1234");
        Press(cut, "Charge");
        WaitFor(cut, "The card number is not valid.");

        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingRecords.CountAsync(b => b.MemberId == member.UserId));
    }

    [TestMethod]
    public async Task Pay_WithAProcessorError_ReportsItAsAFailure()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db);
        await BillingTestData.AddMemberAsync(db, "Gus Gateway", planId: plan.PlanId);

        var cut = Open(staff);
        PressInRow(cut, "Gus Gateway", "Take payment");
        WaitFor(cut, "Card (card reader entry)");
        Press(cut, "Gateway error");
        Press(cut, "Charge");

        WaitFor(cut, "The payment processor reported an error.");
    }

    [TestMethod]
    public async Task Pay_WhenTheGatewayThrows_ShowsAGenericMessageAndClearsTheCard()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db);
        await BillingTestData.AddMemberAsync(db, "Tess Throws", planId: plan.PlanId);
        var fake = UseFakeGateway();
        fake.OnCharge = () => throw new InvalidOperationException("gateway offline");

        var cut = Open(staff);
        PressInRow(cut, "Tess Throws", "Take payment");
        WaitFor(cut, "Card (card reader entry)");
        Press(cut, "Approve");
        Press(cut, "Charge");

        WaitFor(cut, "The payment couldn't be completed.");
        Assert.AreEqual(string.Empty, cut.Find("#number").GetAttribute("value") ?? string.Empty);
        Assert.AreEqual(string.Empty, cut.Find("#cvc").GetAttribute("value") ?? string.Empty);
    }

    [TestMethod]
    public async Task Pay_WhenTheChargeChangesMidPayment_ReportsAConflict()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Cleo Conflict");
        await BillingTestData.AddRecordAsync(db, member.UserId, 40m, BillingPaymentStatus.Pending, description: "Locker fee");
        var fake = UseFakeGateway();
        fake.OnCharge = async () =>
        {
            await using var other = NewContext();
            await other.BillingRecords.ExecuteUpdateAsync(s => s.SetProperty(b => b.Description, "Locker fee (edited)"));
        };

        var cut = Open(staff);
        PressInRow(cut, "Cleo Conflict", "Take payment");
        WaitFor(cut, "Outstanding: Locker fee");
        cut.Find("[id^='item-']").Change(true);
        WaitFor(cut, "Amount to charge");
        Press(cut, "Charge");

        WaitFor(cut, "changed by someone else");
    }

    [TestMethod]
    public async Task Pay_AnOutstandingCharge_MarksItPaid()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Otto Outstanding");
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 40m, BillingPaymentStatus.Failed, description: "Locker fee");

        var cut = Open(staff);
        PressInRow(cut, "Otto Outstanding", "Take payment");
        WaitFor(cut, "Outstanding: Locker fee");
        cut.Find($"#item-{record.TransactionId}").Change(true);
        WaitFor(cut, "Amount to charge");
        Press(cut, "Approve");
        Press(cut, "Charge");

        WaitFor(cut, "approved");
        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync(b => b.TransactionId == record.TransactionId);
        Assert.AreEqual(BillingPaymentStatus.Paid, saved.PaymentStatus);
        Assert.AreEqual(1, await check.BillingRecords.CountAsync(b => b.MemberId == member.UserId));
    }

    [TestMethod]
    public async Task Pay_AProgramRegistration_CreatesAProgramCharge()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Perry Program");
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId, 25m, "Spin Class");

        var cut = Open(staff);
        PressInRow(cut, "Perry Program", "Take payment");
        WaitFor(cut, "Program: Spin Class");
        cut.Find($"#program-{reservation.ReservationId}").Change(true);
        WaitFor(cut, "Amount to charge");
        Press(cut, "Approve");
        Press(cut, "Charge");

        WaitFor(cut, "approved");
        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync(b => b.MemberId == member.UserId);
        Assert.AreEqual(BillingChargeType.Program, saved.ChargeType);
        Assert.AreEqual(reservation.ReservationId, saved.ReservationId);
    }

    [TestMethod]
    public async Task History_ShowsEachStatusRefundedAmountAndReceiptLinks()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Hilda History");
        await BillingTestData.AddRecordAsync(db, member.UserId, 100m, BillingPaymentStatus.Paid, refunded: 20m, description: null);
        await BillingTestData.AddRecordAsync(db, member.UserId, 60m, BillingPaymentStatus.Refunded, refunded: 60m);
        await BillingTestData.AddRecordAsync(db, member.UserId, 10m, BillingPaymentStatus.Waived, adjusted: -10m);
        await BillingTestData.AddRecordAsync(db, member.UserId, 15m, BillingPaymentStatus.Pending);

        var cut = Open(staff);
        PressInRow(cut, "Hilda History", "Take payment");

        WaitFor(cut, "Recent transactions");
        StringAssert.Contains(cut.Markup, "refunded");
        Assert.AreEqual(1, cut.FindAll("span.badge.bg-success").Count(b => b.TextContent == "Paid"));
        Assert.AreEqual(1, cut.FindAll("span.badge.bg-secondary").Count(b => b.TextContent == "Refunded"));
        Assert.AreEqual(1, cut.FindAll("span.badge.bg-info").Count(b => b.TextContent == "Waived"));
        Assert.AreEqual(1, cut.FindAll("table.align-middle span.badge.bg-warning").Count(b => b.TextContent == "Pending"));
        Assert.AreEqual(2, cut.FindAll("table.table.align-middle a[href^='/receipts/']").Count);
    }

    [TestMethod]
    public async Task Adjust_ByFrontDesk_SubmitsARequestForManagerApproval()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Rita Refund");
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 100m, BillingPaymentStatus.Paid);

        var cut = Open(staff);
        PressInRow(cut, "Rita Refund", "Take payment");
        WaitFor(cut, "Recent transactions");
        Press(cut, "Refund / adjust");
        WaitFor(cut, "A manager must approve this before anything changes.");

        Press(cut, "Submit");
        WaitFor(cut, "Give a reason of at least 5 characters");
        StringAssert.Contains(cut.Markup, "Request a refund or adjustment");

        cut.Find("#adjReason").Change("Customer asked for money back");
        cut.Find("#adjAmount").Change("40");
        Press(cut, "Submit");

        WaitFor(cut, "Request sent. A manager will review it.");
        WaitFor(cut, "Request pending");
        Assert.AreEqual(0, cut.FindAll("#adjust-panel").Count);

        await using var check = NewContext();
        var adjustment = await check.BillingAdjustments.SingleAsync(a => a.TransactionId == record.TransactionId);
        Assert.AreEqual(AdjustmentStatus.Pending, adjustment.Status);
        Assert.AreEqual(40m, adjustment.Amount);
        Assert.AreEqual(AdjustmentType.Refund, adjustment.Type);
    }

    [TestMethod]
    public async Task Adjust_Cancel_ClosesThePanel()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Cam Cancel");
        await BillingTestData.AddRecordAsync(db, member.UserId, 100m, BillingPaymentStatus.Paid);

        var cut = Open(staff);
        PressInRow(cut, "Cam Cancel", "Take payment");
        WaitFor(cut, "Recent transactions");
        Press(cut, "Refund / adjust");
        WaitFor(cut, "Request a refund or adjustment");

        Press(cut, "Cancel");

        Assert.AreEqual(0, cut.FindAll("#adjust-panel").Count);
    }

    [TestMethod]
    public async Task Adjust_ByManager_AppliesTheRefundImmediately()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Mona Refund");
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 100m, BillingPaymentStatus.Paid);

        var cut = Open(manager);
        PressInRow(cut, "Mona Refund", "Take payment");
        WaitFor(cut, "Recent transactions");
        Press(cut, "Refund / adjust");
        WaitFor(cut, "approved and applied immediately");

        cut.Find("#adjAmount").Change("30");
        cut.Find("#adjReason").Change("Class was cancelled");
        Press(cut, "Submit");

        WaitFor(cut, AccountsTestData.Money(30m) + " approved and applied.");
        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync(b => b.TransactionId == record.TransactionId);
        Assert.AreEqual(30m, saved.RefundedAmount);
        Assert.AreEqual(AdjustmentStatus.Approved, (await check.BillingAdjustments.SingleAsync()).Status);
    }

    [TestMethod]
    public async Task Adjust_AnOutstandingCharge_OffersCreditAndFeeOptions()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Frank Fee");
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 40m, BillingPaymentStatus.Pending, description: "Locker fee");

        var cut = Open(manager);
        PressInRow(cut, "Frank Fee", "Take payment");
        WaitFor(cut, "Recent transactions");
        Press(cut, "Refund / adjust");
        WaitFor(cut, "Credit (reduce charge)");
        StringAssert.Contains(cut.Markup, "Fee (increase charge)");
        Assert.AreEqual(0, cut.FindAll("option").Count(o => o.TextContent.Contains("Refund to card")));

        cut.Find("#adjType").Change("Fee");
        cut.Find("#adjAmount").Change("5");
        cut.Find("#adjReason").Change("Late payment penalty");
        Press(cut, "Submit");

        WaitFor(cut, "Fee of");
        await using var check = NewContext();
        Assert.AreEqual(5m, (await check.BillingRecords.SingleAsync(b => b.TransactionId == record.TransactionId)).AdjustedAmount);
    }

    [TestMethod]
    public async Task Adjust_ACreditLargerThanTheBalance_ShowsTheValidationMessageAndKeepsThePanelOpen()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Carl Credit");
        await BillingTestData.AddRecordAsync(db, member.UserId, 40m, BillingPaymentStatus.Failed);

        var cut = Open(manager);
        PressInRow(cut, "Carl Credit", "Take payment");
        WaitFor(cut, "Recent transactions");
        Press(cut, "Refund / adjust");
        WaitFor(cut, "Credit (reduce charge)");
        cut.Find("#adjAmount").Change("500");
        cut.Find("#adjReason").Change("Goodwill credit");
        Press(cut, "Submit");

        WaitFor(cut, "The credit is more than");
        Assert.AreEqual(1, cut.FindAll("#adjust-panel").Count);
    }

    [TestMethod]
    public async Task Adjust_WhenTheGatewayRefusesTheRefund_ShowsTheGatewayFailure()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Gail Gateway");
        await BillingTestData.AddRecordAsync(db, member.UserId, 100m, BillingPaymentStatus.Paid);
        var fake = UseFakeGateway();
        fake.RefundResponse = new GatewayResult(false, null, "Processor said no");

        var cut = Open(manager);
        PressInRow(cut, "Gail Gateway", "Take payment");
        WaitFor(cut, "Recent transactions");
        Press(cut, "Refund / adjust");
        WaitFor(cut, "Request a refund or adjustment");
        cut.Find("#adjReason").Change("Customer unhappy");
        Press(cut, "Submit");

        WaitFor(cut, "Processor said no");
    }

    [TestMethod]
    public async Task Adjust_WhenTheGatewayThrows_ShowsAGenericMessage()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Theo Throws");
        await BillingTestData.AddRecordAsync(db, member.UserId, 100m, BillingPaymentStatus.Paid);
        var fake = UseFakeGateway();
        fake.OnRefund = () => throw new InvalidOperationException("offline");

        var cut = Open(manager);
        PressInRow(cut, "Theo Throws", "Take payment");
        WaitFor(cut, "Recent transactions");
        Press(cut, "Refund / adjust");
        WaitFor(cut, "Request a refund or adjustment");
        cut.Find("#adjReason").Change("Customer unhappy");
        Press(cut, "Submit");

        WaitFor(cut, "The request couldn't be saved.");
    }

    [TestMethod]
    public async Task History_WithAPendingRequest_ShowsTheBadgeInsteadOfTheAdjustButton()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Pete Pending");
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 100m, BillingPaymentStatus.Paid);
        await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId, requestedById: staff.UserId);

        var cut = Open(staff);
        PressInRow(cut, "Pete Pending", "Take payment");

        WaitFor(cut, "Request pending");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Contains("Refund / adjust")));
    }

    [TestMethod]
    public async Task History_ForAFullyRefundedCharge_HasNoAdjustButton()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, "Rex Refunded");
        await BillingTestData.AddRecordAsync(db, member.UserId, 60m, BillingPaymentStatus.Refunded, refunded: 60m);

        var cut = Open(staff);
        PressInRow(cut, "Rex Refunded", "Take payment");

        WaitFor(cut, "Recent transactions");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Contains("Refund / adjust")));
    }

    [TestMethod]
    public async Task OpeningAnotherMember_ClosesTheAdjustPanelAndClearsTheMessage()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddFrontDeskAsync(db);
        var first = await BillingTestData.AddMemberAsync(db, "Aaron First");
        await BillingTestData.AddMemberAsync(db, "Zed Second");
        await BillingTestData.AddRecordAsync(db, first.UserId, 100m, BillingPaymentStatus.Paid);

        var cut = Open(staff);
        PressInRow(cut, "Aaron First", "Take payment");
        WaitFor(cut, "Recent transactions");
        Press(cut, "Refund / adjust");
        WaitFor(cut, "Request a refund or adjustment");

        PressInRow(cut, "Zed Second", "Take payment");

        WaitFor(cut, "Zed Second");
        cut.WaitForAssertion(() => Assert.AreEqual(0, cut.FindAll("#adjust-panel").Count), Patience);
    }
}
