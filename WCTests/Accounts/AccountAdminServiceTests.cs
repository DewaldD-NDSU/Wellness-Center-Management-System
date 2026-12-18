using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Accounts;

[TestClass]
public sealed class AccountAdminServiceTests : DbTestBase
{
    private const string Reason = "Requested by the owner";
    private const string NotAdmin = "Only an administrator can do that.";

    private async Task<List<AuditLog>> AuditRowsAsync(string action)
    {
        await using var db = NewContext();
        return await db.AuditLogs.AsNoTracking().Where(a => a.Action == action).OrderBy(a => a.AuditId).ToListAsync();
    }

    // ---- Mask ----------------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(null, "")]
    [DataRow("", "")]
    [DataRow("1", "•")]
    [DataRow("1234", "••••")]
    [DataRow("12345", "•2345")]
    [DataRow("5555550101", "••••••0101")]
    public void Mask_HidesAllButTheLastFourCharacters(string? value, string expected)
    {
        Assert.AreEqual(expected, AccountAdminService.Mask(value));
    }

    [TestMethod]
    public void Mask_CustomKeepCount_ShowsThatManyCharacters()
    {
        Assert.AreEqual("•••••••89", AccountAdminService.Mask("123456789", 2));
        Assert.AreEqual("•••", AccountAdminService.Mask("abc", 3));
        Assert.AreEqual("•••••••••", AccountAdminService.Mask("123456789", 9));
        Assert.AreEqual("•23456789", AccountAdminService.Mask("123456789", 8));
    }

    // ---- CanManageAsync ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task CanManage_OnlyAdministratorsQualify()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var manager = await AccountsTestData.AddManagerAsync(db);
        var member = await AccountsTestData.AddMemberAsync(db);

