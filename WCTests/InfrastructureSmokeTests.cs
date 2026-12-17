using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests;

[TestClass]
public sealed class InfrastructureSmokeTests : DbTestBase
{
    [TestMethod]
    public async Task Database_IsCreatedAndEmptyForEveryTest()
    {
        await using var db = NewContext();
        Assert.AreEqual(0, await db.Users.CountAsync());
        db.MembershipPlans.Add(new MembershipPlan { PlanName = "Smoke", Price = 1m });
        await db.SaveChangesAsync();
        Assert.AreEqual(1, await db.MembershipPlans.CountAsync());
    }

    [TestMethod]
    public async Task Database_IsWipedBetweenTests()
    {
        await using var db = NewContext();
        Assert.AreEqual(0, await db.MembershipPlans.CountAsync());
        Assert.AreEqual(SettingCatalog.Find(SettingCatalog.GuestPrice)!.Default, FacilityRules.Current.Text(SettingCatalog.GuestPrice));
    }
}
