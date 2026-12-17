using System.Globalization;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Policies;

[TestClass]
public sealed class FacilityRulesTests : DbTestBase
{
    // ---- SettingCatalog ------------------------------------------------------------------------------------

    [TestMethod]
    public void SettingCatalog_KeysAreUniqueAndFitTheColumn()
    {
        var keys = SettingCatalog.All.Select(d => d.Key).ToList();

        Assert.AreEqual(keys.Count, keys.Distinct().Count());
        Assert.IsTrue(keys.All(k => k.Length <= 80));
    }

    [TestMethod]
    public void SettingCatalog_EveryDefaultIsValidForItsOwnType()
    {
        foreach (var d in SettingCatalog.All)
        {
            switch (d.Type)
            {
                case SettingType.Whole:
                    Assert.IsTrue(int.TryParse(d.Default, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole), d.Key);
                    Assert.IsTrue(whole >= d.Min && whole <= d.Max, d.Key);
                    break;
                case SettingType.Money:
                    Assert.IsTrue(decimal.TryParse(d.Default, NumberStyles.Number, CultureInfo.InvariantCulture, out var money), d.Key);
                    Assert.IsTrue(money >= d.Min && money <= d.Max, d.Key);
                    break;
                default:
                    Assert.IsTrue(bool.TryParse(d.Default, out _), d.Key);
                    break;
            }

            Assert.IsFalse(string.IsNullOrWhiteSpace(d.Label), d.Key);
            Assert.IsFalse(string.IsNullOrWhiteSpace(d.Group), d.Key);
            Assert.IsFalse(string.IsNullOrWhiteSpace(d.Help), d.Key);
        }
    }

    [TestMethod]
    public void SettingCatalog_FindIsExactAndReturnsNullForUnknownKeys()
    {
        Assert.AreEqual(SettingCatalog.GuestPrice, SettingCatalog.Find("Guest.DayPassPrice")!.Key);
        Assert.IsNull(SettingCatalog.Find("guest.daypassprice"));
        Assert.IsNull(SettingCatalog.Find("Nope"));
    }

    [TestMethod]
    public void SettingCatalog_EveryConstantIsInTheCatalog()
    {
        var constants = new[]
        {
            SettingCatalog.HoldMinDays, SettingCatalog.HoldMaxDays, SettingCatalog.HoldAutoApproveDays, SettingCatalog.HoldYearlyLimitDays,
            SettingCatalog.HoldMinMembershipDays, SettingCatalog.ChangeMaxDaysAhead, SettingCatalog.GuestEnabled, SettingCatalog.GuestPrice,
            SettingCatalog.GuestMaxPerDay, SettingCatalog.GuestMaxPerEmailPerMonth, SettingCatalog.GuestMaxAdvanceDays, SettingCatalog.GuestMinAge,
            SettingCatalog.EnforceHours, SettingCatalog.CheckInLeadMinutes, SettingCatalog.ReminderLeadHours, SettingCatalog.RenewalNoticeDays,
            SettingCatalog.MaxFailedLogins, SettingCatalog.LockoutMinutes
        };

        Assert.AreEqual(constants.Length, SettingCatalog.All.Count);
        foreach (var key in constants)
        {
            Assert.IsNotNull(SettingCatalog.Find(key), key);
        }
    }

    // ---- RuleSnapshot --------------------------------------------------------------------------------------

    [TestMethod]
    public void RuleSnapshot_DefaultsServeTheCatalogDefaults()
    {
        var snapshot = RuleSnapshot.Defaults;

        Assert.AreEqual(7, snapshot.Int(SettingCatalog.HoldMinDays));
        Assert.AreEqual(10.00m, snapshot.Decimal(SettingCatalog.GuestPrice));
        Assert.IsTrue(snapshot.Bool(SettingCatalog.GuestEnabled));
        Assert.AreEqual("90", snapshot.Text(SettingCatalog.HoldMaxDays));
    }

    [TestMethod]
    public void RuleSnapshot_StoredValuesOverrideDefaults()
    {
        var snapshot = new RuleSnapshot(new Dictionary<string, string>
        {
            [SettingCatalog.HoldMinDays] = "14",
            [SettingCatalog.GuestPrice] = "12.75",
            [SettingCatalog.GuestEnabled] = "false"
        });

        Assert.AreEqual(14, snapshot.Int(SettingCatalog.HoldMinDays));
        Assert.AreEqual(12.75m, snapshot.Decimal(SettingCatalog.GuestPrice));
        Assert.IsFalse(snapshot.Bool(SettingCatalog.GuestEnabled));
        Assert.AreEqual("14", snapshot.Text(SettingCatalog.HoldMinDays));
        Assert.AreEqual(90, snapshot.Int(SettingCatalog.HoldMaxDays));
    }

