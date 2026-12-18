using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using WCTests.Attendance;
using WCTests.Infrastructure;
using ClassesPage = Wellness_Center_Management_System.Components.Pages.Classes;

namespace WCTests.Pages;

[TestClass]
public sealed class ClassesPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<ClassesPage> Open(User? user, string? query = null)
    {
        if (user is null)
        {
            SignOut();
        }
        else
        {
            SignIn(user);
        }

        if (query is not null)
        {
            Ctx.Services.GetService<NavigationManager>()!.NavigateTo("/classes" + query);
        }

        var cut = Ctx.Render<ClassesPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading available classes"), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<ClassesPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<ClassesPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private async Task<Member> PlannedMemberAsync(string? name = null, int tier = 1)
    {
        await using var db = NewContext();
        var plan = await AttendanceTestData.AddPlanAsync(db, $"Plan {AttendanceTestData.Next()}");
        plan.TierLevel = tier;
        await db.SaveChangesAsync();
        return await AttendanceTestData.AddMemberAsync(db, name, planId: plan.PlanId);
    }

    private async Task<(ServiceCatalog Service, ProgramSession Session)> ClassAsync(
        string name = "Yoga", int days = 2, int capacity = 10, int reserved = 0, string room = "Studio A", Action<ServiceCatalog>? tweak = null)
    {
        await using var db = NewContext();
        var service = await AttendanceTestData.AddServiceAsync(db, name);
        if (tweak is not null)
        {
            tweak(service);
            await db.SaveChangesAsync();
        }

        var instructor = await AttendanceTestData.AddInstructorAsync(db, $"Ivy {name}");
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId,
            DateTime.Now.AddDays(days), TimeSpan.FromHours(1), room, capacity, reserved);
        return (service, session);
    }

    private async Task<(Member Guardian, Member Child)> FamilyAsync(bool childHasOwnPlan = false, DateTime? childBirth = null)
    {
        await using var db = NewContext();
        var plan = await AttendanceTestData.AddPlanAsync(db, $"Family {AttendanceTestData.Next()}");
        var (guardian, _, child) = await AttendanceTestData.AddFamilyAsync(db, "Gail Guardian", "Kid Kane");
        guardian.MembershipPlanId = plan.PlanId;
        child.DateOfBirth = childBirth ?? DateTime.Today.AddYears(-10);
        if (childHasOwnPlan)
        {
            child.MembershipPlanId = plan.PlanId;
        }

        await db.SaveChangesAsync();
        return (guardian, child);
    }

    private static Action<ServiceCatalog> Youth => s => { s.AgeMin = 5; s.AgeMax = 15; };

    private async Task<Reservation?> ReservationAsync(int memberId, int sessionId)
    {
        await using var db = NewContext();
        return await db.Reservations.AsNoTracking().FirstOrDefaultAsync(r => r.MemberId == memberId && r.ProgramSessionId == sessionId);
    }

    [TestMethod]
    public void Page_WithNoServices_SaysNothingIsAvailable()
    {
        var cut = Open(null);

        StringAssert.Contains(cut.Markup, "There are currently no classes available.");
    }

    [TestMethod]
    public async Task Anonymous_SeesTheScheduleWithALoginPrompt()
    {
        await ClassAsync("Spin");

        var cut = Open(null);

        StringAssert.Contains(cut.Markup, "Log in with a member account");
        StringAssert.Contains(cut.Markup, "Member Login Required");
        StringAssert.Contains(cut.Markup, "Ivy Spin");
        StringAssert.Contains(cut.Markup, "Adult Programs");
        StringAssert.Contains(cut.Markup, "Youth Programs");
        StringAssert.Contains(cut.Markup, "There are currently no youth programs available.");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Register"));
    }

    [TestMethod]
    public async Task Staff_SeeSpotsAndClosedLocationsButCannotRegister()
    {
        await ClassAsync("Open Class", room: "Room Open");
        await ClassAsync("Full Class", room: "Room Full", capacity: 2, reserved: 2);
        await ClassAsync("Closed Class", room: "Room Closed");
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddClosingEquipmentAsync(db, "Room Closed");
        }

        await using var staffDb = NewContext();
        var staff = await AttendanceTestData.AddFrontDeskAsync(staffDb);
        var cut = Open(staff);

        StringAssert.Contains(cut.Markup, "You are viewing the schedule as staff.");
        StringAssert.Contains(cut.Markup, "Members Only");
        StringAssert.Contains(cut.Markup, "Spots Available");
        StringAssert.Contains(cut.Markup, "Session Full");
        StringAssert.Contains(cut.Markup, "Location closed");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Register"));
    }

    [TestMethod]
    public async Task Member_ThatIsEligible_SeesTheirPlanAgeAndStatus()
    {
        await ClassAsync("Pilates", tweak: s => { s.Price = 12.5m; s.ProviderQualifications = "Pilates mat"; });
        var member = await PlannedMemberAsync();

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Your membership:");
        StringAssert.Contains(cut.Markup, "Your age:");
        StringAssert.Contains(cut.Markup, "Active");
        StringAssert.Contains(cut.Markup, "Eligible");
        StringAssert.Contains(cut.Markup, "Led by an instructor qualified in Pilates mat.");
        StringAssert.Contains(cut.Markup, "Youth programs are registered by a guardian for a dependent.");
        Assert.IsFalse(cut.Markup.Contains("Registering for"));
    }

    [TestMethod]
    public async Task Register_ForAnOpenSession_BooksItAndUsesUpASpot()
    {
        var (_, session) = await ClassAsync("Barre", capacity: 5, reserved: 1);
        var member = await PlannedMemberAsync();
        var cut = Open(member);

        Press(cut, "Register");

        WaitFor(cut, "Successfully registered!");
        var reservation = await ReservationAsync(member.UserId, session.SessionId);
        Assert.AreEqual(ReservationStatus.Confirmed, reservation!.Status);
        await using var verify = NewContext();
        Assert.AreEqual(2, (await verify.ProgramSessions.AsNoTracking().FirstAsync(s => s.SessionId == session.SessionId)).ReservedCount);
        StringAssert.Contains(cut.Markup, "Manage in My Reservations");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Register"));
    }

    [TestMethod]
    public async Task Register_ForAFullSession_JoinsTheWaitlist()
    {
        var (_, session) = await ClassAsync("Packed", capacity: 1, reserved: 1);
        var member = await PlannedMemberAsync();
        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "You'll be moved into the session automatically if a spot opens up.");
        Press(cut, "Join Waitlist");

        WaitFor(cut, "added to the waitlist (position 1)");
        Assert.AreEqual(ReservationStatus.Waitlisted, (await ReservationAsync(member.UserId, session.SessionId))!.Status);
        StringAssert.Contains(cut.Markup, "on the waitlist");
    }

    [TestMethod]
    public async Task Sessions_TheMemberAlreadyHolds_ShowTheirStatus()
    {
        var (_, confirmed) = await ClassAsync("Held A");
        var (_, waitlisted) = await ClassAsync("Held B", capacity: 1, reserved: 1);
        var member = await PlannedMemberAsync();
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddReservationAsync(db, member.UserId, confirmed.SessionId);
            await AttendanceTestData.AddReservationAsync(db, member.UserId, waitlisted.SessionId, ReservationStatus.Waitlisted);
        }

        var cut = Open(member);

        Assert.AreEqual(2, System.Text.RegularExpressions.Regex.Matches(cut.Markup, "Manage in My Reservations").Count);
        StringAssert.Contains(cut.Markup, "bg-info text-dark");
        StringAssert.Contains(cut.Markup, "on the waitlist");
    }

    [TestMethod]
    public async Task Member_WithoutAPlan_IsNotEligible()
    {
        await ClassAsync("No Plan Class");
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "No membership plan selected");
        StringAssert.Contains(cut.Markup, "You must select a membership plan.");
        StringAssert.Contains(cut.Markup, "You are not eligible");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Register"));
    }

    [TestMethod]
    public async Task Member_WhoseMembershipIsOnHold_IsNotEligible()
    {
        await ClassAsync("Hold Class");
        await using var db = NewContext();
        var plan = await AttendanceTestData.AddPlanAsync(db, "Held Plan");
        var member = await AttendanceTestData.AddMemberAsync(db, status: MemberMembershipStatus.Holding, planId: plan.PlanId);

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Your membership is not active.");
        StringAssert.Contains(cut.Markup, "Not Eligible");
    }

    [TestMethod]
    public async Task Service_AboveTheMembersTier_ExplainsTheTierRequirement()
    {
        await ClassAsync("Elite Class", tweak: s => s.PrerequisiteTier = 3);
        var member = await PlannedMemberAsync(tier: 1);

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "membership tier is too low. This service requires tier 3.");
    }

    [TestMethod]
    public async Task Service_OutsideTheMembersAge_ExplainsTheAgeRule()
    {
        await ClassAsync("Seniors Only", tweak: s => { s.AgeMin = 60; s.AgeMax = 99; });
        var member = await PlannedMemberAsync();

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "This service is for ");
        StringAssert.Contains(cut.Markup, "You are not eligible");
    }

    [TestMethod]
    public async Task Member_WithoutADateOfBirth_CannotBeAgeChecked()
    {
        await ClassAsync("Birthday Class");
        await using var db = NewContext();
        var plan = await AttendanceTestData.AddPlanAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db, planId: plan.PlanId);
        member.DateOfBirth = default;
        await db.SaveChangesAsync();

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Unavailable");
        StringAssert.Contains(cut.Markup, "Your date of birth is unavailable.");
    }

    [TestMethod]
    public async Task UnavailableService_IsMarkedAndCannotBeBooked()
    {
        await ClassAsync("Paused Class", tweak: s => s.IsAvailable = false);
        var member = await PlannedMemberAsync();

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Service Unavailable");
        StringAssert.Contains(cut.Markup, "Registration Unavailable");
        StringAssert.Contains(cut.Markup, "This service is currently unavailable.");
    }

    [TestMethod]
    public async Task MissingWaiver_BlocksRegistrationAndLinksToThePolicies()
    {
        await ClassAsync("Waiver Class");
        var member = await PlannedMemberAsync();
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddRequiredWaiverAsync(db);
        }

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "You can't register yet.");
        StringAssert.Contains(cut.Markup, "A current signature is needed on:");
        StringAssert.Contains(cut.Markup, "A current waiver or consent is required:");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Register"));
    }

    [TestMethod]
    public async Task SignedWaiver_AllowsRegistration()
    {
        await ClassAsync("Signed Class");
        var member = await PlannedMemberAsync();
        await using (var db = NewContext())
        {
            var document = await AttendanceTestData.AddRequiredWaiverAsync(db);
            await AttendanceTestData.SignAsync(db, member.UserId, document);
        }

        var cut = Open(member);

        Assert.IsFalse(cut.Markup.Contains("You can't register yet."));
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Register"));
    }

    [TestMethod]
    public async Task SessionInAClosedLocation_IsTemporarilyUnavailable()
    {
        await ClassAsync("Closed Studio Class", room: "Closed Studio");
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddClosingEquipmentAsync(db, "Closed Studio");
        }

        var member = await PlannedMemberAsync();

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Temporarily Unavailable");
        StringAssert.Contains(cut.Markup, "Equipment in Closed Studio is out of order");
    }

    [TestMethod]
    public async Task SessionWindow_FiltersByTheSelectedPeriod()
    {
        await ClassAsync("Far Away Class", days: 45);
        var member = await PlannedMemberAsync();
        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "No upcoming sessions scheduled in this period.");
        cut.Find("#window").Change("0");

        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains("No upcoming sessions scheduled in this period.")), Patience);
        StringAssert.Contains(cut.Markup, "Ivy Far Away Class");

        cut.Find("#window").Change("7");
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "No upcoming sessions scheduled in this period."), Patience);
    }

    [TestMethod]
    public async Task AllUpcoming_WithNoSessions_OmitsThePeriodWording()
    {
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddServiceAsync(db, "Sessionless");
        }

        var member = await PlannedMemberAsync();
        var cut = Open(member);

        cut.Find("#window").Change("0");

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "No upcoming sessions scheduled."), Patience);
    }

    [TestMethod]
    public async Task Session_WithAnUnknownInstructor_ShowsToBeAnnounced()
    {
        await using var db = NewContext();
        var service = await AttendanceTestData.AddServiceAsync(db, "Mystery Class");
        await AttendanceTestData.AddSessionAsync(db, service.ServiceId, 999999, DateTime.Now.AddDays(1));
        var member = await PlannedMemberAsync();

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "To be announced");
    }

    [TestMethod]
    public async Task Guardian_CanSwitchToADependentAndRegisterThemForYouthPrograms()
    {
        var (_, youthSession) = await ClassAsync("Kids Swim", tweak: Youth);
        await ClassAsync("Adult Swim");
        var (guardian, child) = await FamilyAsync();
        var cut = Open(guardian);

        StringAssert.Contains(cut.Markup, "Registering for");
        StringAssert.Contains(cut.Markup, "Kid Kane (dependent)");
        Assert.IsTrue(cut.Markup.IndexOf("Adult Programs", StringComparison.Ordinal) < cut.Markup.IndexOf("Youth Programs", StringComparison.Ordinal));
        cut.Find("#participant").Change(child.UserId.ToString());

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Kid Kane's membership:"), Patience);
        StringAssert.Contains(cut.Markup, "(guardian's plan)");
        StringAssert.Contains(cut.Markup, "Adult programs are for members 18 and older.");
        Assert.IsTrue(cut.Markup.IndexOf("Youth Programs", StringComparison.Ordinal) < cut.Markup.IndexOf("Adult Programs", StringComparison.Ordinal));
        // The page shows the new participant before it has re-evaluated eligibility, so wait for the youth card to offer registration.
        cut.WaitForAssertion(() => Assert.IsTrue(cut.FindAll(".card")[0].QuerySelectorAll("button").Any(b => b.TextContent.Trim() == "Register")), Patience);
        Press(cut, "Register");

        WaitFor(cut, "Successfully registered Kid Kane!");
        Assert.IsNotNull(await ReservationAsync(child.UserId, youthSession.SessionId));
        Assert.IsNull(await ReservationAsync(guardian.UserId, youthSession.SessionId));
    }

    [TestMethod]
    public async Task Guardian_WaitlistsADependentForAFullYouthSession()
    {
        var (_, session) = await ClassAsync("Full Kids", capacity: 1, reserved: 1, tweak: Youth);
        var (guardian, child) = await FamilyAsync();
        var cut = Open(guardian, $"?dependent={child.UserId}");

        Press(cut, "Join Waitlist");

        WaitFor(cut, "so Kid Kane was added to the waitlist");
        Assert.AreEqual(ReservationStatus.Waitlisted, (await ReservationAsync(child.UserId, session.SessionId))!.Status);
    }

    [TestMethod]
    public async Task QueryString_PreselectsTheDependent()
    {
        await ClassAsync("Preselect Kids", tweak: Youth);
        var (guardian, child) = await FamilyAsync(childHasOwnPlan: true);

        var cut = Open(guardian, $"?dependent={child.UserId}");

        StringAssert.Contains(cut.Markup, "Kid Kane's membership:");
        Assert.IsFalse(cut.Markup.Contains("(guardian's plan)"));
        StringAssert.Contains(cut.Markup, "Kid Kane's age:");
    }

    [TestMethod]
    public async Task QueryString_IgnoresADependentFromAnotherHousehold()
    {
        await ClassAsync("Preselect Adults");
        var (guardian, _) = await FamilyAsync();
        await using var db = NewContext();
        var stranger = await AttendanceTestData.AddMemberAsync(db, "Stranger Child");

        var cut = Open(guardian, $"?dependent={stranger.UserId}");

        StringAssert.Contains(cut.Markup, "Your membership:");
        Assert.IsFalse(cut.Markup.Contains("Stranger Child"));
    }

    [TestMethod]
    public async Task Dependent_WithAnAdultProgramSelected_ShowsTheWrongAudienceReason()
    {
        await ClassAsync("Grown-up Class");
        var (guardian, child) = await FamilyAsync();

        var cut = Open(guardian, $"?dependent={child.UserId}");

        StringAssert.Contains(cut.Markup, "Adult programs are for members registering themselves, not dependents.");
        StringAssert.Contains(cut.Markup, "Kid Kane is not eligible");
    }

    [TestMethod]
    public async Task Guardian_ViewingYouthPrograms_IsPointedToTheirDependents()
    {
        await ClassAsync("Pointer Kids", tweak: Youth);
        var (guardian, _) = await FamilyAsync();

        var cut = Open(guardian);

        StringAssert.Contains(cut.Markup, "Choose a dependent under");
        StringAssert.Contains(cut.Markup, "Go to My Household");
    }

    [TestMethod]
    public async Task MemberWithoutDependents_IsToldToAddOne()
    {
        await ClassAsync("Lonely Kids", tweak: Youth);
        var member = await PlannedMemberAsync();

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Add a dependent to get started.");
    }

    [TestMethod]
    public async Task Dependent_WithoutADateOfBirth_IsNotEligibleAndNamesTheReason()
    {
        await ClassAsync("Birthless Kids", tweak: Youth);
        var (guardian, child) = await FamilyAsync();
        await using (var db = NewContext())
        {
            (await db.Members.FirstAsync(m => m.UserId == child.UserId)).DateOfBirth = default;
            await db.SaveChangesAsync();
        }

        var cut = Open(guardian, $"?dependent={child.UserId}");

        StringAssert.Contains(cut.Markup, "Kid Kane's date of birth is unavailable.");
    }

    [TestMethod]
    public async Task Dependent_WithoutAnyPlan_NeedsAHouseholdPlan()
    {
        await ClassAsync("Planless Kids", tweak: Youth);
        await using var db = NewContext();
        var (guardian, _, child) = await AttendanceTestData.AddFamilyAsync(db, "Pam Planless", "Penny Planless");
        child.DateOfBirth = DateTime.Today.AddYears(-9);
        await db.SaveChangesAsync();

        var cut = Open(guardian, $"?dependent={child.UserId}");

        StringAssert.Contains(cut.Markup, "A membership plan must be selected for the household.");
    }

    [TestMethod]
    public async Task OnlyThePrimaryGuardian_CanRegisterDependents()
    {
        await ClassAsync("Guarded Kids", tweak: Youth);
        await using var db = NewContext();
        var (_, household, child) = await AttendanceTestData.AddFamilyAsync(db);
        var plan = await AttendanceTestData.AddPlanAsync(db);
        var secondary = await AttendanceTestData.AddMemberAsync(db, "Second Adult", householdId: household.HouseholdId, planId: plan.PlanId);

        var cut = Open(secondary, $"?dependent={child.UserId}");

        Assert.IsFalse(cut.Markup.Contains("Registering for"));
        StringAssert.Contains(cut.Markup, "Your membership:");
    }

    [TestMethod]
    public async Task SwitchingBackToMyself_RestoresTheirOwnView()
    {
        await ClassAsync("Switch Class");
        var (guardian, child) = await FamilyAsync();
        var cut = Open(guardian);

        cut.Find("#participant").Change(child.UserId.ToString());
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Kid Kane's membership:"), Patience);
        cut.Find("#participant").Change(guardian.UserId.ToString());

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Your membership:"), Patience);
    }

    [TestMethod]
    public async Task ChoosingAnInvalidOrUnknownParticipant_ChangesNothing()
    {
        await ClassAsync("Odd Choice Class");
        var (guardian, _) = await FamilyAsync();
        var cut = Open(guardian);

        cut.Find("#participant").Change("not-a-number");
        cut.Find("#participant").Change("424242");

        StringAssert.Contains(cut.Markup, "Your membership:");
    }

    [TestMethod]
    public async Task Register_WhenTheSessionStartedMeanwhile_IsClosed()
    {
        var (_, session) = await ClassAsync("Started Class");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        await using (var db = NewContext())
        {
            var row = await db.ProgramSessions.FirstAsync(s => s.SessionId == session.SessionId);
            row.StartTime = DateTime.Now.AddMinutes(-5);
            row.EndTime = DateTime.Now.AddMinutes(55);
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "Registration is closed for this session.");
    }

    [TestMethod]
    public async Task Register_WhenTheSessionWasRemovedMeanwhile_SaysItCannotBeFound()
    {
        var (_, session) = await ClassAsync("Removed Class");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        await using (var db = NewContext())
        {
            db.ProgramSessions.Remove(await db.ProgramSessions.FirstAsync(s => s.SessionId == session.SessionId));
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "This session could not be found.");
    }

    [TestMethod]
    public async Task Register_WhenTheLocationClosedMeanwhile_ExplainsWhy()
    {
        await ClassAsync("Closing Class", room: "Closing Room");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddClosingEquipmentAsync(db, "Closing Room");
        }

        Press(cut, "Register");

        WaitFor(cut, "Closing Room is closed while equipment there is out of order");
    }

    [TestMethod]
    public async Task Register_WhenTheMembershipLapsedMeanwhile_IsRefused()
    {
        await ClassAsync("Lapsed Class");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        await using (var db = NewContext())
        {
            (await db.Members.FirstAsync(m => m.UserId == member.UserId)).MembershipStatus = MemberMembershipStatus.Inactive;
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "Your membership must be active to register.");
    }

    [TestMethod]
    public async Task Register_WhenThePlanWasRemovedMeanwhile_AsksForAPlan()
    {
        await ClassAsync("Planless Later Class");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        await using (var db = NewContext())
        {
            (await db.Members.FirstAsync(m => m.UserId == member.UserId)).MembershipPlanId = null;
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "Please select a membership plan before registering.");
    }

    [TestMethod]
    public async Task Register_WhenAWaiverBecameRequiredMeanwhile_AsksForTheSignature()
    {
        await ClassAsync("Waiver Later Class");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddRequiredWaiverAsync(db);
        }

        Press(cut, "Register");

        WaitFor(cut, "You need a current signature on");
    }

    [TestMethod]
    public async Task Register_WhenTheBirthDateWasClearedMeanwhile_IsRefused()
    {
        await ClassAsync("Birth Later Class");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        await using (var db = NewContext())
        {
            (await db.Members.FirstAsync(m => m.UserId == member.UserId)).DateOfBirth = default;
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "Your date of birth is unavailable.");
    }

    [TestMethod]
    public async Task Register_WhenTheServiceBecameUnavailableMeanwhile_ExplainsTheRequirements()
    {
        var (service, _) = await ClassAsync("Withdrawn Later Class");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        await using (var db = NewContext())
        {
            (await db.ServiceCatalogs.FirstAsync(s => s.ServiceId == service.ServiceId)).IsAvailable = false;
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "You do not meet the age, membership tier, or service availability requirements.");
    }

    [TestMethod]
    public async Task Register_WhenTheServiceBecameYouthMeanwhile_IsRefused()
    {
        var (service, _) = await ClassAsync("Reclassified Class");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        await using (var db = NewContext())
        {
            var row = await db.ServiceCatalogs.FirstAsync(s => s.ServiceId == service.ServiceId);
            row.AgeMin = 5;
            row.AgeMax = 12;
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "Youth programs can only be booked by a guardian for a dependent.");
    }

    [TestMethod]
    public async Task Register_WhenAlreadyHoldingASeatMeanwhile_IsRefused()
    {
        var (_, session) = await ClassAsync("Double Class");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddReservationAsync(db, member.UserId, session.SessionId);
        }

        Press(cut, "Register");

        WaitFor(cut, "You are already registered for this session.");
    }

    [TestMethod]
    public async Task Register_AfterSigningOut_AsksToLogIn()
    {
        await ClassAsync("Signed Out Class");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        SignOut();

        Press(cut, "Register");

        WaitFor(cut, "Please log in before registering for a class.");
    }

    [TestMethod]
    public async Task Register_WhenTheMemberWasRemovedMeanwhile_NeedsAMemberAccount()
    {
        await ClassAsync("Removed Member Class");
        var member = await PlannedMemberAsync();
        var cut = Open(member);
        SignIn(new Staff { UserId = 987654, Name = "Ghost", Email = "ghost@x.test", Role = "Front Desk Associate", UserType = "Staff" });

        Press(cut, "Register");

        WaitFor(cut, "A member account is required to register.");
    }

    [TestMethod]
    public async Task RegisterDependent_WhenNoLongerTheGuardian_IsRefused()
    {
        await ClassAsync("Custody Kids", tweak: Youth);
        var (guardian, child) = await FamilyAsync();
        var cut = Open(guardian, $"?dependent={child.UserId}");
        await using (var db = NewContext())
        {
            var other = await AttendanceTestData.AddMemberAsync(db, "New Guardian");
            var household = await db.Households.FirstAsync(h => h.PrimaryGuardianId == guardian.UserId);
            household.PrimaryGuardianId = other.UserId;
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "You can only register dependents in your own household.");
    }

    [TestMethod]
    public async Task RegisterDependent_ForAnAdultProgram_IsRefusedByTheServer()
    {
        var (service, _) = await ClassAsync("Switching Kids", tweak: Youth);
        var (guardian, child) = await FamilyAsync();
        var cut = Open(guardian, $"?dependent={child.UserId}");
        await using (var db = NewContext())
        {
            var row = await db.ServiceCatalogs.FirstAsync(s => s.ServiceId == service.ServiceId);
            row.AgeMin = 18;
            row.AgeMax = 99;
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "Adult programs can't be booked for dependents. Please register yourself.");
    }

    [TestMethod]
    public async Task RegisterDependent_WhoseMembershipLapsed_NamesTheChild()
    {
        await ClassAsync("Lapsed Kids", tweak: Youth);
        var (guardian, child) = await FamilyAsync();
        var cut = Open(guardian, $"?dependent={child.UserId}");
        await using (var db = NewContext())
        {
            (await db.Members.FirstAsync(m => m.UserId == child.UserId)).MembershipStatus = MemberMembershipStatus.Inactive;
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "Kid Kane's membership must be active to register.");
    }

    [TestMethod]
    public async Task RegisterDependent_WithoutABirthDate_PointsToMyHousehold()
    {
        await ClassAsync("Birth Kids", tweak: Youth);
        var (guardian, child) = await FamilyAsync();
        var cut = Open(guardian, $"?dependent={child.UserId}");
        await using (var db = NewContext())
        {
            (await db.Members.FirstAsync(m => m.UserId == child.UserId)).DateOfBirth = default;
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "Please set Kid Kane's date of birth in My Household before registering.");
    }

    [TestMethod]
    public async Task RegisterDependent_WhoNowNeedsAWaiver_NamesTheChild()
    {
        await ClassAsync("Waiver Kids", tweak: Youth);
        var (guardian, child) = await FamilyAsync();
        var cut = Open(guardian, $"?dependent={child.UserId}");
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddRequiredWaiverAsync(db);
        }

        Press(cut, "Register");

        WaitFor(cut, "Kid Kane needs a current signature on");
    }

    [TestMethod]
    public async Task RegisterDependent_WhoDoesNotMeetTheRules_NamesTheChild()
    {
        var (service, _) = await ClassAsync("Rules Kids", tweak: Youth);
        var (guardian, child) = await FamilyAsync();
        var cut = Open(guardian, $"?dependent={child.UserId}");
        await using (var db = NewContext())
        {
            (await db.ServiceCatalogs.FirstAsync(s => s.ServiceId == service.ServiceId)).AgeMin = 14;
            await db.SaveChangesAsync();
        }

        Press(cut, "Register");

        WaitFor(cut, "Kid Kane does not meet the age, membership tier, or service availability requirements.");
    }

    [TestMethod]
    public async Task RegisterDependent_AlreadyBooked_NamesTheChild()
    {
        var (_, session) = await ClassAsync("Booked Kids", tweak: Youth);
        var (guardian, child) = await FamilyAsync();
        var cut = Open(guardian, $"?dependent={child.UserId}");
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddReservationAsync(db, child.UserId, session.SessionId);
        }

        Press(cut, "Register");

        WaitFor(cut, "Kid Kane is already registered for this session.");
    }

    [TestMethod]
    public async Task RegisterDependent_WithoutAPlanOfTheirOwn_UsesTheGuardiansPlan()
    {
        var (_, session) = await ClassAsync("Shared Plan Kids", tweak: Youth);
        var (guardian, child) = await FamilyAsync();
        var cut = Open(guardian, $"?dependent={child.UserId}");

        Press(cut, "Register");

        WaitFor(cut, "Successfully registered Kid Kane!");
        Assert.AreEqual(ReservationStatus.Confirmed, (await ReservationAsync(child.UserId, session.SessionId))!.Status);
    }
}
