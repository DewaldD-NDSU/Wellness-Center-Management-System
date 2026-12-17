using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Data;

// The development sample data. Program.cs calls SeedData.Initialize(scope.ServiceProvider) after migrating, so the tests do the same
// against an empty test database: the first run builds everything, later runs only top up what is missing.
[TestClass]
public sealed class SeedDataTests : DbTestBase
{
    private async Task SeedAsync()
    {
        await using var db = NewContext();
        SeedData.Initialize(DataTestData.SeedProvider(db));
    }

    // Row counts of every table the seeding touches; two snapshots are equal when nothing was added or removed.
    private static async Task<Dictionary<string, int>> SnapshotAsync(WellnessCenterContext db) => new()
    {
        ["Users"] = await db.Users.CountAsync(),
        ["Households"] = await db.Households.CountAsync(),
        ["Plans"] = await db.MembershipPlans.CountAsync(),
        ["Services"] = await db.ServiceCatalogs.CountAsync(),
        ["Sessions"] = await db.ProgramSessions.IgnoreQueryFilters().CountAsync(),
        ["Reservations"] = await db.Reservations.CountAsync(),
        ["Attendance"] = await db.AttendanceLogs.CountAsync(),
        ["Schedules"] = await db.StaffSchedules.CountAsync(),
        ["Certifications"] = await db.StaffCertifications.CountAsync(),
        ["RoleRequirements"] = await db.RoleRequirements.CountAsync(),
        ["BillingRecords"] = await db.BillingRecords.CountAsync(),
        ["BillingSchedules"] = await db.BillingSchedules.CountAsync(),
        ["BillingAdjustments"] = await db.BillingAdjustments.CountAsync(),
        ["Requests"] = await db.MembershipRequests.CountAsync(),
        ["Documents"] = await db.PolicyDocuments.CountAsync(),
        ["Consents"] = await db.PolicyConsents.CountAsync(),
        ["Announcements"] = await db.Announcements.CountAsync(),
        ["Notifications"] = await db.Notifications.CountAsync(),
        ["Equipment"] = await db.EquipmentItems.CountAsync(),
        ["Tickets"] = await db.MaintenanceTickets.CountAsync(),
        ["MaintenanceEvents"] = await db.MaintenanceEvents.CountAsync(),
        ["Hours"] = await db.OperatingHours.CountAsync(),
        ["Amenities"] = await db.Amenities.CountAsync(),
        ["Closures"] = await db.FacilityClosures.CountAsync(),
        ["Passes"] = await db.GuestDayPasses.CountAsync(),
        ["CheckIns"] = await db.FacilityCheckIns.CountAsync(),
        ["Availability"] = await db.TrainerAvailabilities.CountAsync(),
        ["Appointments"] = await db.TrainerAppointments.CountAsync()
    };

