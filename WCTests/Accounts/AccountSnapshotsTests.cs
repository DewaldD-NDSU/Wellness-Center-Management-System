using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Accounts;

[TestClass]
public sealed class AccountSnapshotsTests : DbTestBase
{
    [TestMethod]
    public async Task GetAsync_ReturnsNullForMissingAccountsAndCachesExistingSnapshotsUntilInvalidated()
    {
        await using var db = NewContext();
        var manager = await AccountsTestData.AddManagerAsync(db);
        AccountSnapshots.Invalidate(manager.UserId);
        try
        {
            Assert.IsNull(await AccountSnapshots.GetAsync(Factory, int.MaxValue));

            var first = await AccountSnapshots.GetAsync(Factory, manager.UserId);
            Assert.IsNotNull(first);
            Assert.IsTrue(first.Active);
            Assert.AreEqual(manager.UserId.ToString(), first.Fresh.FindFirstValue(ClaimTypes.NameIdentifier));
            Assert.AreEqual(AuthHelper.Fingerprint(first.Fresh), first.Fingerprint);

            await using (var update = NewContext())
            {
                var staff = await update.Staff.SingleAsync(s => s.UserId == manager.UserId);
                staff.Role = "Front Desk Associate";
                staff.Status = StaffStatus.Inactive;
                await update.SaveChangesAsync();
            }

            var cached = await AccountSnapshots.GetAsync(Factory, manager.UserId);
            Assert.AreSame(first, cached);
            Assert.IsTrue(cached!.Active);

            AccountSnapshots.Invalidate(manager.UserId);
            var refreshed = await AccountSnapshots.GetAsync(Factory, manager.UserId);
            Assert.IsNotNull(refreshed);
            Assert.IsFalse(refreshed.Active);
            Assert.AreNotEqual(first.Fingerprint, refreshed.Fingerprint);
            Assert.IsTrue(RoleCatalog.Has(refreshed.Fresh, Permissions.ProcessCheckIn));
        }
        finally
        {
            AccountSnapshots.Invalidate(manager.UserId);
        }
    }

    [TestMethod]
    public async Task GetAsync_RemovesCachedSnapshotWhenAccountIsDeleted()
    {
        await using var db = NewContext();
        var member = await AccountsTestData.AddMemberAsync(db);
        AccountSnapshots.Invalidate(member.UserId);
        try
        {
            Assert.IsNotNull(await AccountSnapshots.GetAsync(Factory, member.UserId));

            await using (var update = NewContext())
            {
                var row = await update.Members.SingleAsync(m => m.UserId == member.UserId);
                update.Members.Remove(row);
                await update.SaveChangesAsync();
            }

            AccountSnapshots.Invalidate(member.UserId);
            Assert.IsNull(await AccountSnapshots.GetAsync(Factory, member.UserId));
        }
        finally
        {
            AccountSnapshots.Invalidate(member.UserId);
        }
    }
}
