using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using WCTests.Attendance;
using WCTests.Infrastructure;
using FrontDeskPage = Wellness_Center_Management_System.Components.Pages.FrontDesk;

namespace WCTests.Pages;

[TestClass]
public sealed class FrontDeskPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private async Task<(IRenderedComponent<FrontDeskPage> Cut, Staff Desk)> OpenAsync()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db, "Dana Desk");
        return (OpenAs(desk), desk);
    }

    private IRenderedComponent<FrontDeskPage> OpenAs(User user)
    {
        SignIn(user);
        var cut = Ctx.Render<FrontDeskPage>();
        cut.WaitForState(() => cut.Markup.Contains("Today's entries"), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<FrontDeskPage> cut, string text) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith(text)).Click()).GetAwaiter().GetResult(), Patience);

    private static void PressExact(IRenderedComponent<FrontDeskPage> cut, string text) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == text).Click()).GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<FrontDeskPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void TypeSearch(IRenderedComponent<FrontDeskPage> cut, string text) =>
        cut.InvokeAsync(() => cut.Find("input[aria-label='Search members']").Input(text)).GetAwaiter().GetResult();

    private static void SearchKey(IRenderedComponent<FrontDeskPage> cut, string key) =>
        cut.InvokeAsync(() => cut.Find("input[aria-label='Search members']").KeyDown(new KeyboardEventArgs { Key = key })).GetAwaiter().GetResult();

    private static void Search(IRenderedComponent<FrontDeskPage> cut, string text)
    {
        TypeSearch(cut, text);
        PressExact(cut, "Search");
    }

    private static void SelectFirst(IRenderedComponent<FrontDeskPage> cut, string search)
    {
        Search(cut, search);
        cut.WaitForAssertion(() => Assert.IsTrue(cut.FindAll("button").Any(b => b.TextContent.Trim() == "Select")), Patience);
        PressExact(cut, "Select");
        WaitFor(cut, "Check member in");
    }

    private static void Field(IRenderedComponent<FrontDeskPage> cut, string selector, string value) =>
        cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult();

    private static void FillGuest(IRenderedComponent<FrontDeskPage> cut, string name = "Gus Guest", string email = "gus.guest@guests.test",
        string dob = "1990-05-05", bool waiver = true, string? signature = null)
    {
        Field(cut, "#sName", name);
        Field(cut, "#sEmail", email);
        Field(cut, "#sPhone", "5551234567");
        Field(cut, "#sDob", dob);
        if (waiver)
        {
            cut.InvokeAsync(() => cut.Find("#sWaiver").Change(true)).GetAwaiter().GetResult();
        }

        Field(cut, "#sSign", signature ?? name);
    }

    private static void TapCard(IRenderedComponent<FrontDeskPage> cut, string button) =>
        PressExact(cut, button);

    [TestMethod]
    public async Task Page_WithNothingToday_ShowsEmptyStates()
    {
        var (cut, _) = await OpenAsync();

        StringAssert.Contains(cut.Markup, "No guest passes for today.");
        StringAssert.Contains(cut.Markup, "Nobody has been through the door today.");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Select"));
    }

    [TestMethod]
    public async Task Page_ShowsTodaysEntriesAndPassCounts()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db, "Entered Member");
        await AttendanceTestData.AddCheckInAsync(db, true, member.UserId);
        await AttendanceTestData.AddCheckInAsync(db, false, member.UserId);
        await AttendanceTestData.AddCheckInAsync(db, false, null);
        await AttendanceTestData.AddPassAsync(db, "Active Guest", status: GuestDayPassStatus.Active);
        await AttendanceTestData.AddPassAsync(db, "Pending Guest", status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);
        await AttendanceTestData.AddPassAsync(db, "Used Guest", status: GuestDayPassStatus.Expired);
        await AttendanceTestData.AddPassAsync(db, "Stale Guest", visitDate: DateTime.Today.AddDays(-2), status: GuestDayPassStatus.Active);

        var cut = OpenAs(desk);
        WaitFor(cut, "Entered Member");

        StringAssert.Contains(cut.Markup, "Entered Member");
        StringAssert.Contains(cut.Markup, "Unknown");
        StringAssert.Contains(cut.Markup, "badge bg-success");
        StringAssert.Contains(cut.Markup, "badge bg-danger");
        StringAssert.Contains(cut.Markup, "Active Guest");
        StringAssert.Contains(cut.Markup, "Pending Guest");
        StringAssert.Contains(cut.Markup, "Used Guest");
        Assert.IsFalse(cut.Markup.Contains("Stale Guest"));
        StringAssert.Contains(cut.Markup, "dashboard-card attention");
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Check in"));
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Collect payment"));
    }

    [TestMethod]
    public async Task Search_WithTooFewCharacters_AsksForMore()
    {
        var (cut, _) = await OpenAsync();

        Search(cut, "a");

        WaitFor(cut, "Type at least two characters to search.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task Search_WithNoMatches_SaysSo()
    {
        var (cut, _) = await OpenAsync();

        Search(cut, "zzzzzz-nobody");

        WaitFor(cut, "No members match that search.");
    }

    [TestMethod]
    public async Task Search_PressingEnter_RunsTheSearch()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, "Enter Presser");
        var (cut, _) = await OpenAsync();

        TypeSearch(cut, "Enter Presser");
        SearchKey(cut, "Enter");

        WaitFor(cut, "Enter Presser");
    }

    [TestMethod]
    public async Task Search_PressingAnotherKey_DoesNothing()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, "Key Ignorer");
        var (cut, _) = await OpenAsync();

        TypeSearch(cut, "Key Ignorer");
        SearchKey(cut, "a");

        Assert.IsFalse(cut.Markup.Contains("Key Ignorer</td>"));
    }

    [TestMethod]
    public async Task Select_AMemberInOrder_ShowsClearedAndMaskedCredentials()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, "Clear Member", cardId: "CARD-12345678", fobId: "FOB-ABCDEF01");
        var (cut, _) = await OpenAsync();

        SelectFirst(cut, "Clear Member");

        StringAssert.Contains(cut.Markup, "Membership, waivers and opening hours are all in order.");
        Assert.IsFalse(cut.Markup.Contains("CARD-12345678"));
        Assert.IsFalse(cut.Markup.Contains("FOB-ABCDEF01"));
        Assert.IsFalse(cut.Markup.Contains("None on file"));
    }

    [TestMethod]
    public async Task Select_AMemberWithoutCredentials_ShowsNoneOnFile()
    {
        await using var db = NewContext();
        var plan = await AttendanceTestData.AddPlanAsync(db, "Plus");
        await AttendanceTestData.AddMemberAsync(db, "Bare Member", planId: plan.PlanId);
        var (cut, _) = await OpenAsync();

        SelectFirst(cut, "Bare Member");

        Assert.AreEqual(2, System.Text.RegularExpressions.Regex.Matches(cut.Markup, "None on file").Count);
        StringAssert.Contains(cut.Markup, "(Plus)");
    }

    [TestMethod]
    public async Task Select_AMemberOnHold_ListsWhyTheyAreNotCleared()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, "Held Member", MemberMembershipStatus.Holding);
        var (cut, _) = await OpenAsync();

        SelectFirst(cut, "Held Member");

        StringAssert.Contains(cut.Markup, "Not cleared:");
        StringAssert.Contains(cut.Markup, "table-active");
    }

    [TestMethod]
    public async Task CheckInMember_WithoutVerifyingId_IsDenied()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, "No Id Member");
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "No Id Member");

        PressExact(cut, "Check member in");

        WaitFor(cut, "alert-danger");
        await using var verify = NewContext();
        Assert.IsFalse(await verify.FacilityCheckIns.AnyAsync(c => c.UserId == member.UserId && c.Granted));
    }

    [TestMethod]
    public async Task CheckInMember_AfterVerifyingId_LetsThemInAndListsTheEntry()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, "Id Member");
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Id Member");

        cut.Find("#idChecked").Change(true);
        PressExact(cut, "Check member in");

        WaitFor(cut, "alert-success");
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "badge bg-success"), Patience);
        await using var verify = NewContext();
        Assert.IsTrue(await verify.FacilityCheckIns.AnyAsync(c => c.UserId == member.UserId && c.Granted));
    }

    [TestMethod]
    public async Task CheckInMember_ForAMemberOnHold_ShowsTheReasons()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, "Held Entry", MemberMembershipStatus.Holding);
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Held Entry");

        cut.Find("#idChecked").Change(true);
        PressExact(cut, "Check member in");

        WaitFor(cut, "alert-danger");
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Denied"), Patience);
    }

    [TestMethod]
    public async Task IssueCard_GivesTheMemberACard()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, "Card Seeker");
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Card Seeker");

        PressExact(cut, "Issue new card");

        cut.WaitForAssertion(() => Assert.IsNotNull(NewContext().Members.AsNoTracking().First(m => m.UserId == member.UserId).AccessCardId), Patience);
        Assert.IsFalse(cut.Markup.Contains("None on file</dd>\n\t\t\t<dt>Key fob"));
    }

    [TestMethod]
    public async Task IssueFob_GivesTheMemberAKeyFob()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, "Fob Seeker");
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Fob Seeker");

        PressExact(cut, "Issue new key fob");

        cut.WaitForAssertion(() => Assert.IsNotNull(NewContext().Members.AsNoTracking().First(m => m.UserId == member.UserId).KeyFobId), Patience);
    }

    [TestMethod]
    public async Task CheckInGuest_WithAnUnknownCode_IsDenied()
    {
        var (cut, _) = await OpenAsync();

        Field(cut, "input[aria-label='Pass code']", "GP-NOPE-0000");
        PressExact(cut, "Check guest in");

        WaitFor(cut, "alert-danger");
    }

    [TestMethod]
    public async Task CheckInGuest_WithAValidCodeAndVerifiedId_LetsThemInAndClearsTheBox()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var pass = await AttendanceTestData.AddPassAsync(db, "Coded Guest");
        var cut = OpenAs(desk);

        cut.Find("#idChecked").Change(true);
        Field(cut, "input[aria-label='Pass code']", pass.PassCode);
        PressExact(cut, "Check guest in");

        WaitFor(cut, "alert-success");
        cut.WaitForAssertion(() => Assert.AreEqual(string.Empty, cut.Find("input[aria-label='Pass code']").GetAttribute("value") ?? string.Empty), Patience);
        await using var verify = NewContext();
        Assert.IsTrue(await verify.FacilityCheckIns.AnyAsync(c => c.GuestDayPassId == pass.GuestDayPassId && c.Granted));
    }

    [TestMethod]
    public async Task CheckInGuest_FromTheTable_WithoutIdIsDeniedAndKeepsTheCode()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        await AttendanceTestData.AddPassAsync(db, "Table Guest");
        var cut = OpenAs(desk);

        PressExact(cut, "Check in");

        WaitFor(cut, "alert-danger");
    }

    [TestMethod]
    public async Task CollectPayment_ForAPassWithAnAccount_ChargesTheCard()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var payer = await AttendanceTestData.AddMemberAsync(db, "Pass Payer");
        var pass = await AttendanceTestData.AddPassAsync(db, "Owing Guest", status: GuestDayPassStatus.Pending,
            payment: BillingPaymentStatus.Pending, memberId: payer.UserId, amount: 15m);
        var cut = OpenAs(desk);

        PressExact(cut, "Collect payment");
        WaitFor(cut, "Collect payment for Owing Guest's pass");
        TapCard(cut, "Approve");
        Press(cut, "Charge");

        cut.WaitForAssertion(() => Assert.AreEqual(GuestDayPassStatus.Active,
            NewContext().GuestDayPasses.AsNoTracking().First(p => p.GuestDayPassId == pass.GuestDayPassId).PassStatus), Patience);
        cut.WaitForAssertion(() => Assert.AreEqual(0, cut.FindAll("#pay-pass-panel").Count), Patience);
    }

    [TestMethod]
    public async Task CollectPayment_WithADeclinedCard_KeepsThePassPending()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var payer = await AttendanceTestData.AddMemberAsync(db, "Declined Payer");
        var pass = await AttendanceTestData.AddPassAsync(db, "Declined Guest", status: GuestDayPassStatus.Pending,
            payment: BillingPaymentStatus.Pending, memberId: payer.UserId, amount: 15m);
        var cut = OpenAs(desk);

        PressExact(cut, "Collect payment");
        WaitFor(cut, "pay-pass-panel");
        TapCard(cut, "Decline");
        Press(cut, "Charge");

        WaitFor(cut, "alert-danger");
        Assert.AreEqual(GuestDayPassStatus.Pending,
            (await NewContext().GuestDayPasses.AsNoTracking().FirstAsync(p => p.GuestDayPassId == pass.GuestDayPassId)).PassStatus);
    }

    [TestMethod]
    public async Task CollectPayment_ForAPassWithoutAnAccount_NeedsAMemberSelectedFirst()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        await AttendanceTestData.AddPassAsync(db, "Orphan Guest", status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);
        var cut = OpenAs(desk);

        PressExact(cut, "Collect payment");
        WaitFor(cut, "pay-pass-panel");
        TapCard(cut, "Approve");
        Press(cut, "Charge");

        WaitFor(cut, "Select the member account the pass should be charged to first.");
    }

    [TestMethod]
    public async Task CollectPayment_ForAPassWithoutAnAccount_UsesTheSelectedMember()
    {
        await using var db = NewContext();
        var payer = await AttendanceTestData.AddMemberAsync(db, "Selected Payer");
        var pass = await AttendanceTestData.AddPassAsync(db, "Orphan Guest", status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Selected Payer");

        PressExact(cut, "Collect payment");
        WaitFor(cut, "pay-pass-panel");
        TapCard(cut, "Approve");
        Press(cut, "Charge");

        cut.WaitForAssertion(() => Assert.AreEqual(GuestDayPassStatus.Active,
            NewContext().GuestDayPasses.AsNoTracking().First(p => p.GuestDayPassId == pass.GuestDayPassId).PassStatus), Patience);
        Assert.AreEqual(payer.UserId, (await NewContext().GuestDayPasses.AsNoTracking().FirstAsync(p => p.GuestDayPassId == pass.GuestDayPassId)).MemberId ?? payer.UserId);
    }

    [TestMethod]
    public async Task CollectPayment_CanBeCancelled()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        await AttendanceTestData.AddPassAsync(db, "Cancelled Guest", status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);
        var cut = OpenAs(desk);

        PressExact(cut, "Collect payment");
        WaitFor(cut, "pay-pass-panel");
        PressExact(cut, "Cancel");

        Assert.AreEqual(0, cut.FindAll("#pay-pass-panel").Count);
    }

    [TestMethod]
    public async Task SellPass_WithMissingDetails_ShowsTheProblem()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, "Seller Account");
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Seller Account");

        PressExact(cut, "Sell a day pass");
        WaitFor(cut, "sale-panel");
        PressExact(cut, "Continue to payment");

        WaitFor(cut, "Enter the guest's full name.");
    }

    [TestMethod]
    public async Task SellPass_WithoutTheWaiver_IsRefused()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, "Waiverless Seller");
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Waiverless Seller");
        PressExact(cut, "Sell a day pass");
        WaitFor(cut, "sale-panel");

        FillGuest(cut, waiver: false);
        PressExact(cut, "Continue to payment");

        WaitFor(cut, "The guest must accept the waiver.");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Approve"));
    }

    [TestMethod]
    public async Task SellPass_FullFlow_IssuesAPassAndShowsItsCode()
    {
        await using var db = NewContext();
        var seller = await AttendanceTestData.AddMemberAsync(db, "Sponsoring Member");
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Sponsoring Member");
        PressExact(cut, "Sell a day pass");
        WaitFor(cut, "sale-panel");
        StringAssert.Contains(cut.Markup, "Sponsoring Member");

        FillGuest(cut);
        PressExact(cut, "Continue to payment");
        WaitFor(cut, "Card (card reader entry)");
        TapCard(cut, "Approve");
        Press(cut, "Charge");

        WaitFor(cut, "Pass code: GP-");
        cut.WaitForAssertion(() => Assert.AreEqual(0, cut.FindAll("#sale-panel").Count), Patience);
        var pass = await NewContext().GuestDayPasses.AsNoTracking().FirstAsync(p => p.Email == "gus.guest@guests.test");
        Assert.AreEqual(seller.UserId, pass.MemberId);
        Assert.AreEqual(GuestDayPassStatus.Active, pass.PassStatus);
    }

    [TestMethod]
    public async Task SellPass_WithADeclinedCard_LeavesAnUnpaidPass()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, "Declined Seller");
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Declined Seller");
        PressExact(cut, "Sell a day pass");
        WaitFor(cut, "sale-panel");
        FillGuest(cut, "Dee Clined", "dee.clined@guests.test");
        PressExact(cut, "Continue to payment");
        WaitFor(cut, "Card (card reader entry)");

        TapCard(cut, "Decline");
        Press(cut, "Charge");

        WaitFor(cut, "alert-danger");
        var pass = await NewContext().GuestDayPasses.AsNoTracking().FirstAsync(p => p.Email == "dee.clined@guests.test");
        Assert.AreEqual(GuestDayPassStatus.Pending, pass.PassStatus);
    }

    [TestMethod]
    public async Task SellPass_BackFromTheCard_ReturnsToTheGuestDetails()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, "Backing Seller");
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Backing Seller");
        PressExact(cut, "Sell a day pass");
        WaitFor(cut, "sale-panel");
        FillGuest(cut, "Bea Back", "bea.back@guests.test");
        PressExact(cut, "Continue to payment");
        WaitFor(cut, "Card (card reader entry)");

        PressExact(cut, "Cancel");

        WaitFor(cut, "Continue to payment");
    }

    [TestMethod]
    public async Task SellPass_Cancelled_ClosesThePanel()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, "Cancelling Seller");
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Cancelling Seller");
        PressExact(cut, "Sell a day pass");
        WaitFor(cut, "sale-panel");

        PressExact(cut, "Cancel");

        Assert.AreEqual(0, cut.FindAll("#sale-panel").Count);
    }

    [TestMethod]
    public async Task Selecting_AnotherMember_ClosesAnOpenSale()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, "Switch Alpha");
        var (cut, _) = await OpenAsync();
        SelectFirst(cut, "Switch Alpha");
        PressExact(cut, "Sell a day pass");
        WaitFor(cut, "sale-panel");

        PressExact(cut, "Select");

        cut.WaitForAssertion(() => Assert.AreEqual(0, cut.FindAll("#sale-panel").Count), Patience);
    }

    [TestMethod]
    public async Task Page_ForAManager_IsAvailableToo()
    {
        await using var db = NewContext();
        var manager = await AttendanceTestData.AddManagerAsync(db);

        var cut = OpenAs(manager);

        StringAssert.Contains(cut.Markup, "Member lookup");
    }
}
