using Bunit;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;
using static WCTests.Policies.PoliciesTestData;
using SettingsPage = Wellness_Center_Management_System.Components.Pages.FacilitySettings;

namespace WCTests.Pages;

[TestClass]
public sealed class FacilitySettingsPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<SettingsPage> Open()
    {
        var cut = Ctx.Render<SettingsPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private async Task<Staff> SignInAdminAsync()
    {
        await using var db = NewContext();
        var admin = await AddAdminAsync(db, "Ada Admin");
        SignIn(admin);
        return admin;
    }

    private static void Press(IRenderedComponent<SettingsPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void PressInRow(IRenderedComponent<SettingsPage> cut, string rowText, string text) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("tbody tr").First(r => r.TextContent.Contains(rowText))
            .QuerySelectorAll("button").First(b => b.TextContent.Trim() == text).Click()).GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<SettingsPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void WaitForGone(IRenderedComponent<SettingsPage> cut, string text) =>
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains(text), $"'{text}' should be gone"), Patience);

    private static void Set(IRenderedComponent<SettingsPage> cut, string selector, object value) =>
        cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult();

    private static string RuleBox(string key) => $"[id='{key}']";

    private static void OpenTab(IRenderedComponent<SettingsPage> cut, string tab)
    {
        Press(cut, tab);
        cut.WaitForState(() => cut.FindAll("button.nav-link.active").Any(b => b.TextContent.Trim() == tab), Patience);
    }

    private static IReadOnlyList<AngleSharp.Dom.IElement> HourRows(IRenderedComponent<SettingsPage> cut) =>
        cut.FindAll("table")[0].QuerySelectorAll("tbody tr").ToList();

    private static void SetRowTime(IRenderedComponent<SettingsPage> cut, int row, int index, string value) =>
        cut.InvokeAsync(() => HourRows(cut)[row].QuerySelectorAll("input[type=time]")[index].Change(value)).GetAwaiter().GetResult();

    private static void CloseRow(IRenderedComponent<SettingsPage> cut, int row, bool closed) =>
        cut.InvokeAsync(() => HourRows(cut)[row].QuerySelector("input[type=checkbox]")!.Change(closed)).GetAwaiter().GetResult();

    private static string DateText(int daysAhead) => DateTime.Today.AddDays(daysAhead).ToString("yyyy-MM-dd");

    [TestMethod]
    public void AnonymousVisitor_IsToldOnlyAnAdministratorCanChangeSettings()
    {
        SignOut();

        var cut = Open();

        StringAssert.Contains(cut.Markup, "Only an administrator can change facility settings.");
        Assert.AreEqual(0, cut.FindAll("button.nav-link").Count);
    }

    [TestMethod]
    public async Task Manager_IsNotAnAdministrator_SoSeesNoSettings()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));

        var cut = Open();

        StringAssert.Contains(cut.Markup, "Only an administrator can change facility settings.");
    }

    [TestMethod]
    public async Task Administrator_SeesEverySettingGroupWithItsDefaults()
    {
        await SignInAdminAsync();

        var cut = Open();

        foreach (var group in SettingCatalog.All.Select(d => d.Group).Distinct())
        {
            StringAssert.Contains(cut.Markup, group);
        }

        Assert.AreEqual("7", cut.Find(RuleBox(SettingCatalog.HoldMinDays)).GetAttribute("value"));
        Assert.AreEqual("10.00", cut.Find(RuleBox(SettingCatalog.GuestPrice)).GetAttribute("value"));
        Assert.IsNotNull(cut.Find(RuleBox(SettingCatalog.GuestEnabled)).GetAttribute("checked"));
        StringAssert.Contains(cut.Markup, "0.00 to 500.00");
        StringAssert.Contains(cut.Markup, "1 to 365");
        StringAssert.Contains(cut.Markup, "active");
    }

    [TestMethod]
    public async Task SaveRules_WithNoChanges_SaysNothingChanged()
    {
        await SignInAdminAsync();
        var cut = Open();

        Press(cut, "Save rules");

        WaitFor(cut, "Nothing changed.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-success"));
    }

    [TestMethod]
    public async Task SaveRules_ChangedNumbers_AreSavedAndReported()
    {
        await SignInAdminAsync();
        var cut = Open();

        Set(cut, RuleBox(SettingCatalog.GuestPrice), "12.50");
        Set(cut, RuleBox(SettingCatalog.GuestMaxPerDay), "40");
        Press(cut, "Save rules");

        WaitFor(cut, "2 settings saved.");
        Assert.AreEqual(12.5m, FacilityRules.Decimal(SettingCatalog.GuestPrice));
        Assert.AreEqual(40, FacilityRules.Int(SettingCatalog.GuestMaxPerDay));
        await using var db = NewContext();
        Assert.AreEqual("12.50", (await db.FacilitySettings.AsNoTracking().SingleAsync(s => s.Key == SettingCatalog.GuestPrice)).Value);
    }

    [TestMethod]
    public async Task SaveRules_OneChange_UsesTheSingularMessage()
    {
        await SignInAdminAsync();
        var cut = Open();

        Set(cut, RuleBox(SettingCatalog.GuestEnabled), false);
        Press(cut, "Save rules");

        WaitFor(cut, "1 setting saved.");
        Assert.IsFalse(FacilityRules.Current.Bool(SettingCatalog.GuestEnabled));
        Assert.IsNull(cut.Find(RuleBox(SettingCatalog.GuestEnabled)).GetAttribute("checked"));
    }

    [TestMethod]
    public async Task SaveRules_TurningAFlagBackOn_IsSavedToo()
    {
        await SignInAdminAsync();
        var cut = Open();
        Set(cut, RuleBox(SettingCatalog.GuestEnabled), false);
        Press(cut, "Save rules");
        WaitFor(cut, "1 setting saved.");

        Set(cut, RuleBox(SettingCatalog.GuestEnabled), true);
        Press(cut, "Save rules");

        cut.WaitForAssertion(() => Assert.IsTrue(FacilityRules.Current.Bool(SettingCatalog.GuestEnabled)), Patience);
    }

    [TestMethod]
    [DataRow("Guest.MaxPerDay", "lots", "must be a whole number from 1 to 1000")]
    [DataRow("Guest.MaxPerDay", "5000", "must be a whole number from 1 to 1000")]
    [DataRow("Guest.DayPassPrice", "cheap", "must be an amount from 0.00 to 500.00")]
    [DataRow("Guest.DayPassPrice", "10.555", "must be an amount from 0.00 to 500.00")]
    public async Task SaveRules_WithABadValue_ShowsWhatIsAllowed(string key, string value, string expected)
    {
        await SignInAdminAsync();
        var cut = Open();

        Set(cut, RuleBox(key), value);
        Press(cut, "Save rules");

        WaitFor(cut, expected);
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
        await using var db = NewContext();
        Assert.AreEqual(0, await db.FacilitySettings.CountAsync());
    }

    [TestMethod]
    public async Task SaveRules_ShortestHoldLongerThanTheLongest_IsRefused()
    {
        await SignInAdminAsync();
        var cut = Open();

        Set(cut, RuleBox(SettingCatalog.HoldMinDays), "100");
        Press(cut, "Save rules");

        WaitFor(cut, "The shortest hold can't be longer than the longest hold.");
    }

    [TestMethod]
    public async Task SaveRules_AutoApprovalPastTheLongestHold_IsRefused()
    {
        await SignInAdminAsync();
        var cut = Open();

        Set(cut, RuleBox(SettingCatalog.HoldAutoApproveDays), "200");
        Press(cut, "Save rules");

        WaitFor(cut, "Auto-approval can't go past the longest hold.");
    }

    [TestMethod]
    public async Task SaveRules_AfterTheAdministratorLostAccess_IsRefusedAndAudited()
    {
        var admin = await SignInAdminAsync();
        var cut = Open();
        await using (var db = NewContext())
        {
            await db.Staff.Where(s => s.UserId == admin.UserId).ExecuteUpdateAsync(u => u.SetProperty(s => s.Role, "Front Desk Associate"));
        }

        Set(cut, RuleBox(SettingCatalog.GuestMaxPerDay), "40");
        Press(cut, "Save rules");

        WaitFor(cut, "Only an administrator can change facility settings.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
    }

    [TestMethod]
    public async Task HoursTab_ShowsTheWeekStartingMonday_WithTheDefaultHours()
    {
        await SignInAdminAsync();
        var cut = Open();

        OpenTab(cut, "Hours and closures");

        var rows = HourRows(cut);
        Assert.AreEqual(7, rows.Count);
        StringAssert.Contains(rows[0].TextContent, "Monday");
        StringAssert.Contains(rows[6].TextContent, "Sunday");
        Assert.AreEqual("06:00", rows[0].QuerySelectorAll("input[type=time]")[0].GetAttribute("value"));
        Assert.AreEqual("22:00", rows[0].QuerySelectorAll("input[type=time]")[1].GetAttribute("value"));
        StringAssert.Contains(cut.Markup, "No upcoming closures.");
    }

    [TestMethod]
    public async Task HoursTab_ShowsAClosedDayWithDisabledTimes()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddHoursAsync(db, null, DayOfWeek.Tuesday, closed: true);
            await AddHoursAsync(db, null, DayOfWeek.Wednesday, 8, 20);
        }

        var cut = Open();
        OpenTab(cut, "Hours and closures");

        var rows = HourRows(cut);
        Assert.IsNotNull(rows[1].QuerySelector("input[type=checkbox]")!.GetAttribute("checked"));
        Assert.IsNotNull(rows[1].QuerySelector("input[type=time]")!.GetAttribute("disabled"));
        Assert.AreEqual("06:00", rows[1].QuerySelectorAll("input[type=time]")[0].GetAttribute("value"), "closed days show the default times");
        Assert.AreEqual("08:00", rows[2].QuerySelectorAll("input[type=time]")[0].GetAttribute("value"));
        Assert.AreEqual("20:00", rows[2].QuerySelectorAll("input[type=time]")[1].GetAttribute("value"));
    }

    [TestMethod]
    public async Task SaveHours_FirstTime_StoresTheWholeWeek_ThenReportsNothingChanged()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Hours and closures");

        Press(cut, "Save hours");
        WaitFor(cut, "Hours saved.");
        await using (var db = NewContext())
        {
            Assert.AreEqual(7, await db.OperatingHours.CountAsync(h => h.AmenityId == null));
        }

        Press(cut, "Save hours");
        WaitFor(cut, "Nothing changed.");
    }

    [TestMethod]
    public async Task SaveHours_ChangedTimesAndAClosedDay_AreStored()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Hours and closures");

        SetRowTime(cut, 0, 0, "08:30");
        SetRowTime(cut, 0, 1, "18:00");
        CloseRow(cut, 6, true);
        Press(cut, "Save hours");

        WaitFor(cut, "Hours saved.");
        await using var db = NewContext();
        var monday = await db.OperatingHours.AsNoTracking().SingleAsync(h => h.AmenityId == null && h.Day == DayOfWeek.Monday);
        Assert.AreEqual(new TimeSpan(8, 30, 0), monday.OpensAt);
        Assert.AreEqual(new TimeSpan(18, 0, 0), monday.ClosesAt);
        Assert.IsTrue((await db.OperatingHours.AsNoTracking().SingleAsync(h => h.AmenityId == null && h.Day == DayOfWeek.Sunday)).IsClosed);
    }

    [TestMethod]
    public async Task SaveHours_ClosingBeforeOpening_ShowsTheProblem()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Hours and closures");

        SetRowTime(cut, 0, 0, "18:00");
        SetRowTime(cut, 0, 1, "08:00");
        Press(cut, "Save hours");

        WaitFor(cut, "Monday: closing time must be after opening time.");
        await using var db = NewContext();
        Assert.AreEqual(0, await db.OperatingHours.CountAsync());
    }

    [TestMethod]
    public async Task SaveHours_WithAnUnreadableTime_AsksForBothTimes()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Hours and closures");

        SetRowTime(cut, 2, 0, "");
        Press(cut, "Save hours");

        WaitFor(cut, "Wednesday: enter an opening and closing time.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
    }

    [TestMethod]
    public async Task SaveHours_WithAnUnreadableClosingTime_AsksForBothTimes()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Hours and closures");

        SetRowTime(cut, 0, 1, "");
        Press(cut, "Save hours");

        WaitFor(cut, "Monday: enter an opening and closing time.");
    }

    [TestMethod]
    public async Task ScopeDropdown_ListsOnlyAmenitiesWithTheirOwnHours_AndLoadsTheirWeek()
    {
        await SignInAdminAsync();
        int poolId;
        await using (var db = NewContext())
        {
            await AddAmenityAsync(db, "Gym", usesFacilityHours: true);
            var pool = await AddAmenityAsync(db, "Pool", usesFacilityHours: false);
            poolId = pool.AmenityId;
            await AddHoursAsync(db, poolId, DayOfWeek.Monday, 7, 11);
        }

        var cut = Open();
        OpenTab(cut, "Hours and closures");
        var options = cut.Find("#scope").QuerySelectorAll("option").Select(o => o.TextContent.Trim()).ToList();
        CollectionAssert.AreEqual(new[] { "Whole facility", "Pool (own hours)" }, options);

        Set(cut, "#scope", poolId.ToString());

        cut.WaitForAssertion(() => Assert.AreEqual("07:00", HourRows(cut)[0].QuerySelectorAll("input[type=time]")[0].GetAttribute("value")), Patience);
        Assert.AreEqual("11:00", HourRows(cut)[0].QuerySelectorAll("input[type=time]")[1].GetAttribute("value"));
    }

    [TestMethod]
    public async Task SaveHours_ForAnAmenityScope_StoresThemAgainstThatAmenity()
    {
        await SignInAdminAsync();
        int poolId;
        await using (var db = NewContext())
        {
            poolId = (await AddAmenityAsync(db, "Pool", usesFacilityHours: false)).AmenityId;
        }

        var cut = Open();
        OpenTab(cut, "Hours and closures");
        Set(cut, "#scope", poolId.ToString());
        cut.WaitForAssertion(() => Assert.AreEqual(poolId.ToString(), cut.Find("#scope").GetAttribute("value")), Patience);

        Press(cut, "Save hours");

        WaitFor(cut, "Hours saved.");
        await using var check = NewContext();
        Assert.AreEqual(7, await check.OperatingHours.CountAsync(h => h.AmenityId == poolId));
        Assert.AreEqual(0, await check.OperatingHours.CountAsync(h => h.AmenityId == null));
    }

    [TestMethod]
    public async Task AddClosure_ForTheWholeFacility_IsListedAndTheReasonCleared()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Hours and closures");

        Set(cut, "#cdate", DateText(10));
        Set(cut, "#creason", "Holiday weekend");
        Press(cut, "Add closure");

        WaitFor(cut, "Closure added.");
        var row = cut.FindAll("table")[1].QuerySelectorAll("tbody tr").Single();
        StringAssert.Contains(row.TextContent, "Holiday weekend");
        StringAssert.Contains(row.TextContent, "Whole facility");
        Assert.AreEqual("", cut.Find("#creason").GetAttribute("value") ?? "");
        Assert.IsFalse(cut.Markup.Contains("No upcoming closures."));
    }

    [TestMethod]
    public async Task AddClosure_ForAnAmenity_ShowsTheAmenityName()
    {
        await SignInAdminAsync();
        int poolId;
        await using (var db = NewContext())
        {
            poolId = (await AddAmenityAsync(db, "Pool")).AmenityId;
        }

        var cut = Open();
        OpenTab(cut, "Hours and closures");

        Set(cut, "#cdate", DateText(11));
        Set(cut, "#creason", "Pool cleaning");
        Set(cut, "#carea", poolId.ToString());
        Press(cut, "Add closure");

        WaitFor(cut, "Closure added.");
        var row = cut.FindAll("table")[1].QuerySelectorAll("tbody tr").Single();
        StringAssert.Contains(row.TextContent, "Pool");
        Assert.IsFalse(row.TextContent.Contains("Whole facility"));
    }

    [TestMethod]
    public async Task AddClosure_WithoutAReason_ShowsAnError()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Hours and closures");

        Press(cut, "Add closure");

        WaitFor(cut, "Give a reason for the closure.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
    }

    [TestMethod]
    public async Task AddClosure_InThePast_IsRefused()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Hours and closures");

        Set(cut, "#cdate", DateText(-3));
        Set(cut, "#creason", "Too late");
        Press(cut, "Add closure");

        WaitFor(cut, "A closure can't be in the past.");
    }

    [TestMethod]
    public async Task AddClosure_OnADateThatIsAlreadyClosed_IsRefused()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddClosureAsync(db, DateTime.Today.AddDays(12));
        }

        var cut = Open();
        OpenTab(cut, "Hours and closures");

        Set(cut, "#cdate", DateText(12));
        Set(cut, "#creason", "Second try");
        Press(cut, "Add closure");

        WaitFor(cut, "That date is already closed.");
    }

    [TestMethod]
    public async Task RemoveClosure_DeletesItFromTheList()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddClosureAsync(db, DateTime.Today.AddDays(9), reason: "Roof repair");
        }

        var cut = Open();
        OpenTab(cut, "Hours and closures");
        StringAssert.Contains(cut.Markup, "Roof repair");

        PressInRow(cut, "Roof repair", "Remove");

        WaitFor(cut, "Closure removed.");
        WaitForGone(cut, "Roof repair");
        StringAssert.Contains(cut.Markup, "No upcoming closures.");
    }

    [TestMethod]
    public async Task RemoveClosure_AlreadyRemovedElsewhere_SaysSo()
    {
        await SignInAdminAsync();
        await using var db = NewContext();
        await AddClosureAsync(db, DateTime.Today.AddDays(9), reason: "Roof repair");
        var cut = Open();
        OpenTab(cut, "Hours and closures");
        await db.FacilityClosures.ExecuteDeleteAsync();

        PressInRow(cut, "Roof repair", "Remove");

        WaitFor(cut, "That closure no longer exists.");
    }

    [TestMethod]
    public async Task PastClosures_AreNotListed()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddClosureAsync(db, DateTime.Today.AddDays(-4), reason: "Old news");
        }

        var cut = Open();
        OpenTab(cut, "Hours and closures");

        Assert.IsFalse(cut.Markup.Contains("Old news"));
    }

    [TestMethod]
    public async Task AmenitiesTab_ListsEachAmenityWithItsRules()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddAmenityAsync(db, "Open Gym", active: true, usesFacilityHours: true, minAge: 0, minTier: 0, requiresActiveMembership: true,
                requiresWaiver: true, guestsAllowed: true, capacity: 0);
            await AddAmenityAsync(db, "Sauna", active: false, usesFacilityHours: false, minAge: 16, minTier: 2, requiresActiveMembership: false,
                requiresWaiver: false, guestsAllowed: false, capacity: 6);
        }

        var cut = Open();
        OpenTab(cut, "Amenities");

        var gym = cut.FindAll("tbody tr").First(r => r.TextContent.Contains("Open Gym")).TextContent;
        StringAssert.Contains(gym, "Open");
        StringAssert.Contains(gym, "Facility hours");
        StringAssert.Contains(gym, "Any");
        StringAssert.Contains(gym, "Required");
        StringAssert.Contains(gym, "Allowed");
        StringAssert.Contains(gym, "Unlimited");
        var sauna = cut.FindAll("tbody tr").First(r => r.TextContent.Contains("Sauna")).TextContent;
        StringAssert.Contains(sauna, "Out of use");
        StringAssert.Contains(sauna, "Own hours");
        StringAssert.Contains(sauna, "16");
        StringAssert.Contains(sauna, "2");
        StringAssert.Contains(sauna, "Not required");
        StringAssert.Contains(sauna, "No");
        StringAssert.Contains(sauna, "6");
        StringAssert.Contains(cut.Markup, "New amenity");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Cancel"));
    }

    [TestMethod]
    public async Task SaveAmenity_New_IsCreatedWithAllItsSettings()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Amenities");

        Set(cut, "#aname", "  Climbing Wall  ");
        Set(cut, "#adesc", "Twelve metre wall");
        Set(cut, "#aage", "12");
        Set(cut, "#atier", "1");
        Set(cut, "#acap", "8");
        Set(cut, "#aact", false);
        Set(cut, "#afh", false);
        Set(cut, "#amem", false);
        Set(cut, "#agst", false);
        Set(cut, "#awv", false);
        Press(cut, "Save amenity");

        WaitFor(cut, "Climbing Wall saved.");
        await using var db = NewContext();
        var saved = await db.Amenities.AsNoTracking().SingleAsync();
        Assert.AreEqual("Climbing Wall", saved.Name);
        Assert.AreEqual("Twelve metre wall", saved.Description);
        Assert.AreEqual(12, saved.MinAge);
        Assert.AreEqual(1, saved.MinTier);
        Assert.AreEqual(8, saved.Capacity);
        Assert.IsFalse(saved.IsActive);
        Assert.IsFalse(saved.UsesFacilityHours);
        Assert.IsFalse(saved.RequiresActiveMembership);
        Assert.IsFalse(saved.GuestsAllowed);
        Assert.IsFalse(saved.RequiresWaiver);
        Assert.AreEqual("", cut.Find("#aname").GetAttribute("value") ?? "");
    }

    [TestMethod]
    public async Task EditAmenity_PrefillsTheForm_SavesChanges_AndCancelResetsIt()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddAmenityAsync(db, "Pool", minAge: 6, minTier: 1, capacity: 20);
        }

        var cut = Open();
        OpenTab(cut, "Amenities");

        PressInRow(cut, "Pool", "Edit");
        StringAssert.Contains(cut.Markup, "Edit Pool");
        Assert.AreEqual("Pool", cut.Find("#aname").GetAttribute("value"));
        Assert.AreEqual("6", cut.Find("#aage").GetAttribute("value"));
        Assert.AreEqual("20", cut.Find("#acap").GetAttribute("value"));

        Press(cut, "Cancel");
        WaitFor(cut, "New amenity");
        Assert.AreEqual("", cut.Find("#aname").GetAttribute("value") ?? "");

        PressInRow(cut, "Pool", "Edit");
        Set(cut, "#acap", "35");
        Set(cut, "#adesc", "   ");
        Press(cut, "Save amenity");

        WaitFor(cut, "Pool saved.");
        await using var check = NewContext();
        var saved = await check.Amenities.AsNoTracking().SingleAsync();
        Assert.AreEqual(35, saved.Capacity);
        Assert.IsNull(saved.Description);
    }

    [TestMethod]
    public async Task SaveAmenity_WithATooShortName_ShowsAnError()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Amenities");

        Set(cut, "#aname", "X");
        Press(cut, "Save amenity");

        WaitFor(cut, "Name must be 2 to 100 characters.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
    }

    [TestMethod]
    public async Task SaveAmenity_WithOutOfRangeLimits_ShowsAnError()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Amenities");

        Set(cut, "#aname", "Courts");
        Set(cut, "#aage", "200");
        Press(cut, "Save amenity");

        WaitFor(cut, "Check the age, plan level and capacity limits.");
    }

    [TestMethod]
    public async Task SaveAmenity_WithADuplicateName_IsRefused()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddAmenityAsync(db, "Pool");
        }

        var cut = Open();
        OpenTab(cut, "Amenities");

        Set(cut, "#aname", "Pool");
        Press(cut, "Save amenity");

        WaitFor(cut, "Another amenity already has that name.");
    }

    [TestMethod]
    public async Task SaveAmenity_DeletedWhileBeingEdited_SaysItNoLongerExists()
    {
        await SignInAdminAsync();
        await using var db = NewContext();
        await AddAmenityAsync(db, "Pool");
        var cut = Open();
        OpenTab(cut, "Amenities");
        PressInRow(cut, "Pool", "Edit");
        await db.Amenities.ExecuteDeleteAsync();

        Press(cut, "Save amenity");

        WaitFor(cut, "That amenity no longer exists.");
    }

    [TestMethod]
    public async Task DeleteAmenity_RemovesIt()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddAmenityAsync(db, "Pool");
        }

        var cut = Open();
        OpenTab(cut, "Amenities");

        PressInRow(cut, "Pool", "Delete");

        WaitFor(cut, "Pool deleted.");
        Assert.AreEqual(0, cut.FindAll("tbody tr").Count);
    }

    [TestMethod]
    public async Task DeleteAmenity_AlreadyGone_SaysSo()
    {
        await SignInAdminAsync();
        await using var db = NewContext();
        await AddAmenityAsync(db, "Pool");
        var cut = Open();
        OpenTab(cut, "Amenities");
        await db.Amenities.ExecuteDeleteAsync();

        PressInRow(cut, "Pool", "Delete");

        WaitFor(cut, "That amenity no longer exists.");
    }

    [TestMethod]
    public async Task DeleteAmenity_ThatWasTheSelectedHoursScope_FallsBackToTheWholeFacility()
    {
        await SignInAdminAsync();
        int poolId;
        await using (var db = NewContext())
        {
            poolId = (await AddAmenityAsync(db, "Pool", usesFacilityHours: false)).AmenityId;
        }

        var cut = Open();
        OpenTab(cut, "Hours and closures");
        Set(cut, "#scope", poolId.ToString());
        cut.WaitForAssertion(() => Assert.AreEqual(poolId.ToString(), cut.Find("#scope").GetAttribute("value")), Patience);
        OpenTab(cut, "Amenities");

        PressInRow(cut, "Pool", "Delete");
        WaitFor(cut, "Pool deleted.");
        OpenTab(cut, "Hours and closures");

        Assert.AreEqual("0", cut.Find("#scope").GetAttribute("value"));
    }

    [TestMethod]
    public async Task RulesTab_CanBeReturnedTo()
    {
        await SignInAdminAsync();
        var cut = Open();
        OpenTab(cut, "Amenities");

        OpenTab(cut, "Rules and limits");

        Assert.IsTrue(cut.FindAll("[id='Guest.DayPassPrice']").Count == 1);
    }
}
