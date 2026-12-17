using System.Security.Claims;
using Wellness_Center_Management_System.Services;

namespace WCTests.Accounts;

[TestClass]
public sealed class PermissionsTests
{
    [TestMethod]
    public void Find_TrimsAndMatchesRolesWithoutCaseSensitivity()
    {
        Assert.AreSame(RoleCatalog.Find(RoleCatalog.Manager), RoleCatalog.Find(" manager "));
        Assert.AreEqual(RoleCatalog.Administrator, RoleCatalog.Find("aDmInIsTrAtOr")?.Name);
        Assert.IsNull(RoleCatalog.Find(null));
        Assert.IsNull(RoleCatalog.Find("Unknown Role"));
    }

    [TestMethod]
    public void ManagerLevel_RecognizesOnlyManagerAndAdministrator()
    {
        Assert.IsTrue(RoleCatalog.IsManagerLevel(" Manager "));
        Assert.IsTrue(RoleCatalog.IsManagerLevel("administrator"));
        Assert.IsFalse(RoleCatalog.IsManagerLevel("Front Desk Associate"));
        Assert.IsFalse(RoleCatalog.IsManagerLevel(null));
    }

    [TestMethod]
    public void PermissionsFor_UsesCatalogAndLeastPrivilegeForUnknownRoles()
    {
        CollectionAssert.Contains(RoleCatalog.PermissionsFor(RoleCatalog.Administrator).ToArray(), Permissions.ManageSettings);
        CollectionAssert.Contains(RoleCatalog.PermissionsFor(RoleCatalog.Manager).ToArray(), Permissions.ViewReports);
        CollectionAssert.DoesNotContain(RoleCatalog.PermissionsFor(RoleCatalog.Manager).ToArray(), Permissions.ManageUsers);
        CollectionAssert.Contains(RoleCatalog.PermissionsFor("Legacy employee").ToArray(), Permissions.ReportMaintenance);
        CollectionAssert.AreEqual(new[] { Permissions.ReportMaintenance }, RoleCatalog.PermissionsFor(null).ToArray());

        Assert.IsTrue(RoleCatalog.Has("Front Desk Associate", Permissions.ProcessPayments));
        Assert.IsFalse(RoleCatalog.Has("Front Desk Associate", Permissions.ManageBilling));
    }

    [TestMethod]
    public void HasPrincipal_RequiresAnExactPermissionClaim()
    {
        var allowed = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(Permissions.ClaimType, Permissions.ViewReports),
            new Claim("other", Permissions.ManageBilling)
        }, "test"));
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());

        Assert.IsTrue(RoleCatalog.Has(allowed, Permissions.ViewReports));
        Assert.IsFalse(RoleCatalog.Has(allowed, Permissions.ManageBilling));
        Assert.IsFalse(RoleCatalog.Has(anonymous, Permissions.ViewReports));
    }

    [TestMethod]
    public void Catalog_ContainsUniquePermissionsAndRoleDefinitions()
    {
        Assert.AreEqual(Permissions.All.Count, Permissions.All.Select(p => p.Key).Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(RoleCatalog.All.Count, RoleCatalog.All.Select(r => r.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.IsTrue(RoleCatalog.All.Single(r => r.IsAdministrator).IsManagerLevel);
        Assert.IsFalse(RoleCatalog.All.Single(r => r.Name == RoleCatalog.Manager).IsAdministrator);
        Assert.IsTrue(RoleCatalog.All.All(r => r.Permissions.All(p => Permissions.All.Any(known => known.Key == p))));
    }
}