        Assert.IsTrue(await AccountAdminService.CanManageAsync(db, admin.UserId));
        Assert.IsFalse(await AccountAdminService.CanManageAsync(db, manager.UserId));
        Assert.IsFalse(await AccountAdminService.CanManageAsync(db, member.UserId));
        Assert.IsFalse(await AccountAdminService.CanManageAsync(db, 999999));
    }

    // ---- Administrator-only guard on every action ----------------------------------------------------------

    [TestMethod]
    public async Task EveryAction_ByANonAdministrator_IsRefusedAndTheAttemptIsAudited()
    {
        await using var db = NewContext();
        var manager = await AccountsTestData.AddManagerAsync(db);
        var target = await AccountsTestData.AddStaffAsync(db, "Front Desk Associate");

        var results = new[]
        {
            await AccountAdminService.ChangeRoleAsync(db, manager.UserId, target.UserId, RoleCatalog.Manager, Reason),
            await AccountAdminService.SetStatusAsync(db, manager.UserId, target.UserId, "Inactive", Reason),
            await AccountAdminService.CreateStaffAsync(db, AccountsTestData.Hasher, manager.UserId, "New Person", "new@x.test", RoleCatalog.Manager),
            await AccountAdminService.ResetPasswordAsync(db, AccountsTestData.Hasher, manager.UserId, target.UserId, Reason)
        };

        foreach (var result in results)
        {
            Assert.IsFalse(result.Success);
            Assert.AreEqual(NotAdmin, result.Message);
            Assert.IsNull(result.TemporaryPassword);
        }

        var denied = await AuditRowsAsync(AuditActions.AccessDenied);
        Assert.AreEqual(4, denied.Count);
        Assert.IsTrue(denied.All(a => !a.Succeeded && a.Severity == AuditSeverity.Warning && a.Category == AuditCategory.Security));
        StringAssert.Contains(denied[0].Summary, "change a staff role");
        StringAssert.Contains(denied[1].Summary, "change an account status");
        StringAssert.Contains(denied[2].Summary, "create a staff account");
        StringAssert.Contains(denied[3].Summary, "reset a password");

        await using var check = NewContext();
        Assert.AreEqual("Front Desk Associate", (await check.Staff.SingleAsync(s => s.UserId == target.UserId)).Role);
        Assert.AreEqual(StaffStatus.Active, (await check.Staff.SingleAsync(s => s.UserId == target.UserId)).Status);
        Assert.IsNull((await check.Staff.SingleAsync(s => s.UserId == target.UserId)).PasswordHash);
        Assert.AreEqual(0, await check.Users.CountAsync(u => u.Email == "new@x.test"));
    }

    // ---- GetAccountsAsync ----------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetAccounts_ListsEveryKindOfAccountWithItsStatusRoleAndMaskedDetails()
    {
        await using var db = NewContext();
        var member = await AccountsTestData.AddMemberAsync(db, "Bea Member", phone: "5555550101", accessCard: "ABCDEFGH", status: MemberMembershipStatus.Holding);
        var staff = await AccountsTestData.AddStaffAsync(db, "Personal Trainer", StaffStatus.OnLeave, "Cal Staff");
        var household = await AccountsTestData.AddHouseholdAccountAsync(db, HouseholdAccountStatus.Suspended, "Dee Household");
        var plain = await AccountsTestData.AddPlainUserAsync(db, "Eve Plain");

        var rows = await AccountAdminService.GetAccountsAsync(db, null, null);

        var byId = rows.ToDictionary(r => r.UserId);
        var memberRow = byId[member.UserId];
        Assert.AreEqual("Member", memberRow.Type);
        Assert.AreEqual("Holding", memberRow.Status);
        Assert.IsNull(memberRow.Role);
        Assert.AreEqual("••••••0101", memberRow.Phone);
        Assert.AreEqual("••••EFGH", memberRow.AccessCard);
        Assert.AreEqual(member.Email, memberRow.Email);

        var staffRow = byId[staff.UserId];
        Assert.AreEqual("Staff", staffRow.Type);
        Assert.AreEqual("Personal Trainer", staffRow.Role);
        Assert.AreEqual("OnLeave", staffRow.Status);
        Assert.AreEqual(string.Empty, staffRow.Phone);
        Assert.AreEqual(string.Empty, staffRow.AccessCard);

        Assert.AreEqual("HouseholdAccount", byId[household.UserId].Type);
        Assert.AreEqual("Suspended", byId[household.UserId].Status);

        Assert.AreEqual("User", byId[plain.UserId].Type);
        Assert.AreEqual("Active", byId[plain.UserId].Status);
    }

    [TestMethod]
    public async Task GetAccounts_AreSortedByName()
    {
        await using var db = NewContext();
        await AccountsTestData.AddStaffAsync(db, "Manager", name: "Zed");
        await AccountsTestData.AddStaffAsync(db, "Manager", name: "Abe");
        await AccountsTestData.AddStaffAsync(db, "Manager", name: "Moe");

        var rows = await AccountAdminService.GetAccountsAsync(db, null, null);

        CollectionAssert.AreEqual(new[] { "Abe", "Moe", "Zed" }, rows.Select(r => r.Name).ToArray());
    }

    [TestMethod]
    public async Task GetAccounts_TypeFilter_KeepsOnlyThatKind()
    {
        await using var db = NewContext();
        await AccountsTestData.AddMemberAsync(db, "Only Member");
        await AccountsTestData.AddStaffAsync(db, "Manager", name: "Only Staff");

        var staff = await AccountAdminService.GetAccountsAsync(db, null, "Staff");
        var members = await AccountAdminService.GetAccountsAsync(db, null, "Member");

        CollectionAssert.AreEqual(new[] { "Only Staff" }, staff.Select(r => r.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "Only Member" }, members.Select(r => r.Name).ToArray());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public async Task GetAccounts_BlankTypeAndSearch_AreIgnored(string blank)
    {
        await using var db = NewContext();
        await AccountsTestData.AddStaffAsync(db, "Manager", name: "One");
        await AccountsTestData.AddStaffAsync(db, "Manager", name: "Two");

        Assert.AreEqual(2, (await AccountAdminService.GetAccountsAsync(db, blank, blank)).Count);
    }

    [TestMethod]
    public async Task GetAccounts_Search_MatchesNameOrEmailAndTrimsTheTerm()
    {
        await using var db = NewContext();
        await AccountsTestData.AddStaffAsync(db, "Manager", name: "Alice Walker", email: "alice@x.test");
        await AccountsTestData.AddStaffAsync(db, "Manager", name: "Bob Smith", email: "walker.bob@x.test");
        await AccountsTestData.AddStaffAsync(db, "Manager", name: "Carl Jones", email: "carl@x.test");

        var byTerm = await AccountAdminService.GetAccountsAsync(db, "  walker ", null);
        var none = await AccountAdminService.GetAccountsAsync(db, "nobody-here", null);

        CollectionAssert.AreEqual(new[] { "Alice Walker", "Bob Smith" }, byTerm.Select(r => r.Name).ToArray());
        Assert.AreEqual(0, none.Count);
    }

    [TestMethod]
    public async Task GetAccounts_SearchAndTypeTogether_BothApply()
    {
        await using var db = NewContext();
        await AccountsTestData.AddStaffAsync(db, "Manager", name: "Sam Staff");
        await AccountsTestData.AddMemberAsync(db, "Sam Member");

        var rows = await AccountAdminService.GetAccountsAsync(db, "Sam", "Member");

        CollectionAssert.AreEqual(new[] { "Sam Member" }, rows.Select(r => r.Name).ToArray());
    }

    [TestMethod]
    public async Task GetAccounts_ReturnsAtMostThreeHundredRows()
    {
        await using (var seed = NewContext())
        {
            var staff = Enumerable.Range(0, 305).Select(i => new Staff
            {
                Name = $"Bulk {i:D3}", Email = $"bulk{i}@accounts.test", Role = "Manager", UserType = "Staff"
            });
            seed.Staff.AddRange(staff);
            await seed.SaveChangesAsync();
        }

        await using var db = NewContext();
        var rows = await AccountAdminService.GetAccountsAsync(db, null, null);

        Assert.AreEqual(300, rows.Count);
        Assert.AreEqual("Bulk 000", rows[0].Name);
    }

    // ---- ChangeRoleAsync -----------------------------------------------------------------------------------

    [TestMethod]
    [DataRow("")]
    [DataRow("    ")]
    [DataRow(" abcd ")]
    public async Task ChangeRole_ReasonUnderFiveCharacters_IsRefused(string reason)
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var target = await AccountsTestData.AddStaffAsync(db, "Front Desk Associate");

        var result = await AccountAdminService.ChangeRoleAsync(db, admin.UserId, target.UserId, RoleCatalog.Manager, reason);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "at least 5 characters");
    }

    [TestMethod]
    public async Task ChangeRole_UnknownRole_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var target = await AccountsTestData.AddStaffAsync(db, "Front Desk Associate");

        var result = await AccountAdminService.ChangeRoleAsync(db, admin.UserId, target.UserId, "Janitor", Reason);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Choose one of the listed roles.", result.Message);
    }

    [TestMethod]
    public async Task ChangeRole_TargetThatIsNotStaff_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var member = await AccountsTestData.AddMemberAsync(db);

        var onMember = await AccountAdminService.ChangeRoleAsync(db, admin.UserId, member.UserId, RoleCatalog.Manager, Reason);
        var onMissing = await AccountAdminService.ChangeRoleAsync(db, admin.UserId, 999999, RoleCatalog.Manager, Reason);

        Assert.AreEqual("Only staff accounts have roles.", onMember.Message);
        Assert.AreEqual("Only staff accounts have roles.", onMissing.Message);
        Assert.IsFalse(onMember.Success || onMissing.Success);
    }

    [TestMethod]
    [DataRow("Front Desk Associate")]
    [DataRow("  front desk associate ")]
    public async Task ChangeRole_SameRoleAlreadyHeld_IsRefused(string requested)
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var target = await AccountsTestData.AddStaffAsync(db, "Front Desk Associate");

        var result = await AccountAdminService.ChangeRoleAsync(db, admin.UserId, target.UserId, requested, Reason);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("They already have that role.", result.Message);
        Assert.AreEqual(0, (await AuditRowsAsync(AuditActions.RoleChanged)).Count);
    }

    [TestMethod]
    public async Task ChangeRole_AdministratorChangingTheirOwnRole_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.ChangeRoleAsync(db, admin.UserId, admin.UserId, RoleCatalog.Manager, Reason);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "own administrator role");
        await using var check = NewContext();
        Assert.AreEqual(RoleCatalog.Administrator, (await check.Staff.SingleAsync(s => s.UserId == admin.UserId)).Role);
    }

    [TestMethod]
    public async Task ChangeRole_RemovingTheOnlyActiveAdministrator_IsRefused()
    {
        await using var db = NewContext();
        var actingAdmin = await AccountsTestData.AddAdminAsync(db, StaffStatus.OnLeave);
        var onlyActive = await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.ChangeRoleAsync(db, actingAdmin.UserId, onlyActive.UserId, RoleCatalog.Manager, Reason);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "only active administrator");
        await using var check = NewContext();
        Assert.AreEqual(RoleCatalog.Administrator, (await check.Staff.SingleAsync(s => s.UserId == onlyActive.UserId)).Role);
    }

    [TestMethod]
    public async Task ChangeRole_PromotingStaff_SavesTheRoleAndAuditsWhatWasGained()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var target = await AccountsTestData.AddStaffAsync(db, "Front Desk Associate", name: "Fran Desk");

        var result = await AccountAdminService.ChangeRoleAsync(db, admin.UserId, target.UserId, "  manager ", "  Promoted after review  ");

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Fran Desk is now Manager. It takes effect on their next page load.", result.Message);
        Assert.IsNull(result.TemporaryPassword);
        await using var check = NewContext();
        Assert.AreEqual(RoleCatalog.Manager, (await check.Staff.SingleAsync(s => s.UserId == target.UserId)).Role);

        var audit = (await AuditRowsAsync(AuditActions.RoleChanged)).Single();
        Assert.AreEqual(AuditCategory.Permissions, audit.Category);
        Assert.AreEqual(AuditSeverity.Critical, audit.Severity);
        Assert.AreEqual("Staff", audit.TargetType);
        Assert.AreEqual(target.UserId.ToString(), audit.TargetId);
        Assert.AreEqual("Fran Desk's role changed from Front Desk Associate to Manager.", audit.Summary);
        StringAssert.Contains(audit.Details, "Reason: Promoted after review.");
        StringAssert.Contains(audit.Details, Permissions.ViewReports);
        StringAssert.Contains(audit.Details, "Lost: none.");
    }

    [TestMethod]
    public async Task ChangeRole_Demotion_ListsTheLostPermissionsAndGainsNone()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var target = await AccountsTestData.AddManagerAsync(db);

        var result = await AccountAdminService.ChangeRoleAsync(db, admin.UserId, target.UserId, "Front Desk Associate", Reason);

        Assert.IsTrue(result.Success);
        var details = (await AuditRowsAsync(AuditActions.RoleChanged)).Single().Details!;
        StringAssert.Contains(details, "Gained: none.");
        StringAssert.Contains(details, Permissions.ManageBilling);
    }

    [TestMethod]
    public async Task ChangeRole_DemotingAnAdministrator_IsAllowedWhenAnotherActiveAdministratorExists()
    {
        await using var db = NewContext();
        var actor = await AccountsTestData.AddAdminAsync(db);
        var other = await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.ChangeRoleAsync(db, actor.UserId, other.UserId, RoleCatalog.Manager, Reason);

        Assert.IsTrue(result.Success);
        var details = (await AuditRowsAsync(AuditActions.RoleChanged)).Single().Details!;
        StringAssert.Contains(details, Permissions.ManageUsers);
    }

    // ---- SetStatusAsync ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task SetStatus_ShortReason_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var member = await AccountsTestData.AddMemberAsync(db);

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, member.UserId, "Inactive", "no");

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "at least 5 characters");
    }

    [TestMethod]
    public async Task SetStatus_UnknownAccount_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, 999999, "Active", Reason);

        Assert.AreEqual("That account no longer exists.", result.Message);
    }

    [TestMethod]
    public async Task SetStatus_DeactivatingYourOwnAccount_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, admin.UserId, "Inactive", Reason);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("You can't deactivate your own account.", result.Message);
    }

    [TestMethod]
    public async Task SetStatus_PlainUser_HasNoStatus()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var plain = await AccountsTestData.AddPlainUserAsync(db);

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, plain.UserId, "Active", Reason);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("That kind of account has no status.", result.Message);
    }

    [TestMethod]
    [DataRow("Bogus")]
    [DataRow("7")]
    [DataRow("")]
    public async Task SetStatus_Staff_UnknownStatusText_IsRefused(string status)
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var target = await AccountsTestData.AddStaffAsync(db, "Front Desk Associate");

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, target.UserId, status, Reason);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Unknown status.", result.Message);
    }

    [TestMethod]
    [DataRow("Inactive", StaffStatus.Inactive, AuditSeverity.Warning)]
    [DataRow("OnLeave", StaffStatus.OnLeave, AuditSeverity.Info)]
    public async Task SetStatus_Staff_SavesTheNewStatusAndAuditsIt(string status, StaffStatus expected, AuditSeverity severity)
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var target = await AccountsTestData.AddStaffAsync(db, "Front Desk Associate", name: "Fran Desk");

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, target.UserId, status, "  Left the company  ");

        Assert.IsTrue(result.Success);
        Assert.AreEqual($"Fran Desk is now {status}.", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(expected, (await check.Staff.SingleAsync(s => s.UserId == target.UserId)).Status);

        var audit = (await AuditRowsAsync(AuditActions.StatusChanged)).Single();
        Assert.AreEqual(AuditCategory.Account, audit.Category);
        Assert.AreEqual(severity, audit.Severity);
        Assert.AreEqual("Staff", audit.TargetType);
        Assert.AreEqual(target.UserId.ToString(), audit.TargetId);
        Assert.AreEqual($"Fran Desk's account changed from Active to {status}.", audit.Summary);
        Assert.AreEqual("Reason: Left the company.", audit.Details);
    }

    [TestMethod]
    public async Task SetStatus_Staff_AlreadyInThatStatus_IsRefusedWithoutAChange()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var target = await AccountsTestData.AddStaffAsync(db, "Front Desk Associate");

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, target.UserId, "Active", Reason);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("The account is already Active.", result.Message);
        Assert.AreEqual(0, (await AuditRowsAsync(AuditActions.StatusChanged)).Count);
    }

    [TestMethod]
    [DataRow("Inactive")]
    [DataRow("OnLeave")]
    public async Task SetStatus_LastActiveAdministrator_CannotBeTakenOutOfService(string status)
    {
        await using var db = NewContext();
        var actingAdmin = await AccountsTestData.AddAdminAsync(db, StaffStatus.OnLeave);
        var onlyActive = await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.SetStatusAsync(db, actingAdmin.UserId, onlyActive.UserId, status, Reason);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "only active administrator");
        await using var check = NewContext();
        Assert.AreEqual(StaffStatus.Active, (await check.Staff.SingleAsync(s => s.UserId == onlyActive.UserId)).Status);
    }

    [TestMethod]
    public async Task SetStatus_AdministratorCanBeDeactivatedWhenAnotherActiveOneExists()
    {
        await using var db = NewContext();
        var actor = await AccountsTestData.AddAdminAsync(db);
        var other = await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.SetStatusAsync(db, actor.UserId, other.UserId, "Inactive", Reason);

        Assert.IsTrue(result.Success);
        await using var check = NewContext();
        Assert.AreEqual(StaffStatus.Inactive, (await check.Staff.SingleAsync(s => s.UserId == other.UserId)).Status);
    }

    [TestMethod]
    public async Task SetStatus_ReactivatingAnAdministrator_NeedsNoSpareAdministrator()
    {
        await using var db = NewContext();
        var actor = await AccountsTestData.AddAdminAsync(db, StaffStatus.OnLeave);
        var inactive = await AccountsTestData.AddAdminAsync(db, StaffStatus.Inactive);

        var result = await AccountAdminService.SetStatusAsync(db, actor.UserId, inactive.UserId, "Active", Reason);

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    [DataRow("Holding")]
    [DataRow("inactive")]
    [DataRow("Bogus")]
    public async Task SetStatus_Member_OnlyActiveOrInactiveAreAllowed(string status)
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var member = await AccountsTestData.AddMemberAsync(db);

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, member.UserId, status, Reason);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Active or Inactive");
    }

    [TestMethod]
    public async Task SetStatus_Member_CanBeDeactivatedAndReactivated()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var member = await AccountsTestData.AddMemberAsync(db, "Mia Member");

        var off = await AccountAdminService.SetStatusAsync(db, admin.UserId, member.UserId, "Inactive", Reason);
        await using (var check = NewContext())
        {
            Assert.IsTrue(off.Success);
            Assert.AreEqual(MemberMembershipStatus.Inactive, (await check.Members.SingleAsync(m => m.UserId == member.UserId)).MembershipStatus);
        }

        var on = await AccountAdminService.SetStatusAsync(db, admin.UserId, member.UserId, "Active", Reason);
        await using (var check = NewContext())
        {
            Assert.IsTrue(on.Success);
            Assert.AreEqual(MemberMembershipStatus.Active, (await check.Members.SingleAsync(m => m.UserId == member.UserId)).MembershipStatus);
        }

        var audits = await AuditRowsAsync(AuditActions.StatusChanged);
        Assert.AreEqual(2, audits.Count);
        Assert.AreEqual(AuditSeverity.Warning, audits[0].Severity);
        Assert.AreEqual(AuditSeverity.Info, audits[1].Severity);
        Assert.AreEqual("Member", audits[0].TargetType);
    }

    [TestMethod]
    public async Task SetStatus_Member_OnHoldCanBeSwitchedBackToActive()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var member = await AccountsTestData.AddMemberAsync(db, status: MemberMembershipStatus.Holding);

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, member.UserId, "Active", Reason);

        Assert.IsTrue(result.Success);
        StringAssert.Contains((await AuditRowsAsync(AuditActions.StatusChanged)).Single().Summary, "from Holding to Active");
    }

    [TestMethod]
    public async Task SetStatus_Member_AlreadyActive_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var member = await AccountsTestData.AddMemberAsync(db);

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, member.UserId, "Active", Reason);

        Assert.AreEqual("The account is already Active.", result.Message);
    }

    [TestMethod]
    [DataRow("Bogus")]
    [DataRow("9")]
    public async Task SetStatus_HouseholdAccount_UnknownStatus_IsRefused(string status)
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var account = await AccountsTestData.AddHouseholdAccountAsync(db);

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, account.UserId, status, Reason);

        Assert.AreEqual("Unknown status.", result.Message);
    }

    [TestMethod]
    [DataRow("Inactive", HouseholdAccountStatus.Inactive, AuditSeverity.Warning)]
    [DataRow("Suspended", HouseholdAccountStatus.Suspended, AuditSeverity.Info)]
    public async Task SetStatus_HouseholdAccount_SavesTheNewStatus(string status, HouseholdAccountStatus expected, AuditSeverity severity)
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var account = await AccountsTestData.AddHouseholdAccountAsync(db);

        var result = await AccountAdminService.SetStatusAsync(db, admin.UserId, account.UserId, status, Reason);

        Assert.IsTrue(result.Success);
        await using var check = NewContext();
        Assert.AreEqual(expected, (await check.HouseholdAccounts.SingleAsync(h => h.UserId == account.UserId)).AccountStatus);
        var audit = (await AuditRowsAsync(AuditActions.StatusChanged)).Single();
        Assert.AreEqual(severity, audit.Severity);
        Assert.AreEqual("HouseholdAccount", audit.TargetType);
    }

    [TestMethod]
    public async Task SetStatus_HouseholdAccount_SuspendedCanBeReactivated_AndSameStatusIsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var account = await AccountsTestData.AddHouseholdAccountAsync(db, HouseholdAccountStatus.Suspended);

        var same = await AccountAdminService.SetStatusAsync(db, admin.UserId, account.UserId, "Suspended", Reason);
        var back = await AccountAdminService.SetStatusAsync(db, admin.UserId, account.UserId, "Active", Reason);

        Assert.AreEqual("The account is already Suspended.", same.Message);
        Assert.IsTrue(back.Success);
    }

    // ---- CreateStaffAsync ----------------------------------------------------------------------------------

    [TestMethod]
    [DataRow("")]
    [DataRow(" A ")]
    public async Task CreateStaff_NameTooShort_IsRefused(string name)
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.CreateStaffAsync(db, AccountsTestData.Hasher, admin.UserId, name, "new@x.test", RoleCatalog.Manager);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Enter the person's name.", result.Message);
    }

    [TestMethod]
    public async Task CreateStaff_NameLongerThanOneHundred_IsRefused_ButExactlyOneHundredIsAccepted()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);

        var tooLong = await AccountAdminService.CreateStaffAsync(db, AccountsTestData.Hasher, admin.UserId, new string('n', 101), "a@x.test", RoleCatalog.Manager);
        var limit = await AccountAdminService.CreateStaffAsync(db, AccountsTestData.Hasher, admin.UserId, new string('n', 100), "b@x.test", RoleCatalog.Manager);

        Assert.IsFalse(tooLong.Success);
        Assert.IsTrue(limit.Success);
    }

    [TestMethod]
    [DataRow("not-an-email")]
    [DataRow("")]
    [DataRow("two@@x.test")]
    public async Task CreateStaff_InvalidEmail_IsRefused(string email)
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.CreateStaffAsync(db, AccountsTestData.Hasher, admin.UserId, "New Person", email, RoleCatalog.Manager);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Enter a valid email address.", result.Message);
    }

    [TestMethod]
    public async Task CreateStaff_EmailLongerThan254Characters_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var email = new string('a', 250) + "@x.co";

        var result = await AccountAdminService.CreateStaffAsync(db, AccountsTestData.Hasher, admin.UserId, "New Person", email, RoleCatalog.Manager);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Enter a valid email address.", result.Message);
    }

    [TestMethod]
    public async Task CreateStaff_UnknownRole_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.CreateStaffAsync(db, AccountsTestData.Hasher, admin.UserId, "New Person", "new@x.test", "Janitor");

        Assert.AreEqual("Choose one of the listed roles.", result.Message);
    }

    [TestMethod]
    public async Task CreateStaff_EmailAlreadyUsedByAnyAccount_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        await AccountsTestData.AddMemberAsync(db, email: "taken@x.test");

        var result = await AccountAdminService.CreateStaffAsync(db, AccountsTestData.Hasher, admin.UserId, "New Person", "taken@x.test", RoleCatalog.Manager);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("An account with that email already exists.", result.Message);
    }

    [TestMethod]
    public async Task CreateStaff_ValidRequest_CreatesAnActiveStaffAccountWithATemporaryPassword()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.CreateStaffAsync(
            db, AccountsTestData.Hasher, admin.UserId, "  Tess Trainer ", " tess@x.test ", "personal trainer");

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Account created for Tess Trainer.", result.Message);
        Assert.IsNotNull(result.TemporaryPassword);

        await using var check = NewContext();
        var staff = await check.Staff.SingleAsync(s => s.Email == "tess@x.test");
        Assert.AreEqual("Tess Trainer", staff.Name);
        Assert.AreEqual("Personal Trainer", staff.Role);
        Assert.AreEqual(StaffStatus.Active, staff.Status);
        Assert.AreEqual("Staff", staff.UserType);
        Assert.AreNotEqual(result.TemporaryPassword, staff.PasswordHash);
        Assert.AreEqual(PasswordVerificationResult.Success, AccountsTestData.Hasher.VerifyHashedPassword(staff, staff.PasswordHash!, result.TemporaryPassword!));

        var audit = (await AuditRowsAsync(AuditActions.AccountCreated)).Single();
        Assert.AreEqual(AuditCategory.Permissions, audit.Category);
        Assert.AreEqual(AuditSeverity.Warning, audit.Severity);
        Assert.AreEqual("Staff", audit.TargetType);
        Assert.AreEqual(staff.UserId.ToString(), audit.TargetId);
        Assert.AreEqual("tess@x.test", audit.Details);
        Assert.IsFalse(audit.Summary.Contains(result.TemporaryPassword!) || (audit.Details ?? "").Contains(result.TemporaryPassword!));
    }

    [TestMethod]
    public async Task CreateStaff_TemporaryPassword_HasTheDocumentedShapeAndIsNotReused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var passwords = new List<string>();

        for (var i = 0; i < 25; i++)
        {
            var result = await AccountAdminService.CreateStaffAsync(
                db, AccountsTestData.Hasher, admin.UserId, "Temp Person", $"temp{i}@x.test", RoleCatalog.Manager);
            Assert.IsTrue(result.Success);
            passwords.Add(result.TemporaryPassword!);
        }

        foreach (var password in passwords)
        {
            Assert.AreEqual(12, password.Length);
            Assert.IsTrue(char.IsLetter(password[0]), "starts with a letter");
            Assert.IsTrue(char.IsDigit(password[^1]), "ends with a digit");
            Assert.IsTrue(password.All(char.IsAsciiLetterOrDigit));
            Assert.IsFalse(password.IndexOfAny(new[] { '0', '1', 'O', 'l', 'I' }) >= 0, "no look-alike characters");
        }

        Assert.AreEqual(passwords.Count, passwords.Distinct().Count());
    }

    // ---- ResetPasswordAsync --------------------------------------------------------------------------------

    [TestMethod]
    public async Task ResetPassword_ShortReason_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var target = await AccountsTestData.AddStaffAsync(db, "Manager");

        var result = await AccountAdminService.ResetPasswordAsync(db, AccountsTestData.Hasher, admin.UserId, target.UserId, " ab ");

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "at least 5 characters");
    }

    [TestMethod]
    public async Task ResetPassword_OnYourOwnAccount_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.ResetPasswordAsync(db, AccountsTestData.Hasher, admin.UserId, admin.UserId, Reason);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Change Password");
    }

    [TestMethod]
    public async Task ResetPassword_UnknownAccount_IsRefused()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);

        var result = await AccountAdminService.ResetPasswordAsync(db, AccountsTestData.Hasher, admin.UserId, 999999, Reason);

        Assert.AreEqual("That account no longer exists.", result.Message);
    }

    [TestMethod]
    public async Task ResetPassword_SetsANewHashAndNeverLogsThePassword()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var member = await AccountsTestData.AddMemberAsync(db, "Mia Member");
        member.PasswordHash = AccountsTestData.Hasher.HashPassword(member, "OldPassword1");
        await db.SaveChangesAsync();
        var oldHash = member.PasswordHash;

        var result = await AccountAdminService.ResetPasswordAsync(db, AccountsTestData.Hasher, admin.UserId, member.UserId, "  Forgot it  ");

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Password reset for Mia Member.", result.Message);
        Assert.IsNotNull(result.TemporaryPassword);

        await using var check = NewContext();
        var saved = await check.Members.SingleAsync(m => m.UserId == member.UserId);
        Assert.AreNotEqual(oldHash, saved.PasswordHash);
        Assert.AreEqual(PasswordVerificationResult.Success, AccountsTestData.Hasher.VerifyHashedPassword(saved, saved.PasswordHash!, result.TemporaryPassword!));
        Assert.AreEqual(PasswordVerificationResult.Failed, AccountsTestData.Hasher.VerifyHashedPassword(saved, saved.PasswordHash!, "OldPassword1"));

        var audit = (await AuditRowsAsync(AuditActions.PasswordReset)).Single();
        Assert.AreEqual(AuditCategory.Security, audit.Category);
        Assert.AreEqual(AuditSeverity.Warning, audit.Severity);
        Assert.AreEqual("Member", audit.TargetType);
        Assert.AreEqual(member.UserId.ToString(), audit.TargetId);
        Assert.AreEqual("Reason: Forgot it.", audit.Details);

        await using var logs = NewContext();
        var everything = string.Join("\n", await logs.AuditLogs.Select(a => a.Summary + " " + a.Details).ToListAsync());
        Assert.IsFalse(everything.Contains(result.TemporaryPassword!));
        Assert.IsFalse(everything.Contains(saved.PasswordHash!));
    }
}