    // ---- First run ----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesThePeople()
    {
        await SeedAsync();

        await using var db = NewContext();
        Assert.AreEqual(13, await db.Members.CountAsync());
        Assert.AreEqual(22, await db.Staff.CountAsync());
        Assert.AreEqual(2, await db.HouseholdAccounts.CountAsync());
        Assert.AreEqual(2, await db.Households.CountAsync());
        Assert.AreEqual(1, await db.Users.CountAsync(u => u.UserType == "User"));
        Assert.AreEqual(13 + 22 + 2 + 1, await db.Users.CountAsync());
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesPlansAndPrograms()
    {
        await SeedAsync();

        await using var db = NewContext();
        var plans = await db.MembershipPlans.OrderBy(p => p.TierLevel).ToListAsync();

        Assert.AreEqual(3, plans.Count);
        CollectionAssert.AreEqual(new[] { "Basic", "Standard", "Premium" }, plans.Select(p => p.PlanName).ToArray());
        CollectionAssert.AreEqual(new[] { 25m, 40m, 60m }, plans.Select(p => p.Price).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 3, 6 }, plans.Select(p => p.MinimumCommitmentMonths).ToArray());
        Assert.IsTrue(plans.All(p => p.ActiveStatus && p.BillingFrequency == PlanBillingFrequency.Monthly));
        Assert.IsTrue(plans[2].CheckEntitlement("Personal training discounts"));

        var services = await db.ServiceCatalogs.ToListAsync();
        Assert.AreEqual(10, services.Count);
        Assert.AreEqual(6, services.Count(s => s.AgeMin == ServiceCatalog.AdultAge));
        Assert.AreEqual(4, services.Count(s => s.IsYouthProgram));
        Assert.AreEqual(45m, services.Single(s => s.ServiceName == "Personal Training").Price);
        Assert.IsTrue(services.All(s => !string.IsNullOrEmpty(s.ProviderQualifications)));
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_SpreadsMembersAcrossEveryPlan()
    {
        await SeedAsync();

        await using var db = NewContext();
        var members = await db.Members.ToListAsync();

        Assert.IsTrue(members.All(m => m.MembershipPlanId != null));
        Assert.AreEqual(3, members.Select(m => m.MembershipPlanId).Distinct().Count());
        Assert.IsTrue(members.All(m => m.ContractStartDate != null));
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_LinksHouseholdsToTheirMembers()
    {
        await SeedAsync();

        await using var db = NewContext();
        var avery = await db.Members.SingleAsync(m => m.Email == "avery.johnson@example.com");
        var household = await db.Households.SingleAsync(h => h.PrimaryGuardianId == avery.UserId);
        var dependents = await db.Members.Where(m => m.LinkedHouseholdId == household.HouseholdId).OrderBy(m => m.Email).ToListAsync();
        var account = await db.HouseholdAccounts.SingleAsync(a => a.HouseholdId == household.HouseholdId);

        Assert.AreEqual(avery.LinkedHouseholdId, household.HouseholdId);
        Assert.AreEqual(3, dependents.Count);
        Assert.AreEqual(2, household.DependentMemberIds.Count);
        Assert.AreEqual(avery.UserId, account.PrimaryGuardianId);
        Assert.AreEqual(HouseholdAccountStatus.Active, account.AccountStatus);
        Assert.AreEqual("HouseholdAccount", account.UserType);
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_GivesEveryAccountTheSamePassword()
    {
        await SeedAsync();

        await using var db = NewContext();
        var users = await db.Users.ToListAsync();
        var hasher = new PasswordHasher<User>();

        Assert.IsTrue(users.All(u => !string.IsNullOrEmpty(u.PasswordHash)));
        Assert.AreEqual("Password123!", SeedData.SeedPassword);
        foreach (var email in new[] { "admin@example.com", "manager@example.com", "avery.johnson@example.com", "riley.morgan@example.com", "johnson.household@example.com" })
        {
            var user = users.Single(u => u.Email == email);
            Assert.AreEqual(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(user, user.PasswordHash!, SeedData.SeedPassword), email);
        }

        var admin = users.Single(u => u.Email == "admin@example.com");
        Assert.AreEqual(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(admin, admin.PasswordHash!, "wrong"));
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesAdministratorManagerAndRoster()
    {
        await SeedAsync();

        await using var db = NewContext();
        var staff = await db.Staff.ToListAsync();

        Assert.AreEqual(RoleCatalog.Administrator, staff.Single(s => s.Email == "admin@example.com").Role);
        Assert.AreEqual(1, staff.Count(s => s.Role == RoleCatalog.Administrator));
        var manager = staff.Single(s => s.Email == "manager@example.com");
        Assert.AreEqual(RoleCatalog.Manager, manager.Role);
        Assert.AreEqual("Staff", manager.UserType);
        Assert.AreEqual(3, staff.Count(s => s.Role == RoleCatalog.Manager));
        Assert.IsTrue(staff.Count(s => s.Role == "Youth Instructor") >= 3);
        Assert.IsTrue(staff.Count(s => s.Role == "Front Desk Associate") >= 3);
        Assert.AreEqual(StaffStatus.OnLeave, staff.Single(s => s.Email == "quinn.brooks@example.com").Status);
        Assert.IsTrue(staff.All(s => s.UserType == "Staff"));
        Assert.AreEqual(staff.Count, staff.Select(s => s.AccessCardId).Distinct().Count());
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_GivesTrainersProfilesAndHours()
    {
        await SeedAsync();

        await using var db = NewContext();
        var jamie = await db.Staff.SingleAsync(s => s.Email == "jamie.rivera@example.com");
        var riley = await db.Staff.SingleAsync(s => s.Email == "riley.chen@example.com");

        Assert.IsFalse(string.IsNullOrEmpty(jamie.Bio));
        Assert.IsFalse(string.IsNullOrEmpty(jamie.Specialties));
        Assert.IsTrue(riley.IsTrainer);
        Assert.IsTrue(await db.TrainerAvailabilities.AnyAsync(a => a.TrainerId == jamie.UserId));
        Assert.IsTrue(await db.TrainerAvailabilities.AnyAsync(a => a.TrainerId == riley.UserId));
        var windows = await db.TrainerAvailabilities.ToListAsync();
        Assert.IsFalse(windows.Any(a => a.StartTime.DayOfWeek == DayOfWeek.Sunday));
        Assert.IsTrue(windows.All(a => a.EndTime > a.StartTime));
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_FillsDatesOfBirthRelativeToToday()
    {
        await SeedAsync();

        await using var db = NewContext();
        var members = await db.Members.ToListAsync();
        var today = DateTime.Today;

        Assert.IsTrue(members.All(m => m.DateOfBirth > DateTime.MinValue));
        Assert.AreEqual(today.AddYears(-38).AddDays(-40), members.Single(m => m.Email == "avery.johnson@example.com").DateOfBirth);
        Assert.AreEqual(today.AddYears(-7).AddDays(-300), members.Single(m => m.Email == "gray.thompson@example.com").DateOfBirth);
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesSchedulingData()
    {
        await SeedAsync();

        await using var db = NewContext();

        Assert.IsTrue(await db.RoleRequirements.AnyAsync());
        Assert.IsTrue(await db.StaffSchedules.CountAsync() > 4);
        Assert.IsTrue(await db.StaffCertifications.AnyAsync(c => c.ExpiresOn < DateTime.Today));
        Assert.IsTrue(await db.StaffCertifications.AnyAsync(c => c.ExpiresOn > DateTime.Today));
        Assert.IsTrue(await db.ProgramSessions.CountAsync(s => s.StartTime > DateTime.Now) > 5);
        Assert.IsTrue(await db.ProgramSessions.CountAsync(s => s.StartTime < DateTime.Now) > 5);
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesReservationsAndAttendance()
    {
        await SeedAsync();

        await using var db = NewContext();

        Assert.IsTrue(await db.Reservations.AnyAsync());
        Assert.IsTrue(await db.AttendanceLogs.AnyAsync());
        Assert.IsTrue(await db.AttendanceLogs.AnyAsync(l => l.RecordedByStaffId != null));
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesYouthConsentsForDependents()
    {
        await SeedAsync();

        await using var db = NewContext();
        var dependentIds = await db.Members
            .Where(m => new[] { "blake.smith@example.com", "cameron.lee@example.com", "finley.wilson@example.com", "gray.thompson@example.com" }.Contains(m.Email))
            .Select(m => m.UserId)
            .ToListAsync();

        Assert.AreEqual(4, dependentIds.Count);
        foreach (var id in dependentIds)
        {
            Assert.AreEqual(1, await db.PolicyConsents.CountAsync(c => c.MemberId == id && c.DocumentType == "Youth Participation Consent"));
        }
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesBillingHistoryAndSchedules()
    {
        await SeedAsync();

        await using var db = NewContext();
        var records = await db.BillingRecords.ToListAsync();

        Assert.IsTrue(records.Count > 0);
        Assert.IsTrue(records.All(r => !string.IsNullOrEmpty(r.Description)));
        Assert.IsTrue(records.Where(r => r.PaymentStatus == BillingPaymentStatus.Paid).All(r => r.ReceiptUrl != null));
        Assert.IsTrue(records.Where(r => r.PaymentStatus == BillingPaymentStatus.Failed).All(r => r.FailureReason != null));
        Assert.IsTrue(records.Any(r => r.ChargeType == BillingChargeType.GuestPass));

        var schedules = await db.BillingSchedules.ToListAsync();
        Assert.IsTrue(schedules.Count > 0);
        Assert.IsTrue(schedules.All(s => !string.IsNullOrEmpty(s.PaymentToken)));
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesGuestPassesAndKeyFobs()
    {
        await SeedAsync();

        await using var db = NewContext();
        var avery = await db.Members.SingleAsync(m => m.Email == "avery.johnson@example.com");
        var passes = await db.GuestDayPasses.ToListAsync();

        Assert.AreEqual("SEED-FOB-001", avery.KeyFobId);
        Assert.AreEqual(13, await db.Members.CountAsync(m => m.KeyFobId != null && m.KeyFobId.StartsWith("SEED-FOB-")));
        Assert.AreEqual(3, passes.Count);
        Assert.IsTrue(passes.Any(p => p.PassCode == "GP-TAYL-2345" && p.PassStatus == GuestDayPassStatus.Active));
        Assert.IsTrue(await db.FacilityCheckIns.AnyAsync());
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesMembershipLifecycleRequests()
    {
        await SeedAsync();

        await using var db = NewContext();
        var requests = await db.MembershipRequests.ToListAsync();

        Assert.IsTrue(requests.Count > 0);
        Assert.IsTrue(requests.Select(r => r.Type).Distinct().Count() >= 2);
        Assert.IsTrue(requests.Any(r => r.IsOpen));
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesPoliciesAndConsents()
    {
        await SeedAsync();

        await using var db = NewContext();
        var documents = await db.PolicyDocuments.ToListAsync();

        Assert.AreEqual(6, documents.Count);
        Assert.IsTrue(documents.All(d => !string.IsNullOrEmpty(d.Body)));
        Assert.IsTrue(documents.Any(d => d.DocumentType == "Facility Waiver" && d.RequiredForParticipation && d.ValidMonths == 12));
        Assert.IsTrue(documents.Any(d => d.DocumentType == "Youth Participation Consent" && d.Audience == PolicyAudience.Dependents));
        Assert.IsTrue(await db.PolicyConsents.CountAsync() >= 13);
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesFacilitySettings()
    {
        await SeedAsync();

        await using var db = NewContext();
        var facilityHours = await db.OperatingHours.Where(h => h.AmenityId == null).ToListAsync();
        var pool = await db.Amenities.SingleAsync(a => a.Name == "Swimming Pool");

        Assert.AreEqual(7, facilityHours.Count);
        Assert.AreEqual(TimeSpan.FromHours(8), facilityHours.Single(h => h.Day == DayOfWeek.Saturday).OpensAt);
        Assert.AreEqual(TimeSpan.FromHours(20), facilityHours.Single(h => h.Day == DayOfWeek.Sunday).ClosesAt);
        Assert.AreEqual(7, await db.OperatingHours.CountAsync(h => h.AmenityId == pool.AmenityId));
        Assert.AreEqual(5, await db.Amenities.CountAsync());
        Assert.IsFalse(pool.UsesFacilityHours);
        Assert.AreEqual(2, await db.FacilityClosures.CountAsync());
    }

    [TestMethod]
    public async Task Initialize_EmptyDatabase_CreatesMaintenanceAndAnnouncement()
    {
        await SeedAsync();

        await using var db = NewContext();

        Assert.IsTrue(await db.EquipmentItems.AnyAsync());
        Assert.IsTrue(await db.MaintenanceTickets.AnyAsync());
        Assert.IsTrue(await db.MaintenanceEvents.AnyAsync());
        var announcement = await db.Announcements.SingleAsync();
        Assert.AreEqual("Welcome to notifications", announcement.Title);
        Assert.IsTrue(await db.Notifications.AnyAsync(n => n.AnnouncementId == announcement.AnnouncementId));
    }

    // ---- Later runs ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Initialize_SecondRun_AddsNothing()
    {
        await SeedAsync();
        Dictionary<string, int> before;
        await using (var db = NewContext())
        {
            before = await SnapshotAsync(db);
        }

        await SeedAsync();

        await using var after = NewContext();
        var second = await SnapshotAsync(after);
        foreach (var (table, count) in before)
        {
            Assert.AreEqual(count, second[table], table);
        }
    }

    [TestMethod]
    public async Task Initialize_SecondRun_DoesNotOverwriteEditsMadeInTheApp()
    {
        await SeedAsync();
        var custom = new DateTime(1980, 6, 15);
        await using (var db = NewContext())
        {
            var avery = await db.Members.SingleAsync(m => m.Email == "avery.johnson@example.com");
            avery.DateOfBirth = custom;
            var yoga = await db.ServiceCatalogs.SingleAsync(s => s.ServiceName == "Yoga");
            yoga.ProviderQualifications = "Custom Qualification";
            var jamie = await db.Staff.SingleAsync(s => s.Email == "jamie.rivera@example.com");
            jamie.Bio = "My own bio";
            await db.SaveChangesAsync();
        }

        await SeedAsync();

        await using var read = NewContext();
        Assert.AreEqual(custom, (await read.Members.SingleAsync(m => m.Email == "avery.johnson@example.com")).DateOfBirth);
        Assert.AreEqual("Custom Qualification", (await read.ServiceCatalogs.SingleAsync(s => s.ServiceName == "Yoga")).ProviderQualifications);
        Assert.AreEqual("My own bio", (await read.Staff.SingleAsync(s => s.Email == "jamie.rivera@example.com")).Bio);
    }

    [TestMethod]
    public async Task Initialize_SecondRun_RestoresAMissingManagerAndMissingDateOfBirth()
    {
        await SeedAsync();
        await using (var db = NewContext())
        {
            await db.Staff.Where(s => s.Email == "manager@example.com").ExecuteDeleteAsync();
            await db.Members.Where(m => m.Email == "avery.johnson@example.com").ExecuteUpdateAsync(s => s.SetProperty(m => m.DateOfBirth, DateTime.MinValue));
        }

        await SeedAsync();

        await using var read = NewContext();
        Assert.IsTrue(await read.Staff.AnyAsync(s => s.Email == "manager@example.com"));
        Assert.AreEqual(DateTime.Today.AddYears(-38).AddDays(-40), (await read.Members.SingleAsync(m => m.Email == "avery.johnson@example.com")).DateOfBirth);
    }

    [TestMethod]
    public async Task Initialize_SecondRun_AddsOnlyRosterPeopleThatAreMissing()
    {
        await SeedAsync();
        int before;
        await using (var db = NewContext())
        {
            var sam = await db.Staff.SingleAsync(s => s.Email == "sam.okafor@example.com");
            await db.StaffSchedules.Where(s => s.StaffId == sam.UserId).ExecuteDeleteAsync();
            await db.Staff.Where(s => s.UserId == sam.UserId).ExecuteDeleteAsync();
            before = await db.Staff.CountAsync();
        }

        await SeedAsync();

        await using var read = NewContext();
        var sam2 = await read.Staff.SingleAsync(s => s.Email == "sam.okafor@example.com");
        Assert.AreEqual(before + 1, await read.Staff.CountAsync());
        Assert.AreEqual(2, await read.StaffSchedules.CountAsync(s => s.StaffId == sam2.UserId));
        Assert.AreEqual("Front Desk Associate", sam2.Role);
        Assert.IsNotNull(sam2.PasswordHash);
    }

    [TestMethod]
    public async Task Initialize_SecondRun_TopsUpOnlyEmptyTables()
    {
        await SeedAsync();
        await using (var db = NewContext())
        {
            await db.FacilityClosures.ExecuteDeleteAsync();
            await db.Amenities.Where(a => a.Name != "Swimming Pool").ExecuteDeleteAsync();
        }

        await SeedAsync();

        await using var read = NewContext();
        // Amenities are only added when none exist, so a partial removal sticks; closures come back because the table was empty.
        Assert.AreEqual(1, await read.Amenities.CountAsync());
        Assert.AreEqual(2, await read.FacilityClosures.CountAsync());
    }

    [TestMethod]
    public async Task Initialize_DatabaseThatAlreadyHasUsers_OnlyTopsUpReferenceData()
    {
        await using (var db = NewContext())
        {
            await DataTestData.AddMemberAsync(db, email: "existing@data.test");
        }

        await SeedAsync();

        await using var read = NewContext();
        Assert.AreEqual(1, await read.Members.CountAsync());
        Assert.IsFalse(await read.Members.AnyAsync(m => m.Email == "avery.johnson@example.com"));
        Assert.IsTrue(await read.Staff.AnyAsync(s => s.Email == "manager@example.com"));
        Assert.IsTrue(await read.OperatingHours.AnyAsync());
        Assert.IsTrue(await read.PolicyDocuments.AnyAsync());
    }

    [TestMethod]
    public void Initialize_MissingOptionsRegistration_Throws()
    {
        var empty = new Microsoft.Extensions.DependencyInjection.ServiceCollection().BuildServiceProvider();

        Assert.ThrowsExactly<InvalidOperationException>(() => SeedData.Initialize(empty));
    }
}
