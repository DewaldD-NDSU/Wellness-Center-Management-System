using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Notifications;

// Completing, approving and rejecting repairs.
[TestClass]
public sealed class MaintenanceResolveTests : DbTestBase
{
    private const string Notes = "Replaced the drive belt";

    private static async Task<(NotificationsMaintenanceScene Scene, MaintenanceTicket Ticket)> OutOfOrderTicketAsync(
        WellnessCenterContext db, bool closes = false, int? technicianOverride = null)
    {
        var scene = await NotificationsMaintenanceData.SeedAsync(db, closes);
        var ticket = await NotificationsTestData.AddTicketAsync(
            db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, technicianOverride ?? scene.Technician.UserId,
            MaintenanceTicketStatus.OutOfOrder, takenOutOfService: true);
        var equipment = await db.EquipmentItems.FindAsync(scene.Treadmill.EquipmentId);
        equipment!.Status = EquipmentStatus.OutOfOrder;
        await db.SaveChangesAsync();
        return (scene, ticket);
    }

    // ---- Complete -------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Complete_ForAnUnknownTicketOrActor_IsNotFound()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var noTicket = await MaintenanceService.CompleteAsync(db, scene.Manager.UserId, 9999, RepairOutcome.Repaired, Notes);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId);
        var noActor = await MaintenanceService.CompleteAsync(db, 9999, ticket.TicketId, RepairOutcome.Repaired, Notes);

