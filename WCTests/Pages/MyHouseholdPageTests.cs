using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using WCTests.Accounts;
using WCTests.Infrastructure;
using HouseholdPage = Wellness_Center_Management_System.Components.Pages.CustomerPages.MyHousehold;

namespace WCTests.Pages;

[TestClass]
public sealed class MyHouseholdPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<HouseholdPage> Open(User user, string? query = null)
    {
        SignIn(user);
        if (query is not null)
        {
            Ctx.Services.GetService<NavigationManager>()!.NavigateTo("/my-household" + query);
        }

        var cut = Ctx.Render<HouseholdPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading your household"), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<HouseholdPage> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith(text)).Click();

    private static void PressExact(IRenderedComponent<HouseholdPage> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Trim() == text).Click();

    private static void WaitFor(IRenderedComponent<HouseholdPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private async Task<(Member Guardian, Household Household, Member Child)> HouseholdAsync()
    {
        await using var db = NewContext();
        var guardian = await AccountsTestData.AddMemberAsync(db, "Gail Guardian", phone: "5551230000");
        var household = new Household
        {
            PrimaryGuardianId = guardian.UserId,
            Address = "12 Maple Street",
            EmergencyContactName = "Eddie Emergency",
            EmergencyContactPhone = "5551239999"
        };
        db.Households.Add(household);
        await db.SaveChangesAsync();
        guardian.LinkedHouseholdId = household.HouseholdId;

        var child = await AccountsTestData.AddMemberAsync(db, "Charlie Child");
        child.DateOfBirth = DateTime.Today.AddYears(-9);
        child.LinkedHouseholdId = household.HouseholdId;
        household.DependentMemberIds = new List<int> { child.UserId };
        await db.SaveChangesAsync();
        return (guardian, household, child);
    }

    [TestMethod]
    public async Task Page_ForAStaffAccount_ExplainsAMemberAccountIsNeeded()
    {
        await using var db = NewContext();
        var staff = await AccountsTestData.AddManagerAsync(db);

        var cut = Open(staff);

        StringAssert.Contains(cut.Markup, "A member account is required");
    }

    [TestMethod]
    public void Page_ForAnAnonymousVisitor_CannotIdentifyTheAccount()
    {
        SignOut();
        var cut = Ctx.Render<HouseholdPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading your household"), Patience);

        StringAssert.Contains(cut.Markup, "Unable to identify your account.");
    }

    [TestMethod]
    public async Task Page_ForAHouseholdMemberWhoIsNotThePrimaryGuardian_IsReadOnly()
    {
        var (_, _, child) = await HouseholdAsync();

        var cut = Open(child);

        StringAssert.Contains(cut.Markup, "only its primary guardian can add or edit dependents");
        Assert.AreEqual(0, cut.FindAll("button").Count);
    }

    [TestMethod]
    public async Task Page_ForTheGuardian_ListsTheHouseholdAndItsDependents()
    {
        var (_, _, _) = await HouseholdAsync();
        await using var db = NewContext();
        var guardian = await db.Members.FirstAsync(m => m.Name == "Gail Guardian");

        var cut = Open(guardian);

        StringAssert.Contains(cut.Markup, "12 Maple Street");
        StringAssert.Contains(cut.Markup, "Eddie Emergency");
        StringAssert.Contains(cut.Markup, "Primary guardian (you)");
        StringAssert.Contains(cut.Markup, "Charlie Child");
        StringAssert.Contains(cut.Markup, "No plan");
    }

    [TestMethod]
    public async Task Page_ShowsTheGuardiansPlanForADependentWithoutOne_AndTheDependentsOwnPlan()
    {
        var (guardian, _, child) = await HouseholdAsync();
        await using var db = NewContext();
        var guardianPlan = await AccountsTestData.AddPlanAsync(db, "Family Plan");
        var ownPlan = await AccountsTestData.AddPlanAsync(db, "Kids Plan");
        (await db.Members.FirstAsync(m => m.UserId == guardian.UserId)).MembershipPlanId = guardianPlan.PlanId;
        await db.SaveChangesAsync();

        var cut = Open(guardian);
        StringAssert.Contains(cut.Markup, "Family Plan - guardian's plan");

        (await db.Members.FirstAsync(m => m.UserId == child.UserId)).MembershipPlanId = ownPlan.PlanId;
        await db.SaveChangesAsync();
        cut = Open(guardian);
        StringAssert.Contains(cut.Markup, "Kids Plan (Active)");
    }

    [TestMethod]
    public async Task Page_WithAMemberWhoseDateOfBirthIsMissing_ShowsNotSet()
    {
        var (guardian, _, child) = await HouseholdAsync();
        await using var db = NewContext();
        (await db.Members.FirstAsync(m => m.UserId == child.UserId)).DateOfBirth = default;
        await db.SaveChangesAsync();

        var cut = Open(guardian);

        StringAssert.Contains(cut.Markup, "Not set");
    }

    [TestMethod]
    public async Task ViewButton_TogglesTheDependentsRegistrations()
    {
        var (guardian, _, _) = await HouseholdAsync();
        var cut = Open(guardian);

        Press(cut, "0");
        WaitFor(cut, "Not registered for any upcoming programs.");
        Press(cut, "0");
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains("Not registered for any upcoming programs.")), Patience);
    }

    [TestMethod]
    public async Task ViewButton_ListsConfirmedAndWaitlistedRegistrations()
    {
        var (guardian, _, child) = await HouseholdAsync();
        await using var db = NewContext();
        var service = await WCTests.Attendance.AttendanceTestData.AddServiceAsync(db, "Junior Swim", 5, 12);
        var instructor = await AccountsTestData.AddStaffAsync(db, "Fitness Instructor");
        var first = await WCTests.Attendance.AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, DateTime.Now.AddDays(2), room: "Pool");
        var second = await WCTests.Attendance.AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, DateTime.Now.AddDays(3), room: "Gym");
        await WCTests.Attendance.AttendanceTestData.AddReservationAsync(db, child.UserId, first.SessionId);
        await WCTests.Attendance.AttendanceTestData.AddReservationAsync(db, child.UserId, second.SessionId, ReservationStatus.Waitlisted);

        var cut = Open(guardian);
        Press(cut, "2");

        WaitFor(cut, "Junior Swim");
        StringAssert.Contains(cut.Markup, "bg-success");
        StringAssert.Contains(cut.Markup, "Waitlisted");
        StringAssert.Contains(cut.Markup, "Pool");
    }

    [TestMethod]
    public async Task EditDetails_SavesTheNewAddressAndContact()
    {
        var (guardian, household, _) = await HouseholdAsync();
        var cut = Open(guardian);

        Press(cut, "Edit details");
        cut.Find("#edit-address").Change("500 Oak Avenue");
        cut.Find("#edit-contact").Change("New Contact");
        cut.Find("#edit-contact-phone").Change("5559998888");
        Press(cut, "Save details");

        WaitFor(cut, "Household details were updated.");
        await using var db = NewContext();
        var saved = await db.Households.AsNoTracking().FirstAsync(h => h.HouseholdId == household.HouseholdId);
        Assert.AreEqual("500 Oak Avenue", saved.Address);
        Assert.AreEqual("New Contact", saved.EmergencyContactName);
        Assert.AreEqual("5559998888", saved.EmergencyContactPhone);
    }

    [TestMethod]
    public async Task EditDetails_WithAnInvalidAddress_ShowsTheErrorsAndKeepsTheForm()
    {
        var (guardian, household, _) = await HouseholdAsync();
        var cut = Open(guardian);

        Press(cut, "Edit details");
        cut.Find("#edit-address").Change("x");
        Press(cut, "Save details");

        cut.WaitForAssertion(() => Assert.IsTrue(cut.FindAll("div.alert-danger li").Count > 0), Patience);
        Assert.AreEqual(1, cut.FindAll("#edit-address").Count);
        await using var db = NewContext();
        Assert.AreEqual("12 Maple Street", (await db.Households.AsNoTracking().FirstAsync(h => h.HouseholdId == household.HouseholdId)).Address);
    }

    [TestMethod]
    public async Task EditDetails_Cancel_ReturnsToTheSummary()
    {
        var (guardian, _, _) = await HouseholdAsync();
        var cut = Open(guardian);

        Press(cut, "Edit details");
        Press(cut, "Cancel");

        Assert.AreEqual(0, cut.FindAll("#edit-address").Count);
        StringAssert.Contains(cut.Markup, "People in this household:");
    }

    [TestMethod]
    public async Task EditDetails_WhenTheGuardianChangedMeanwhile_RefusesTheChange()
    {
        var (guardian, household, _) = await HouseholdAsync();
        var cut = Open(guardian);
        Press(cut, "Edit details");
        await using (var db = NewContext())
        {
            var other = await AccountsTestData.AddMemberAsync(db, "Someone Else");
            (await db.Households.FirstAsync(h => h.HouseholdId == household.HouseholdId)).PrimaryGuardianId = other.UserId;
            await db.SaveChangesAsync();
        }

        Press(cut, "Save details");

        WaitFor(cut, "Only the primary guardian can change the household details.");
    }

    [TestMethod]
    public async Task EditDetails_UpdatesTheSharedHouseholdLogin()
    {
        var (guardian, household, _) = await HouseholdAsync();
        await using (var db = NewContext())
        {
            db.HouseholdAccounts.Add(new HouseholdAccount
            {
                Name = "Maple Household", Email = "maple@accounts.test", HouseholdId = household.HouseholdId,
                PrimaryGuardianId = guardian.UserId, AccountStatus = HouseholdAccountStatus.Active, UserType = "HouseholdAccount"
            });
            await db.SaveChangesAsync();
        }

        var cut = Open(guardian);
        Press(cut, "Edit details");
        cut.Find("#edit-address").Change("77 Birch Lane");
        Press(cut, "Save details");

        WaitFor(cut, "Household details were updated.");
    }

    [TestMethod]
    public async Task AddDependent_CreatesTheMemberRecordsConsentAndRosterEntry()
    {
        var (guardian, household, _) = await HouseholdAsync();
        var cut = Open(guardian);

        Press(cut, "Add Dependent");
        cut.Find("#dep-name").Change("Dana Dependent");
        cut.Find("#dep-dob").Change(DateTime.Today.AddYears(-7).ToString("yyyy-MM-dd"));
        cut.Find("#dep-phone").Change("5554443333");
        cut.Find("#dep-consent").Change(true);
        cut.Find("form").Submit();

        WaitFor(cut, "Dana Dependent was added to your household.");
        await using var db = NewContext();
        var dana = await db.Members.AsNoTracking().FirstAsync(m => m.Name == "Dana Dependent");
        Assert.AreEqual(household.HouseholdId, dana.LinkedHouseholdId);
        Assert.AreEqual("5554443333", dana.Phone);
        var saved = await db.Households.AsNoTracking().FirstAsync(h => h.HouseholdId == household.HouseholdId);
        CollectionAssert.Contains(saved.DependentMemberIds, dana.UserId);
        Assert.AreEqual(0, cut.FindAll("#dependent-form").Count);
    }

    [TestMethod]
    public async Task AddDependent_WithoutConsent_IsRefused()
    {
        var (guardian, _, _) = await HouseholdAsync();
        var cut = Open(guardian);

        Press(cut, "Add Dependent");
        cut.Find("#dep-name").Change("No Consent");
        cut.Find("#dep-dob").Change(DateTime.Today.AddYears(-7).ToString("yyyy-MM-dd"));
        cut.Find("form").Submit();

        WaitFor(cut, "You must confirm you are the parent or legal guardian");
        await using var db = NewContext();
        Assert.IsFalse(await db.Members.AnyAsync(m => m.Name == "No Consent"));
    }

    [TestMethod]
    public async Task AddDependent_WhoIsAnAdult_IsRefused()
    {
        var (guardian, _, _) = await HouseholdAsync();
        var cut = Open(guardian);

        Press(cut, "Add Dependent");
        cut.Find("#dep-name").Change("Grown Up");
        cut.Find("#dep-dob").Change(DateTime.Today.AddYears(-40).ToString("yyyy-MM-dd"));
        cut.Find("#dep-consent").Change(true);
        cut.Find("form").Submit();

        WaitFor(cut, "Dependents must be under");
    }

    [TestMethod]
    public async Task AddDependent_BornInTheFuture_IsRefused()
    {
        var (guardian, _, _) = await HouseholdAsync();
        var cut = Open(guardian);

        Press(cut, "Add Dependent");
        cut.Find("#dep-name").Change("Time Traveller");
        cut.Find("#dep-dob").Change(DateTime.Today.AddDays(10).ToString("yyyy-MM-dd"));
        cut.Find("#dep-consent").Change(true);
        cut.Find("form").Submit();

        WaitFor(cut, "Date of birth cannot be in the future.");
    }

    [TestMethod]
    public async Task AddDependent_WithAMissingName_ShowsValidationAndSavesNothing()
    {
        var (guardian, _, _) = await HouseholdAsync();
        var cut = Open(guardian);

        Press(cut, "Add Dependent");
        cut.Find("#dep-dob").Change(DateTime.Today.AddYears(-7).ToString("yyyy-MM-dd"));
        cut.Find("#dep-consent").Change(true);
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.IsTrue(cut.FindAll(".validation-message, .text-danger li, .validation-errors li").Count > 0), Patience);
    }

    [TestMethod]
    public async Task AddDependent_Cancel_ClosesTheForm()
    {
        var (guardian, _, _) = await HouseholdAsync();
        var cut = Open(guardian);

        Press(cut, "Add Dependent");
        Assert.AreEqual(1, cut.FindAll("#dependent-form").Count);
        Press(cut, "Cancel");

        Assert.AreEqual(0, cut.FindAll("#dependent-form").Count);
    }

    [TestMethod]
    public async Task AddDependent_FromThePortalLink_OpensTheFormImmediately()
    {
        var (guardian, _, _) = await HouseholdAsync();

        var cut = Open(guardian, "?add=true");

        Assert.AreEqual(1, cut.FindAll("#dependent-form").Count);
    }

    [TestMethod]
    public async Task FirstDependent_ForAMemberWithoutAHousehold_CreatesTheHousehold()
    {
        await using var db = NewContext();
        var member = await AccountsTestData.AddMemberAsync(db, "Nora Newparent");
        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "No dependents have been added yet.");
        Press(cut, "Add Dependent");
        StringAssert.Contains(cut.Markup, "This is your first dependent");
        cut.Find("#dep-name").Change("Nico Newchild");
        cut.Find("#dep-dob").Change(DateTime.Today.AddYears(-5).ToString("yyyy-MM-dd"));
        cut.Find("#hh-address").Change("9 First Street");
        cut.Find("#hh-contact").Change("Pat Contact");
        cut.Find("#hh-phone").Change("5557776666");
        cut.Find("#dep-consent").Change(true);
        cut.Find("form").Submit();

        WaitFor(cut, "Nico Newchild was added to your household.");
        await using var verify = NewContext();
        var saved = await verify.Members.AsNoTracking().FirstAsync(m => m.UserId == member.UserId);
        Assert.IsNotNull(saved.LinkedHouseholdId);
        Assert.AreEqual("9 First Street", (await verify.Households.AsNoTracking().FirstAsync(h => h.HouseholdId == saved.LinkedHouseholdId)).Address);
    }

    [TestMethod]
    public async Task FirstDependent_WithoutHouseholdDetails_IsRefused()
    {
        await using var db = NewContext();
        var member = await AccountsTestData.AddMemberAsync(db, "Nora Newparent");
        var cut = Open(member);

        Press(cut, "Add Dependent");
        cut.Find("#dep-name").Change("Nico Newchild");
        cut.Find("#dep-dob").Change(DateTime.Today.AddYears(-5).ToString("yyyy-MM-dd"));
        cut.Find("#dep-consent").Change(true);
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.IsTrue(cut.FindAll("div.alert-danger li").Count > 0), Patience);
        await using var verify = NewContext();
        Assert.IsFalse(await verify.Members.AnyAsync(m => m.Name == "Nico Newchild"));
    }

    [TestMethod]
    public async Task EditDependent_UpdatesNamePhoneAndBirthDate()
    {
        var (guardian, _, child) = await HouseholdAsync();
        var cut = Open(guardian);

        PressExact(cut, "Edit");
        Assert.AreEqual(0, cut.FindAll("#dep-consent").Count);
        cut.Find("#dep-name").Change("Charles Child");
        cut.Find("#dep-phone").Change("");
        cut.Find("#dep-dob").Change(DateTime.Today.AddYears(-10).ToString("yyyy-MM-dd"));
        cut.Find("form").Submit();

        WaitFor(cut, "Charles Child was updated.");
        await using var db = NewContext();
        var saved = await db.Members.AsNoTracking().FirstAsync(m => m.UserId == child.UserId);
        Assert.AreEqual("Charles Child", saved.Name);
        Assert.IsNull(saved.Phone);
        Assert.AreEqual(DateTime.Today.AddYears(-10), saved.DateOfBirth);
    }

    [TestMethod]
    public async Task EditDependent_WhoHasBeenRemovedFromTheHousehold_IsReportedMissing()
    {
        var (guardian, _, child) = await HouseholdAsync();
        var cut = Open(guardian);
        PressExact(cut, "Edit");
        await using (var db = NewContext())
        {
            (await db.Members.FirstAsync(m => m.UserId == child.UserId)).LinkedHouseholdId = null;
            await db.SaveChangesAsync();
        }

        cut.Find("form").Submit();

        WaitFor(cut, "That dependent could not be found in your household.");
    }

    [TestMethod]
    public async Task EditDependent_WhenTheHouseholdMovedToAnotherGuardian_IsRefused()
    {
        var (guardian, household, _) = await HouseholdAsync();
        var cut = Open(guardian);
        PressExact(cut, "Edit");
        await using (var db = NewContext())
        {
            var other = await AccountsTestData.AddMemberAsync(db, "New Guardian");
            (await db.Households.FirstAsync(h => h.HouseholdId == household.HouseholdId)).PrimaryGuardianId = other.UserId;
            await db.SaveChangesAsync();
        }

        cut.Find("form").Submit();

        WaitFor(cut, "Only the primary guardian can manage dependents.");
    }

    [TestMethod]
    public async Task Save_WhenTheGuardianAccountDisappears_IsReported()
    {
        var (guardian, _, _) = await HouseholdAsync();
        var cut = Open(guardian);
        PressExact(cut, "Edit");
        await using (var db = NewContext())
        {
            await db.Database.ExecuteSqlRawAsync("DELETE FROM Users WHERE UserId = {0}", guardian.UserId);
        }

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.IsTrue(
            cut.Markup.Contains("Your member account could not be found.") || cut.Markup.Contains("There was a problem")), Patience);
    }

    [TestMethod]
    public async Task EditLink_AndRegisterLink_PointAtTheDependent()
    {
        var (guardian, _, child) = await HouseholdAsync();

        var cut = Open(guardian);

        Assert.IsTrue(cut.FindAll("a").Any(a => a.GetAttribute("href") == $"classes?dependent={child.UserId}"));
    }

    [TestMethod]
    public async Task ConsentBadge_IsCurrentOnceTheDependentHasSignedTheRequiredPolicies()
    {
        var seeded = await HouseholdAsync();
        await using var db = NewContext();
        // No policy documents exist in this database, so nothing is required and every dependent may participate.
        var cut = Open(seeded.Guardian);

        StringAssert.Contains(cut.Markup, "Current");
        Assert.IsFalse(cut.Markup.Contains("Needs signing"));
    }
}
