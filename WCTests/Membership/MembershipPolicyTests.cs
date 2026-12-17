using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Membership;

[TestClass]
public sealed class MembershipPolicyTests : DbTestBase
{
    private static MembershipPlan Plan(decimal price, PlanBillingFrequency frequency = PlanBillingFrequency.Monthly, int tier = 1, int commitment = 0) =>
        new() { PlanId = 1, PlanName = "P", Price = price, BillingFrequency = frequency, TierLevel = tier, MinimumCommitmentMonths = commitment };

    // ---- The settings behind the policy ---------------------------------------------------------------------

    [TestMethod]
    public void Settings_WithNothingStored_UseTheCatalogDefaults()
    {
        Assert.AreEqual(7, MembershipPolicy.HoldMinDays);
        Assert.AreEqual(90, MembershipPolicy.HoldMaxDays);
        Assert.AreEqual(30, MembershipPolicy.HoldAutoApproveDays);
        Assert.AreEqual(90, MembershipPolicy.HoldYearlyLimitDays);
        Assert.AreEqual(30, MembershipPolicy.HoldMinMembershipDays);
        Assert.AreEqual(60, MembershipPolicy.MaxDaysAhead);
    }

    [TestMethod]
    public async Task Settings_StoredByAnAdministrator_AreTheOnesInForce()
    {
        await using var db = NewContext();
        db.FacilitySettings.AddRange(
            new FacilitySetting { Key = SettingCatalog.HoldMinDays, Value = "3" },
            new FacilitySetting { Key = SettingCatalog.HoldMaxDays, Value = "45" },
            new FacilitySetting { Key = SettingCatalog.HoldAutoApproveDays, Value = "10" },
            new FacilitySetting { Key = SettingCatalog.HoldYearlyLimitDays, Value = "60" },
            new FacilitySetting { Key = SettingCatalog.HoldMinMembershipDays, Value = "0" },
            new FacilitySetting { Key = SettingCatalog.ChangeMaxDaysAhead, Value = "14" });
        await db.SaveChangesAsync();

        await FacilityRules.ReloadAsync(db);

        Assert.AreEqual(3, MembershipPolicy.HoldMinDays);
        Assert.AreEqual(45, MembershipPolicy.HoldMaxDays);
        Assert.AreEqual(10, MembershipPolicy.HoldAutoApproveDays);
        Assert.AreEqual(60, MembershipPolicy.HoldYearlyLimitDays);
        Assert.AreEqual(0, MembershipPolicy.HoldMinMembershipDays);
        Assert.AreEqual(14, MembershipPolicy.MaxDaysAhead);
    }

    // ---- Monthly equivalent ---------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(PlanBillingFrequency.Monthly, "19.99", "19.99")]
    [DataRow(PlanBillingFrequency.Weekly, "10", "43.33")]
    [DataRow(PlanBillingFrequency.Weekly, "12", "52.00")]
    [DataRow(PlanBillingFrequency.Quarterly, "100", "33.33")]
    [DataRow(PlanBillingFrequency.Quarterly, "90", "30.00")]
    [DataRow(PlanBillingFrequency.Annually, "100", "8.33")]
    [DataRow(PlanBillingFrequency.Annually, "120", "10.00")]
    [DataRow(PlanBillingFrequency.Annually, "0.01", "0.00")]
    [DataRow(PlanBillingFrequency.Monthly, "0", "0.00")]
    public void MonthlyEquivalent_ConvertsEachBillingFrequencyToAMonth(PlanBillingFrequency frequency, string price, string expected)
    {
        var result = MembershipPolicy.MonthlyEquivalent(decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), frequency);

