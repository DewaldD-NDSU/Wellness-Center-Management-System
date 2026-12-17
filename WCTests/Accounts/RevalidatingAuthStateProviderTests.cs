using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Accounts;

[TestClass]
public sealed class RevalidatingAuthStateProviderTests : DbTestBase
{
    [TestMethod]
    public async Task ValidateAuthenticationState_AllowsAnonymousButRejectsSignedInUsersWithoutAnIdOrAccount()
    {
        var provider = new RevalidatingAuthStateProvider(NullLoggerFactory.Instance, Factory);
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());
        var noId = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "Missing ID") }, "test"));
        var missingAccount = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, int.MaxValue.ToString())
        }, "test"));

        Assert.IsTrue(await ValidateAsync(provider, anonymous));
        Assert.IsFalse(await ValidateAsync(provider, noId));
        Assert.IsFalse(await ValidateAsync(provider, missingAccount));
    }

    [TestMethod]
    public async Task ValidateAuthenticationState_RequiresTheAccountToRemainActiveAndItsFingerprintToMatch()
    {
        await using var db = NewContext();
        var manager = await AccountsTestData.AddManagerAsync(db);
        AccountSnapshots.Invalidate(manager.UserId);
        var provider = new RevalidatingAuthStateProvider(NullLoggerFactory.Instance, Factory);
        var signedIn = AuthHelper.CreatePrincipal(manager);
        try
        {
            Assert.IsTrue(await ValidateAsync(provider, signedIn));

            var staleRole = AuthHelper.CreatePrincipal(new Staff
            {
                UserId = manager.UserId,
                Name = manager.Name,
                Email = manager.Email,
                UserType = manager.UserType,
                Role = "Front Desk Associate"
            });
            Assert.IsFalse(await ValidateAsync(provider, staleRole));

            await using (var update = NewContext())
            {
                var staff = await update.Staff.FindAsync(manager.UserId);
                Assert.IsNotNull(staff);
                staff.Status = StaffStatus.Inactive;
                await update.SaveChangesAsync();
            }

            AccountSnapshots.Invalidate(manager.UserId);
            Assert.IsFalse(await ValidateAsync(provider, signedIn));
        }
        finally
        {
            AccountSnapshots.Invalidate(manager.UserId);
        }
    }

    private static Task<bool> ValidateAsync(RevalidatingAuthStateProvider provider, ClaimsPrincipal principal)
    {
        var method = typeof(RevalidatingAuthStateProvider).GetMethod(
            "ValidateAuthenticationStateAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(method);
        return (Task<bool>)method.Invoke(provider, new object[]
        {
            new AuthenticationState(principal),
            CancellationToken.None
        })!;
    }
}
