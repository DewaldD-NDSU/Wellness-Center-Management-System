using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Policies;

[TestClass]
public sealed class FacilityServiceTests : DbTestBase
{
    private static Amenity AmenityInput(int id = 0, string name = "Pool") => new()
    {
        AmenityId = id,
        Name = name,
        Description = "Indoor lap pool",
        IsActive = true,
        UsesFacilityHours = false,
        MinAge = 0,
        MinTier = 0,
        RequiresActiveMembership = true,
        GuestsAllowed = true,
        RequiresWaiver = false,
        Capacity = 25
    };

    // ---- Amenity saves --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task SaveAmenity_NonAdminIsDenied()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);

        var result = await FacilityService.SaveAmenityAsync(db, manager.UserId, AmenityInput());

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Only an administrator can change facility settings.", result.Message);
        await using var verify = NewContext();
        Assert.AreEqual(0, await verify.Amenities.CountAsync());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("A")]
    [DataRow("A name that is deliberately made longer than one hundred characters in total so it is rejected by the save method")]
    public async Task SaveAmenity_NameOutsideTwoToOneHundredCharactersIsRejected(string name)
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveAmenityAsync(db, admin.UserId, AmenityInput(name: name));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Name must be 2 to 100 characters.", result.Message);
    }

    [TestMethod]
    [DataRow(-1, 0, 1)]
    [DataRow(121, 0, 1)]
    [DataRow(0, -1, 1)]
    [DataRow(0, 101, 1)]
    [DataRow(0, 0, -1)]
    [DataRow(0, 0, 100001)]
    public async Task SaveAmenity_InvalidAgeTierOrCapacityIsRejected(int minAge, int minTier, int capacity)
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var input = AmenityInput();
        input.MinAge = minAge;
        input.MinTier = minTier;
        input.Capacity = capacity;

        var result = await FacilityService.SaveAmenityAsync(db, admin.UserId, input);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Check the age, plan level and capacity limits.", result.Message);
    }

    [TestMethod]
    public async Task SaveAmenity_DuplicateNameIsRejectedCaseInsensitively()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        await PoliciesTestData.AddAmenityAsync(db, "Pool");

        var result = await FacilityService.SaveAmenityAsync(db, admin.UserId, AmenityInput(name: "  pool  "));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Another amenity already has that name.", result.Message);
    }

    [TestMethod]
    public async Task SaveAmenity_InsertsAndTrimsAllPersistedValues()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var input = AmenityInput(name: "  Lap Pool  ");
        input.Description = "  Eight lanes  ";
        input.MinAge = 12;
        input.MinTier = 2;
        input.Capacity = 40;

        var result = await FacilityService.SaveAmenityAsync(db, admin.UserId, input);

        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual("Lap Pool saved.", result.Message);
        await using var verify = NewContext();
        var saved = await verify.Amenities.SingleAsync();
        Assert.AreEqual("Lap Pool", saved.Name);
        Assert.AreEqual("Eight lanes", saved.Description);
        Assert.AreEqual(12, saved.MinAge);
        Assert.AreEqual(2, saved.MinTier);
        Assert.AreEqual(40, saved.Capacity);
        Assert.IsFalse(saved.UsesFacilityHours);
    }

    [TestMethod]
    public async Task SaveAmenity_NameBoundaryLengthsAreAccepted()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var two = await FacilityService.SaveAmenityAsync(db, admin.UserId, AmenityInput(name: "AB"));
        var hundred = await FacilityService.SaveAmenityAsync(db, admin.UserId, AmenityInput(name: new string('X', 100)));

        Assert.IsTrue(two.Success, two.Message);
        Assert.IsTrue(hundred.Success, hundred.Message);
        await using var verify = NewContext();
        Assert.AreEqual(2, await verify.Amenities.CountAsync());
    }

    [TestMethod]
    public async Task SaveAmenity_UpdatesExistingAndNullsBlankDescription()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var existing = await PoliciesTestData.AddAmenityAsync(db, "Old Name", capacity: 10);
        var input = AmenityInput(existing.AmenityId, "New Name");
        input.Description = "   ";
        input.IsActive = false;
        input.GuestsAllowed = false;

        var result = await FacilityService.SaveAmenityAsync(db, admin.UserId, input);

        Assert.IsTrue(result.Success, result.Message);
        var saved = await NewContext().Amenities.SingleAsync(a => a.AmenityId == existing.AmenityId);
        Assert.AreEqual("New Name", saved.Name);
        Assert.IsNull(saved.Description);
        Assert.IsFalse(saved.IsActive);
        Assert.IsFalse(saved.GuestsAllowed);
    }

    [TestMethod]
    public async Task SaveAmenity_MissingExistingIdIsReported()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveAmenityAsync(db, admin.UserId, AmenityInput(987654, "Pool"));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("That amenity no longer exists.", result.Message);
    }

    [TestMethod]
    public async Task DeleteAmenity_NonAdminAndMissingIdAreRejected()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var denied = await FacilityService.DeleteAmenityAsync(db, manager.UserId, 987654);
        var missing = await FacilityService.DeleteAmenityAsync(db, admin.UserId, 987654);

        Assert.IsFalse(denied.Success);
        Assert.AreEqual("Only an administrator can change facility settings.", denied.Message);
        Assert.IsFalse(missing.Success);
        Assert.AreEqual("That amenity no longer exists.", missing.Message);
    }

    [TestMethod]
    public async Task DeleteAmenity_RemovesExistingAmenity()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var amenity = await PoliciesTestData.AddAmenityAsync(db, "Sauna");

        var result = await FacilityService.DeleteAmenityAsync(db, admin.UserId, amenity.AmenityId);

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Sauna deleted.", result.Message);
        await using var verify = NewContext();
        Assert.AreEqual(0, await verify.Amenities.CountAsync());
    }

    // ---- Door access ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task CheckAccess_UnknownAreaAndUnknownMemberAreRejected()
    {
        await using var db = NewContext();
        var amenity = await PoliciesTestData.AddAmenityAsync(db, "Gym", requiresWaiver: false);

        var unknownArea = await FacilityService.CheckAccessAsync(db, 1, 987654, DateTime.Now);
        var unknownMember = await FacilityService.CheckAccessAsync(db, 987654, amenity.AmenityId, DateTime.Now);

        Assert.IsFalse(unknownArea.Allowed);
        CollectionAssert.AreEqual(new[] { "Unknown area." }, unknownArea.Reasons.ToArray());
        Assert.IsFalse(unknownMember.Allowed);
        CollectionAssert.AreEqual(new[] { "Not a member." }, unknownMember.Reasons.ToArray());
    }

    [TestMethod]
    public async Task CheckAccess_AggregatesHoldAgeTierAndWaiverReasons()
    {
        await using var db = NewContext();
        var plan = await PoliciesTestData.AddPlanAsync(db, tier: 1, name: "Basic");
        var member = await PoliciesTestData.AddMemberAsync(db,
            status: MemberMembershipStatus.Holding, dateOfBirth: DateTime.Today.AddYears(-10), planId: plan.PlanId);
        var amenity = await PoliciesTestData.AddAmenityAsync(db, "Youth Pool", minAge: 18, minTier: 3, requiresWaiver: true);
        await PoliciesTestData.AddWeekAsync(db, amenity.AmenityId, 9, 17);
        await PoliciesTestData.AddDocumentAsync(db, "Facility Waiver");

        var result = await FacilityService.CheckAccessAsync(db, member.UserId, amenity.AmenityId, MondayAt(10));

        Assert.IsFalse(result.Allowed);
        Assert.AreEqual(4, result.Reasons.Count);
        CollectionAssert.Contains(result.Reasons.ToArray(), "Membership is on hold.");
        CollectionAssert.Contains(result.Reasons.ToArray(), "Must be 18 or older.");
        CollectionAssert.Contains(result.Reasons.ToArray(), "Needs a membership at level 3 or higher.");
        Assert.IsTrue(result.Reasons.Any(r => r.StartsWith("Waiver needed:")));
    }

    [TestMethod]
    public async Task CheckAccess_MissingDateOfBirthGetsANamedReason()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        member.DateOfBirth = default;
        await db.SaveChangesAsync();
        var amenity = await PoliciesTestData.AddAmenityAsync(db, "Gym", minAge: 16, requiresWaiver: false);

        var result = await FacilityService.CheckAccessAsync(db, member.UserId, amenity.AmenityId, MondayAt(10));

        Assert.IsFalse(result.Allowed);
        CollectionAssert.Contains(result.Reasons.ToArray(), "Date of birth is missing, so age can't be checked.");
    }

    [TestMethod]
    public async Task CheckAccess_HouseholdTierCanComeFromTheGuardian()
    {
        await using var db = NewContext();
        var gold = await PoliciesTestData.AddPlanAsync(db, tier: 3, name: "Gold");
        var (guardian, dependent, _) = await PoliciesTestData.AddFamilyAsync(db, dependentName: "Young Member");
        guardian.MembershipPlanId = gold.PlanId;
        await db.SaveChangesAsync();
        var amenity = await PoliciesTestData.AddAmenityAsync(db, "Courts", minTier: 3, requiresWaiver: false);

        var result = await FacilityService.CheckAccessAsync(db, dependent.UserId, amenity.AmenityId, MondayAt(10));

        Assert.IsTrue(result.Allowed, string.Join(" | ", result.Reasons));
    }

    [TestMethod]
    public async Task CheckAccess_SignedWaiverAllowsAnOtherwiseEligibleMember()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, "Facility Waiver");
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver);
        var amenity = await PoliciesTestData.AddAmenityAsync(db, "Studio", requiresWaiver: true);

        var result = await FacilityService.CheckAccessAsync(db, member.UserId, amenity.AmenityId, MondayAt(10));

        Assert.IsTrue(result.Allowed, string.Join(" | ", result.Reasons));
        Assert.AreEqual(0, result.Reasons.Count);
    }

    [TestMethod]
    public async Task CheckAccess_InactiveOrClosedAmenityAddsOpenOrInactiveReason()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var amenity = await PoliciesTestData.AddAmenityAsync(db, "Sauna", active: false, requiresWaiver: false);

        var result = await FacilityService.CheckAccessAsync(db, member.UserId, amenity.AmenityId, MondayAt(10));

        Assert.IsFalse(result.Allowed);
        CollectionAssert.AreEqual(new[] { "Sauna is not in service." }, result.Reasons.ToArray());
    }

    private static DateTime MondayAt(int hour) => PoliciesTestData.NextWeekday(DayOfWeek.Monday).AddHours(hour);

    // ---- Guest limits --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task CheckGuestVisit_DisabledRuleRejectsIssuance()
    {
        await using var db = NewContext();
        await PoliciesTestData.SetRulesAsync(db, (SettingCatalog.GuestEnabled, "false"));

        var result = await FacilityService.CheckGuestVisitAsync(db, "Guest@Example.com", DateTime.Today.AddDays(1));

        Assert.IsFalse(result.Allowed);
        Assert.AreEqual("Guest day passes are not being issued right now.", result.Reason);
    }

    [TestMethod]
    public async Task CheckGuestVisit_RejectsDatesPastTheAdvanceLimit()
    {
        await using var db = NewContext();
        await PoliciesTestData.SetRulesAsync(db,
            (SettingCatalog.GuestMaxAdvanceDays, "30"),
            (SettingCatalog.EnforceHours, "false"));

        var result = await FacilityService.CheckGuestVisitAsync(db, "guest@example.com", DateTime.Today.AddDays(31));

        Assert.IsFalse(result.Allowed);
        Assert.AreEqual("Passes can be booked up to 30 days ahead.", result.Reason);
    }

    [TestMethod]
    public async Task CheckGuestVisit_DailyLimitCountsOnlyUncancelledPasses()
    {
        await using var db = NewContext();
        await PoliciesTestData.SetRulesAsync(db,
            (SettingCatalog.GuestMaxPerDay, "1"),
            (SettingCatalog.EnforceHours, "false"));
        var date = DateTime.Today.AddDays(1);
        await PoliciesTestData.AddGuestPassAsync(db, date, "one@example.com", GuestDayPassStatus.Pending);
        await PoliciesTestData.AddGuestPassAsync(db, date, "two@example.com", GuestDayPassStatus.Cancelled);

        var blocked = await FacilityService.CheckGuestVisitAsync(db, "three@example.com", date);

        Assert.IsFalse(blocked.Allowed);
        Assert.AreEqual("No more guest passes are available for that date.", blocked.Reason);

        await using var clean = NewContext();
        await clean.GuestDayPasses.Where(p => p.PassStatus == GuestDayPassStatus.Pending).ExecuteDeleteAsync();
        var allowed = await FacilityService.CheckGuestVisitAsync(clean, "three@example.com", date);
        Assert.IsTrue(allowed.Allowed, allowed.Reason);
    }

    [TestMethod]
    public async Task CheckGuestVisit_MonthlyEmailLimitIsCaseAndWhitespaceInsensitve()
    {
        await using var db = NewContext();
        await PoliciesTestData.SetRulesAsync(db,
            (SettingCatalog.GuestMaxPerEmailPerMonth, "1"),
            (SettingCatalog.GuestMaxPerDay, "50"),
            (SettingCatalog.EnforceHours, "false"));
        var date = DateTime.Today.AddDays(1);
        await PoliciesTestData.AddGuestPassAsync(db, date, "Guest@Example.com", GuestDayPassStatus.Active);

        var result = await FacilityService.CheckGuestVisitAsync(db, "  guest@example.COM  ", date);

        Assert.IsFalse(result.Allowed);
        Assert.AreEqual("This email has reached the limit of 1 guest visits for the month.", result.Reason);
    }

    [TestMethod]
    public async Task CheckGuestVisit_OpenFutureDateHasNoBlockingLimit()
    {
        await using var db = NewContext();
        await PoliciesTestData.SetRulesAsync(db, (SettingCatalog.EnforceHours, "false"));

        var result = await FacilityService.CheckGuestVisitAsync(db, " new.guest@example.com ", DateTime.Today.AddDays(1));

        Assert.IsTrue(result.Allowed, result.Reason);
        Assert.IsNull(result.Reason);
    }

    [TestMethod]
    public async Task CheckGuestVisit_ClosedFacilityDayBlocksTheGuest()
    {
        await using var db = NewContext();
        var monday = PoliciesTestData.NextWeekday(DayOfWeek.Monday);
        await PoliciesTestData.AddClosureAsync(db, monday, null, "Deep clean");

        var result = await FacilityService.CheckGuestVisitAsync(db, "guest@example.com", monday);

        Assert.IsFalse(result.Allowed);
        StringAssert.Contains(result.Reason, "Deep clean");
    }
}