    [TestMethod]
    public void RuleSnapshot_UnreadableStoredValuesFallBackToTheDefault()
    {
        var snapshot = new RuleSnapshot(new Dictionary<string, string>
        {
            [SettingCatalog.HoldMinDays] = "seven",
            [SettingCatalog.GuestPrice] = "ten",
            [SettingCatalog.GuestEnabled] = "maybe",
            [SettingCatalog.EnforceHours] = "nope"
        });

        Assert.AreEqual(7, snapshot.Int(SettingCatalog.HoldMinDays));
        Assert.AreEqual(10.00m, snapshot.Decimal(SettingCatalog.GuestPrice));
        Assert.IsTrue(snapshot.Bool(SettingCatalog.GuestEnabled));
        Assert.IsTrue(snapshot.Bool(SettingCatalog.EnforceHours));
    }

    [TestMethod]
    public void RuleSnapshot_UnknownKeysReadAsZeroOrFalse()
    {
        var snapshot = RuleSnapshot.Defaults;

        Assert.AreEqual("0", snapshot.Text("Not.AKey"));
        Assert.AreEqual(0, snapshot.Int("Not.AKey"));
        Assert.AreEqual(0m, snapshot.Decimal("Not.AKey"));
        Assert.IsFalse(snapshot.Bool("Not.AKey"));
    }

    [TestMethod]
    public void RuleSnapshot_UnknownKeyWithGarbageStoredStillFallsBack()
    {
        var snapshot = new RuleSnapshot(new Dictionary<string, string> { ["Not.AKey"] = "abc" });

        Assert.AreEqual("abc", snapshot.Text("Not.AKey"));
        Assert.AreEqual(0, snapshot.Int("Not.AKey"));
        Assert.AreEqual(0m, snapshot.Decimal("Not.AKey"));
        Assert.IsFalse(snapshot.Bool("Not.AKey"));
    }

    [TestMethod]
    public void RuleSnapshot_ParsesWithTheInvariantCulture()
    {
        var snapshot = new RuleSnapshot(new Dictionary<string, string> { [SettingCatalog.GuestPrice] = "1,234.50" });

        Assert.AreEqual(1234.50m, snapshot.Decimal(SettingCatalog.GuestPrice));
    }

    // ---- FacilityRules -------------------------------------------------------------------------------------

    [TestMethod]
    public void FacilityRules_StartFromTheCatalogDefaultsOnAnEmptyDatabase()
    {
        Assert.AreEqual(7, FacilityRules.Int(SettingCatalog.HoldMinDays));
        Assert.AreEqual(10.00m, FacilityRules.Decimal(SettingCatalog.GuestPrice));
        Assert.IsTrue(FacilityRules.Bool(SettingCatalog.GuestEnabled));
        Assert.AreEqual("50", FacilityRules.Current.Text(SettingCatalog.GuestMaxPerDay));
    }

    [TestMethod]
    public async Task FacilityRules_ReloadPicksUpStoredSettings()
    {
        await using var db = NewContext();
        db.FacilitySettings.Add(new FacilitySetting { Key = SettingCatalog.GuestMaxPerDay, Value = "5" });
        db.FacilitySettings.Add(new FacilitySetting { Key = SettingCatalog.GuestPrice, Value = "22.50" });
        db.FacilitySettings.Add(new FacilitySetting { Key = SettingCatalog.GuestEnabled, Value = "false" });
        await db.SaveChangesAsync();
        var before = FacilityRules.Current;

        await FacilityRules.ReloadAsync(db);

        Assert.AreEqual(5, FacilityRules.Int(SettingCatalog.GuestMaxPerDay));
        Assert.AreEqual(22.50m, FacilityRules.Decimal(SettingCatalog.GuestPrice));
        Assert.IsFalse(FacilityRules.Bool(SettingCatalog.GuestEnabled));
        Assert.AreNotSame(before, FacilityRules.Current);
    }

    [TestMethod]
    public async Task FacilityRules_ReloadAfterRemovingASettingReturnsToTheDefault()
    {
        await using var db = NewContext();
        await PoliciesTestData.SetRulesAsync(db, (SettingCatalog.GuestMaxPerDay, "5"));
        Assert.AreEqual(5, FacilityRules.Int(SettingCatalog.GuestMaxPerDay));

        db.FacilitySettings.RemoveRange(db.FacilitySettings);
        await db.SaveChangesAsync();
        await FacilityRules.ReloadAsync(db);

        Assert.AreEqual(50, FacilityRules.Int(SettingCatalog.GuestMaxPerDay));
    }

    [TestMethod]
    public async Task FacilityRules_AnOldSnapshotIsNotAffectedByAReload()
    {
        await using var db = NewContext();
        var snapshot = FacilityRules.Current;

        await PoliciesTestData.SetRulesAsync(db, (SettingCatalog.GuestMaxPerDay, "5"));

        Assert.AreEqual(50, snapshot.Int(SettingCatalog.GuestMaxPerDay));
        Assert.AreEqual(5, FacilityRules.Current.Int(SettingCatalog.GuestMaxPerDay));
    }
}
