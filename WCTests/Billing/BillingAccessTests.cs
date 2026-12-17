using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Billing;

[TestClass]
public sealed class BillingAccessTests : DbTestBase
{
    // ---- IsManagerAsync ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task IsManager_ManagerAndAdministrator_AreManagers()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var admin = await BillingTestData.AddStaffAsync(db, RoleCatalog.Administrator);

        Assert.IsTrue(await BillingAccess.IsManagerAsync(db, manager.UserId));
        Assert.IsTrue(await BillingAccess.IsManagerAsync(db, admin.UserId));
    }

    [TestMethod]
    public async Task IsManager_FrontDeskTrainerMemberAndUnknownId_AreNotManagers()
    {
        await using var db = NewContext();
        var desk = await BillingTestData.AddFrontDeskAsync(db);
        var trainer = await BillingTestData.AddStaffAsync(db, "Personal Trainer");
        var member = await BillingTestData.AddMemberAsync(db);

        Assert.IsFalse(await BillingAccess.IsManagerAsync(db, desk.UserId));
        Assert.IsFalse(await BillingAccess.IsManagerAsync(db, trainer.UserId));
        Assert.IsFalse(await BillingAccess.IsManagerAsync(db, member.UserId));
        Assert.IsFalse(await BillingAccess.IsManagerAsync(db, 999999));
    }

    // ---- IsBillingStaffAsync -------------------------------------------------------------------------------

    [TestMethod]
    [DataRow("Administrator")]
    [DataRow("Manager")]
    [DataRow("Front Desk Associate")]
    [DataRow("Senior Front Desk Lead")]
    public async Task IsBillingStaff_AdministratorManagerAndFrontDeskRoles_Qualify(string role)
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddStaffAsync(db, role);

        Assert.IsTrue(await BillingAccess.IsBillingStaffAsync(db, staff.UserId));
    }

    [TestMethod]
    [DataRow("Personal Trainer")]
    [DataRow("Fitness Instructor")]
    [DataRow("Maintenance Technician")]
    public async Task IsBillingStaff_OtherStaffRoles_DoNotQualify(string role)
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddStaffAsync(db, role);

        Assert.IsFalse(await BillingAccess.IsBillingStaffAsync(db, staff.UserId));
    }

    [TestMethod]
    public async Task IsBillingStaff_InactiveStaff_DoNotQualifyButOnLeaveDo()
    {
        await using var db = NewContext();
        var inactive = await BillingTestData.AddStaffAsync(db, RoleCatalog.Manager, StaffStatus.Inactive);
        var onLeave = await BillingTestData.AddStaffAsync(db, RoleCatalog.Manager, StaffStatus.OnLeave);

        Assert.IsFalse(await BillingAccess.IsBillingStaffAsync(db, inactive.UserId));
        Assert.IsTrue(await BillingAccess.IsBillingStaffAsync(db, onLeave.UserId));
    }

    [TestMethod]
    public async Task IsBillingStaff_MemberAndUnknownId_DoNotQualify()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);

        Assert.IsFalse(await BillingAccess.IsBillingStaffAsync(db, member.UserId));
        Assert.IsFalse(await BillingAccess.IsBillingStaffAsync(db, 999999));
    }

    // ---- ResolveOwnerAsync ---------------------------------------------------------------------------------

    [TestMethod]
    public async Task ResolveOwner_Member_IsTheirOwnId()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);

        Assert.AreEqual(member.UserId, await BillingAccess.ResolveOwnerAsync(db, member.UserId));
    }

    [TestMethod]
    public async Task ResolveOwner_ActiveHouseholdAccount_IsThePrimaryGuardian()
    {
        await using var db = NewContext();
        var guardian = await BillingTestData.AddMemberAsync(db);
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        var account = await BillingTestData.AddHouseholdAccountAsync(db, household.HouseholdId, guardian.UserId);

        Assert.AreEqual(guardian.UserId, await BillingAccess.ResolveOwnerAsync(db, account.UserId));
    }

    [TestMethod]
    [DataRow(HouseholdAccountStatus.Inactive)]
    [DataRow(HouseholdAccountStatus.Suspended)]
    public async Task ResolveOwner_NonActiveHouseholdAccount_HasNoOwner(HouseholdAccountStatus status)
    {
        await using var db = NewContext();
        var guardian = await BillingTestData.AddMemberAsync(db);
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        var account = await BillingTestData.AddHouseholdAccountAsync(db, household.HouseholdId, guardian.UserId, status);

        Assert.IsNull(await BillingAccess.ResolveOwnerAsync(db, account.UserId));
    }

    [TestMethod]
    public async Task ResolveOwner_StaffAndUnknownId_HaveNoOwner()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddManagerAsync(db);

        Assert.IsNull(await BillingAccess.ResolveOwnerAsync(db, staff.UserId));
        Assert.IsNull(await BillingAccess.ResolveOwnerAsync(db, 999999));
    }

    // ---- CanViewAsync --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task CanView_OwnRecord_IsAllowed()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);

        Assert.IsTrue(await BillingAccess.CanViewAsync(db, member.UserId, member.UserId));
    }

    [TestMethod]
    public async Task CanView_AnotherMembersRecord_IsDenied()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var other = await BillingTestData.AddMemberAsync(db);

        Assert.IsFalse(await BillingAccess.CanViewAsync(db, member.UserId, other.UserId));
    }

    [TestMethod]
    public async Task CanView_HouseholdLoginSeesTheGuardiansRecords()
    {
        await using var db = NewContext();
        var guardian = await BillingTestData.AddMemberAsync(db);
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        var account = await BillingTestData.AddHouseholdAccountAsync(db, household.HouseholdId, guardian.UserId);

        Assert.IsTrue(await BillingAccess.CanViewAsync(db, account.UserId, guardian.UserId));
    }

    [TestMethod]
    public async Task CanView_BillingStaffSeeEveryoneAndOtherStaffSeeNobody()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var desk = await BillingTestData.AddFrontDeskAsync(db);
        var trainer = await BillingTestData.AddStaffAsync(db, "Personal Trainer");

        Assert.IsTrue(await BillingAccess.CanViewAsync(db, desk.UserId, member.UserId));
        Assert.IsFalse(await BillingAccess.CanViewAsync(db, trainer.UserId, member.UserId));
    }
}
