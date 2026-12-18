using Bunit;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using WCTests.Infrastructure;
using static WCTests.Scheduling.SchedulingTestData;
using TrainerSchedulePage = Wellness_Center_Management_System.Components.Pages.TrainerSchedule;

namespace WCTests.Pages;

[TestClass]
public sealed class TrainerSchedulePageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<TrainerSchedulePage> Open(User user)
    {
        SignIn(user);
        var cut = Ctx.Render<TrainerSchedulePage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<TrainerSchedulePage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void PressInRow(IRenderedComponent<TrainerSchedulePage> cut, string rowText, string text) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("tr").Where(r => r.TextContent.Contains(rowText))
            .SelectMany(r => r.QuerySelectorAll("button")).First(b => b.TextContent.Trim() == text).Click()).GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<TrainerSchedulePage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void Set(IRenderedComponent<TrainerSchedulePage> cut, string selector, object value) =>
        cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult();

    private static void FillWindow(IRenderedComponent<TrainerSchedulePage> cut, DateTime date, string from, string to)
    {
        Set(cut, "#avail-date", date.ToString("yyyy-MM-dd"));
        Set(cut, "#avail-start", from + ":00");
        Set(cut, "#avail-end", to + ":00");
    }

    private async Task<Staff> TrainerAsync(string name = "Tess Trainer")
    {
        await using var db = NewContext();
        return await AddTrainerAsync(db, name);
    }

    [TestMethod]
    public async Task Page_ForAStaffMemberWhoIsNotATrainer_ExplainsWhoCanUseIt()
    {
        await using var db = NewContext();
        var desk = await AddFrontDeskAsync(db);

        var cut = Open(desk);

        StringAssert.Contains(cut.Markup, "Only trainers and managers can manage trainer schedules.");
        Assert.AreEqual(0, cut.FindAll("#trainer").Count);
    }

    [TestMethod]
    public void Page_WithoutASignedInUser_ShowsTheSameExplanation()
    {
        SignOut();
        var cut = Ctx.Render<TrainerSchedulePage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);

        StringAssert.Contains(cut.Markup, "Only trainers and managers can manage trainer schedules.");
    }

    [TestMethod]
    public async Task Page_ForAManagerWithNoTrainersOnStaff_ShowsNoPicker()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var cut = Open(manager);

        StringAssert.Contains(cut.Markup, "Only trainers and managers can manage trainer schedules.");
    }

    [TestMethod]
    public async Task Page_ForATrainer_ShowsOnlyTheirOwnInformationAndNoPicker()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            await AddTrainerAsync(db, "Other Trainer");
            await db.Staff.Where(s => s.UserId == trainer.UserId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Bio, "Ten years coaching.")
                .SetProperty(x => x.Specialties, "Strength, Mobility")
                .SetProperty(x => x.Certification, "NASM-CPT"));
        }

        var cut = Open(trainer);

        StringAssert.Contains(cut.Markup, "Set when you can be booked, and manage your upcoming appointments.");
        Assert.AreEqual(0, cut.FindAll("#trainer").Count);
        Assert.AreEqual("Strength, Mobility", cut.Find("#specialties").GetAttribute("value"));
        Assert.AreEqual("NASM-CPT", cut.Find("#certification").GetAttribute("value"));
        StringAssert.Contains(cut.Find("#bio").GetAttribute("value") ?? cut.Find("#bio").TextContent, "Ten years coaching.");
    }

    [TestMethod]
    public async Task Page_ForAManager_ListsEveryTrainerAndStartsWithTheFirst()
    {
        await using (var db = NewContext())
        {
            await AddTrainerAsync(db, "Zed Trainer");
            await AddTrainerAsync(db, "Abe Trainer");
        }

        Staff manager;
        await using (var db = NewContext())
        {
            manager = await AddManagerAsync(db);
        }

        var cut = Open(manager);

        var options = cut.FindAll("#trainer option").Select(o => o.TextContent.Trim()).ToList();
        CollectionAssert.AreEqual(new[] { "Abe Trainer", "Zed Trainer" }, options);
        Assert.AreEqual(2, options.Count);
        Assert.IsFalse(cut.Markup.Contains("Set when you can be booked"));
    }

    [TestMethod]
    public async Task Manager_SwitchingTrainers_LoadsThatTrainersDetails_AndIgnoresUnknownChoices()
    {
        Staff manager;
        Staff second;
        await using (var db = NewContext())
        {
            var first = await AddTrainerAsync(db, "Abe Trainer");
            second = await AddTrainerAsync(db, "Zed Trainer");
            manager = await AddManagerAsync(db);
            await db.Staff.Where(s => s.UserId == second.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Specialties, "Boxing"));
            await AddAvailabilityAsync(db, second.UserId, Future(3, 9), Future(3, 12));
        }

        var cut = Open(manager);
        Press(cut, "List");
        StringAssert.Contains(cut.Markup, "No upcoming availability.");

        Set(cut, "#trainer", second.UserId.ToString());
        WaitFor(cut, "Boxing".Length > 0 ? "Upcoming availability" : "");
        cut.WaitForAssertion(() => Assert.AreEqual("Boxing", cut.Find("#specialties").GetAttribute("value")), Patience);
        Assert.IsFalse(cut.Markup.Contains("No upcoming availability."));

        Set(cut, "#trainer", "999999");
        Set(cut, "#trainer", "not-a-number");
        Assert.AreEqual("Boxing", cut.Find("#specialties").GetAttribute("value"));
    }

    [TestMethod]
    public async Task Manager_ChangingTrainer_ClearsAnyPreviousMessage()
    {
        Staff manager;
        Staff second;
        await using (var db = NewContext())
        {
            await AddTrainerAsync(db, "Abe Trainer");
            second = await AddTrainerAsync(db, "Zed Trainer");
            manager = await AddManagerAsync(db);
        }

        var cut = Open(manager);
        Press(cut, "Save information");
        WaitFor(cut, "Trainer information saved.");

        Set(cut, "#trainer", second.UserId.ToString());

        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains("Trainer information saved.")), Patience);
    }

    [TestMethod]
    public async Task SaveInformation_StoresTrimmedValues_AndBlanksBecomeNull()
    {
        var trainer = await TrainerAsync();
        var cut = Open(trainer);
        Set(cut, "#specialties", "  Yoga, Pilates  ");
        Set(cut, "#certification", "  ");
        Set(cut, "#bio", "  Friendly.  ");

        Press(cut, "Save information");

        WaitFor(cut, "Trainer information saved.");
        StringAssert.Contains(cut.Markup, "alert-success");
        await using var db = NewContext();
        var saved = await db.Staff.AsNoTracking().SingleAsync(s => s.UserId == trainer.UserId);
        Assert.AreEqual("Yoga, Pilates", saved.Specialties);
        Assert.AreEqual("Friendly.", saved.Bio);
        Assert.IsTrue(string.IsNullOrEmpty(saved.Certification));
    }

    [TestMethod]
    public async Task SaveInformation_AfterLosingTheTrainerRole_IsRefused()
    {
        var trainer = await TrainerAsync();
        var cut = Open(trainer);
        await using (var db = NewContext())
        {
            await db.Staff.Where(s => s.UserId == trainer.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Role, "Front Desk Associate"));
        }

        Press(cut, "Save information");

        WaitFor(cut, "You can't edit this trainer's information.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task AddWindow_SavesIt_AndShowsItInTheList()
    {
        var trainer = await TrainerAsync();
        var cut = Open(trainer);
        var day = DateTime.Today.AddDays(3);
        FillWindow(cut, day, "09:00", "12:00");

        Press(cut, "Add window");

        WaitFor(cut, "Availability added.");
        Press(cut, "List");
        StringAssert.Contains(cut.Markup, "9:00 AM");
        StringAssert.Contains(cut.Markup, "12:00 PM");
        StringAssert.Contains(cut.Markup, day.ToString("dddd, MMM d, yyyy"));
        await using var db = NewContext();
        Assert.AreEqual(1, await db.TrainerAvailabilities.CountAsync(a => a.TrainerId == trainer.UserId));
    }

    [TestMethod]
    public async Task AddWindow_WithAnEndBeforeTheStart_ExplainsTheRule()
    {
        var trainer = await TrainerAsync();
        var cut = Open(trainer);
        FillWindow(cut, DateTime.Today.AddDays(2), "15:00", "10:00");

        Press(cut, "Add window");

        WaitFor(cut, "The end time must be after the start time, on the same day, and no more than 12 hours later.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task AddWindow_LongerThanTwelveHours_IsRefused()
    {
        var trainer = await TrainerAsync();
        var cut = Open(trainer);
        FillWindow(cut, DateTime.Today.AddDays(2), "06:00", "20:00");

        Press(cut, "Add window");

        WaitFor(cut, "no more than 12 hours later");
    }

    [TestMethod]
    public async Task AddWindow_InThePast_IsRefused()
    {
        var trainer = await TrainerAsync();
        var cut = Open(trainer);
        FillWindow(cut, DateTime.Today.AddDays(-2), "09:00", "12:00");

        Press(cut, "Add window");

        WaitFor(cut, "That window has already ended.");
    }

    [TestMethod]
    public async Task AddWindow_OverlappingAnExistingOne_IsRefused()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            await AddAvailabilityAsync(db, trainer.UserId, Future(4, 9), Future(4, 12));
        }

        var cut = Open(trainer);
        FillWindow(cut, DateTime.Today.AddDays(4), "11:00", "14:00");

        Press(cut, "Add window");

        WaitFor(cut, "That overlaps a window you already have.");
    }

    [TestMethod]
    public async Task AddWindow_AfterLosingTheTrainerRole_IsRefused()
    {
        var trainer = await TrainerAsync();
        var cut = Open(trainer);
        await using (var db = NewContext())
        {
            await db.Staff.Where(s => s.UserId == trainer.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Role, "Front Desk Associate"));
        }

        Press(cut, "Add window");

        WaitFor(cut, "You can't change this trainer's availability.");
    }

    [TestMethod]
    public async Task ListView_ShowsEmptyStates()
    {
        var trainer = await TrainerAsync();
        var cut = Open(trainer);

        Press(cut, "List");

        StringAssert.Contains(cut.Markup, "No upcoming availability. Members can't book until you add some.");
        StringAssert.Contains(cut.Markup, "No upcoming appointments.");
        Assert.IsFalse(cut.Markup.Contains("Recent history"));
    }

    [TestMethod]
    public async Task ListView_RemoveWindow_DeletesIt()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            await AddAvailabilityAsync(db, trainer.UserId, Future(4, 9), Future(4, 12));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        Press(cut, "Remove");

        WaitFor(cut, "Availability removed.");
        StringAssert.Contains(cut.Markup, "No upcoming availability.");
    }

    [TestMethod]
    public async Task ListView_RemoveWindowWithAnAppointment_IsRefused()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAvailabilityAsync(db, trainer.UserId, Future(4, 9), Future(4, 12));
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(4, 10));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        PressInRow(cut, "9:00 AM", "Remove");

        WaitFor(cut, "That window has appointments in it. Cancel them first, then remove the window.");
    }

    [TestMethod]
    public async Task ListView_RemoveWindowThatIsGone_SaysSo()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            await AddAvailabilityAsync(db, trainer.UserId, Future(4, 9), Future(4, 12));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        await using (var db = NewContext())
        {
            await db.TrainerAvailabilities.ExecuteDeleteAsync();
        }

        Press(cut, "Remove");

        WaitFor(cut, "That window no longer exists.");
    }

    [TestMethod]
    public async Task ListView_RemoveWindowAfterLosingTheTrainerRole_IsRefused()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            await AddAvailabilityAsync(db, trainer.UserId, Future(4, 9), Future(4, 12));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        await using (var db = NewContext())
        {
            var other = await AddTrainerAsync(db, "Other Trainer");
            await db.TrainerAvailabilities.ExecuteUpdateAsync(s => s.SetProperty(x => x.TrainerId, other.UserId));
        }

        Press(cut, "Remove");

        WaitFor(cut, "You can't change this trainer's availability.");
    }

    [TestMethod]
    public async Task ListView_ShowsUpcomingAppointments_WithTheRightButtonForEach()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var future = await AddMemberAsync(db, name: "Future Fiona");
            var started = await AddMemberAsync(db, name: "Started Sam");
            await AddAppointmentAsync(db, future.UserId, trainer.UserId, Future(2, 10), 45, sessionType: "Mobility");
            await AddAppointmentAsync(db, started.UserId, trainer.UserId, DateTime.Now.AddMinutes(-20), 60);
        }

        var cut = Open(trainer);
        Press(cut, "List");

        var futureRow = cut.FindAll("tr").First(r => r.TextContent.Contains("Future Fiona"));
        StringAssert.Contains(futureRow.TextContent, "(45 min)");
        StringAssert.Contains(futureRow.TextContent, "Mobility");
        Assert.AreEqual("Cancel", futureRow.QuerySelector("button")!.TextContent.Trim());
        var startedRow = cut.FindAll("tr").First(r => r.TextContent.Contains("Started Sam"));
        Assert.AreEqual("Mark completed", startedRow.QuerySelector("button")!.TextContent.Trim());
        Assert.IsTrue(cut.Markup.IndexOf("Started Sam") < cut.Markup.IndexOf("Future Fiona"));
    }

    [TestMethod]
    public async Task ListView_CancelAnAppointment_ReopensTheTime()
    {
        var trainer = await TrainerAsync();
        TrainerAppointment appointment;
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(2, 10));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        Press(cut, "Cancel");

        WaitFor(cut, "Appointment cancelled. The time is open for booking again.");
        StringAssert.Contains(cut.Markup, "Recent history");
        await using var check = NewContext();
        Assert.AreEqual(TrainerAppointmentStatus.Cancelled, (await check.TrainerAppointments.SingleAsync(a => a.AppointmentId == appointment.AppointmentId)).Status);
    }

    [TestMethod]
    public async Task ListView_CancelAnAppointmentThatStartedMeanwhile_IsRefused()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddMinutes(30));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        await using (var db = NewContext())
        {
            await db.TrainerAppointments.ExecuteUpdateAsync(s => s.SetProperty(x => x.DateTime, DateTime.Now.AddMinutes(-5)));
        }

        Press(cut, "Cancel");

        WaitFor(cut, "That appointment has already started.");
    }

    [TestMethod]
    public async Task ListView_CancelAnAppointmentAlreadyHandled_IsRefused()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(2, 10));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        await using (var db = NewContext())
        {
            await db.TrainerAppointments.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, TrainerAppointmentStatus.Completed));
        }

        Press(cut, "Cancel");

        WaitFor(cut, "That appointment was already cancelled or completed.");
    }

    [TestMethod]
    public async Task ListView_CancelAnAppointmentReassignedToSomeoneElse_IsRefused()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(2, 10));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        await using (var db = NewContext())
        {
            var other = await AddTrainerAsync(db, "Other Trainer");
            await db.TrainerAppointments.ExecuteUpdateAsync(s => s.SetProperty(x => x.TrainerId, other.UserId));
        }

        Press(cut, "Cancel");

        WaitFor(cut, "You can't cancel this appointment.");
    }

    [TestMethod]
    public async Task ListView_CancelAnAppointmentThatWasDeleted_SaysItCouldNotBeFound()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(2, 10));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        await using (var db = NewContext())
        {
            await db.TrainerAppointments.ExecuteDeleteAsync();
        }

        Press(cut, "Cancel");

        WaitFor(cut, "That appointment could not be found.");
    }

    [TestMethod]
    public async Task ListView_MarkAStartedAppointmentCompleted_MovesItToHistory()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddMinutes(-20));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        Press(cut, "Mark completed");

        WaitFor(cut, "Appointment marked as completed.");
        StringAssert.Contains(cut.Markup, "Recent history");
        StringAssert.Contains(cut.Markup, "No upcoming appointments.");
        StringAssert.Contains(cut.Find("h2.h4 ~ div table, div.section-card:last-of-type table").TextContent, "Completed");
    }

    [TestMethod]
    public async Task ListView_CompleteAnAppointmentThatWasMovedLater_IsRefused()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddMinutes(-20));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        await using (var db = NewContext())
        {
            await db.TrainerAppointments.ExecuteUpdateAsync(s => s.SetProperty(x => x.DateTime, DateTime.Now.AddHours(3)));
        }

        Press(cut, "Mark completed");

        WaitFor(cut, "That appointment hasn't started yet.");
    }

    [TestMethod]
    public async Task ListView_CompleteAnAppointmentAlreadyHandled_IsRefused()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddMinutes(-20));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        await using (var db = NewContext())
        {
            await db.TrainerAppointments.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, TrainerAppointmentStatus.Cancelled));
        }

        Press(cut, "Mark completed");

        WaitFor(cut, "That appointment was already cancelled or completed.");
    }

    [TestMethod]
    public async Task ListView_CompleteAnAppointmentReassigned_IsRefused()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddMinutes(-20));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        await using (var db = NewContext())
        {
            var other = await AddTrainerAsync(db, "Other Trainer");
            await db.TrainerAppointments.ExecuteUpdateAsync(s => s.SetProperty(x => x.TrainerId, other.UserId));
        }

        Press(cut, "Mark completed");

        WaitFor(cut, "You can't update this appointment.");
    }

    [TestMethod]
    public async Task ListView_CompleteAnAppointmentThatWasDeleted_SaysItCouldNotBeFound()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddMinutes(-20));
        }

        var cut = Open(trainer);
        Press(cut, "List");
        await using (var db = NewContext())
        {
            await db.TrainerAppointments.ExecuteDeleteAsync();
        }

        Press(cut, "Mark completed");

        WaitFor(cut, "That appointment could not be found.");
    }

    [TestMethod]
    public async Task History_ShowsTheTwentyMostRecentFinishedAppointments()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            for (var i = 1; i <= 22; i++)
            {
                await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Today.AddDays(-i).AddHours(10),
                    status: i % 2 == 0 ? TrainerAppointmentStatus.Completed : TrainerAppointmentStatus.Cancelled);
            }
        }

        var cut = Open(trainer);
        Press(cut, "List");

        var history = cut.FindAll("div.section-card").Last();
        Assert.AreEqual(20, history.QuerySelectorAll("tbody tr").Length);
        StringAssert.Contains(history.TextContent, "Cancelled");
        StringAssert.Contains(history.TextContent, "Completed");
    }

    [TestMethod]
    public async Task CalendarView_ShowsWindowsAndAppointmentsAsEvents_AndTheViewsToggle()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            var start = DateTime.Now.AddMinutes(5);
            await AddAvailabilityAsync(db, trainer.UserId, start, start.AddHours(3));
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, start.AddMinutes(60), 30, TrainerAppointmentStatus.Scheduled, "Mobility");
        }

        var cut = Open(trainer);

        StringAssert.Contains(cut.Markup, "Availability windows can be removed from the calendar.");
        StringAssert.Contains(cut.Markup, "Open availability");
        StringAssert.Contains(cut.Markup, "Booked appointment");
        StringAssert.Contains(cut.Markup, "wc-ev-primary");
        StringAssert.Contains(cut.Markup, "wc-ev-warning");
        StringAssert.Contains(cut.Markup, "Mia Member");

        Press(cut, "List");
        StringAssert.Contains(cut.Markup, "Upcoming availability");
        Press(cut, "Calendar");
        StringAssert.Contains(cut.Markup, "Availability windows can be removed");
    }

    [TestMethod]
    public async Task CalendarView_ColoursCompletedAndCancelledAppointments_AndNavigatesMonths()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddMinutes(-90), 30, TrainerAppointmentStatus.Completed);
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddMinutes(-200), 30, TrainerAppointmentStatus.Cancelled);
        }

        var cut = Open(trainer);

        StringAssert.Contains(cut.Markup, "wc-ev-success");
        StringAssert.Contains(cut.Markup, "wc-ev-secondary");

        cut.InvokeAsync(() => cut.Find("button[aria-label='Next month']").Click()).GetAwaiter().GetResult();
        WaitFor(cut, DateTime.Today.AddMonths(1).ToString("MMMM yyyy"));
    }

    [TestMethod]
    public async Task CalendarView_RemoveWindowFromTheDayPanel_DeletesIt_AndShowsTheMessage()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var start = DateTime.Now.AddMinutes(5);
            await AddAvailabilityAsync(db, trainer.UserId, start, start.AddHours(2));
        }

        var cut = Open(trainer);
        cut.InvokeAsync(() => cut.Find("button.wc-cal-event").Click()).GetAwaiter().GetResult();

        WaitFor(cut, "Availability removed.");
        await using var db2 = NewContext();
        Assert.AreEqual(0, await db2.TrainerAvailabilities.CountAsync());
    }

    [TestMethod]
    public async Task CalendarView_ClickingAnAppointment_DoesNothing()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddMinutes(5), 30);
        }

        var cut = Open(trainer);
        cut.InvokeAsync(() => cut.Find("button.wc-cal-event").Click()).GetAwaiter().GetResult();

        Assert.IsFalse(cut.Markup.Contains("Availability removed."));
        Assert.IsFalse(cut.Markup.Contains("No longer"));
    }

    [TestMethod]
    public async Task CalendarView_ShowsRemoveFailuresAboveTheCalendar()
    {
        var trainer = await TrainerAsync();
        await using (var db = NewContext())
        {
            var member = await AddMemberAsync(db, name: "Mia Member");
            var start = DateTime.Now.AddMinutes(5);
            await AddAvailabilityAsync(db, trainer.UserId, start, start.AddHours(2));
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, start.AddMinutes(10), 30);
        }

        var cut = Open(trainer);
        cut.InvokeAsync(() => cut.FindAll("button.wc-cal-event").First(b => b.TextContent.Contains("Available")).Click()).GetAwaiter().GetResult();

        WaitFor(cut, "That window has appointments in it.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }
}
