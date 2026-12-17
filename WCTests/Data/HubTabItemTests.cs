using System.Security.Claims;
using Wellness_Center_Management_System.Components;
using Wellness_Center_Management_System.Services;

namespace WCTests.Data;

// A hub tab shows for a signed-in person who holds any of its permissions and is in one of its roles.
[TestClass]
public sealed class HubTabItemTests
{
    private static ClaimsPrincipal SignedIn(string[]? permissions = null, string[]? roles = null)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, "Test Person") };
        claims.AddRange((permissions ?? []).Select(p => new Claim(Permissions.ClaimType, p)));
        claims.AddRange((roles ?? []).Select(r => new Claim(ClaimTypes.Role, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static ClaimsPrincipal Anonymous() => new(new ClaimsIdentity());

    [TestMethod]
    public void Record_KeepsItsValues_AndHasNoRestrictionsByDefault()
    {
        var tab = new HubTabItem("/billing", "Billing");

        Assert.AreEqual("/billing", tab.Href);
        Assert.AreEqual("Billing", tab.Label);
        Assert.IsNull(tab.AnyPermission);
        Assert.IsNull(tab.Roles);
        Assert.AreEqual(new HubTabItem("/billing", "Billing"), tab);
    }

    [TestMethod]
    public void IsAllowed_Anonymous_IsAlwaysFalse()
    {
        Assert.IsFalse(new HubTabItem("/a", "A").IsAllowed(Anonymous()));
        Assert.IsFalse(new HubTabItem("/a", "A", ["p"], "Manager").IsAllowed(Anonymous()));
    }

    [TestMethod]
    public void IsAllowed_NoIdentityAtAll_IsFalse()
    {
        Assert.IsFalse(new HubTabItem("/a", "A").IsAllowed(new ClaimsPrincipal()));
    }

    [TestMethod]
    public void IsAllowed_SignedInWithNoRestrictions_IsTrue()
    {
        Assert.IsTrue(new HubTabItem("/a", "A").IsAllowed(SignedIn()));
    }

    [TestMethod]
    public void IsAllowed_EmptyPermissionListAndBlankRoles_CountAsNoRestrictionExceptSeparatorOnlyRoles()
    {
        Assert.IsTrue(new HubTabItem("/a", "A", [], "").IsAllowed(SignedIn()));
        Assert.IsTrue(new HubTabItem("/a", "A", [], "   ").IsAllowed(SignedIn()));
        Assert.IsFalse(new HubTabItem("/a", "A", null, " , ,").IsAllowed(SignedIn()));
    }

    [TestMethod]
    public void IsAllowed_AnyOneOfTheListedPermissionsIsEnough()
    {
        var tab = new HubTabItem("/a", "A", ["billing.view", "billing.edit"]);

        Assert.IsTrue(tab.IsAllowed(SignedIn(["billing.edit"])));
        Assert.IsTrue(tab.IsAllowed(SignedIn(["billing.view", "other"])));
    }

    [TestMethod]
    public void IsAllowed_MissingEveryListedPermission_IsFalse()
    {
        var tab = new HubTabItem("/a", "A", ["billing.view"]);

        Assert.IsFalse(tab.IsAllowed(SignedIn(["other"])));
        Assert.IsFalse(tab.IsAllowed(SignedIn()));
    }

    [TestMethod]
    public void IsAllowed_PermissionCheckIsExactValueOfThePermissionClaim()
    {
        var tab = new HubTabItem("/a", "A", ["billing.view"]);
        var wrongClaimType = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("scope", "billing.view") }, "TestAuth"));

        Assert.IsFalse(tab.IsAllowed(wrongClaimType));
        Assert.IsFalse(tab.IsAllowed(SignedIn(["Billing.View"])));
    }

    [TestMethod]
    public void IsAllowed_RoleList_AnyListedRoleIsEnough()
    {
        var tab = new HubTabItem("/a", "A", null, "Manager,Administrator");

        Assert.IsTrue(tab.IsAllowed(SignedIn(roles: ["Administrator"])));
        Assert.IsTrue(tab.IsAllowed(SignedIn(roles: ["Manager"])));
        Assert.IsFalse(tab.IsAllowed(SignedIn(roles: ["Member"])));
        Assert.IsFalse(tab.IsAllowed(SignedIn()));
    }

    [TestMethod]
    public void IsAllowed_RoleList_IgnoresSpacesAndEmptyEntries()
    {
        var tab = new HubTabItem("/a", "A", null, " Manager , ,Administrator ,");

        Assert.IsTrue(tab.IsAllowed(SignedIn(roles: ["Manager"])));
        Assert.IsTrue(tab.IsAllowed(SignedIn(roles: ["Administrator"])));
        Assert.IsFalse(tab.IsAllowed(SignedIn(roles: [""])));
    }

    [TestMethod]
    public void IsAllowed_BothListsMustPass()
    {
        var tab = new HubTabItem("/a", "A", ["billing.view"], "Manager");

        Assert.IsTrue(tab.IsAllowed(SignedIn(["billing.view"], ["Manager"])));
        Assert.IsFalse(tab.IsAllowed(SignedIn(["billing.view"], ["Member"])));
        Assert.IsFalse(tab.IsAllowed(SignedIn(["other"], ["Manager"])));
        Assert.IsFalse(tab.IsAllowed(SignedIn()));
    }
}
