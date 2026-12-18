using Bunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using WCTests.Accounts;
using WCTests.Attendance;
using WCTests.Infrastructure;
using WCTests.Membership;
using RegistrationsPage = Wellness_Center_Management_System.Components.Pages.CustomerPages.MyRegistrations;

namespace WCTests.Pages;

[TestClass]
public sealed class MyRegistrationsPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<RegistrationsPage> Open(User user)
    {
        SignIn(user);
        var cut = Ctx.Render<RegistrationsPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading your reservations"), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<RegistrationsPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<RegistrationsPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private async Task<(Member Member, ServiceCatalog Service, Staff Instructor)> BaseAsync(string serviceName = "Yoga")
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, "Mia Member");
        var service = await AttendanceTestData.AddServiceAsync(db, serviceName);
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        return (member, service, instructor);
    }

    private async Task<Reservation> ReserveAsync(int memberId, int serviceId, int instructorId, DateTime start, ReservationStatus status = ReservationStatus.Confirmed,
        TimeSpan? length = null, string room = "Studio A", int reserved = 1, int capacity = 20, bool cancelledSession = false)
    {
        await using var db = NewContext();
        var session = await AttendanceTestData.AddSessionAsync(db, serviceId, instructorId, start, length, room, capacity, reserved, cancelledSession);
        return await AttendanceTestData.AddReservationAsync(db, memberId, session.SessionId, status);
    }

    private static DateTime Soon => DateTime.Now.AddDays(2);

    [TestMethod]
    public void Page_ForAnAnonymousVisitor_CannotIdentifyTheAccount()
    {
        SignOut();
        var cut = Ctx.Render<RegistrationsPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading your reservations"), Patience);

        StringAssert.Contains(cut.Markup, "Unable to identify your account.");
    }

    [TestMethod]
    public async Task Page_WhenTheDatabaseFails_ShowsALoadingProblem()
    {
        var (member, _, _) = await BaseAsync();
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(new AccountsThrowingFactory());

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "There was a problem loading your reservations.");
    }

    [TestMethod]
    public async Task Page_WithNoReservations_SaysSo()
    {
        var (member, _, _) = await BaseAsync();

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "You do not have any reservations yet.");
        Assert.IsFalse(cut.Markup.Contains("Current Registrations"));
    }

    [TestMethod]
    public async Task Page_ListsCurrentRegistrationsWithTheirDetails()
    {
        var (member, service, instructor) = await BaseAsync("Morning Yoga");
        var start = DateTime.Today.AddDays(3).AddHours(9);
        await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, start, room: "Studio Z");

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Current Registrations");
        StringAssert.Contains(cut.Markup, "Morning Yoga");
        StringAssert.Contains(cut.Markup, "A class");
        StringAssert.Contains(cut.Markup, start.ToString("MMMM d, yyyy"));
        StringAssert.Contains(cut.Markup, "9:00 AM");
        StringAssert.Contains(cut.Markup, "10:00 AM");
        StringAssert.Contains(cut.Markup, "Studio Z");
        StringAssert.Contains(cut.Markup, "Confirmed");
        StringAssert.Contains(cut.Markup, "Cancel Registration");
        Assert.IsFalse(cut.Markup.Contains("Past &amp; Cancelled"));
        Assert.IsFalse(cut.Markup.Contains("(dependent)"));
    }

    [TestMethod]
    public async Task Page_ShowsPastAndCancelledRegistrations_InTheirOwnSection_NewestFirst()
    {
        var (member, service, instructor) = await BaseAsync();
        await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, DateTime.Now.AddDays(-5), ReservationStatus.Confirmed, room: "Old Room");
        await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, DateTime.Now.AddDays(-2), ReservationStatus.Waitlisted, room: "Newer Room");
        await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, Soon, ReservationStatus.Cancelled, room: "Cancelled Room");

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "You have no current registrations.");
        StringAssert.Contains(cut.Markup, "Past &amp; Cancelled");
        StringAssert.Contains(cut.Markup, "released automatically");
        var markup = cut.Markup;
        Assert.IsTrue(markup.IndexOf("Cancelled Room") < markup.IndexOf("Newer Room"));
        Assert.IsTrue(markup.IndexOf("Newer Room") < markup.IndexOf("Old Room"));
        Assert.AreEqual(2, cut.FindAll("p").Count(p => p.TextContent.Contains("Reservation Status:") && p.TextContent.Contains("Expired")));
        Assert.AreEqual(1, cut.FindAll("p").Count(p => p.TextContent.Contains("Reservation Status:") && p.TextContent.Contains("Cancelled")));
        Assert.AreEqual(0, cut.FindAll("button").Count);
    }

    [TestMethod]
    public async Task Page_ARunningSession_IsCurrentButCannotBeCancelled()
    {
        var (member, service, instructor) = await BaseAsync();
        await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, DateTime.Now.AddMinutes(-10));

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Current Registrations");
        Assert.AreEqual(0, cut.FindAll("button").Count);
    }

    [TestMethod]
    public async Task Page_ForAGuardian_ShowsDependentsRegistrationsWithTheirName()
    {
        Member guardian;
        Member child;
        ServiceCatalog service;
        Staff instructor;
        await using (var db = NewContext())
        {
            (guardian, _, child) = await AttendanceTestData.AddFamilyAsync(db, "Gail Guardian", "Charlie Child");
            await AttendanceTestData.AddMemberAsync(db, "Stranger Danger");
            service = await AttendanceTestData.AddServiceAsync(db, "Swim", 1, 99);
            instructor = await AttendanceTestData.AddInstructorAsync(db);
        }

        await ReserveAsync(child.UserId, service.ServiceId, instructor.UserId, Soon);
        await ReserveAsync(guardian.UserId, service.ServiceId, instructor.UserId, Soon.AddDays(1), room: "Own Room");

        var cut = Open(guardian);

        StringAssert.Contains(cut.Markup, "Charlie Child (dependent)");
        StringAssert.Contains(cut.Markup, "Own Room");
        Assert.AreEqual(1, cut.FindAll("strong").Count(s => s.TextContent.Contains("Participant:")));
    }

    [TestMethod]
    public async Task Page_ForADependent_ShowsOnlyTheirOwnRegistrations()
    {
        Member child;
        ServiceCatalog service;
        Staff instructor;
        Member guardian;
        await using (var db = NewContext())
        {
            (guardian, _, child) = await AttendanceTestData.AddFamilyAsync(db);
            service = await AttendanceTestData.AddServiceAsync(db, "Swim", 1, 99);
            instructor = await AttendanceTestData.AddInstructorAsync(db);
        }

        await ReserveAsync(guardian.UserId, service.ServiceId, instructor.UserId, Soon, room: "Guardian Room");
        await ReserveAsync(child.UserId, service.ServiceId, instructor.UserId, Soon.AddDays(1), room: "Child Room");

        var cut = Open(child);

        StringAssert.Contains(cut.Markup, "Child Room");
        Assert.IsFalse(cut.Markup.Contains("Guardian Room"));
    }

    [TestMethod]
    public async Task Cancel_AsksForConfirmation_AndKeepItDismissesTheQuestion()
    {
        var (member, service, instructor) = await BaseAsync();
        await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, Soon);
        var cut = Open(member);

        Press(cut, "Cancel Registration");
        WaitFor(cut, "Cancel this registration?");
        StringAssert.Contains(cut.Markup, "Your spot will be released to the next person in line.");

        Press(cut, "Keep it");

        Assert.IsFalse(cut.Markup.Contains("Cancel this registration?"));
        StringAssert.Contains(cut.Markup, "Cancel Registration");
    }

    [TestMethod]
    public async Task Cancel_Confirmed_ReleasesTheSpot()
    {
        var (member, service, instructor) = await BaseAsync("Spin");
        var reservation = await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, Soon, reserved: 3);
        var cut = Open(member);

        Press(cut, "Cancel Registration");
        Press(cut, "Yes, cancel");

        WaitFor(cut, "your Spin registration was cancelled.");
        StringAssert.Contains(cut.Markup, "alert-success");
        await using var db = NewContext();
        Assert.AreEqual(ReservationStatus.Cancelled, (await db.Reservations.SingleAsync(r => r.ReservationId == reservation.ReservationId)).Status);
        Assert.AreEqual(2, (await db.ProgramSessions.SingleAsync()).ReservedCount);
        StringAssert.Contains(cut.Markup, "Past &amp; Cancelled");
    }

    [TestMethod]
    public async Task Cancel_ForADependent_NamesThem()
    {
        Member guardian;
        Member child;
        ServiceCatalog service;
        Staff instructor;
        await using (var db = NewContext())
        {
            (guardian, _, child) = await AttendanceTestData.AddFamilyAsync(db, "Gail Guardian", "Charlie Child");
            service = await AttendanceTestData.AddServiceAsync(db, "Swim", 1, 99);
            instructor = await AttendanceTestData.AddInstructorAsync(db);
        }

        await ReserveAsync(child.UserId, service.ServiceId, instructor.UserId, Soon);
        var cut = Open(guardian);

        Press(cut, "Cancel Registration");
        Press(cut, "Yes, cancel");

        WaitFor(cut, "Charlie Child's Swim registration was cancelled.");
    }

    [TestMethod]
    public async Task Cancel_Confirmed_WithAWaitlist_PromotesTheNextPerson()
    {
        var (member, service, instructor) = await BaseAsync("Barre");
        Reservation waiting;
        await using (var db = NewContext())
        {
            var other = await AttendanceTestData.AddMemberAsync(db, "Wendy Waiting");
            var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, Soon, capacity: 1, reserved: 1);
            await AttendanceTestData.AddReservationAsync(db, member.UserId, session.SessionId);
            waiting = await AttendanceTestData.AddReservationAsync(db, other.UserId, session.SessionId, ReservationStatus.Waitlisted);
        }

        var cut = Open(member);

        Press(cut, "Cancel Registration");
        Press(cut, "Yes, cancel");

        WaitFor(cut, "The next person on the waitlist was moved into the spot.");
        await using var check = NewContext();
        Assert.AreEqual(ReservationStatus.Confirmed, (await check.Reservations.SingleAsync(r => r.ReservationId == waiting.ReservationId)).Status);
    }

    [TestMethod]
    public async Task Waitlisted_CanLeaveTheWaitlist()
    {
        var (member, service, instructor) = await BaseAsync("Pilates");
        await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, Soon, ReservationStatus.Waitlisted, reserved: 20);
        var cut = Open(member);

        Press(cut, "Leave Waitlist");
        WaitFor(cut, "Leave this waitlist?");
        Assert.IsFalse(cut.Markup.Contains("released to the next person"));

        Press(cut, "Yes, leave waitlist");

        WaitFor(cut, "your spot on the Pilates waitlist was removed.");
    }

    [TestMethod]
    public async Task Cancel_AfterTheSessionStarted_IsRefused()
    {
        var (member, service, instructor) = await BaseAsync();
        await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, DateTime.Now.AddMinutes(30));
        var cut = Open(member);
        Press(cut, "Cancel Registration");
        await using (var db = NewContext())
        {
            await db.ProgramSessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.StartTime, DateTime.Now.AddMinutes(-5)));
        }

        Press(cut, "Yes, cancel");

        WaitFor(cut, "This session has already started, so it can no longer be cancelled.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task Cancel_OfAnAlreadyCancelledRegistration_IsRefused()
    {
        var (member, service, instructor) = await BaseAsync();
        var reservation = await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, Soon);
        var cut = Open(member);
        Press(cut, "Cancel Registration");
        await using (var db = NewContext())
        {
            await db.Reservations.Where(r => r.ReservationId == reservation.ReservationId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ReservationStatus.Cancelled));
        }

        Press(cut, "Yes, cancel");

        WaitFor(cut, "This registration was already cancelled or has ended.");
    }

    [TestMethod]
    public async Task Cancel_OfARegistrationThatIsNoLongerYours_IsRefused()
    {
        var (member, service, instructor) = await BaseAsync();
        var reservation = await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, Soon);
        var cut = Open(member);
        Press(cut, "Cancel Registration");
        await using (var db = NewContext())
        {
            var stranger = await AttendanceTestData.AddMemberAsync(db, "Sam Stranger");
            await db.Reservations.Where(r => r.ReservationId == reservation.ReservationId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.MemberId, stranger.UserId));
        }

        Press(cut, "Yes, cancel");

        WaitFor(cut, "You can only cancel your own registrations or those of dependents in your household.");
    }

    [TestMethod]
    public async Task Cancel_OfARegistrationThatWasDeleted_SaysItCouldNotBeFound()
    {
        var (member, service, instructor) = await BaseAsync();
        await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, Soon);
        var cut = Open(member);
        Press(cut, "Cancel Registration");
        await using (var db = NewContext())
        {
            await db.Reservations.ExecuteDeleteAsync();
        }

        Press(cut, "Yes, cancel");

        WaitFor(cut, "That registration could not be found.");
    }

    [TestMethod]
    public async Task Cancel_WhenTheDatabaseFails_ShowsAProblemMessage()
    {
        var (member, service, instructor) = await BaseAsync();
        await ReserveAsync(member.UserId, service.ServiceId, instructor.UserId, Soon);
        var scripted = new ScriptedFactory(Factory);
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(scripted);
        var cut = Open(member);
        Press(cut, "Cancel Registration");
        scripted.Before = _ => throw new InvalidOperationException("The database is unavailable.");

        Press(cut, "Yes, cancel");

        WaitFor(cut, "There was a problem cancelling this registration. Please try again.");
        StringAssert.Contains(cut.Markup, "alert-danger");
        StringAssert.Contains(cut.Markup, "Cancel Registration");
    }
}
