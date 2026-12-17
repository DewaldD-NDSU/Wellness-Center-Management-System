using System.Security.Claims;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;

namespace WCTests.Accounts;

[TestClass]
public sealed class AuthHelperTests
{
    private static Staff StaffWithRole(string role, StaffStatus status = StaffStatus.Active) =>
        new() { UserId = 7, Name = "Sam Staff", Email = "sam@x.test", Role = role, Status = status, UserType = "Staff" };

    private static IEnumerable<string> Roles(ClaimsPrincipal principal) =>
        principal.Claims.Where(c => c.Type == ClaimTypes.Role).Select(c => c.Value);

    // ---- IsActive ------------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(MemberMembershipStatus.Active, true)]
    [DataRow(MemberMembershipStatus.Holding, true)]
    [DataRow(MemberMembershipStatus.Inactive, false)]
    public void IsActive_Member_OnlyInactiveIsBlocked(MemberMembershipStatus status, bool expected)
    {
        Assert.AreEqual(expected, AuthHelper.IsActive(new Member { MembershipStatus = status }));
    }

    [TestMethod]
    [DataRow(HouseholdAccountStatus.Active, true)]
    [DataRow(HouseholdAccountStatus.Suspended, true)]
    [DataRow(HouseholdAccountStatus.Inactive, false)]
    public void IsActive_HouseholdAccount_OnlyInactiveIsBlocked(HouseholdAccountStatus status, bool expected)
    {
        Assert.AreEqual(expected, AuthHelper.IsActive(new HouseholdAccount { AccountStatus = status }));
    }

    [TestMethod]
    [DataRow(StaffStatus.Active, true)]
    [DataRow(StaffStatus.OnLeave, true)]
    [DataRow(StaffStatus.Inactive, false)]
    public void IsActive_Staff_OnlyInactiveIsBlocked(StaffStatus status, bool expected)
    {
        Assert.AreEqual(expected, AuthHelper.IsActive(StaffWithRole("Manager", status)));
    }

    [TestMethod]
    public void IsActive_PlainUser_IsActive()
    {
        Assert.IsTrue(AuthHelper.IsActive(new User()));
    }

    // ---- CreatePrincipal -----------------------------------------------------------------------------------

