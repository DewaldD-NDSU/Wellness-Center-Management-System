using Bunit;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using WCTests.Attendance;
using WCTests.Infrastructure;
using GuestRegistrationPage = Wellness_Center_Management_System.Components.Pages.GuestRegistration;

namespace WCTests.Pages;

[TestClass]
public sealed class GuestRegistrationPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<GuestRegistrationPage> Open(User? user)
    {
        if (user is null)
        {
            SignOut();
        }
        else
        {
            SignIn(user);
        }

        var cut = Ctx.Render<GuestRegistrationPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private static void PressWhere(IRenderedComponent<GuestRegistrationPage> cut, Func<string, bool> match) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => match(b.TextContent.Trim())).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void Press(IRenderedComponent<GuestRegistrationPage> cut, string exactText) =>
        PressWhere(cut, t => t == exactText);

    private static void WaitFor(IRenderedComponent<GuestRegistrationPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void Field(IRenderedComponent<GuestRegistrationPage> cut, string selector, string value) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult(), Patience);

    private static void Tick(IRenderedComponent<GuestRegistrationPage> cut) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find("#gWaiver").Change(true)).GetAwaiter().GetResult(), Patience);

    private static void FillGuest(IRenderedComponent<GuestRegistrationPage> cut, string name = "Gus Guest", string email = "gus@guest.test",
        string phone = "", string dob = "1990-04-04", DateTime? visit = null, string? signature = null, bool accept = true)
    {
        Field(cut, "#gName", name);
        Field(cut, "#gEmail", email);
        Field(cut, "#gPhone", phone);
        Field(cut, "#gDob", dob);
        Field(cut, "#gVisit", (visit ?? DateTime.Today).ToString("yyyy-MM-dd"));
        if (accept)
        {
            Tick(cut);
        }

        Field(cut, "#gSign", signature ?? name);
    }

    private static void Continue(IRenderedComponent<GuestRegistrationPage> cut) =>
        PressWhere(cut, t => t.StartsWith("Continue to payment"));

    private static void PayNew(IRenderedComponent<GuestRegistrationPage> cut) =>
        PressWhere(cut, t => t.StartsWith("Pay ") && t.EndsWith("get my pass"));

    private async Task<Member> MemberAsync(string name = "Mem Ber")
    {
        await using var db = NewContext();
        return await AttendanceTestData.AddMemberAsync(db, name);
    }

    [TestMethod]
    public void SignedOut_OffersSignInAndRegistration()
    {
        var cut = Open(null);

        StringAssert.Contains(cut.Markup, "need a free member account");
        Assert.IsTrue(cut.FindAll("a").Any(a => a.GetAttribute("href")!.StartsWith("login?ReturnUrl=")));
        Assert.IsTrue(cut.FindAll("a").Any(a => a.GetAttribute("href")!.StartsWith("register?ReturnUrl=")));
    }

    [TestMethod]
    public async Task Staff_AreSentToTheFrontDesk()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);

        var cut = Open(desk);

        StringAssert.Contains(cut.Markup, "Staff sell day passes from the");
        Assert.AreEqual(0, cut.FindAll("#gName").Count);
    }

    [TestMethod]
    public async Task Member_SeesAFormPrefilledWithTheirDetails_AndNoPasses()
    {
        var member = await MemberAsync("Prefilled Person");

        var cut = Open(member);

        Assert.AreEqual("Prefilled Person", cut.Find("#gName").GetAttribute("value"));
        Assert.AreEqual(member.Email, cut.Find("#gEmail").GetAttribute("value"));
        StringAssert.Contains(cut.Markup, "None yet.");
        StringAssert.Contains(cut.Markup, "Guests must be");
    }

    [TestMethod]
    public async Task Member_WithoutADateOfBirth_StartsWithABlankBirthDate()
    {
        var member = await MemberAsync();
        await using (var db = NewContext())
        {
            var row = await db.Members.SingleAsync(m => m.UserId == member.UserId);
            row.DateOfBirth = default;
            await db.SaveChangesAsync();
        }

        var cut = Open(member);

        Assert.IsTrue(string.IsNullOrEmpty(cut.Find("#gDob").GetAttribute("value")));
    }

    [TestMethod]
    public async Task RegisteringSomeoneElse_ClearsTheForm()
    {
        var member = await MemberAsync("Clear Me");
        var cut = Open(member);

        Press(cut, "I'm registering someone else");

        cut.WaitForAssertion(() => Assert.IsTrue(string.IsNullOrEmpty(cut.Find("#gName").GetAttribute("value"))));
        Assert.IsTrue(string.IsNullOrEmpty(cut.Find("#gEmail").GetAttribute("value")));
    }

    [TestMethod]
    public async Task Member_ListsPassesTheyRegistered_WithPayNowOnlyForUnpaidPending()
    {
        var member = await MemberAsync();
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddPassAsync(db, "Paid Guest", memberId: member.UserId, visitDate: DateTime.Today.AddDays(1), code: "PAID1111");
            await AttendanceTestData.AddPassAsync(db, "Owing Guest", memberId: member.UserId, visitDate: DateTime.Today.AddDays(1),
                status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending, code: "OWES2222");
            await AttendanceTestData.AddPassAsync(db, "Somebody Elses", memberId: (await AttendanceTestData.AddMemberAsync(db, "Other")).UserId);
        }

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Paid Guest");
        StringAssert.Contains(cut.Markup, "OWES2222");
        Assert.IsFalse(cut.Markup.Contains("Somebody Elses"));
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Pay now"));
    }

    [TestMethod]
    public async Task Continue_WithoutAName_ExplainsWhatIsMissing()
    {
        var member = await MemberAsync();
        var cut = Open(member);
        Press(cut, "I'm registering someone else");

        Continue(cut);

        WaitFor(cut, "Enter the guest's full name.");
        StringAssert.Contains(cut.Markup, "alert-danger");
        Assert.AreEqual(1, cut.FindAll("#gName").Count);
    }

    [TestMethod]
    public async Task Continue_WithoutAcceptingTheWaiver_IsRefused()
    {
        var member = await MemberAsync();
        var cut = Open(member);
        FillGuest(cut, accept: false);

        Continue(cut);

        WaitFor(cut, "The guest must accept the waiver.");
    }

    [TestMethod]
    public async Task Continue_WithAMismatchedSignature_IsRefused()
    {
        var member = await MemberAsync();
        var cut = Open(member);
        FillGuest(cut, signature: "Someone Different");

        Continue(cut);

        WaitFor(cut, "Type the guest's full name exactly as entered above");
    }

    [TestMethod]
    public async Task Continue_ForAMemberEmail_IsRefused()
    {
        var member = await MemberAsync();
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddMemberAsync(db, "Existing Member", email: "existing@guest.test");
        }

        var cut = Open(member);
        FillGuest(cut, email: "existing@guest.test");

        Continue(cut);

        WaitFor(cut, "belongs to an active member");
    }

    [TestMethod]
    public async Task Continue_WithValidDetails_ShowsTheCardStep_AndBackReturnsToDetails()
    {
        var member = await MemberAsync();
        var cut = Open(member);
        FillGuest(cut);

        Continue(cut);

        WaitFor(cut, "Pay for Gus Guest's pass on");
        Assert.AreEqual(0, cut.FindAll("#gName").Count);
        Press(cut, "Cancel");
        cut.WaitForAssertion(() => Assert.AreEqual(1, cut.FindAll("#gName").Count));
        Assert.AreEqual("Gus Guest", cut.Find("#gName").GetAttribute("value"));
    }

    [TestMethod]
    public async Task Pay_WithAnApprovedCard_IssuesThePass()
    {
        var member = await MemberAsync();
        var cut = Open(member);
        FillGuest(cut, phone: "7015550123");
        Continue(cut);
        WaitFor(cut, "Pay for Gus Guest's pass on");

        Press(cut, "Approve");
        PayNew(cut);

        WaitFor(cut, "Your pass");
        StringAssert.Contains(cut.Markup, "alert-success");
        StringAssert.Contains(cut.Markup, "Gus Guest");
        cut.WaitForAssertion(() => Assert.AreEqual(1, cut.FindAll("#gName").Count));
        Assert.IsTrue(string.IsNullOrEmpty(cut.Find("#gName").GetAttribute("value")));
        await using var verify = NewContext();
        var pass = await verify.GuestDayPasses.SingleAsync();
        Assert.AreEqual(GuestDayPassStatus.Active, pass.PassStatus);
        Assert.AreEqual(member.UserId, pass.MemberId);
        Assert.AreEqual("7015550123", pass.Phone);
    }

    [TestMethod]
    public async Task Pay_WithADeclinedCard_LeavesAPendingPassThatCanBePaidLater()
    {
        var member = await MemberAsync();
        var cut = Open(member);
        FillGuest(cut);
        Continue(cut);
        WaitFor(cut, "Pay for Gus Guest's pass on");

        Press(cut, "Decline");
        PayNew(cut);

        WaitFor(cut, "alert-danger");
        StringAssert.Contains(cut.Markup, "Your pass");
        StringAssert.Contains(cut.Markup, "Pending");
        WaitFor(cut, "Pay now");

        Press(cut, "Pay now");
        WaitFor(cut, "Pay for the pass for Gus Guest");
        Press(cut, "Approve");
        PressWhere(cut, t => t.StartsWith("Pay ") && !t.EndsWith("get my pass") && t != "Pay now");

        cut.WaitForAssertion(() => Assert.AreEqual(GuestDayPassStatus.Active, NewContext().GuestDayPasses.AsNoTracking().Single().PassStatus), Patience);
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Pay now"));
    }

    [TestMethod]
    public async Task Pay_WithoutCardDetails_StaysOnThePaymentStep()
    {
        var member = await MemberAsync();
        var cut = Open(member);
        FillGuest(cut);
        Continue(cut);
        WaitFor(cut, "Pay for Gus Guest's pass on");

        PayNew(cut);

        WaitFor(cut, "alert-danger");
        StringAssert.Contains(cut.Markup, "Pay for Gus Guest's pass on");
        await using var verify = NewContext();
        Assert.AreEqual(0, await verify.GuestDayPasses.CountAsync());
    }

    [TestMethod]
    public async Task Pay_WhenAnotherPassTookTheLastPlace_ExplainsAndStaysOnPayment()
    {
        var member = await MemberAsync();
        var cut = Open(member);
        FillGuest(cut);
        Continue(cut);
        WaitFor(cut, "Pay for Gus Guest's pass on");
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddPassAsync(db, "Gus Guest", email: "gus@guest.test", status: GuestDayPassStatus.Pending,
                payment: BillingPaymentStatus.Pending, memberId: (await AttendanceTestData.AddMemberAsync(db, "Rival")).UserId);
        }

        Press(cut, "Approve");
        PayNew(cut);

        WaitFor(cut, "already has a pass for that date");
        StringAssert.Contains(cut.Markup, "Pay for Gus Guest's pass on");
    }

    [TestMethod]
    public async Task FreePass_IsIssuedWithoutACharge()
    {
        var member = await MemberAsync();
        await using (var db = NewContext())
        {
            await AttendanceTestData.SetRuleAsync(db, "Guest.DayPassPrice", "0");
        }

        var cut = Open(member);
        FillGuest(cut);
        Continue(cut);
        WaitFor(cut, "Pay for Gus Guest's pass on");

        Press(cut, "Approve");
        PayNew(cut);

        WaitFor(cut, "There is no fee.");
        StringAssert.Contains(cut.Markup, "Your pass");
    }

    [TestMethod]
    public async Task PayNow_CancelClosesThePanel()
    {
        var member = await MemberAsync();
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddPassAsync(db, "Owing Guest", memberId: member.UserId, visitDate: DateTime.Today.AddDays(1),
                status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);
        }

        var cut = Open(member);
        Press(cut, "Pay now");
        WaitFor(cut, "Pay for the pass for Owing Guest");
        Press(cut, "Cancel");

        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains("Pay for the pass for")));
        Assert.AreEqual(1, cut.FindAll("#gName").Count);
    }

    [TestMethod]
    public async Task PayNow_WithoutCardDetails_ShowsTheProblemAndKeepsThePanel()
    {
        var member = await MemberAsync();
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddPassAsync(db, "Owing Guest", memberId: member.UserId, visitDate: DateTime.Today.AddDays(1),
                status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);
        }

        var cut = Open(member);
        Press(cut, "Pay now");
        WaitFor(cut, "Pay for the pass for Owing Guest");
        PressWhere(cut, t => t.StartsWith("Pay ") && t != "Pay now");

        WaitFor(cut, "alert-danger");
        StringAssert.Contains(cut.Markup, "Pay for the pass for Owing Guest");
    }

    [TestMethod]
    public async Task PayNow_AfterTheVisitDatePassed_ExpiresThePass()
    {
        var member = await MemberAsync();
        GuestDayPass pass;
        await using (var db = NewContext())
        {
            pass = await AttendanceTestData.AddPassAsync(db, "Late Guest", memberId: member.UserId, visitDate: DateTime.Today,
                status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);
        }

        var cut = Open(member);
        Press(cut, "Pay now");
        WaitFor(cut, "Pay for the pass for Late Guest");
        await using (var db = NewContext())
        {
            var row = await db.GuestDayPasses.SingleAsync(p => p.GuestDayPassId == pass.GuestDayPassId);
            row.VisitDate = DateTime.Today.AddDays(-1);
            await db.SaveChangesAsync();
        }

        Press(cut, "Approve");
        PressWhere(cut, t => t.StartsWith("Pay ") && t != "Pay now");

        WaitFor(cut, "The visit date has passed.");
    }

    [TestMethod]
    public async Task PayNow_WhenThePassIsGone_ReportsItAndClosesThePanel()
    {
        var member = await MemberAsync();
        GuestDayPass pass;
        await using (var db = NewContext())
        {
            pass = await AttendanceTestData.AddPassAsync(db, "Vanishing Guest", memberId: member.UserId, visitDate: DateTime.Today.AddDays(1),
                status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);
        }

        var cut = Open(member);
        Press(cut, "Pay now");
        WaitFor(cut, "Pay for the pass for Vanishing Guest");
        await using (var db = NewContext())
        {
            db.GuestDayPasses.Remove(await db.GuestDayPasses.SingleAsync(p => p.GuestDayPassId == pass.GuestDayPassId));
            await db.SaveChangesAsync();
        }

        Press(cut, "Approve");
        PressWhere(cut, t => t.StartsWith("Pay ") && t != "Pay now");

        WaitFor(cut, "That pass wasn't found.");
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains("Pay for the pass for")));
    }
}
