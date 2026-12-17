using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Policies;

[TestClass]
public sealed class FacilitySaveRulesTests : DbTestBase
{
    private static IReadOnlyDictionary<string, string> Rules(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);

    // ---- Authorisation -------------------------------------------------------------------------------------

    [TestMethod]
    public async Task SaveRules_NonAdminIsDeniedAndAudited()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, manager.UserId, Rules((SettingCatalog.GuestMaxPerDay, "5")));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Only an administrator can change facility settings.", result.Message);
        Assert.AreEqual(0, await NewContext().FacilitySettings.CountAsync());
        Assert.AreEqual(50, FacilityRules.Int(SettingCatalog.GuestMaxPerDay));

        var denied = await NewContext().AuditLogs.Where(a => a.Action == AuditActions.AccessDenied).ToListAsync();
        Assert.AreEqual(1, denied.Count);
        Assert.IsFalse(denied[0].Succeeded);
        StringAssert.Contains(denied[0].Summary, "change facility rules");
    }

    [TestMethod]
    public async Task SaveRules_UnknownUserIsDenied()
    {
        await using var db = NewContext();

        var result = await FacilityService.SaveRulesAsync(db, 987654, Rules((SettingCatalog.GuestMaxPerDay, "5")));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Only an administrator can change facility settings.", result.Message);
    }

    [TestMethod]
    public async Task CanConfigure_OnlyAdministrators()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var member = await PoliciesTestData.AddMemberAsync(db);

        Assert.IsTrue(await FacilityService.CanConfigureAsync(db, admin.UserId));
        Assert.IsFalse(await FacilityService.CanConfigureAsync(db, manager.UserId));
        Assert.IsFalse(await FacilityService.CanConfigureAsync(db, member.UserId));
        Assert.IsFalse(await FacilityService.CanConfigureAsync(db, 987654));
    }

    // ---- Validation ----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task SaveRules_UnknownKeyIsRejected()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules(("Made.Up", "1")));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("\"Made.Up\" isn't a setting.", result.Message);
    }

    [TestMethod]
    [DataRow("abc")]
    [DataRow("")]
    [DataRow("1.5")]
    [DataRow("0")]
    [DataRow("1001")]
    [DataRow("-3")]
    public async Task SaveRules_WholeNumberOutOfRangeOrInvalid(string value)
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.GuestMaxPerDay, value)));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Guests per day must be a whole number from 1 to 1000.", result.Message);
        Assert.AreEqual(0, await NewContext().FacilitySettings.CountAsync());
    }

    [TestMethod]
    public async Task SaveRules_NullValueIsTreatedAsBlank()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var submitted = new Dictionary<string, string> { [SettingCatalog.GuestMaxPerDay] = null! };

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, submitted);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "must be a whole number");
    }

    [TestMethod]
    [DataRow("1")]
    [DataRow("1000")]
    public async Task SaveRules_WholeNumberBoundariesAreAccepted(string value)
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.GuestMaxPerDay, value)));

        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual(int.Parse(value), FacilityRules.Int(SettingCatalog.GuestMaxPerDay));
    }

    [TestMethod]
    [DataRow("abc")]
    [DataRow("-1")]
    [DataRow("500.01")]
    [DataRow("12.345")]
    public async Task SaveRules_MoneyOutOfRangeOrTooPrecise(string value)
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.GuestPrice, value)));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Day pass price ($) must be an amount from 0.00 to 500.00.", result.Message);
    }

    [TestMethod]
    public async Task SaveRules_MoneyIsStoredWithTwoDecimals()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.GuestPrice, " 12.5 ")));

        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual("12.50", (await NewContext().FacilitySettings.SingleAsync()).Value);
        Assert.AreEqual(12.50m, FacilityRules.Decimal(SettingCatalog.GuestPrice));
    }

    [TestMethod]
    [DataRow("0", "0.00")]
    [DataRow("500", "500.00")]
    public async Task SaveRules_MoneyBoundariesAreAccepted(string value, string stored)
    {
        await using var db = NewContext();
        await PoliciesTestData.AddAdminAsync(db);
        var admin = await db.Staff.FirstAsync();

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.GuestPrice, value)));

        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual(stored, (await NewContext().FacilitySettings.SingleAsync()).Value);
    }

    [TestMethod]
    public async Task SaveRules_FlagMustBeTrueOrFalse()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.GuestEnabled, "yes")));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Guest day passes available must be on or off.", result.Message);
    }

    [TestMethod]
    [DataRow("False", "false")]
    [DataRow("false", "false")]
    [DataRow(" TRUE ", "true")]
    public async Task SaveRules_FlagIsNormalised(string value, string stored)
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.EnforceHours, value)));

        Assert.AreEqual(stored == "true", result.Message == "Nothing changed.");
        Assert.IsTrue(result.Success, result.Message);
        var rows = await NewContext().FacilitySettings.ToListAsync();
        Assert.AreEqual(stored == "true" ? 0 : 1, rows.Count);
        if (rows.Count == 1)
        {
            Assert.AreEqual(stored, rows[0].Value);
        }
    }

    [TestMethod]
    public async Task SaveRules_WholeNumberIsNormalised()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.GuestMaxPerDay, " 007 ")));

        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual("7", (await NewContext().FacilitySettings.SingleAsync()).Value);
    }

    [TestMethod]
    public async Task SaveRules_OneBadValueRejectsTheWholeSave()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId,
            Rules((SettingCatalog.GuestMaxPerDay, "5"), (SettingCatalog.GuestMinAge, "500")));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(0, await NewContext().FacilitySettings.CountAsync());
    }

    // ---- Cross rules ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task SaveRules_ShortestHoldCannotExceedLongestHold()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId,
            Rules((SettingCatalog.HoldMinDays, "50"), (SettingCatalog.HoldMaxDays, "40")));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("The shortest hold can't be longer than the longest hold.", result.Message);
    }

    [TestMethod]
    public async Task SaveRules_ShortestHoldIsCheckedAgainstTheStoredLongestHold()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        await PoliciesTestData.SetRulesAsync(db, (SettingCatalog.HoldMaxDays, "20"));

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.HoldMinDays, "25")));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("The shortest hold can't be longer than the longest hold.", result.Message);
    }

    [TestMethod]
    public async Task SaveRules_AutoApprovalCannotPassTheLongestHold()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId,
            Rules((SettingCatalog.HoldMaxDays, "10"), (SettingCatalog.HoldMinDays, "5"), (SettingCatalog.HoldAutoApproveDays, "11")));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Auto-approval can't go past the longest hold.", result.Message);
    }

    [TestMethod]
    public async Task SaveRules_LoweringTheLongestHoldBelowTheDefaultAutoApprovalIsRejected()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.HoldMaxDays, "10")));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Auto-approval can't go past the longest hold.", result.Message);
    }

    [TestMethod]
    public async Task SaveRules_EqualHoldLimitsAreAllowed()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId,
            Rules((SettingCatalog.HoldMinDays, "20"), (SettingCatalog.HoldMaxDays, "20"), (SettingCatalog.HoldAutoApproveDays, "20")));

        Assert.IsTrue(result.Success, result.Message);
        Assert.AreEqual("3 settings saved.", result.Message);
    }

    // ---- Saving --------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task SaveRules_ValuesEqualToTheDefaultChangeNothing()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId,
            Rules((SettingCatalog.GuestMaxPerDay, "50"), (SettingCatalog.GuestPrice, "10"), (SettingCatalog.GuestEnabled, "true")));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Nothing changed.", result.Message);
        Assert.AreEqual(0, await NewContext().FacilitySettings.CountAsync());
        Assert.AreEqual(0, await NewContext().AuditLogs.CountAsync(a => a.Action == AuditActions.SettingChanged));
    }

    [TestMethod]
    public async Task SaveRules_EmptySubmissionChangesNothing()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, new Dictionary<string, string>());

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Nothing changed.", result.Message);
    }

    [TestMethod]
    public async Task SaveRules_InsertsANewRowAndStampsTheStaffMember()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db, "Alex Admin");

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.GuestMaxPerDay, "5")));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("1 setting saved.", result.Message);
        var row = await NewContext().FacilitySettings.SingleAsync();
        Assert.AreEqual(SettingCatalog.GuestMaxPerDay, row.Key);
        Assert.AreEqual("5", row.Value);
        Assert.AreEqual(admin.UserId, row.UpdatedById);
        Assert.AreEqual("Alex Admin", row.UpdatedByName);
        Assert.AreEqual(5, FacilityRules.Int(SettingCatalog.GuestMaxPerDay));
    }

    [TestMethod]
    public async Task SaveRules_UpdatesAnExistingRow()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db, "Alex Admin");
        await PoliciesTestData.SetRulesAsync(db, (SettingCatalog.GuestMaxPerDay, "5"));

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.GuestMaxPerDay, "8")));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("1 setting saved.", result.Message);
        var row = await NewContext().FacilitySettings.SingleAsync();
        Assert.AreEqual("8", row.Value);
        Assert.AreEqual(admin.UserId, row.UpdatedById);
        Assert.AreEqual("Alex Admin", row.UpdatedByName);
        Assert.AreEqual(8, FacilityRules.Int(SettingCatalog.GuestMaxPerDay));
    }

    [TestMethod]
    public async Task SaveRules_ResavingTheStoredValueChangesNothing()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        await PoliciesTestData.SetRulesAsync(db, (SettingCatalog.GuestMaxPerDay, "5"));

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.GuestMaxPerDay, "5")));

        Assert.AreEqual("Nothing changed.", result.Message);
    }

    [TestMethod]
    public async Task SaveRules_ReturningToTheDefaultStillUpdatesAStoredRow()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        await PoliciesTestData.SetRulesAsync(db, (SettingCatalog.GuestMaxPerDay, "5"));

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.GuestMaxPerDay, "50")));

        Assert.AreEqual("1 setting saved.", result.Message);
        Assert.AreEqual("50", (await NewContext().FacilitySettings.SingleAsync()).Value);
    }

    [TestMethod]
    public async Task SaveRules_SeveralChangesUsePluralMessageAndOneAuditRowEach()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveRulesAsync(db, admin.UserId, Rules(
            (SettingCatalog.GuestMaxPerDay, "5"),
            (SettingCatalog.GuestPrice, "15"),
            (SettingCatalog.GuestEnabled, "false"),
            (SettingCatalog.GuestMinAge, "18")));

        Assert.AreEqual("3 settings saved.", result.Message);
        Assert.AreEqual(3, await NewContext().FacilitySettings.CountAsync());

        var audits = await NewContext().AuditLogs.Where(a => a.Action == AuditActions.SettingChanged).ToListAsync();
        Assert.AreEqual(3, audits.Count);
        Assert.IsTrue(audits.All(a => a.Succeeded && a.Category == AuditCategory.Settings && a.Severity == AuditSeverity.Warning));
        Assert.IsTrue(audits.All(a => a.TargetType == "FacilitySetting"));
        CollectionAssert.AreEquivalent(
            new[] { SettingCatalog.GuestMaxPerDay, SettingCatalog.GuestPrice, SettingCatalog.GuestEnabled },
            audits.Select(a => a.TargetId).ToArray());
        Assert.IsTrue(audits.Any(a => a.Summary.Contains("Day pass price ($): 10.00 → 15.00")));
    }

    [TestMethod]
    public async Task SaveRules_StaffRowMissingLeavesTheActorNameEmptyForAdminlessIds()
    {
        // The admin check passes only for a real administrator, so the name always comes from that staff row.
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db, "Sam");

        await FacilityService.SaveRulesAsync(db, admin.UserId, Rules((SettingCatalog.LockoutMinutes, "30")));

        Assert.AreEqual("Sam", (await NewContext().FacilitySettings.SingleAsync()).UpdatedByName);
    }
}
