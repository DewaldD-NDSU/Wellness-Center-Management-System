using Bunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using WCTests.Billing;
using WCTests.Infrastructure;
using WCTests.Membership;
using static WCTests.Notifications.NotificationsTestData;
using EquipmentPage = Wellness_Center_Management_System.Components.Pages.EquipmentManager;

namespace WCTests.Pages;

[TestClass]
public sealed class EquipmentManagerPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<EquipmentPage> Open()
    {
        var cut = Ctx.Render<EquipmentPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private async Task<Staff> SignInManagerAsync()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db, "Manny Manager");
        SignIn(manager);
        return manager;
    }

    private static void Press(IRenderedComponent<EquipmentPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void PressInRow(IRenderedComponent<EquipmentPage> cut, string rowText, string text) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("tbody tr").First(r => r.TextContent.Contains(rowText))
            .QuerySelectorAll("button").First(b => b.TextContent.Trim() == text).Click()).GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<EquipmentPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void WaitForGone(IRenderedComponent<EquipmentPage> cut, string text) =>
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains(text), $"'{text}' should be gone"), Patience);

    private static void Type(IRenderedComponent<EquipmentPage> cut, string selector, string value) =>
        cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult();

    private static void Tick(IRenderedComponent<EquipmentPage> cut, string selector, bool value) =>
        cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult();

    private static void TickRow(IRenderedComponent<EquipmentPage> cut, string rowText, bool value) =>
        cut.InvokeAsync(() => cut.FindAll("tbody tr").First(r => r.TextContent.Contains(rowText))
            .QuerySelector("td input[type=checkbox]")!.Change(value)).GetAwaiter().GetResult();

    private static void FillNew(IRenderedComponent<EquipmentPage> cut, string name, string location, string category = "Cardio", bool closes = false)
    {
        Type(cut, "input[placeholder='Name']", name);
        Type(cut, "input[placeholder^='Location']", location);
        Type(cut, "input[placeholder='Category']", category);
        if (closes)
        {
            Tick(cut, "#newCloses", true);
        }
    }

    [TestMethod]
    public void AnonymousVisitor_IsToldOnlyManagersCanManageEquipment()
    {
        SignOut();

        var cut = Open();

        StringAssert.Contains(cut.Markup, "Only managers can manage equipment.");
        Assert.AreEqual(0, cut.FindAll("table").Count);
    }

    [TestMethod]
    public async Task NonManagerStaff_IsToldOnlyManagersCanManageEquipment()
    {
        await using var db = NewContext();
        SignIn(await BillingTestData.AddFrontDeskAsync(db));

        var cut = Open();

        StringAssert.Contains(cut.Markup, "Only managers can manage equipment.");
    }

    [TestMethod]
    public async Task Manager_SeesTheEquipmentTableWithStatusTicketsAndCategory()
    {
        await SignInManagerAsync();
        await using (var db = NewContext())
        {
            var reporter = await BillingTestData.AddFrontDeskAsync(db);
            var treadmill = await AddEquipmentAsync(db, "Treadmill 1", "Gym", EquipmentStatus.OutOfOrder, closesLocation: true);
            await AddEquipmentAsync(db, "Yoga Mats", "Studio A");
            await AddTicketAsync(db, reporter.UserId, treadmill.EquipmentId);
            await AddTicketAsync(db, reporter.UserId, treadmill.EquipmentId, status: MaintenanceTicketStatus.PendingApproval);
            await AddTicketAsync(db, reporter.UserId, treadmill.EquipmentId, status: MaintenanceTicketStatus.Resolved);
        }

        var cut = Open();

        var rows = cut.FindAll("tbody tr");
        Assert.AreEqual(2, rows.Count);
        var gym = rows.First(r => r.TextContent.Contains("Treadmill 1"));
        StringAssert.Contains(gym.TextContent, "Out of order");
        StringAssert.Contains(gym.TextContent, "Cardio");
        StringAssert.Contains(gym.TextContent, "since");
        Assert.AreEqual("2", gym.QuerySelectorAll("td")[3].TextContent.Trim());
        Assert.IsNotNull(gym.QuerySelector("td input[type=checkbox]")!.GetAttribute("checked"));
        var mats = rows.First(r => r.TextContent.Contains("Yoga Mats"));
        Assert.AreEqual("0", mats.QuerySelectorAll("td")[3].TextContent.Trim());
        Assert.IsNull(mats.QuerySelector("td input[type=checkbox]")!.GetAttribute("checked"));
    }

    [TestMethod]
    public async Task Manager_WithNoCategory_ShowsNoCategoryLine()
    {
        await SignInManagerAsync();
        await using (var db = NewContext())
        {
            db.EquipmentItems.Add(new Equipment { Name = "Rack", Location = "Gym", Category = "" });
            await db.SaveChangesAsync();
        }

        var cut = Open();

        Assert.AreEqual(0, cut.FindAll("tbody small.text-muted").Count(s => s.TextContent.Trim() == ""), "no empty category line");
        StringAssert.Contains(cut.Markup, "Rack");
    }

    [TestMethod]
    public async Task Add_AValidItem_ListsItAndClearsTheForm()
    {
        await SignInManagerAsync();
        var cut = Open();

        FillNew(cut, "  Rowing Machine  ", "  Gym  ", "Cardio", closes: true);
        Press(cut, "Add");

        WaitFor(cut, "Rowing Machine was added.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-success"));
        Assert.AreEqual("", cut.Find("input[placeholder='Name']").GetAttribute("value") ?? "");
        Assert.IsNull(cut.Find("#newCloses").GetAttribute("checked"));
        await using var db = NewContext();
        var saved = await db.EquipmentItems.AsNoTracking().SingleAsync();
        Assert.AreEqual("Rowing Machine", saved.Name);
        Assert.AreEqual("Gym", saved.Location);
        Assert.IsTrue(saved.ClosesLocationWhenUnavailable);
        Assert.AreEqual(1, cut.FindAll("tbody tr").Count);
    }

    [TestMethod]
    public async Task Add_WithoutAName_ShowsAnError()
    {
        await SignInManagerAsync();
        var cut = Open();

        FillNew(cut, "", "Gym");
        Press(cut, "Add");

        WaitFor(cut, "Enter a name and a location (2 to 100 characters each).");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
    }

    [TestMethod]
    public async Task Add_ADuplicate_IsRefused_ButARetiredOneDoesNotBlockIt()
    {
        await SignInManagerAsync();
        await using (var db = NewContext())
        {
            await AddEquipmentAsync(db, "Rower", "Gym");
            await AddEquipmentAsync(db, "Bike", "Gym", EquipmentStatus.Retired);
        }

        var cut = Open();
        FillNew(cut, "Rower", "Gym");
        Press(cut, "Add");
        WaitFor(cut, "That equipment is already listed for that location.");

        FillNew(cut, "Bike", "Gym");
        Press(cut, "Add");
        WaitFor(cut, "Bike was added.");
    }

    [TestMethod]
    public async Task ShowRetired_RevealsRetiredEquipment_WithoutActions()
    {
        await SignInManagerAsync();
        await using (var db = NewContext())
        {
            await AddEquipmentAsync(db, "Old Bike", "Gym", EquipmentStatus.Retired);
            await AddEquipmentAsync(db, "New Bike", "Gym");
        }

        var cut = Open();
        Assert.IsFalse(cut.Markup.Contains("Old Bike"));

        Tick(cut, "#showRetired", true);

        WaitFor(cut, "Old Bike");
        var retiredRow = cut.FindAll("tbody tr").First(r => r.TextContent.Contains("Old Bike"));
        Assert.IsFalse(retiredRow.QuerySelectorAll("button").Any(b => b.TextContent.Trim() == "Retire"));
        Assert.IsNotNull(retiredRow.QuerySelector("td input[type=checkbox]")!.GetAttribute("disabled"));

        Tick(cut, "#showRetired", false);
        WaitForGone(cut, "Old Bike");
    }

    [TestMethod]
    public async Task ToggleCloses_SavesTheSetting_AndRecordsHistory()
    {
        await SignInManagerAsync();
        await using (var db = NewContext())
        {
            await AddEquipmentAsync(db, "Treadmill", "Gym");
        }

        var cut = Open();
        TickRow(cut, "Treadmill", true);

        WaitFor(cut, "The setting was saved.");
        await using var check = NewContext();
        Assert.IsTrue((await check.EquipmentItems.AsNoTracking().SingleAsync()).ClosesLocationWhenUnavailable);
        Assert.AreEqual(1, await check.MaintenanceEvents.CountAsync(e => e.Type == MaintenanceEventType.EquipmentUpdated));

        TickRow(cut, "Treadmill", false);
        cut.WaitForAssertion(() => Assert.IsFalse(check.EquipmentItems.AsNoTracking().Single().ClosesLocationWhenUnavailable), Patience);
    }

    [TestMethod]
    public async Task ToggleCloses_WhenAlreadyInThatState_SaysNoChangeWasNeeded()
    {
        await SignInManagerAsync();
        await using var db = NewContext();
        await AddEquipmentAsync(db, "Treadmill", "Gym");
        var cut = Open();
        await db.EquipmentItems.ExecuteUpdateAsync(u => u.SetProperty(e => e.ClosesLocationWhenUnavailable, true));

        TickRow(cut, "Treadmill", true);

        WaitFor(cut, "No change was needed.");
    }

    [TestMethod]
    public async Task ToggleCloses_ForEquipmentRemovedMeanwhile_ShowsNotFound()
    {
        await SignInManagerAsync();
        await using var db = NewContext();
        await AddEquipmentAsync(db, "Treadmill", "Gym");
        var cut = Open();
        await db.EquipmentItems.ExecuteDeleteAsync();

        TickRow(cut, "Treadmill", true);

        WaitFor(cut, "That equipment could not be found.");
    }

    [TestMethod]
    public async Task Retire_ShowsTheReasonBox_AndCancelHidesIt()
    {
        await SignInManagerAsync();
        await using (var db = NewContext())
        {
            await AddEquipmentAsync(db, "Treadmill", "Gym");
        }

        var cut = Open();
        PressInRow(cut, "Treadmill", "Retire");
        WaitFor(cut, "Reason for retiring");
        Assert.IsTrue(cut.FindAll("button").Any(b => b.TextContent.Trim() == "Confirm retire"));

        Press(cut, "Cancel");

        WaitForGone(cut, "Reason for retiring");
    }

    [TestMethod]
    public async Task Retire_WithAShortReason_ShowsAnError_AndKeepsTheBoxOpen()
    {
        await SignInManagerAsync();
        await using (var db = NewContext())
        {
            await AddEquipmentAsync(db, "Treadmill", "Gym");
        }

        var cut = Open();
        PressInRow(cut, "Treadmill", "Retire");
        Type(cut, "input[placeholder='Reason for retiring']", "bad");
        Press(cut, "Confirm retire");

        WaitFor(cut, "Give a reason for retiring the equipment (5 to 400 characters).");
        StringAssert.Contains(cut.Markup, "Reason for retiring");
    }

    [TestMethod]
    public async Task Retire_WithAReason_RetiresItAndClosesItsOpenTickets()
    {
        await SignInManagerAsync();
        int equipmentId;
        await using (var db = NewContext())
        {
            var reporter = await BillingTestData.AddFrontDeskAsync(db);
            var treadmill = await AddEquipmentAsync(db, "Treadmill", "Gym");
            equipmentId = treadmill.EquipmentId;
            await AddTicketAsync(db, reporter.UserId, equipmentId);
        }

        var cut = Open();
        PressInRow(cut, "Treadmill", "Retire");
        Type(cut, "input[placeholder='Reason for retiring']", "Beyond economical repair");
        Press(cut, "Confirm retire");

        WaitFor(cut, "Treadmill was retired and 1 open ticket(s) were closed.");
        Assert.AreEqual(0, cut.FindAll("tbody tr").Count);
        await using var check = NewContext();
        Assert.AreEqual(EquipmentStatus.Retired, (await check.EquipmentItems.AsNoTracking().SingleAsync()).Status);
        Assert.AreEqual(MaintenanceTicketStatus.Unrepairable, (await check.MaintenanceTickets.AsNoTracking().SingleAsync()).Status);
    }

    [TestMethod]
    public async Task Retire_WithNoOpenTickets_SaysSo()
    {
        await SignInManagerAsync();
        await using (var db = NewContext())
        {
            await AddEquipmentAsync(db, "Treadmill", "Gym");
        }

        var cut = Open();
        PressInRow(cut, "Treadmill", "Retire");
        Type(cut, "input[placeholder='Reason for retiring']", "Replaced by a newer model");
        Press(cut, "Confirm retire");

        WaitFor(cut, "Treadmill was retired.");
    }

    [TestMethod]
    public async Task Retire_EquipmentRetiredMeanwhile_ShowsAnError()
    {
        await SignInManagerAsync();
        await using var db = NewContext();
        await AddEquipmentAsync(db, "Treadmill", "Gym");
        var cut = Open();
        PressInRow(cut, "Treadmill", "Retire");
        Type(cut, "input[placeholder='Reason for retiring']", "Replaced by a newer model");
        await db.EquipmentItems.ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, EquipmentStatus.Retired));

        Press(cut, "Confirm retire");

        WaitFor(cut, "That equipment is already retired.");
    }

    [TestMethod]
    public async Task Retire_EquipmentDeletedMeanwhile_ShowsNotFound()
    {
        await SignInManagerAsync();
        await using var db = NewContext();
        await AddEquipmentAsync(db, "Treadmill", "Gym");
        var cut = Open();
        PressInRow(cut, "Treadmill", "Retire");
        Type(cut, "input[placeholder='Reason for retiring']", "Replaced by a newer model");
        await db.EquipmentItems.ExecuteDeleteAsync();

        Press(cut, "Confirm retire");

        WaitFor(cut, "That equipment could not be found.");
    }

    [TestMethod]
    public async Task History_WithNoEntries_SaysSo_AndCanBeHidden()
    {
        await SignInManagerAsync();
        await using (var db = NewContext())
        {
            await AddEquipmentAsync(db, "Treadmill", "Gym");
        }

        var cut = Open();
        PressInRow(cut, "Treadmill", "History");

        WaitFor(cut, "No history yet.");
        PressInRow(cut, "Treadmill", "Hide history");
        WaitForGone(cut, "No history yet.");
    }

    [TestMethod]
    public async Task History_ListsEntries_WithALinkToTheTicketWhenThereIsOne()
    {
        var manager = await SignInManagerAsync();
        int ticketId;
        await using (var db = NewContext())
        {
            var treadmill = await AddEquipmentAsync(db, "Treadmill", "Gym");
            var ticket = await AddTicketAsync(db, manager.UserId, treadmill.EquipmentId);
            ticketId = ticket.TicketId;
            db.MaintenanceEvents.Add(new MaintenanceEvent
            {
                TicketId = ticketId, EquipmentId = treadmill.EquipmentId, ActorId = manager.UserId, ActorName = "Manny Manager",
                Type = MaintenanceEventType.StatusChanged, Summary = "Belt replaced", Timestamp = DateTime.UtcNow
            });
            db.MaintenanceEvents.Add(new MaintenanceEvent
            {
                EquipmentId = treadmill.EquipmentId, ActorName = "System", Type = MaintenanceEventType.EquipmentAdded,
                Summary = "Added to the gym", Timestamp = DateTime.UtcNow.AddMinutes(-5)
            });
            await db.SaveChangesAsync();
        }

        var cut = Open();
        PressInRow(cut, "Treadmill", "History");

        WaitFor(cut, "Belt replaced");
        StringAssert.Contains(cut.Markup, "Added to the gym");
        var links = cut.FindAll("li a");
        Assert.AreEqual(1, links.Count);
        Assert.AreEqual($"maintenance/{ticketId}", links[0].GetAttribute("href"));
    }

    [TestMethod]
    public async Task OpeningOneHistory_ThenAnother_SwitchesWhichIsShown()
    {
        await SignInManagerAsync();
        await using (var db = NewContext())
        {
            await AddEquipmentAsync(db, "Treadmill", "Gym");
            await AddEquipmentAsync(db, "Yoga Mats", "Studio A");
        }

        var cut = Open();
        PressInRow(cut, "Treadmill", "History");
        WaitFor(cut, "No history yet.");

        PressInRow(cut, "Yoga Mats", "History");

        cut.WaitForAssertion(() => Assert.AreEqual(1, cut.FindAll("tbody tr").Count(r => r.TextContent.Contains("No history yet."))), Patience);
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Hide history"));
    }

    [TestMethod]
    public async Task Page_WhenTheListCannotBeLoaded_ShowsAnError()
    {
        await SignInManagerAsync();
        var scripted = new ScriptedFactory(Factory);
        // The first context checks the role; the second one loads the list.
        scripted.Before = _ => scripted.Calls > 1 ? throw new InvalidOperationException("down") : Task.CompletedTask;
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(scripted);

        var cut = Open();

        StringAssert.Contains(cut.Markup, "We couldn't load the equipment list. Please try again.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
    }

    [TestMethod]
    public async Task Action_WhenTheDatabaseFails_ShowsASaveError_AndTheButtonsComeBack()
    {
        await SignInManagerAsync();
        var scripted = new ScriptedFactory(Factory);
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(scripted);
        var cut = Open();
        scripted.Before = _ => throw new InvalidOperationException("down");

        FillNew(cut, "Rower", "Gym");
        Press(cut, "Add");

        WaitFor(cut, "That change couldn't be saved. Please try again.");
        Assert.IsNull(cut.FindAll("button").First(b => b.TextContent.Trim() == "Add").GetAttribute("disabled"));
    }

    [TestMethod]
    public async Task Actions_AfterTheManagerLosesAccess_AreRefused()
    {
        var manager = await SignInManagerAsync();
        await using var db = NewContext();
        await AddEquipmentAsync(db, "Treadmill", "Gym");
        var cut = Open();
        await db.Staff.Where(s => s.UserId == manager.UserId).ExecuteUpdateAsync(u => u.SetProperty(s => s.Role, "Front Desk Associate"));

        FillNew(cut, "Rower", "Gym");
        Press(cut, "Add");
        WaitFor(cut, "Only managers can add equipment.");

        TickRow(cut, "Treadmill", true);
        WaitFor(cut, "Only managers can change equipment settings.");

        PressInRow(cut, "Treadmill", "Retire");
        Type(cut, "input[placeholder='Reason for retiring']", "Replaced by a newer model");
        Press(cut, "Confirm retire");
        WaitFor(cut, "Only managers can retire equipment.");
    }
}