        Assert.AreEqual(MaintenanceOutcome.NotFound, noTicket.Outcome);
        Assert.AreEqual(MaintenanceOutcome.NotFound, noActor.Outcome);
    }

    [TestMethod]
    public async Task Complete_ByAnUnassignedNonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.CompleteAsync(db, scene.Reporter.UserId, ticket.TicketId, RepairOutcome.Repaired, Notes);

        Assert.AreEqual(MaintenanceOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only the assigned employee or a manager can update this ticket.", result.Message);
    }

    [TestMethod]
    [DataRow(MaintenanceTicketStatus.PendingApproval, "The repair is already waiting for a manager's approval.")]
    [DataRow(MaintenanceTicketStatus.Resolved, "This ticket is already closed.")]
    [DataRow(MaintenanceTicketStatus.Unrepairable, "This ticket is already closed.")]
    public async Task Complete_ForANonWorkableTicket_IsInvalidState(MaintenanceTicketStatus status, string message)
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, scene.Technician.UserId, status);

        var result = await MaintenanceService.CompleteAsync(db, scene.Technician.UserId, ticket.TicketId, RepairOutcome.Repaired, Notes);

        Assert.AreEqual(MaintenanceOutcome.InvalidState, result.Outcome);
        Assert.AreEqual(message, result.Message);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("abcd")]
    public async Task Complete_WithShortNotes_IsInvalid(string notes)
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.CompleteAsync(db, scene.Technician.UserId, ticket.TicketId, RepairOutcome.Repaired, notes);

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task Complete_WithNullNotes_IsInvalid()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.CompleteAsync(db, scene.Technician.UserId, ticket.TicketId, RepairOutcome.Repaired, null!);

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task Complete_WithOverlongNotes_IsInvalid()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.CompleteAsync(db, scene.Technician.UserId, ticket.TicketId, RepairOutcome.Repaired, new string('x', 1001));

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task Complete_ByTheTechnician_SendsTheRepairForApproval()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.CompleteAsync(db, scene.Technician.UserId, ticket.TicketId, RepairOutcome.Repaired, Notes);

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Message, "sent to a manager for approval");
        await using var check = NewContext();
        var saved = await NotificationsMaintenanceData.TicketAsync(check, ticket.TicketId);
        Assert.AreEqual(MaintenanceTicketStatus.PendingApproval, saved.Status);
        Assert.AreEqual(Notes, saved.ResolutionNotes);
        Assert.AreEqual(EquipmentStatus.OutOfOrder, (await NotificationsMaintenanceData.EquipmentAsync(check, scene.Treadmill.EquipmentId)).Status);
        var note = (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Manager.UserId)).Single();
        Assert.AreEqual("Repair ready for approval: Treadmill 1", note.Subject);
        Assert.IsTrue((await NotificationsMaintenanceData.EventsAsync(check, ticket.TicketId)).Any(e => e.Type == MaintenanceEventType.RepairCompleted));
    }

    [TestMethod]
    public async Task Complete_ByAManager_ResolvesAndReturnsTheEquipmentToService()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.CompleteAsync(db, scene.Manager.UserId, ticket.TicketId, RepairOutcome.Repaired, Notes);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual($"Ticket #{ticket.TicketId} is resolved and Treadmill 1 is back in service.", result.Message);
        await using var check = NewContext();
        var saved = await NotificationsMaintenanceData.TicketAsync(check, ticket.TicketId);
        Assert.AreEqual(MaintenanceTicketStatus.Resolved, saved.Status);
        Assert.IsNotNull(saved.DateResolved);
        Assert.IsFalse(saved.TakenOutOfService);
        Assert.AreEqual(EquipmentStatus.Available, (await NotificationsMaintenanceData.EquipmentAsync(check, scene.Treadmill.EquipmentId)).Status);
        var types = (await NotificationsMaintenanceData.EventsAsync(check, ticket.TicketId)).Select(e => e.Type).ToList();
        CollectionAssert.IsSubsetOf(
            new[] { MaintenanceEventType.RepairCompleted, MaintenanceEventType.RepairApproved, MaintenanceEventType.EquipmentReturned }, types);
        Assert.AreEqual(1, (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Technician.UserId)).Count);
    }

    [TestMethod]
    public async Task Complete_ByAManager_WhenAnotherTicketStillHoldsTheEquipment_KeepsItOutOfService()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);
        await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, takenOutOfService: true);

        var result = await MaintenanceService.CompleteAsync(db, scene.Manager.UserId, ticket.TicketId, RepairOutcome.Repaired, Notes);

        StringAssert.Contains(result.Message, "stays out of service because another open ticket is holding it");
        await using var check = NewContext();
        Assert.AreEqual(EquipmentStatus.OutOfOrder, (await NotificationsMaintenanceData.EquipmentAsync(check, scene.Treadmill.EquipmentId)).Status);
    }

    [TestMethod]
    public async Task Complete_ByAManager_ForATicketWithoutEquipment_JustResolves()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, technicianId: scene.Technician.UserId, location: "Lobby");

        var result = await MaintenanceService.CompleteAsync(db, scene.Manager.UserId, ticket.TicketId, RepairOutcome.Repaired, Notes);

        Assert.AreEqual($"Ticket #{ticket.TicketId} is resolved.", result.Message);
    }

    [TestMethod]
    public async Task Complete_ByAManager_WhenTheEquipmentWasAlreadyAvailable_JustResolves()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, scene.Technician.UserId);

        var result = await MaintenanceService.CompleteAsync(db, scene.Manager.UserId, ticket.TicketId, RepairOutcome.Repaired, Notes);

        Assert.AreEqual($"Ticket #{ticket.TicketId} is resolved.", result.Message);
    }

    [TestMethod]
    public async Task Complete_ByAManager_WhenTheEquipmentWasRetired_DoesNotReviveIt()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);
        var equipment = await db.EquipmentItems.FindAsync(scene.Treadmill.EquipmentId);
        equipment!.Status = EquipmentStatus.Retired;
        await db.SaveChangesAsync();

        var result = await MaintenanceService.CompleteAsync(db, scene.Manager.UserId, ticket.TicketId, RepairOutcome.Repaired, Notes);

        Assert.IsTrue(result.Succeeded);
        await using var check = NewContext();
        Assert.AreEqual(EquipmentStatus.Retired, (await NotificationsMaintenanceData.EquipmentAsync(check, scene.Treadmill.EquipmentId)).Status);
        Assert.IsFalse((await NotificationsMaintenanceData.TicketAsync(check, ticket.TicketId)).TakenOutOfService);
    }

    [TestMethod]
    public async Task Complete_AsUnrepairable_ClosesTheTicketAndKeepsTheEquipmentOut()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.CompleteAsync(db, scene.Technician.UserId, ticket.TicketId, RepairOutcome.Unrepairable, Notes);

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Message, "closed as unrepairable");
        await using var check = NewContext();
        var saved = await NotificationsMaintenanceData.TicketAsync(check, ticket.TicketId);
        Assert.AreEqual(MaintenanceTicketStatus.Unrepairable, saved.Status);
        Assert.IsNotNull(saved.DateResolved);
        Assert.AreEqual(EquipmentStatus.OutOfOrder, (await NotificationsMaintenanceData.EquipmentAsync(check, scene.Treadmill.EquipmentId)).Status);
        var note = (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Manager.UserId)).Single();
        Assert.AreEqual("Unrepairable: Treadmill 1", note.Subject);
    }

    [TestMethod]
    public async Task Complete_AsUnrepairable_TakesAvailableEquipmentOutOfService()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db, closesLocation: true);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, scene.Technician.UserId);

        await MaintenanceService.CompleteAsync(db, scene.Technician.UserId, ticket.TicketId, RepairOutcome.Unrepairable, Notes);

        await using var check = NewContext();
        Assert.AreEqual(EquipmentStatus.OutOfOrder, (await NotificationsMaintenanceData.EquipmentAsync(check, scene.Treadmill.EquipmentId)).Status);
        Assert.IsTrue((await NotificationsMaintenanceData.TicketAsync(check, ticket.TicketId)).TakenOutOfService);
        Assert.IsTrue(await MaintenanceService.IsLocationClosedAsync(check, "gym"));
    }

    [TestMethod]
    public async Task Complete_AsUnrepairable_ForARetiredItem_DoesNotChangeIt()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var retired = await NotificationsTestData.AddEquipmentAsync(db, "Old Bike", "Gym", EquipmentStatus.Retired);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, retired.EquipmentId, scene.Technician.UserId);

        await MaintenanceService.CompleteAsync(db, scene.Technician.UserId, ticket.TicketId, RepairOutcome.Unrepairable, Notes);

        await using var check = NewContext();
        Assert.AreEqual(EquipmentStatus.Retired, (await NotificationsMaintenanceData.EquipmentAsync(check, retired.EquipmentId)).Status);
    }

    [TestMethod]
    public async Task Complete_AsUnrepairable_ForATicketWithoutEquipment_Closes()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, technicianId: scene.Technician.UserId, location: "Lobby");

        var result = await MaintenanceService.CompleteAsync(db, scene.Technician.UserId, ticket.TicketId, RepairOutcome.Unrepairable, Notes);

        Assert.IsTrue(result.Succeeded);
        await using var check = NewContext();
        var note = (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Manager.UserId)).Single();
        Assert.AreEqual("Unrepairable: Lobby", note.Subject);
    }

    // ---- Approve --------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Approve_ByANonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.ApproveRepairAsync(db, scene.Technician.UserId, ticket.TicketId);

        Assert.AreEqual(MaintenanceOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    public async Task Approve_ForAnUnknownTicket_IsNotFound()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.ApproveRepairAsync(db, scene.Manager.UserId, 9999);

        Assert.AreEqual(MaintenanceOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    public async Task Approve_WhenNotPending_IsInvalidState()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.ApproveRepairAsync(db, scene.Manager.UserId, ticket.TicketId);

        Assert.AreEqual(MaintenanceOutcome.InvalidState, result.Outcome);
        Assert.AreEqual("This ticket isn't waiting for approval.", result.Message);
    }

    [TestMethod]
    public async Task Approve_ClosesThePendingTicketAndReturnsTheEquipment()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);
        await MaintenanceService.CompleteAsync(db, scene.Technician.UserId, ticket.TicketId, RepairOutcome.Repaired, Notes);

        var result = await MaintenanceService.ApproveRepairAsync(db, scene.Manager.UserId, ticket.TicketId);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual($"Ticket #{ticket.TicketId} is resolved and Treadmill 1 is back in service.", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(MaintenanceTicketStatus.Resolved, (await NotificationsMaintenanceData.TicketAsync(check, ticket.TicketId)).Status);
        Assert.AreEqual(EquipmentStatus.Available, (await NotificationsMaintenanceData.EquipmentAsync(check, scene.Treadmill.EquipmentId)).Status);
        var tech = await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Technician.UserId);
        Assert.IsTrue(tech.Any(n => n.Subject == "Repair approved: Treadmill 1"));
        var reporter = await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Reporter.UserId);
        Assert.IsTrue(reporter.Any(n => n.Subject == "Repair approved: Treadmill 1"));
    }

    // ---- Reject ---------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Reject_ByANonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.RejectRepairAsync(db, scene.Technician.UserId, ticket.TicketId, "Still slipping");

        Assert.AreEqual(MaintenanceOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("abcd")]
    public async Task Reject_WithAShortReason_IsInvalid(string reason)
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.RejectRepairAsync(db, scene.Manager.UserId, ticket.TicketId, reason);

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task Reject_WithNullOrOverlongReason_IsInvalid()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var nullReason = await MaintenanceService.RejectRepairAsync(db, scene.Manager.UserId, ticket.TicketId, null!);
        var tooLong = await MaintenanceService.RejectRepairAsync(db, scene.Manager.UserId, ticket.TicketId, new string('x', 501));

        Assert.AreEqual(MaintenanceOutcome.Invalid, nullReason.Outcome);
        Assert.AreEqual(MaintenanceOutcome.Invalid, tooLong.Outcome);
    }

    [TestMethod]
    public async Task Reject_ForAnUnknownTicket_IsNotFound()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.RejectRepairAsync(db, scene.Manager.UserId, 9999, "Still slipping");

        Assert.AreEqual(MaintenanceOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    public async Task Reject_WhenNotPending_IsInvalidState()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);

        var result = await MaintenanceService.RejectRepairAsync(db, scene.Manager.UserId, ticket.TicketId, "Still slipping");

        Assert.AreEqual(MaintenanceOutcome.InvalidState, result.Outcome);
    }

    [TestMethod]
    public async Task Reject_SendsThePendingTicketBackToTheTechnician()
    {
        await using var db = NewContext();
        var (scene, ticket) = await OutOfOrderTicketAsync(db);
        await MaintenanceService.CompleteAsync(db, scene.Technician.UserId, ticket.TicketId, RepairOutcome.Repaired, Notes);

        var result = await MaintenanceService.RejectRepairAsync(db, scene.Manager.UserId, ticket.TicketId, "  Still slipping  ");

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual($"Ticket #{ticket.TicketId} was sent back to the technician.", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(MaintenanceTicketStatus.InProgress, (await NotificationsMaintenanceData.TicketAsync(check, ticket.TicketId)).Status);
        var evt = (await NotificationsMaintenanceData.EventsAsync(check, ticket.TicketId)).Last(e => e.Type == MaintenanceEventType.RepairRejected);
        Assert.AreEqual("Repair not approved, sent back for more work: Still slipping", evt.Summary);
        var note = (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Technician.UserId)).Last();
        Assert.AreEqual("Repair sent back: Treadmill 1", note.Subject);
    }

    [TestMethod]
    public async Task Reject_ForAnUnassignedTicket_NotifiesNobody()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(
            db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, status: MaintenanceTicketStatus.PendingApproval);

        var result = await MaintenanceService.RejectRepairAsync(db, scene.Manager.UserId, ticket.TicketId, "Still slipping");

        Assert.IsTrue(result.Succeeded);
        await using var check = NewContext();
        Assert.AreEqual(0, (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Technician.UserId)).Count);
    }
}
