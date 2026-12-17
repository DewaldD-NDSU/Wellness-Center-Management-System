using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;
using WCTests.Infrastructure;

namespace WCTests.Notifications;

// Assigning technicians and moving tickets between the working statuses.
[TestClass]
public sealed class MaintenanceAssignAndStatusTests : DbTestBase
{
    // ---- Assign --------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Assign_GivesTheTicketToATechnicianAndTellsThem()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, priority: MaintenancePriority.High);

        var result = await MaintenanceService.AssignAsync(db, scene.Manager.UserId, ticket.TicketId, scene.Technician.UserId);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual($"Ticket #{ticket.TicketId} was assigned to Tom Technician.", result.Message);
        Assert.AreEqual(ticket.TicketId, result.TicketId);
        await using var check = NewContext();
        Assert.AreEqual(scene.Technician.UserId, (await NotificationsMaintenanceData.TicketAsync(check, ticket.TicketId)).AssignedTechnicianId);
        var evt = (await NotificationsMaintenanceData.EventsAsync(check, ticket.TicketId)).Single();
        Assert.AreEqual(MaintenanceEventType.Assigned, evt.Type);
        Assert.AreEqual("Assigned to Tom Technician.", evt.Summary);
        Assert.AreEqual("Mia Manager", evt.ActorName);
        var note = (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Technician.UserId)).Single();
        Assert.AreEqual("Maintenance ticket assigned to you: Treadmill 1", note.Subject);
        StringAssert.StartsWith(note.Body, $"Ticket #{ticket.TicketId} (Treadmill 1) (High priority):");
        Assert.AreEqual($"/maintenance/{ticket.TicketId}", note.LinkUrl);
    }

    [TestMethod]
    public async Task Assign_ForATicketWithoutEquipment_NamesTheLocation()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, location: "Lobby");

        await MaintenanceService.AssignAsync(db, scene.Manager.UserId, ticket.TicketId, scene.Technician.UserId);

        await using var check = NewContext();
        var note = (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Technician.UserId)).Single();
        Assert.AreEqual("Maintenance ticket assigned to you: Lobby", note.Subject);
    }

    [TestMethod]
    public async Task Assign_ToAnotherTechnician_RecordsTheReassignment()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var second = await NotificationsTestData.AddTechnicianAsync(db, "Sam Second");
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, scene.Technician.UserId);

        var result = await MaintenanceService.AssignAsync(db, scene.Manager.UserId, ticket.TicketId, second.UserId);

        Assert.IsTrue(result.Succeeded);
        await using var check = NewContext();
        var evt = (await NotificationsMaintenanceData.EventsAsync(check, ticket.TicketId)).Single();
        Assert.AreEqual("Reassigned from Tom Technician to Sam Second.", evt.Summary);
        Assert.AreEqual(second.UserId, (await NotificationsMaintenanceData.TicketAsync(check, ticket.TicketId)).AssignedTechnicianId);
    }

    [TestMethod]
    public async Task Assign_WhenTheManagerIsTheTechnician_SkipsTheirOwnNotification()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var managerTech = await BillingTestData.AddStaffAsync(db, RoleCatalog.Manager + " Maintenance", name: "Max Both");
        var admin = await BillingTestData.AddStaffAsync(db, RoleCatalog.Administrator, name: "Ada Admin");
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId);

        // A technician whose role also contains "Maintenance" can be assigned by an administrator.
        var result = await MaintenanceService.AssignAsync(db, admin.UserId, ticket.TicketId, managerTech.UserId);

        Assert.IsTrue(result.Succeeded);
        await using var check = NewContext();
        Assert.AreEqual(1, (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, managerTech.UserId)).Count);
        Assert.AreEqual(0, (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, admin.UserId)).Count);
    }

    [TestMethod]
    public async Task Assign_ByANonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId);

        var result = await MaintenanceService.AssignAsync(db, scene.Technician.UserId, ticket.TicketId, scene.Technician.UserId);

        Assert.AreEqual(MaintenanceOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only managers can assign maintenance tickets.", result.Message);
    }

    [TestMethod]
    public async Task Assign_MissingTicket_IsNotFound()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.AssignAsync(db, scene.Manager.UserId, 777777, scene.Technician.UserId);

        Assert.AreEqual(MaintenanceOutcome.NotFound, result.Outcome);
        Assert.AreEqual("That ticket could not be found.", result.Message);
    }

    [TestMethod]
    [DataRow(MaintenanceTicketStatus.Resolved)]
    [DataRow(MaintenanceTicketStatus.Unrepairable)]
    public async Task Assign_ClosedTicket_IsInvalidState(MaintenanceTicketStatus status)
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, status: status, dateResolved: DateTime.UtcNow);

        var result = await MaintenanceService.AssignAsync(db, scene.Manager.UserId, ticket.TicketId, scene.Technician.UserId);

        Assert.AreEqual(MaintenanceOutcome.InvalidState, result.Outcome);
        Assert.AreEqual("Closed tickets can't be reassigned.", result.Message);
    }

    [TestMethod]
    public async Task Assign_ToSomeoneWhoIsNotMaintenanceStaff_IsInvalid()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId);
        var member = await NotificationsTestData.AddMemberAsync(db);

        var notMaintenance = await MaintenanceService.AssignAsync(db, scene.Manager.UserId, ticket.TicketId, scene.Reporter.UserId);
        var notStaff = await MaintenanceService.AssignAsync(db, scene.Manager.UserId, ticket.TicketId, member.UserId);
        var missing = await MaintenanceService.AssignAsync(db, scene.Manager.UserId, ticket.TicketId, 888888);

        foreach (var result in new[] { notMaintenance, notStaff, missing })
        {
            Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
            Assert.AreEqual("Choose a maintenance employee.", result.Message);
        }
    }

    [TestMethod]
    public async Task Assign_ToTheCurrentTechnician_IsInvalidState()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, technicianId: scene.Technician.UserId);

        var result = await MaintenanceService.AssignAsync(db, scene.Manager.UserId, ticket.TicketId, scene.Technician.UserId);

        Assert.AreEqual(MaintenanceOutcome.InvalidState, result.Outcome);
        Assert.AreEqual("The ticket is already assigned to Tom Technician.", result.Message);
    }

    // ---- Update status -------------------------------------------------------------------------------------

    [TestMethod]
    public async Task UpdateStatus_ByTheAssignedTechnician_MovesTheTicketAndRecordsTheNote()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, scene.Technician.UserId);

        var result = await MaintenanceService.UpdateStatusAsync(db, scene.Technician.UserId, ticket.TicketId, MaintenanceTicketStatus.InProgress, "  Ordered a new belt  ");

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual($"Ticket #{ticket.TicketId} is now In progress.", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(MaintenanceTicketStatus.InProgress, (await NotificationsMaintenanceData.TicketAsync(check, ticket.TicketId)).Status);
        var evt = (await NotificationsMaintenanceData.EventsAsync(check, ticket.TicketId)).Single();
        Assert.AreEqual(MaintenanceEventType.StatusChanged, evt.Type);
        Assert.AreEqual("Status changed from Open to In progress. Ordered a new belt", evt.Summary);
    }

    [TestMethod]
    public async Task UpdateStatus_WithoutANote_OmitsIt()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId);

        await MaintenanceService.UpdateStatusAsync(db, scene.Manager.UserId, ticket.TicketId, MaintenanceTicketStatus.InProgress, null);

        await using var check = NewContext();
        Assert.AreEqual("Status changed from Open to In progress.", (await NotificationsMaintenanceData.EventsAsync(check, ticket.TicketId)).Single().Summary);
    }

    [TestMethod]
    public async Task UpdateStatus_ToOutOfOrder_TakesTheEquipmentOutOfService()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db, closesLocation: true);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, status: MaintenanceTicketStatus.InProgress);

        var result = await MaintenanceService.UpdateStatusAsync(db, scene.Manager.UserId, ticket.TicketId, MaintenanceTicketStatus.OutOfOrder, "Unsafe");

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual($"Ticket #{ticket.TicketId} is now Out of order.", result.Message);
        await using var check = NewContext();
        var saved = await NotificationsMaintenanceData.TicketAsync(check, ticket.TicketId);
        Assert.AreEqual(MaintenanceTicketStatus.OutOfOrder, saved.Status);
        Assert.IsTrue(saved.TakenOutOfService);
        Assert.AreEqual(EquipmentStatus.OutOfOrder, (await NotificationsMaintenanceData.EquipmentAsync(check, scene.Treadmill.EquipmentId)).Status);
        CollectionAssert.AreEqual(
            new[] { MaintenanceEventType.EquipmentOutOfService, MaintenanceEventType.StatusChanged },
            (await NotificationsMaintenanceData.EventsAsync(check, ticket.TicketId)).Select(e => e.Type).ToArray());
    }

    [TestMethod]
    public async Task UpdateStatus_BackToOpenFromOutOfOrder_KeepsTheEquipmentOut()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var broken = await NotificationsTestData.AddEquipmentAsync(db, "Bike 2", "Gym", EquipmentStatus.OutOfOrder);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, broken.EquipmentId, status: MaintenanceTicketStatus.OutOfOrder, takenOutOfService: true);

        var result = await MaintenanceService.UpdateStatusAsync(db, scene.Manager.UserId, ticket.TicketId, MaintenanceTicketStatus.Open, "");

        Assert.IsTrue(result.Succeeded);
        await using var check = NewContext();
        Assert.AreEqual(EquipmentStatus.OutOfOrder, (await NotificationsMaintenanceData.EquipmentAsync(check, broken.EquipmentId)).Status);
        Assert.AreEqual("Status changed from Out of order to Open.", (await NotificationsMaintenanceData.EventsAsync(check, ticket.TicketId)).Single().Summary);
    }

    [TestMethod]
    [DataRow(MaintenanceTicketStatus.Resolved)]
    [DataRow(MaintenanceTicketStatus.PendingApproval)]
    [DataRow(MaintenanceTicketStatus.Unrepairable)]
    public async Task UpdateStatus_ToAClosingStatus_IsInvalid(MaintenanceTicketStatus status)
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId);

        var result = await MaintenanceService.UpdateStatusAsync(db, scene.Manager.UserId, ticket.TicketId, status, null);

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Use Mark repaired or Mark unrepairable to close a ticket.", result.Message);
    }

    [TestMethod]
    public async Task UpdateStatus_WithAMissingTicketOrUser_IsNotFound()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId);

        var missingTicket = await MaintenanceService.UpdateStatusAsync(db, scene.Manager.UserId, 777777, MaintenanceTicketStatus.InProgress, null);
        var missingUser = await MaintenanceService.UpdateStatusAsync(db, 999999, ticket.TicketId, MaintenanceTicketStatus.InProgress, null);

        Assert.AreEqual(MaintenanceOutcome.NotFound, missingTicket.Outcome);
        Assert.AreEqual(MaintenanceOutcome.NotFound, missingUser.Outcome);
    }

    [TestMethod]
    public async Task UpdateStatus_ByAnUnassignedNonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, technicianId: scene.Technician.UserId);

        var result = await MaintenanceService.UpdateStatusAsync(db, scene.Reporter.UserId, ticket.TicketId, MaintenanceTicketStatus.InProgress, null);

        Assert.AreEqual(MaintenanceOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only the assigned employee or a manager can update this ticket.", result.Message);
    }

    [TestMethod]
    public async Task UpdateStatus_WhileAwaitingApproval_IsInvalidState()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, status: MaintenanceTicketStatus.PendingApproval);

        var result = await MaintenanceService.UpdateStatusAsync(db, scene.Manager.UserId, ticket.TicketId, MaintenanceTicketStatus.InProgress, null);

        Assert.AreEqual(MaintenanceOutcome.InvalidState, result.Outcome);
        Assert.AreEqual("The repair is waiting for a manager's approval.", result.Message);
    }

    [TestMethod]
    public async Task UpdateStatus_OnAClosedTicket_IsInvalidState()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, status: MaintenanceTicketStatus.Resolved, dateResolved: DateTime.UtcNow);

        var result = await MaintenanceService.UpdateStatusAsync(db, scene.Manager.UserId, ticket.TicketId, MaintenanceTicketStatus.InProgress, null);

        Assert.AreEqual(MaintenanceOutcome.InvalidState, result.Outcome);
        Assert.AreEqual("This ticket is closed.", result.Message);
    }

    [TestMethod]
    public async Task UpdateStatus_ToTheSameStatus_IsInvalidState()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, status: MaintenanceTicketStatus.InProgress);

        var result = await MaintenanceService.UpdateStatusAsync(db, scene.Manager.UserId, ticket.TicketId, MaintenanceTicketStatus.InProgress, null);

        Assert.AreEqual(MaintenanceOutcome.InvalidState, result.Outcome);
        Assert.AreEqual("The ticket is already In progress.", result.Message);
    }

    [TestMethod]
    public async Task UpdateStatus_ToOutOfOrderWithoutEquipment_IsInvalid()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, location: "Lobby");

        var result = await MaintenanceService.UpdateStatusAsync(db, scene.Manager.UserId, ticket.TicketId, MaintenanceTicketStatus.OutOfOrder, null);

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Only tickets for equipment can be set to Out of order.", result.Message);
    }

    [TestMethod]
    public async Task UpdateStatus_ToOutOfOrderForRetiredEquipment_IsInvalid()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var retired = await NotificationsTestData.AddEquipmentAsync(db, "Old Rower", "Gym", EquipmentStatus.Retired);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, retired.EquipmentId);

        var result = await MaintenanceService.UpdateStatusAsync(db, scene.Manager.UserId, ticket.TicketId, MaintenanceTicketStatus.OutOfOrder, null);

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
    }

    // ---- Pure helpers --------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(MaintenanceTicketStatus.Open, true, true)]
    [DataRow(MaintenanceTicketStatus.InProgress, true, true)]
    [DataRow(MaintenanceTicketStatus.OutOfOrder, true, true)]
    [DataRow(MaintenanceTicketStatus.PendingApproval, true, false)]
    [DataRow(MaintenanceTicketStatus.Resolved, false, false)]
    [DataRow(MaintenanceTicketStatus.Unrepairable, false, false)]
    public void IsActive_AndIsWorkable_ClassifyEachStatus(MaintenanceTicketStatus status, bool active, bool workable)
    {
        Assert.AreEqual(active, MaintenanceService.IsActive(status));
        Assert.AreEqual(workable, MaintenanceService.IsWorkable(status));
    }

    [TestMethod]
    public void CanWorkOn_RequiresAWorkableTicketAndAManagerOrTheAssignee()
    {
        var assigned = new MaintenanceTicket { AssignedTechnicianId = 5, Status = MaintenanceTicketStatus.InProgress };
        var pending = new MaintenanceTicket { AssignedTechnicianId = 5, Status = MaintenanceTicketStatus.PendingApproval };

        Assert.IsTrue(MaintenanceService.CanWorkOn(assigned, 5, false));
        Assert.IsTrue(MaintenanceService.CanWorkOn(assigned, 9, true));
        Assert.IsFalse(MaintenanceService.CanWorkOn(assigned, 9, false));
        Assert.IsFalse(MaintenanceService.CanWorkOn(pending, 5, true));
        Assert.IsFalse(MaintenanceService.CanWorkOn(new MaintenanceTicket { Status = MaintenanceTicketStatus.Open }, 5, false));
    }

    [TestMethod]
    [DataRow(MaintenanceTicketStatus.Open, "Open")]
    [DataRow(MaintenanceTicketStatus.InProgress, "In progress")]
    [DataRow(MaintenanceTicketStatus.OutOfOrder, "Out of order")]
    [DataRow(MaintenanceTicketStatus.PendingApproval, "Awaiting approval")]
    [DataRow(MaintenanceTicketStatus.Resolved, "Resolved")]
    [DataRow(MaintenanceTicketStatus.Unrepairable, "Unrepairable")]
    public void StatusName_ReadsNaturally(MaintenanceTicketStatus status, string expected) =>
        Assert.AreEqual(expected, MaintenanceService.StatusName(status));

    [TestMethod]
    public async Task GetTechnicians_ListsMaintenanceStaffByName()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var zed = await NotificationsTestData.AddTechnicianAsync(db, "Zed Zimmer");
        var amy = await NotificationsTestData.AddTechnicianAsync(db, "Amy Adams");

        var technicians = await MaintenanceService.GetTechniciansAsync(db);

        CollectionAssert.AreEqual(
            new[] { amy.UserId, scene.Technician.UserId, zed.UserId }, technicians.Select(t => t.UserId).ToArray());
    }
}
