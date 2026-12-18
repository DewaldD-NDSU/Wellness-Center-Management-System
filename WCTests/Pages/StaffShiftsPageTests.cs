using Bunit;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using WCTests.Infrastructure;
using static WCTests.Scheduling.SchedulingTestData;
using StaffShiftsPage = Wellness_Center_Management_System.Components.Pages.StaffShifts;

namespace WCTests.Pages;

[TestClass]
public sealed class StaffShiftsPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private const string StartFormat = "yyyy-MM-ddTHH:mm";

    private IRenderedComponent<StaffShiftsPage> Open(User user)
    {
        SignIn(user);
        var cut = Ctx.Render<StaffShiftsPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<StaffShiftsPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void PressInRow(IRenderedComponent<StaffShiftsPage> cut, string rowText, string text) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("tr").Where(r => r.TextContent.Contains(rowText))
            .SelectMany(r => r.QuerySelectorAll("button")).First(b => b.TextContent.Trim() == text).Click()).GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<StaffShiftsPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void WaitForGone(IRenderedComponent<StaffShiftsPage> cut, string text) =>
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains(text), $"'{text}' should be gone"), Patience);

    private static void Set(IRenderedComponent<StaffShiftsPage> cut, string selector, object value) =>
        cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult();

    private static void ListMode(IRenderedComponent<StaffShiftsPage> cut) => Press(cut, "List");

    private static void FillShift(IRenderedComponent<StaffShiftsPage> cut, Staff person, string role, string zone, DateTime start, string hours = "4", string? notes = null)
    {
        Set(cut, "#shStaff", person.UserId.ToString());
        Set(cut, "#shRole", role);
        Set(cut, "#shZone", zone);
        Set(cut, "#shStart", start.ToString(StartFormat));
        Set(cut, "#shHours", hours);
        if (notes is not null)
        {
            Set(cut, "#shNotes", notes);
        }
    }

    private async Task<(Staff Manager, Staff Desk)> TeamAsync()
    {
        await using var db = NewContext();
        return (await AddManagerAsync(db, "Mona Manager"), await AddFrontDeskAsync(db, "Dana Desk"));
    }

    private async Task<List<StaffSchedule>> ShiftsAsync()
    {
        await using var db = NewContext();
        return await db.StaffSchedules.AsNoTracking().OrderBy(s => s.ShiftStart).ToListAsync();
    }

    [TestMethod]
    public async Task Employee_SeesTheirViewWithoutManagementControls()
    {
        var (_, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(1, 9), Future(1, 13));
        }

        var cut = Open(desk);

        StringAssert.Contains(cut.Markup, "Your upcoming shifts and the team schedule.");
        StringAssert.Contains(cut.Markup, "Your certifications");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Contains("Assign a shift")));
        Assert.AreEqual(1, cut.FindAll("#mineOnly").Count);
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() is "Record" or "Add"));
    }

    [TestMethod]
    public async Task Manager_SeesTheManagementControls()
    {
        var (manager, _) = await TeamAsync();

        var cut = Open(manager);

        StringAssert.Contains(cut.Markup, "Assign shifts, record qualifications");
        StringAssert.Contains(cut.Markup, "+ Assign a shift");
        StringAssert.Contains(cut.Markup, "Class schedule");
        StringAssert.Contains(cut.Markup, "Staff certifications");
        Assert.AreEqual(0, cut.FindAll("#mineOnly").Count);
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Record"));
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Add"));
    }

    [TestMethod]
    public async Task ListMode_ShowsShiftsWithChecks_AndHighlightsTheViewersOwn()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(1, 9), Future(1, 13), zone: "Front desk");
            await AddShiftAsync(db, manager.UserId, Future(2, 9), Future(2, 12), "Manager", "Office");
        }

        var cut = Open(desk);
        ListMode(cut);

        var rows = cut.FindAll("tbody tr").Where(r => r.TextContent.Contains("Front desk") || r.TextContent.Contains("Office")).ToList();
        Assert.IsTrue(rows.Any(r => r.ClassName == "table-active" && r.TextContent.Contains("Dana Desk")));
        Assert.IsTrue(rows.Any(r => r.ClassName != "table-active" && r.TextContent.Contains("Mona Manager")));
        StringAssert.Contains(cut.Markup, "9:00 AM");
        StringAssert.Contains(cut.Markup, "badge bg-success");
    }

    [TestMethod]
    public async Task ListMode_ShowsNotesConflictsAndWarnings()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(1, 9), Future(1, 13), "Front Desk Associate", "Front desk");
            var overlap = await AddShiftAsync(db, desk.UserId, Future(1, 12), Future(1, 15), "Lifeguard", "Pool");
            overlap.Notes = "Cover";
            await db.SaveChangesAsync();
            await AddRequirementAsync(db, "Lifeguard", "Lifeguard Cert");
        }

        var cut = Open(manager);
        ListMode(cut);

        StringAssert.Contains(cut.Markup, "Pool - Cover");
        StringAssert.Contains(cut.Markup, "Overlaps another shift");
        StringAssert.Contains(cut.Markup, "Missing certification: Lifeguard Cert.");
        StringAssert.Contains(cut.Markup, "Staff role is Front Desk Associate.");
        StringAssert.Contains(cut.Markup, "Needs attention");
        StringAssert.Contains(cut.Markup, "is double-booked");
    }

    [TestMethod]
    public async Task ListMode_ShowsNoShiftsMessage_AndTheDateWindowControlsApply()
    {
        var (_, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(10, 9), Future(10, 13));
        }

        var cut = Open(desk);
        ListMode(cut);
        Assert.IsFalse(cut.Markup.Contains("No shifts in this period."));
        WaitFor(cut, "Front Desk Associate");
        await Task.Delay(1500); // let the list-mode reload settle so it can't overwrite the filtered one

        Set(cut, "#days", "7");
        WaitFor(cut, "No shifts in this period.");

        Set(cut, "#days", "30");
        WaitForGone(cut, "No shifts in this period.");

        Set(cut, "#from", Future(20, 0).ToString("yyyy-MM-dd"));
        WaitFor(cut, "No shifts in this period.");
    }

    [TestMethod]
    public async Task OnlyMyShifts_FiltersTheTeamSchedule()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(1, 9), Future(1, 13));
            await AddShiftAsync(db, manager.UserId, Future(2, 9), Future(2, 12), "Manager", "Office");
        }

        var cut = Open(desk);
        ListMode(cut);
        StringAssert.Contains(cut.Markup, "Office");

        Set(cut, "#mineOnly", true);

        WaitForGone(cut, "Office");
        StringAssert.Contains(cut.Markup, "Front desk");
    }

    [TestMethod]
    public async Task CalendarMode_ShowsShiftsAsEvents_AndNavigatesMonths()
    {
        var (_, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(0, 9), Future(0, 13));
        }

        var cut = Open(desk);

        Assert.AreEqual(1, cut.FindAll("button.wc-cal-event").Count);
        StringAssert.Contains(cut.Markup, DateTime.Today.ToString("MMMM yyyy"));
        StringAssert.Contains(cut.Markup, "Your shift");

        cut.InvokeAsync(() => cut.Find("button[aria-label='Next month']").Click()).GetAwaiter().GetResult();
        WaitFor(cut, DateTime.Today.AddMonths(1).ToString("MMMM yyyy"));
        Assert.AreEqual(0, cut.FindAll("button.wc-cal-event").Count);

        cut.InvokeAsync(() => cut.Find("button[aria-label='Previous month']").Click()).GetAwaiter().GetResult();
        cut.InvokeAsync(() => cut.Find("button[aria-label='Previous month']").Click()).GetAwaiter().GetResult();
        WaitFor(cut, DateTime.Today.AddMonths(-1).ToString("MMMM yyyy"));

        Press(cut, "Today");
        WaitFor(cut, DateTime.Today.ToString("MMMM yyyy"));
        WaitFor(cut, "wc-cal-event");
    }

    [TestMethod]
    public async Task CalendarMode_ColorsConflictsAndWarnings_AndEmployeesCannotEdit()
    {
        var (_, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(0, 8), Future(0, 12), "Lifeguard", "Pool");
            await AddShiftAsync(db, desk.UserId, Future(0, 11), Future(0, 14), "Front Desk Associate", "Front desk");
            await AddRequirementAsync(db, "Lifeguard", "Lifeguard Cert");
        }

        var cut = Open(desk);

        StringAssert.Contains(cut.Markup, "wc-ev-danger");
        Assert.AreEqual(0, cut.FindAll("div.wc-cal-day button").Count(b => b.TextContent.Trim() == "Edit"));
    }

    [TestMethod]
    public async Task CalendarMode_WithAWarningOnly_UsesTheWarningColour()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(0, 8), Future(0, 12), "Manager", "Office");
        }

        var cut = Open(manager);

        StringAssert.Contains(cut.Markup, "wc-ev-warning");
    }

    [TestMethod]
    public async Task CalendarMode_ClickingAShiftAsAManager_OpensTheEditForm()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(0, 9), Future(0, 13), "Front Desk Associate", "Front desk");
        }

        var cut = Open(manager);
        cut.InvokeAsync(() => cut.Find("button.wc-cal-event").Click()).GetAwaiter().GetResult();

        WaitFor(cut, "Change shift");
        Assert.AreEqual("Front desk", cut.Find("#shZone").GetAttribute("value"));
    }

    [TestMethod]
    public async Task ShiftForm_OpensEmpty_AndCancelClosesIt()
    {
        var (manager, _) = await TeamAsync();
        var cut = Open(manager);

        Press(cut, "+ Assign a shift");

        WaitFor(cut, "Assign a shift");
        Assert.AreEqual(1, cut.FindAll("#shift-form").Count);
        Assert.AreEqual("8", cut.Find("#shHours").GetAttribute("value"));
        StringAssert.Contains(cut.Find("#shift-form").TextContent, "Assign shift");

        cut.InvokeAsync(() => cut.Find("#shift-form button.btn-link").Click()).GetAwaiter().GetResult();
        Assert.AreEqual(0, cut.FindAll("#shift-form").Count);
    }

    [TestMethod]
    public async Task ShiftForm_ListsStaffWithTheirStatusWhenNotActive()
    {
        var (manager, _) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddStaffAsync(db, "Personal Trainer", StaffStatus.OnLeave, "Lee Leave");
            await AddStaffAsync(db, "Personal Trainer", StaffStatus.Inactive, "Ian Inactive");
        }

        var cut = Open(manager);
        Press(cut, "+ Assign a shift");

        StringAssert.Contains(cut.Find("#shStaff").TextContent, "Lee Leave (Personal Trainer) - OnLeave");
        StringAssert.Contains(cut.Find("#shStaff").TextContent, "Ian Inactive (Personal Trainer) - Inactive");
        StringAssert.Contains(cut.Find("#shStaff").TextContent, "Dana Desk (Front Desk Associate)");
    }

    [TestMethod]
    public async Task Save_AssignsTheShift_AndReportsIt()
    {
        var (manager, desk) = await TeamAsync();
        var cut = Open(manager);
        Press(cut, "+ Assign a shift");
        FillShift(cut, desk, "Front Desk Associate", "Front desk", Future(1, 9), "4", "Opening");

        Press(cut, "Assign shift");

        WaitFor(cut, "Shift assigned for Dana Desk.");
        StringAssert.Contains(cut.Markup, "alert-success");
        Assert.AreEqual(0, cut.FindAll("#shift-form").Count);
        var saved = (await ShiftsAsync()).Single();
        Assert.AreEqual(desk.UserId, saved.StaffId);
        Assert.AreEqual(Future(1, 13), saved.ShiftEnd);
        Assert.AreEqual("Opening", saved.Notes);
    }

    [TestMethod]
    public async Task Save_WithConcerns_SavesAndListsTheWarnings()
    {
        var (manager, desk) = await TeamAsync();
        var cut = Open(manager);
        Press(cut, "+ Assign a shift");
        FillShift(cut, desk, "Manager", "Office", Future(1, 6), "12");

        Press(cut, "Assign shift");

        WaitFor(cut, "Shift assigned for Dana Desk.");
        StringAssert.Contains(cut.Markup, "alert-warning");
        StringAssert.Contains(cut.Markup, "Dana Desk's role is Front Desk Associate, not Manager.");
        StringAssert.Contains(cut.Markup, "long shift");
        Assert.AreEqual(1, (await ShiftsAsync()).Count);
    }

    [TestMethod]
    public async Task Save_WithAnInvalidForm_KeepsItOpenWithTheReason()
    {
        var (manager, _) = await TeamAsync();
        var cut = Open(manager);
        Press(cut, "+ Assign a shift");

        Press(cut, "Assign shift");

        WaitFor(cut, "Choose a staff member.");
        StringAssert.Contains(cut.Find("#shift-form").InnerHtml, "alert-danger");
        Assert.AreEqual(1, cut.FindAll("#shift-form").Count);
        Assert.AreEqual(0, (await ShiftsAsync()).Count);
    }

    [TestMethod]
    public async Task Save_WithAClearedStartTime_AsksForACompleteOne()
    {
        var (manager, desk) = await TeamAsync();
        var cut = Open(manager);
        Press(cut, "+ Assign a shift");
        FillShift(cut, desk, "Front Desk Associate", "Front desk", Future(1, 9));
        Set(cut, "#shStart", string.Empty);

        Press(cut, "Assign shift");
        WaitFor(cut, "Enter a complete start date and time.");

        Press(cut, "Check for conflicts");
        WaitFor(cut, "Enter a complete start date and time.");
        Assert.AreEqual(0, (await ShiftsAsync()).Count);

        Set(cut, "#shStart", Future(1, 9).ToString(StartFormat));
        Press(cut, "Assign shift");
        WaitFor(cut, "Shift assigned");
    }

    [TestMethod]
    public async Task CheckForConflicts_ReportsCleanWarningsAndConflicts()
    {
        var (manager, desk) = await TeamAsync();
        var cut = Open(manager);
        Press(cut, "+ Assign a shift");
        FillShift(cut, desk, "Front Desk Associate", "Front desk", Future(1, 9));

        Press(cut, "Check for conflicts");
        WaitFor(cut, "No conflicts.");
        StringAssert.Contains(cut.Find("#shift-form").InnerHtml, "alert-success");

        Set(cut, "#shRole", "Manager");
        Press(cut, "Check for conflicts");
        WaitFor(cut, "No conflicts. Warnings:");
        StringAssert.Contains(cut.Find("#shift-form").TextContent, "not Manager");

        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(1, 10), Future(1, 12));
        }

        Press(cut, "Check for conflicts");
        WaitFor(cut, "already has a shift that overlaps this one");
        StringAssert.Contains(cut.Find("#shift-form").InnerHtml, "alert-danger");
        Assert.AreEqual(1, (await ShiftsAsync()).Count);
    }

    [TestMethod]
    public async Task EditingAShift_ChangesItInPlace()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(1, 9), Future(1, 13), "Front Desk Associate", "Front desk");
        }

        var cut = Open(manager);
        ListMode(cut);
        PressInRow(cut, "Dana Desk", "Edit");
        WaitFor(cut, "Change shift");
        Assert.AreEqual("4", cut.Find("#shHours").GetAttribute("value"));
        Set(cut, "#shZone", "Lobby");

        Press(cut, "Save changes");

        WaitFor(cut, "Shift updated for Dana Desk.");
        var shift = (await ShiftsAsync()).Single();
        Assert.AreEqual("Lobby", shift.LocationZone);
    }

    [TestMethod]
    public async Task EditingAShift_ThatWasRemovedMeanwhile_ShowsTheError()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(1, 9), Future(1, 13));
        }

        var cut = Open(manager);
        ListMode(cut);
        PressInRow(cut, "Dana Desk", "Edit");
        WaitFor(cut, "Change shift");
        await using (var db = NewContext())
        {
            await db.StaffSchedules.ExecuteDeleteAsync();
        }

        Press(cut, "Save changes");

        WaitFor(cut, "That shift no longer exists.");
    }

    [TestMethod]
    public async Task RemovingAShift_DeletesIt()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(1, 9), Future(1, 13));
        }

        var cut = Open(manager);
        ListMode(cut);
        PressInRow(cut, "Dana Desk", "Remove");

        WaitFor(cut, "Shift removed for Dana Desk.");
        Assert.AreEqual(0, (await ShiftsAsync()).Count);
        StringAssert.Contains(cut.Markup, "No shifts in this period.");
    }

    [TestMethod]
    public async Task RemovingAShiftThatIsAlreadyGone_ShowsTheError()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(1, 9), Future(1, 13));
        }

        var cut = Open(manager);
        ListMode(cut);
        await using (var db = NewContext())
        {
            await db.StaffSchedules.ExecuteDeleteAsync();
        }

        PressInRow(cut, "Dana Desk", "Remove");

        WaitFor(cut, "That shift no longer exists.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task ActionsAfterLosingTheManagerRole_AreRefused()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddShiftAsync(db, desk.UserId, Future(1, 9), Future(1, 13));
        }

        var cut = Open(manager);
        ListMode(cut);
        await using (var db = NewContext())
        {
            await db.Staff.Where(s => s.UserId == manager.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Role, "Front Desk Associate"));
        }

        PressInRow(cut, "Dana Desk", "Remove");

        WaitFor(cut, "don't have permission to manage staff schedules");
    }

    [TestMethod]
    public async Task Certifications_ListCurrentExpiredAndLegacyEntries()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await db.Staff.Where(s => s.UserId == desk.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Certification, "Legacy CPR"));
            await AddCertificationAsync(db, desk.UserId, "First Aid");
            await AddCertificationAsync(db, desk.UserId, "Lifeguard", DateTime.Today.AddDays(90));
            await AddCertificationAsync(db, desk.UserId, "Old Training", DateTime.Today.AddDays(-30));
        }

        var cut = Open(manager);

        StringAssert.Contains(cut.Markup, "Legacy CPR");
        StringAssert.Contains(cut.Markup, "First Aid");
        StringAssert.Contains(cut.Markup, DateTime.Today.AddDays(90).ToString("MMM d, yyyy"));
        StringAssert.Contains(cut.Markup, "Expired " + DateTime.Today.AddDays(-30).ToString("MMM d, yyyy"));
        StringAssert.Contains(cut.Markup, "No expiry");
    }

    [TestMethod]
    public async Task Certifications_ForAnEmployee_ShowOnlyTheirOwn_WithoutRemoveButtons()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddCertificationAsync(db, desk.UserId, "Desk Cert");
            await AddCertificationAsync(db, manager.UserId, "Manager Cert");
            await db.Staff.Where(s => s.UserId == desk.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Certification, "Legacy CPR"));
        }

        var cut = Open(desk);

        StringAssert.Contains(cut.Markup, "Desk Cert");
        StringAssert.Contains(cut.Markup, "Legacy CPR");
        Assert.IsFalse(cut.Markup.Contains("Manager Cert"));
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Remove"));
    }

    [TestMethod]
    public async Task RecordingACertification_AddsIt_AndClearsTheForm()
    {
        var (manager, desk) = await TeamAsync();
        var cut = Open(manager);
        Set(cut, "select[aria-label='Staff member']", desk.UserId.ToString());
        Set(cut, "input[aria-label='Certification name']", "CPR Certified");
        Set(cut, "input[aria-label='Issued on']", DateTime.Today.AddDays(-10).ToString("yyyy-MM-dd"));
        Set(cut, "input[aria-label='Expires on']", DateTime.Today.AddDays(300).ToString("yyyy-MM-dd"));

        Press(cut, "Record");

        WaitFor(cut, "CPR Certified recorded for Dana Desk.");
        cut.WaitForAssertion(() => Assert.AreEqual(string.Empty, cut.Find("input[aria-label='Certification name']").GetAttribute("value") ?? string.Empty), Patience);
        await using var db = NewContext();
        Assert.AreEqual(1, await db.StaffCertifications.CountAsync(c => c.StaffId == desk.UserId && c.Name == "CPR Certified"));
    }

    [TestMethod]
    public async Task RecordingACertification_WithBadInput_ShowsTheErrorsAndKeepsTheForm()
    {
        var (manager, desk) = await TeamAsync();
        var cut = Open(manager);

        Press(cut, "Record");
        WaitFor(cut, "Enter a certification name");

        Set(cut, "input[aria-label='Certification name']", "CPR Certified");
        Press(cut, "Record");
        WaitFor(cut, "Choose a staff member.");

        Set(cut, "select[aria-label='Staff member']", desk.UserId.ToString());
        Set(cut, "input[aria-label='Issued on']", DateTime.Today.ToString("yyyy-MM-dd"));
        Set(cut, "input[aria-label='Expires on']", DateTime.Today.AddDays(-5).ToString("yyyy-MM-dd"));
        Press(cut, "Record");
        WaitFor(cut, "can't expire before it was issued");
        StringAssert.Contains(cut.Markup, "alert-danger");
        Assert.AreEqual("CPR Certified", cut.Find("input[aria-label='Certification name']").GetAttribute("value"));
    }

    [TestMethod]
    public async Task RemovingACertification_DeletesIt()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddCertificationAsync(db, desk.UserId, "Remove Me Cert");
        }

        var cut = Open(manager);
        PressInRow(cut, "Remove Me Cert", "Remove");

        WaitFor(cut, "Certification removed.");
        WaitForGone(cut, "Remove Me Cert");
    }

    [TestMethod]
    public async Task RemovingACertificationThatIsGone_ShowsTheError()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddCertificationAsync(db, desk.UserId, "Ghost Cert");
        }

        var cut = Open(manager);
        await using (var db = NewContext())
        {
            await db.StaffCertifications.ExecuteDeleteAsync();
        }

        PressInRow(cut, "Ghost Cert", "Remove");

        WaitFor(cut, "That certification no longer exists.");
    }

    [TestMethod]
    public async Task Requirements_ListedForEveryone_ButEditableOnlyByManagers()
    {
        var (manager, desk) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddRequirementAsync(db, "Lifeguard", "Water Safety");
        }

        var asDesk = Open(desk);
        StringAssert.Contains(asDesk.Markup, "Water Safety");
        Assert.AreEqual(0, asDesk.FindAll("button").Count(b => b.TextContent.Trim() == "Remove"));

        var asManager = Open(manager);
        PressInRow(asManager, "Water Safety", "Remove");
        WaitFor(asManager, "Requirement removed.");
    }

    [TestMethod]
    public async Task AddingARequirement_ShowsItAndClearsTheCertificationBox()
    {
        var (manager, _) = await TeamAsync();
        var cut = Open(manager);
        Set(cut, "input[aria-label='Role']", "Lifeguard");
        Set(cut, "input[aria-label='Required certification']", "Water Safety");

        Press(cut, "Add");

        WaitFor(cut, "Lifeguard now requires Water Safety.");
        cut.WaitForAssertion(() => Assert.AreEqual(string.Empty, cut.Find("input[aria-label='Required certification']").GetAttribute("value") ?? string.Empty), Patience);
        StringAssert.Contains(cut.Find("div.col-lg-5 table").TextContent, "Water Safety");

        Set(cut, "input[aria-label='Required certification']", "Water Safety");
        Press(cut, "Add");
        WaitFor(cut, "Lifeguard already requires Water Safety.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task AddingARequirement_WithoutARole_ShowsTheError()
    {
        var (manager, _) = await TeamAsync();
        var cut = Open(manager);

        Press(cut, "Add");

        WaitFor(cut, "Choose a role and enter a certification");
    }

    [TestMethod]
    public async Task RemovingARequirementThatIsGone_ShowsTheError()
    {
        var (manager, _) = await TeamAsync();
        await using (var db = NewContext())
        {
            await AddRequirementAsync(db, "Lifeguard", "Gone Cert");
        }

        var cut = Open(manager);
        await using (var db = NewContext())
        {
            await db.RoleRequirements.ExecuteDeleteAsync();
        }

        PressInRow(cut, "Gone Cert", "Remove");

        WaitFor(cut, "That requirement no longer exists.");
    }
}