    [TestMethod]
    public void CreatePrincipal_Member_HasIdentityClaimsAndMemberRoleOnly()
    {
        var member = new Member { UserId = 12, Name = "Mia Member", Email = "mia@x.test", UserType = "Member" };

        var principal = AuthHelper.CreatePrincipal(member);

        Assert.IsTrue(principal.Identity!.IsAuthenticated);
        Assert.AreEqual("Cookies", principal.Identity.AuthenticationType);
        Assert.AreEqual("12", principal.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.AreEqual("Mia Member", principal.FindFirstValue(ClaimTypes.Name));
        Assert.AreEqual("mia@x.test", principal.FindFirstValue(ClaimTypes.Email));
        CollectionAssert.AreEqual(new[] { "Member" }, Roles(principal).ToArray());
        Assert.IsNull(principal.FindFirst(AuthHelper.StaffRoleClaim));
        Assert.IsFalse(principal.HasClaim(c => c.Type == Permissions.ClaimType));
    }

    [TestMethod]
    public void CreatePrincipal_NullUserType_FallsBackToUserRole()
    {
        var principal = AuthHelper.CreatePrincipal(new User { UserId = 1, Name = "No Type", Email = "n@x.test", UserType = null });

        CollectionAssert.AreEqual(new[] { "User" }, Roles(principal).ToArray());
    }

    [TestMethod]
    public void CreatePrincipal_HouseholdAccount_UsesItsUserTypeAsRole()
    {
        var account = new HouseholdAccount { UserId = 3, Name = "The Lees", Email = "lee@x.test", UserType = "HouseholdAccount" };

        CollectionAssert.AreEqual(new[] { "HouseholdAccount" }, Roles(AuthHelper.CreatePrincipal(account)).ToArray());
    }

    [TestMethod]
    public void CreatePrincipal_FrontDesk_IsStaffWithoutManagerRole()
    {
        var principal = AuthHelper.CreatePrincipal(StaffWithRole("Front Desk Associate"));

        CollectionAssert.AreEqual(new[] { "Staff" }, Roles(principal).ToArray());
        Assert.AreEqual("Front Desk Associate", principal.FindFirstValue(AuthHelper.StaffRoleClaim));
        Assert.IsTrue(RoleCatalog.Has(principal, Permissions.ProcessCheckIn));
        Assert.IsFalse(RoleCatalog.Has(principal, Permissions.ManageUsers));
    }

    [TestMethod]
    public void CreatePrincipal_Manager_GetsManagerRoleButNotAdmin()
    {
        var principal = AuthHelper.CreatePrincipal(StaffWithRole(RoleCatalog.Manager));

        CollectionAssert.AreEqual(new[] { "Staff", "Manager" }, Roles(principal).ToArray());
        Assert.IsTrue(principal.IsInRole("Manager"));
        Assert.IsFalse(principal.IsInRole("Admin"));
        Assert.IsTrue(RoleCatalog.Has(principal, Permissions.ViewReports));
        Assert.IsFalse(RoleCatalog.Has(principal, Permissions.ViewAuditLog));
    }

    [TestMethod]
    public void CreatePrincipal_Administrator_GetsManagerAndAdminRolesAndEveryPermission()
    {
        var principal = AuthHelper.CreatePrincipal(StaffWithRole(RoleCatalog.Administrator));

        CollectionAssert.AreEqual(new[] { "Staff", "Manager", "Admin" }, Roles(principal).ToArray());
        var granted = principal.Claims.Where(c => c.Type == Permissions.ClaimType).Select(c => c.Value).ToList();
        CollectionAssert.AreEquivalent(Permissions.All.Select(p => p.Key).ToList(), granted);
    }

    [TestMethod]
    public void CreatePrincipal_ManagerRoleNameIsMatchedIgnoringCaseAndSpaces()
    {
        var principal = AuthHelper.CreatePrincipal(StaffWithRole(" manager "));

        Assert.IsTrue(principal.IsInRole("Manager"));
    }

    [TestMethod]
    public void CreatePrincipal_StaffRoleMissingFromTheCatalog_OnlyGetsTheEverybodyPermission()
    {
        var principal = AuthHelper.CreatePrincipal(StaffWithRole("Janitor"));

        var granted = principal.Claims.Where(c => c.Type == Permissions.ClaimType).Select(c => c.Value).ToArray();
        CollectionAssert.AreEqual(new[] { Permissions.ReportMaintenance }, granted);
        Assert.IsFalse(principal.IsInRole("Manager"));
    }

    // ---- Fingerprint ---------------------------------------------------------------------------------------

    [TestMethod]
    public void Fingerprint_SamePerson_GivesTheSameValueEveryTime()
    {
        var staff = StaffWithRole(RoleCatalog.Manager);

        Assert.AreEqual(AuthHelper.Fingerprint(AuthHelper.CreatePrincipal(staff)), AuthHelper.Fingerprint(AuthHelper.CreatePrincipal(staff)));
    }

    [TestMethod]
    public void Fingerprint_IgnoresNameAndEmail()
    {
        var before = StaffWithRole(RoleCatalog.Manager);
        var after = StaffWithRole(RoleCatalog.Manager);
        after.Name = "Renamed Person";
        after.Email = "renamed@x.test";

        Assert.AreEqual(AuthHelper.Fingerprint(AuthHelper.CreatePrincipal(before)), AuthHelper.Fingerprint(AuthHelper.CreatePrincipal(after)));
    }

    [TestMethod]
    public void Fingerprint_RoleChange_ChangesTheValue()
    {
        var manager = AuthHelper.Fingerprint(AuthHelper.CreatePrincipal(StaffWithRole(RoleCatalog.Manager)));
        var desk = AuthHelper.Fingerprint(AuthHelper.CreatePrincipal(StaffWithRole("Front Desk Associate")));

        Assert.AreNotEqual(manager, desk);
    }

    [TestMethod]
    public void Fingerprint_DifferentUserId_ChangesTheValue()
    {
        var a = StaffWithRole(RoleCatalog.Manager);
        var b = StaffWithRole(RoleCatalog.Manager);
        b.UserId = 8;

        Assert.AreNotEqual(AuthHelper.Fingerprint(AuthHelper.CreatePrincipal(a)), AuthHelper.Fingerprint(AuthHelper.CreatePrincipal(b)));
    }

    [TestMethod]
    public void Fingerprint_DoesNotDependOnClaimOrder()
    {
        var one = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "1"), new Claim(ClaimTypes.Role, "Staff"), new Claim(AuthHelper.StaffRoleClaim, "Manager")
        }));
        var two = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(AuthHelper.StaffRoleClaim, "Manager"), new Claim(ClaimTypes.Role, "Staff"), new Claim(ClaimTypes.NameIdentifier, "1")
        }));

        Assert.AreEqual(AuthHelper.Fingerprint(one), AuthHelper.Fingerprint(two));
    }

    [TestMethod]
    public void Fingerprint_PrincipalWithoutTrackedClaims_IsEmpty()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "Just a name") }));

        Assert.AreEqual(string.Empty, AuthHelper.Fingerprint(principal));
    }

    [TestMethod]
    public void Fingerprint_ListsTypeAndValueOfEachTrackedClaim()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "5"), new Claim(Permissions.ClaimType, "ViewReports") }));

        var fingerprint = AuthHelper.Fingerprint(principal);

        StringAssert.Contains(fingerprint, ClaimTypes.NameIdentifier + "=5");
        StringAssert.Contains(fingerprint, "permission=ViewReports");
        StringAssert.Contains(fingerprint, "|");
    }

    // ---- IsLocalUrl ----------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow("/", true)]
    [DataRow("/home", true)]
    [DataRow("/members/5?tab=billing", true)]
    [DataRow("/a/b", true)]
    [DataRow(null, false)]
    [DataRow("", false)]
    [DataRow("//evil.example", false)]
    [DataRow("/\\evil.example", false)]
    [DataRow("https://evil.example", false)]
    [DataRow("home", false)]
    [DataRow("\\home", false)]
    public void IsLocalUrl_OnlyAllowsPathsInsideTheSite(string? url, bool expected)
    {
        Assert.AreEqual(expected, AuthHelper.IsLocalUrl(url));
    }
}