        Assert.AreEqual(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), result);
    }

    [TestMethod]
    public void MonthlyEquivalent_RoundsHalfToEven()
    {
        Assert.AreEqual(10.12m, MembershipPolicy.MonthlyEquivalent(10.125m, PlanBillingFrequency.Monthly));
        Assert.AreEqual(10.14m, MembershipPolicy.MonthlyEquivalent(10.135m, PlanBillingFrequency.Monthly));
    }

    [TestMethod]
    public void MonthlyEquivalent_UnknownFrequency_IsTreatedAsMonthly() =>
        Assert.AreEqual(25m, MembershipPolicy.MonthlyEquivalent(25m, (PlanBillingFrequency)99));

    [TestMethod]
    public void MonthlyEquivalent_ForAPlan_UsesItsPriceAndFrequency() =>
        Assert.AreEqual(33.33m, MembershipPolicy.MonthlyEquivalent(Plan(100m, PlanBillingFrequency.Quarterly)));

    // ---- Classify -------------------------------------------------------------------------------------------

    [TestMethod]
    public void Classify_HigherTier_IsUpgradeEvenWhenCheaper() =>
        Assert.AreEqual(PlanChangeKind.Upgrade, MembershipPolicy.Classify(Plan(100m, tier: 1), Plan(10m, tier: 2)));

    [TestMethod]
    public void Classify_LowerTier_IsDowngradeEvenWhenDearer() =>
        Assert.AreEqual(PlanChangeKind.Downgrade, MembershipPolicy.Classify(Plan(10m, tier: 3), Plan(100m, tier: 2)));

    [TestMethod]
    public void Classify_SameTierDearerPlan_IsUpgrade() =>
        Assert.AreEqual(PlanChangeKind.Upgrade, MembershipPolicy.Classify(Plan(50m), Plan(60m)));

    [TestMethod]
    public void Classify_SameTierCheaperPlan_IsDowngrade() =>
        Assert.AreEqual(PlanChangeKind.Downgrade, MembershipPolicy.Classify(Plan(50m), Plan(49.99m)));

    [TestMethod]
    public void Classify_SameTierSameMonthlyPrice_IsSwitch() =>
        Assert.AreEqual(PlanChangeKind.Switch, MembershipPolicy.Classify(Plan(50m), Plan(50m)));

    [TestMethod]
    public void Classify_ComparesMonthlyEquivalentsAcrossFrequencies()
    {
        // 600 a year is 50 a month, so it equals the 50 monthly plan; 10 a week is 43.33 a month, below it.
        Assert.AreEqual(PlanChangeKind.Switch, MembershipPolicy.Classify(Plan(50m), Plan(600m, PlanBillingFrequency.Annually)));
        Assert.AreEqual(PlanChangeKind.Downgrade, MembershipPolicy.Classify(Plan(50m), Plan(10m, PlanBillingFrequency.Weekly)));
        Assert.AreEqual(PlanChangeKind.Upgrade, MembershipPolicy.Classify(Plan(40m), Plan(10m, PlanBillingFrequency.Weekly)));
    }

    // ---- Contract end ---------------------------------------------------------------------------------------

    [TestMethod]
    public void ContractEnd_NoStartDate_IsNull() =>
        Assert.IsNull(MembershipPolicy.ContractEnd(null, Plan(10m, commitment: 12)));

    [TestMethod]
    public void ContractEnd_NoPlan_IsNull() =>
        Assert.IsNull(MembershipPolicy.ContractEnd(new DateTime(2026, 1, 1), null));

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public void ContractEnd_PlanWithoutCommitment_IsNull(int months) =>
        Assert.IsNull(MembershipPolicy.ContractEnd(new DateTime(2026, 1, 1), Plan(10m, commitment: months)));

    [TestMethod]
    public void ContractEnd_AddsTheCommitmentToTheStartDate()
    {
        Assert.AreEqual(new DateTime(2027, 3, 15), MembershipPolicy.ContractEnd(new DateTime(2026, 3, 15), Plan(10m, commitment: 12)));
        Assert.AreEqual(new DateTime(2031, 3, 15), MembershipPolicy.ContractEnd(new DateTime(2026, 3, 15), Plan(10m, commitment: 60)));
    }

    [TestMethod]
    public void ContractEnd_DropsTheTimeOfDay() =>
        Assert.AreEqual(new DateTime(2026, 4, 10), MembershipPolicy.ContractEnd(new DateTime(2026, 1, 10, 17, 45, 0), Plan(10m, commitment: 3)));

    [TestMethod]
    public void ContractEnd_StartingOnMonthEnd_ClampsToTheShorterMonth()
    {
        Assert.AreEqual(new DateTime(2026, 2, 28), MembershipPolicy.ContractEnd(new DateTime(2026, 1, 31), Plan(10m, commitment: 1)));
        Assert.AreEqual(new DateTime(2024, 2, 29), MembershipPolicy.ContractEnd(new DateTime(2024, 1, 31), Plan(10m, commitment: 1)));
        Assert.AreEqual(new DateTime(2025, 2, 28), MembershipPolicy.ContractEnd(new DateTime(2024, 2, 29), Plan(10m, commitment: 12)));
    }

    // ---- Proration ------------------------------------------------------------------------------------------

    private static BillingSchedule Schedule(decimal amount, DateTime next, PlanBillingFrequency frequency = PlanBillingFrequency.Monthly) =>
        new() { Amount = amount, NextBillingDate = next, Frequency = frequency };

    [TestMethod]
    public void Proration_UpgradeWithTenDaysLeft_IsTheDailyDifferenceTimesTheDays()
    {
        var today = new DateTime(2026, 6, 1);

        var charge = MembershipPolicy.Proration(Schedule(50m, today.AddDays(10)), Plan(100m), today);

        // (100 - 50) * 12 / 365 = 1.6438 a day.
        Assert.AreEqual(16.44m, charge);
    }

    [TestMethod]
    [DataRow(1, "1.64")]
    [DataRow(30, "49.32")]
    [DataRow(365, "600.00")]
    public void Proration_ScalesWithTheDaysRemaining(int days, string expected)
    {
        var today = new DateTime(2026, 6, 1);

        var charge = MembershipPolicy.Proration(Schedule(50m, today.AddDays(days)), Plan(100m), today);

        Assert.AreEqual(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), charge);
    }

    [TestMethod]
    public void Proration_NextBillingToday_IsZero()
    {
        var today = new DateTime(2026, 6, 1, 18, 0, 0);

        Assert.AreEqual(0m, MembershipPolicy.Proration(Schedule(50m, new DateTime(2026, 6, 1, 8, 0, 0)), Plan(100m), today));
    }

    [TestMethod]
    public void Proration_NextBillingInThePast_IsZero()
    {
        var today = new DateTime(2026, 6, 1);

        Assert.AreEqual(0m, MembershipPolicy.Proration(Schedule(50m, today.AddDays(-5)), Plan(100m), today));
    }

    [TestMethod]
    public void Proration_IgnoresTimeOfDay_WhenCountingDays()
    {
        var today = new DateTime(2026, 6, 1, 23, 59, 0);

        var charge = MembershipPolicy.Proration(Schedule(50m, new DateTime(2026, 6, 11, 0, 1, 0)), Plan(100m), today);

        Assert.AreEqual(16.44m, charge);
    }

    [TestMethod]
    public void Proration_Downgrade_NeverCharges()
    {
        var today = new DateTime(2026, 6, 1);

        Assert.AreEqual(0m, MembershipPolicy.Proration(Schedule(100m, today.AddDays(10)), Plan(20m), today));
    }

    [TestMethod]
    public void Proration_SamePrice_IsZero()
    {
        var today = new DateTime(2026, 6, 1);

        Assert.AreEqual(0m, MembershipPolicy.Proration(Schedule(50m, today.AddDays(10)), Plan(50m), today));
    }

    [TestMethod]
    public void Proration_WeeklyScheduleIsComparedByItsMonthlyEquivalent()
    {
        var today = new DateTime(2026, 6, 1);

        // 10 a week is 43.33 a month; the new plan is 100 a month; five days remain.
        var charge = MembershipPolicy.Proration(Schedule(10m, today.AddDays(5), PlanBillingFrequency.Weekly), Plan(100m), today);

        Assert.AreEqual(9.32m, charge);
    }

    [TestMethod]
    public void Proration_NewPlanBilledAnnually_UsesItsMonthlyEquivalent()
    {
        var today = new DateTime(2026, 6, 1);

        // 1200 a year is 100 a month, the same as the monthly case.
        var charge = MembershipPolicy.Proration(Schedule(50m, today.AddDays(10)), Plan(1200m, PlanBillingFrequency.Annually), today);

        Assert.AreEqual(16.44m, charge);
    }
}
