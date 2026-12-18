using Bunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using WCTests.Accounts;
using WCTests.Billing;
using WCTests.Infrastructure;
using WCTests.Membership;
using static WCTests.Notifications.NotificationsTestData;
using TicketDetailPage = Wellness_Center_Management_System.Components.Pages.MaintenanceTicketDetail;

namespace WCTests.Pages;

[TestClass]
public sealed class MaintenanceTicketDetailPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<TicketDetailPage> Open(int ticketId)
    {
        var cut = Ctx.Render<TicketDetailPage>(p => p.Add(x => x.TicketId, ticketId));
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<TicketDetailPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<TicketDetailPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void Choose(IRenderedComponent<TicketDetailPage> cut, int selectIndex, string value) =>
        cut.InvokeAsync(() => cut.FindAll("select")[selectIndex].Change(value)).GetAwaiter().GetResult();

    private static void TypeNote(IRenderedComponent<TicketDetailPage> cut, string selector, string value) =>
        cut.InvokeAsync(() => cut.Find(selector).Input(value)).GetAwaiter().GetResult();

    private static void ChangeNote(IRenderedComponent<TicketDetailPage> cut, string selector, string value) =>
        cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult();

    private static bool HasButton(IRenderedComponent<TicketDetailPage> cut, string text) =>
        cut.FindAll("button").Any(b => b.TextContent.Trim() == text);

    private sealed record Scene(Staff Manager, Staff Tech, Staff Reporter, Equipment Equipment, MaintenanceTicket Ticket);

    // A manager, an assigned technician and a reporter, with one ticket on a treadmill.
    private async Task<Scene> BuildAsync(MaintenanceTicketStatus status = MaintenanceTicketStatus.Open, bool assigned = true,
        EquipmentStatus equipmentStatus = EquipmentStatus.Available, bool closes = false, bool takenOut = false)
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db, "Manny Manager");
        var tech = await AddTechnicianAsync(db, "Terry Tech");
        var reporter = await BillingTestData.AddFrontDeskAsync(db, "Rita Reporter");
        var equipment = await AddEquipmentAsync(db, "Treadmill 1", "Gym", equipmentStatus, closes);
        var ticket = await AddTicketAsync(db, reporter.UserId, equipment.EquipmentId, assigned ? tech.UserId : null, status, takenOutOfService: takenOut);
        return new Scene(manager, tech, reporter, equipment, ticket);
    }

    [TestMethod]
    public void UnknownTicket_ShowsNotFound()
    {
        var cut = Open(99999);

        StringAssert.Contains(cut.Markup, "That ticket could not be found.");
        Assert.AreEqual(0, cut.FindAll("select").Count);
    }

    [TestMethod]
    public void Page_WhenTheDatabaseIsDown_ShowsNotFoundInsteadOfCrashing()
    {
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(new AccountsThrowingFactory());

        var cut = Open(1);

        StringAssert.Contains(cut.Markup, "That ticket could not be found.");
    }

    [TestMethod]
    public async Task Manager_SeesTheTicketDetailsAndEveryControl()
    {
        var s = await BuildAsync();
        SignIn(s.Manager);

        var cut = Open(s.Ticket.TicketId);

        StringAssert.Contains(cut.Markup, $"Ticket #{s.Ticket.TicketId}");
        StringAssert.Contains(cut.Markup, "Treadmill 1");
        StringAssert.Contains(cut.Markup, "The belt is slipping");
        StringAssert.Contains(cut.Markup, "Rita Reporter");
        StringAssert.Contains(cut.Markup, "Terry Tech");
        StringAssert.Contains(cut.Markup, "Available");
        Assert.IsTrue(HasButton(cut, "Assign"));
        Assert.IsTrue(HasButton(cut, "Update"));
        Assert.IsTrue(HasButton(cut, "Mark repaired"));
        Assert.IsTrue(HasButton(cut, "Mark unrepairable"));
        StringAssert.Contains(cut.Markup, "As a manager your repair is approved immediately");
        Assert.IsFalse(cut.Markup.Contains("Closed"), "an open ticket has no closed date");
        Assert.IsFalse(cut.Markup.Contains("Work done"));
        Assert.IsFalse(HasButton(cut, "Approve repair"));
    }

    [TestMethod]
    public async Task Manager_AssignDropdownListsTechniciansAndPreselectsTheAssignee()
    {
        var s = await BuildAsync();
        SignIn(s.Manager);

        var cut = Open(s.Ticket.TicketId);

        var assign = cut.FindAll("select")[0];
        StringAssert.Contains(assign.InnerHtml, "Terry Tech");
        Assert.AreEqual(s.Tech.UserId.ToString(), assign.GetAttribute("value"));
        Assert.IsNull(cut.FindAll("button").First(b => b.TextContent.Trim() == "Assign").GetAttribute("disabled"));
    }

    [TestMethod]
    public async Task Manager_AssignButtonIsDisabledUntilSomeoneIsChosen()
    {
        var s = await BuildAsync(assigned: false);
        SignIn(s.Manager);

        var cut = Open(s.Ticket.TicketId);

        StringAssert.Contains(cut.Markup, "Unassigned");
        Assert.IsNotNull(cut.FindAll("button").First(b => b.TextContent.Trim() == "Assign").GetAttribute("disabled"));
    }

    [TestMethod]
    public async Task Technician_AssignedToTheTicket_SeesWorkControlsButNoAssignCard()
    {
        var s = await BuildAsync();
        SignIn(s.Tech);

        var cut = Open(s.Ticket.TicketId);

        Assert.IsFalse(HasButton(cut, "Assign"));
        Assert.IsTrue(HasButton(cut, "Update"));
        StringAssert.Contains(cut.Markup, "A manager approves the repair before the equipment returns to service.");
    }

    [TestMethod]
    public async Task Technician_NotAssigned_CanOnlyReadTheTicket()
    {
        var s = await BuildAsync();
        await using var db = NewContext();
        var other = await AddTechnicianAsync(db, "Other Tech");
        SignIn(other);

        var cut = Open(s.Ticket.TicketId);

        Assert.IsFalse(HasButton(cut, "Assign"));
        Assert.IsFalse(HasButton(cut, "Update"));
        Assert.IsFalse(HasButton(cut, "Mark repaired"));
        StringAssert.Contains(cut.Markup, "History");
    }

    [TestMethod]
    public async Task FacilityIssue_WithoutEquipment_DisablesTheOutOfOrderChoice()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var ticket = await AddTicketAsync(db, manager.UserId, equipmentId: null, location: "Lobby");
        SignIn(manager);

        var cut = Open(ticket.TicketId);

        StringAssert.Contains(cut.Markup, "Facility issue (no equipment)");
        var outOfOrder = cut.FindAll("select")[1].QuerySelectorAll("option").First(o => o.GetAttribute("value") == "OutOfOrder");
        Assert.IsNotNull(outOfOrder.GetAttribute("disabled"));
    }

    [TestMethod]
    public async Task OutOfOrderEquipment_ThatClosesItsRoom_ShowsTheWarning()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.OutOfOrder, equipmentStatus: EquipmentStatus.OutOfOrder, closes: true, takenOut: true);
        SignIn(s.Manager);

        var cut = Open(s.Ticket.TicketId);

        StringAssert.Contains(cut.Markup, "Out of order");
        StringAssert.Contains(cut.Markup, "Sessions in Gym can't be reserved until it is back.");
    }

    [TestMethod]
    public async Task OutOfOrderEquipment_ThatDoesNotCloseItsRoom_HasNoWarning()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.OutOfOrder, equipmentStatus: EquipmentStatus.OutOfOrder, closes: false, takenOut: true);
        SignIn(s.Manager);

        var cut = Open(s.Ticket.TicketId);

        Assert.IsFalse(cut.Markup.Contains("can't be reserved until it is back"));
    }

    [TestMethod]
    public async Task RetiredEquipment_ShowsItsStatusBadge()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.Unrepairable, equipmentStatus: EquipmentStatus.Retired);
        SignIn(s.Manager);

        var cut = Open(s.Ticket.TicketId);

        StringAssert.Contains(cut.Markup, "Retired");
        StringAssert.Contains(cut.Markup, "bg-dark");
    }

    [TestMethod]
    public async Task ClosedTicket_ShowsTheClosedDateAndWorkDone_AndOffersNoControls()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.Resolved);
        await using (var db = NewContext())
        {
            await db.MaintenanceTickets.Where(t => t.TicketId == s.Ticket.TicketId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.DateResolved, DateTime.UtcNow).SetProperty(t => t.ResolutionNotes, "Replaced the belt"));
        }

        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);

        StringAssert.Contains(cut.Markup, "Closed");
        StringAssert.Contains(cut.Markup, "Work done");
        StringAssert.Contains(cut.Markup, "Replaced the belt");
        Assert.IsFalse(HasButton(cut, "Assign"));
        Assert.IsFalse(HasButton(cut, "Update"));
        Assert.IsFalse(HasButton(cut, "Approve repair"));
    }

    [TestMethod]
    [DataRow(MaintenanceTicketStatus.Open, MaintenancePriority.Low, "bg-primary", "bg-light text-dark border")]
    [DataRow(MaintenanceTicketStatus.InProgress, MaintenancePriority.Normal, "bg-info text-dark", "bg-secondary")]
    [DataRow(MaintenanceTicketStatus.PendingApproval, MaintenancePriority.High, "bg-warning text-dark", "bg-warning text-dark")]
    [DataRow(MaintenanceTicketStatus.Resolved, MaintenancePriority.Urgent, "bg-success", "bg-danger")]
    public async Task Badges_FollowTheTicketStatusAndPriority(MaintenanceTicketStatus status, MaintenancePriority priority, string statusClass, string priorityClass)
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db);
        var ticket = await AddTicketAsync(db, manager.UserId, status: status, priority: priority);
        SignIn(manager);

        var cut = Open(ticket.TicketId);

        var badges = cut.FindAll("h1 .badge");
        StringAssert.Contains(badges[0].ClassName, statusClass);
        StringAssert.Contains(badges[1].ClassName, priorityClass);
        StringAssert.Contains(badges[1].TextContent, priority.ToString());
    }

    [TestMethod]
    public async Task PendingApproval_Manager_SeesTheApprovalCard()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.PendingApproval);
        SignIn(s.Manager);

        var cut = Open(s.Ticket.TicketId);

        StringAssert.Contains(cut.Markup, "Repair awaiting approval");
        Assert.IsTrue(HasButton(cut, "Approve repair"));
        Assert.IsTrue(HasButton(cut, "Send back"));
        Assert.IsFalse(HasButton(cut, "Update"));
        StringAssert.Contains(cut.Markup, "Awaiting approval");
    }

    [TestMethod]
    public async Task PendingApproval_Technician_SeesOnlyTheWaitingNotice()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.PendingApproval);
        SignIn(s.Tech);

        var cut = Open(s.Ticket.TicketId);

        StringAssert.Contains(cut.Markup, "waiting for a manager's approval");
        Assert.IsFalse(HasButton(cut, "Approve repair"));
        Assert.IsFalse(HasButton(cut, "Update"));
    }

    [TestMethod]
    public async Task Assign_ANewTechnician_ReassignsAndRecordsTheHistory()
    {
        var s = await BuildAsync();
        int newTechId;
        await using (var db = NewContext())
        {
            newTechId = (await AddTechnicianAsync(db, "Nora New")).UserId;
        }

        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);

        Choose(cut, 0, newTechId.ToString());
        Press(cut, "Assign");

        WaitFor(cut, "was assigned to Nora New.");
        StringAssert.Contains(cut.Markup, "Reassigned from Terry Tech to Nora New.");
        await using var check = NewContext();
        Assert.AreEqual(newTechId, (await check.MaintenanceTickets.AsNoTracking().SingleAsync()).AssignedTechnicianId);
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-success"));
    }

    [TestMethod]
    public async Task Assign_TheCurrentTechnicianAgain_ShowsAnError()
    {
        var s = await BuildAsync();
        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);

        Press(cut, "Assign");

        WaitFor(cut, "The ticket is already assigned to Terry Tech.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
    }

    [TestMethod]
    public async Task Assign_ToAnUnassignedTicket_NotifiesTheTechnician()
    {
        var s = await BuildAsync(assigned: false);
        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);

        Choose(cut, 0, s.Tech.UserId.ToString());
        Press(cut, "Assign");

        WaitFor(cut, "Assigned to Terry Tech.");
        await using var db = NewContext();
        Assert.AreEqual(1, (await NotificationsForAsync(db, s.Tech.UserId)).Count);
    }

    [TestMethod]
    public async Task UpdateStatus_ToInProgress_SavesTheNoteAndClearsTheBox()
    {
        var s = await BuildAsync();
        SignIn(s.Tech);
        var cut = Open(s.Ticket.TicketId);

        ChangeNote(cut, "input[placeholder^='Note']", "Parts ordered");
        Press(cut, "Update");

        WaitFor(cut, "is now In progress.");
        StringAssert.Contains(cut.Markup, "Parts ordered");
        Assert.AreEqual("", cut.Find("input[placeholder^='Note']").GetAttribute("value") ?? "");
        await using var db = NewContext();
        Assert.AreEqual(MaintenanceTicketStatus.InProgress, (await db.MaintenanceTickets.AsNoTracking().SingleAsync()).Status);
    }

    [TestMethod]
    public async Task UpdateStatus_WhenAlreadyInProgress_DefaultsTheChoiceToOpen()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.InProgress);
        SignIn(s.Tech);
        var cut = Open(s.Ticket.TicketId);

        Press(cut, "Update");

        WaitFor(cut, "is now Open.");
    }

    [TestMethod]
    public async Task UpdateStatus_ToOutOfOrder_TakesTheEquipmentOutOfService()
    {
        var s = await BuildAsync(closes: true);
        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);

        Choose(cut, 1, "OutOfOrder");
        Press(cut, "Update");

        WaitFor(cut, "is now Out of order.");
        WaitFor(cut, "Sessions in Gym can't be reserved until it is back.");
        await using var db = NewContext();
        Assert.AreEqual(EquipmentStatus.OutOfOrder, (await db.EquipmentItems.AsNoTracking().SingleAsync()).Status);
    }

    [TestMethod]
    public async Task UpdateStatus_ToTheSameStatus_ShowsAnError()
    {
        var s = await BuildAsync();
        SignIn(s.Tech);
        var cut = Open(s.Ticket.TicketId);

        Choose(cut, 0, "Open");
        Press(cut, "Update");

        WaitFor(cut, "The ticket is already Open.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
    }

    [TestMethod]
    public async Task UpdateStatus_AfterTheTicketMovedOn_ExplainsWhy()
    {
        var s = await BuildAsync();
        SignIn(s.Tech);
        var cut = Open(s.Ticket.TicketId);
        await using (var db = NewContext())
        {
            await db.MaintenanceTickets.ExecuteUpdateAsync(u => u.SetProperty(t => t.Status, MaintenanceTicketStatus.PendingApproval));
        }

        Press(cut, "Update");

        WaitFor(cut, "The repair is waiting for a manager's approval.");
    }

    [TestMethod]
    public async Task CompleteRepaired_AsATechnician_SendsTheRepairForApproval()
    {
        var s = await BuildAsync();
        SignIn(s.Tech);
        var cut = Open(s.Ticket.TicketId);

        TypeNote(cut, "textarea", "Replaced the belt and tested it");
        Press(cut, "Mark repaired");

        WaitFor(cut, "was recorded and sent to a manager for approval.");
        StringAssert.Contains(cut.Markup, "waiting for a manager's approval");
        Assert.IsFalse(HasButton(cut, "Mark repaired"));
        await using var db = NewContext();
        Assert.AreEqual(MaintenanceTicketStatus.PendingApproval, (await db.MaintenanceTickets.AsNoTracking().SingleAsync()).Status);
        Assert.AreEqual(1, (await NotificationsForAsync(db, s.Manager.UserId)).Count);
    }

    [TestMethod]
    public async Task CompleteRepaired_WithShortNotes_AsksForMore()
    {
        var s = await BuildAsync();
        SignIn(s.Tech);
        var cut = Open(s.Ticket.TicketId);

        TypeNote(cut, "textarea", "ok");
        Press(cut, "Mark repaired");

        WaitFor(cut, "Describe the work that was done in 5 to 1000 characters.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
    }

    [TestMethod]
    public async Task CompleteRepaired_AsAManager_ClosesTheTicketAndReturnsTheEquipment()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.OutOfOrder, equipmentStatus: EquipmentStatus.OutOfOrder, takenOut: true);
        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);

        TypeNote(cut, "textarea", "Swapped the motor");
        Press(cut, "Mark repaired");

        WaitFor(cut, "is back in service.");
        StringAssert.Contains(cut.Markup, "Work done");
        StringAssert.Contains(cut.Markup, "Swapped the motor");
        await using var db = NewContext();
        Assert.AreEqual(EquipmentStatus.Available, (await db.EquipmentItems.AsNoTracking().SingleAsync()).Status);
    }

    [TestMethod]
    public async Task CompleteUnrepairable_ClosesTheTicketAndKeepsTheEquipmentOut()
    {
        var s = await BuildAsync();
        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);

        TypeNote(cut, "textarea", "The frame is cracked");
        Press(cut, "Mark unrepairable");

        WaitFor(cut, "was closed as unrepairable.");
        await using var db = NewContext();
        Assert.AreEqual(MaintenanceTicketStatus.Unrepairable, (await db.MaintenanceTickets.AsNoTracking().SingleAsync()).Status);
        Assert.AreEqual(EquipmentStatus.OutOfOrder, (await db.EquipmentItems.AsNoTracking().SingleAsync()).Status);
    }

    [TestMethod]
    public async Task Approve_ResolvesTheTicket_AndNotifiesTheTechnician()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.PendingApproval, equipmentStatus: EquipmentStatus.OutOfOrder, takenOut: true);
        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);

        Press(cut, "Approve repair");

        WaitFor(cut, "is back in service.");
        Assert.IsFalse(HasButton(cut, "Approve repair"));
        await using var db = NewContext();
        Assert.AreEqual(MaintenanceTicketStatus.Resolved, (await db.MaintenanceTickets.AsNoTracking().SingleAsync()).Status);
        Assert.IsTrue((await NotificationsForAsync(db, s.Tech.UserId)).Count >= 1);
    }

    [TestMethod]
    public async Task Approve_WhenSomeoneElseAlreadyDecided_ShowsAnError()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.PendingApproval);
        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);
        await using (var db = NewContext())
        {
            await db.MaintenanceTickets.ExecuteUpdateAsync(u => u.SetProperty(t => t.Status, MaintenanceTicketStatus.Resolved));
        }

        Press(cut, "Approve repair");

        WaitFor(cut, "This ticket isn't waiting for approval.");
    }

    [TestMethod]
    public async Task SendBack_WithoutAReason_AsksForOne()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.PendingApproval);
        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);

        Press(cut, "Send back");

        WaitFor(cut, "Explain what still needs work (5 to 500 characters).");
    }

    [TestMethod]
    public async Task SendBack_WithAReason_ReturnsTheTicketToTheTechnician()
    {
        var s = await BuildAsync(MaintenanceTicketStatus.PendingApproval);
        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);

        ChangeNote(cut, "input[placeholder^='What still']", "The belt still slips");
        Press(cut, "Send back");

        WaitFor(cut, "was sent back to the technician.");
        StringAssert.Contains(cut.Markup, "The belt still slips");
        await using var db = NewContext();
        Assert.AreEqual(MaintenanceTicketStatus.InProgress, (await db.MaintenanceTickets.AsNoTracking().SingleAsync()).Status);
        Assert.AreEqual(1, (await NotificationsForAsync(db, s.Tech.UserId)).Count);
    }

    [TestMethod]
    public async Task AnAction_WhenTheDatabaseFails_ShowsASaveError_AndTheButtonsComeBack()
    {
        var s = await BuildAsync();
        var scripted = new ScriptedFactory(Factory);
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(scripted);
        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);
        scripted.Before = _ => throw new InvalidOperationException("down");

        Press(cut, "Update");

        WaitFor(cut, "That change couldn't be saved. Please try again.");
        Assert.IsNull(cut.FindAll("button").First(b => b.TextContent.Trim() == "Update").GetAttribute("disabled"));
    }

    [TestMethod]
    public async Task Reload_AfterAnAction_WhenTheDatabaseFails_ShowsALoadError()
    {
        var s = await BuildAsync();
        var faulty = new ScriptedFactory(Factory);
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(faulty);
        SignIn(s.Manager);
        var cut = Open(s.Ticket.TicketId);
        var calls = faulty.Calls;
        // The action's own context is the next call; fail the one after it (the reload).
        faulty.Before = _ =>
        {
            if (faulty.Calls > calls + 1)
            {
                throw new InvalidOperationException("down");
            }

            return Task.CompletedTask;
        };

        Press(cut, "Update");

        WaitFor(cut, "We couldn't load this ticket. Please try again.");
    }
}
