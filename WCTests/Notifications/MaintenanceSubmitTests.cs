using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;
using WCTests.Infrastructure;

namespace WCTests.Notifications;

// Reporting a problem: validation, the out-of-service option and who is told.
[TestClass]
public sealed class MaintenanceSubmitTests : DbTestBase
{
    private static TicketInput Input(
        int? equipmentId = null, string location = "Gym", string description = "The belt is slipping badly",
        MaintenancePriority priority = MaintenancePriority.High, bool takeOutOfService = false) =>
        new(equipmentId, location, description, priority, takeOutOfService);

    [TestMethod]
    public async Task Submit_CreatesAnOpenTicketAndTellsTheManagers()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var otherManager = await BillingTestData.AddStaffAsync(db, RoleCatalog.Administrator, name: "Ada Admin");

        var result = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(scene.Treadmill.EquipmentId, location: "  ", description: "  The belt is slipping badly  "));

        Assert.AreEqual(MaintenanceOutcome.Success, result.Outcome);
        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual($"Ticket #{result.TicketId} was submitted and added to the maintenance queue.", result.Message);
        await using var check = NewContext();
        var ticket = await NotificationsMaintenanceData.TicketAsync(check, result.TicketId!.Value);
        Assert.AreEqual(MaintenanceTicketStatus.Open, ticket.Status);
        Assert.AreEqual("Gym", ticket.Location);
        Assert.AreEqual("The belt is slipping badly", ticket.IssueDescription);
        Assert.AreEqual(scene.Reporter.UserId, ticket.ReportedByStaffId);
        Assert.AreEqual(scene.Treadmill.EquipmentId, ticket.EquipmentId);
        Assert.AreEqual(MaintenancePriority.High, ticket.Priority);
        Assert.IsFalse(ticket.TakenOutOfService);

        var events = await NotificationsMaintenanceData.EventsAsync(check, ticket.TicketId);
        Assert.AreEqual(MaintenanceEventType.Submitted, events.Single().Type);
        Assert.AreEqual("Rita Reporter", events.Single().ActorName);
        Assert.AreEqual("Rita Reporter reported: The belt is slipping badly", events.Single().Summary);

        var managerNote = (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Manager.UserId)).Single();
        Assert.AreEqual("New High maintenance ticket: Treadmill 1", managerNote.Subject);
        Assert.AreEqual($"/maintenance/{ticket.TicketId}", managerNote.LinkUrl);
        StringAssert.Contains(managerNote.Body, "Rita Reporter reported a problem at Gym");
        Assert.AreEqual(1, (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, otherManager.UserId)).Count);
        Assert.AreEqual(0, (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Reporter.UserId)).Count);
        Assert.AreEqual(0, (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Technician.UserId)).Count);
    }

    [TestMethod]
    public async Task Submit_ForAFacilityHazardWithoutEquipment_UsesTheLocation()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(null, "Lobby", "Wet floor near the door", MaintenancePriority.Urgent));

        Assert.IsTrue(result.Succeeded);
        await using var check = NewContext();
        var ticket = await NotificationsMaintenanceData.TicketAsync(check, result.TicketId!.Value);
        Assert.IsNull(ticket.EquipmentId);
        Assert.AreEqual("Lobby", ticket.Location);
        var note = (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Manager.UserId)).Single();
        Assert.AreEqual("New Urgent maintenance ticket: Lobby", note.Subject);
    }

    [TestMethod]
    public async Task Submit_WhenTheManagerReportsIt_DoesNotNotifyThemselves()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.SubmitAsync(db, scene.Manager.UserId, Input(scene.Treadmill.EquipmentId));

        Assert.IsTrue(result.Succeeded);
        await using var check = NewContext();
        Assert.AreEqual(0, (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Manager.UserId)).Count);
    }

    [TestMethod]
    public async Task Submit_WithTakeOutOfService_TakesTheEquipmentOutAndFlagsTheTicket()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db, closesLocation: true);

        var result = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(scene.Treadmill.EquipmentId, takeOutOfService: true));

        Assert.IsTrue(result.Succeeded);
        await using var check = NewContext();
        var ticket = await NotificationsMaintenanceData.TicketAsync(check, result.TicketId!.Value);
        Assert.AreEqual(MaintenanceTicketStatus.OutOfOrder, ticket.Status);
        Assert.IsTrue(ticket.TakenOutOfService);
        var equipment = await NotificationsMaintenanceData.EquipmentAsync(check, scene.Treadmill.EquipmentId);
        Assert.AreEqual(EquipmentStatus.OutOfOrder, equipment.Status);

        var events = await NotificationsMaintenanceData.EventsAsync(check, ticket.TicketId);
        CollectionAssert.AreEqual(
            new[] { MaintenanceEventType.Submitted, MaintenanceEventType.EquipmentOutOfService, MaintenanceEventType.StatusChanged },
            events.Select(e => e.Type).ToArray());
        Assert.AreEqual("Treadmill 1 was taken out of service. Sessions in Gym can't be reserved until it is back.", events[1].Summary);
        var note = (await NotificationsMaintenanceData.MaintenanceNotesAsync(check, scene.Manager.UserId)).Single();
        StringAssert.EndsWith(note.Body, "The equipment was taken out of service.");
    }

    [TestMethod]
    public async Task Submit_WithTakeOutOfService_WhenEquipmentIsAlreadyOut_DoesNotRepeatTheEquipmentEvent()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var broken = await NotificationsTestData.AddEquipmentAsync(db, "Bike 2", "Gym", EquipmentStatus.OutOfOrder);

        var result = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(broken.EquipmentId, takeOutOfService: true));

        Assert.IsTrue(result.Succeeded);
        await using var check = NewContext();
        var events = await NotificationsMaintenanceData.EventsAsync(check, result.TicketId);
        CollectionAssert.AreEqual(new[] { MaintenanceEventType.Submitted, MaintenanceEventType.StatusChanged }, events.Select(e => e.Type).ToArray());
        Assert.IsTrue((await NotificationsMaintenanceData.TicketAsync(check, result.TicketId!.Value)).TakenOutOfService);
    }

    [TestMethod]
    public async Task Submit_ByANonEmployee_IsNotAllowed()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var member = await NotificationsTestData.AddMemberAsync(db);

        var result = await MaintenanceService.SubmitAsync(db, member.UserId, Input(scene.Treadmill.EquipmentId));
        var unknown = await MaintenanceService.SubmitAsync(db, 999999, Input(scene.Treadmill.EquipmentId));

        Assert.AreEqual(MaintenanceOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only employees can submit maintenance tickets.", result.Message);
        Assert.AreEqual(MaintenanceOutcome.NotAllowed, unknown.Outcome);
        Assert.IsNull(result.TicketId);
        Assert.AreEqual(0, db.MaintenanceTickets.Count());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("    ")]
    [DataRow("Oops")]
    public async Task Submit_WithATooShortDescription_IsInvalid(string description)
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(scene.Treadmill.EquipmentId, description: description));

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Describe the problem in 5 to 1000 characters.", result.Message);
    }

    [TestMethod]
    public async Task Submit_DescriptionLengthBoundaries()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var shortest = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(scene.Treadmill.EquipmentId, description: new string('a', 5)));
        var longest = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(scene.Treadmill.EquipmentId, description: new string('b', 1000)));
        var tooLong = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(scene.Treadmill.EquipmentId, description: new string('c', 1001)));

        Assert.IsTrue(shortest.Succeeded);
        Assert.IsTrue(longest.Succeeded);
        Assert.AreEqual(MaintenanceOutcome.Invalid, tooLong.Outcome);
    }

    [TestMethod]
    public async Task Submit_WithAnUndefinedPriority_IsInvalid()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(scene.Treadmill.EquipmentId, priority: (MaintenancePriority)99));

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Choose a priority.", result.Message);
    }

    [TestMethod]
    public async Task Submit_ForMissingEquipment_IsNotFound()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(424242));

        Assert.AreEqual(MaintenanceOutcome.NotFound, result.Outcome);
        Assert.AreEqual("That equipment could not be found.", result.Message);
    }

    [TestMethod]
    public async Task Submit_ForRetiredEquipment_IsInvalid()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var retired = await NotificationsTestData.AddEquipmentAsync(db, "Old Rower", "Gym", EquipmentStatus.Retired);

        var result = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(retired.EquipmentId));

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
        Assert.AreEqual("That equipment has been retired.", result.Message);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("x")]
    public async Task Submit_WithoutEquipmentAndNoUsableLocation_IsInvalid(string location)
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(null, location));

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Choose the equipment, or enter where the problem is.", result.Message);
    }

    [TestMethod]
    public async Task Submit_WithATooLongLocation_IsInvalid()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(null, new string('L', 101)));

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task Submit_TakeOutOfServiceWithoutEquipment_IsInvalid()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, Input(null, "Lobby", takeOutOfService: true));

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Choose the equipment you want taken out of service.", result.Message);
        Assert.AreEqual(0, db.MaintenanceTickets.Count());
    }

    [TestMethod]
    public async Task Submit_WithANullDescriptionOrLocation_IsTreatedAsEmpty()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var noDescription = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, new TicketInput(scene.Treadmill.EquipmentId, "Gym", null!, MaintenancePriority.Low, false));
        var noLocation = await MaintenanceService.SubmitAsync(db, scene.Reporter.UserId, new TicketInput(null, null!, "Something is wrong here", MaintenancePriority.Low, false));

        Assert.AreEqual(MaintenanceOutcome.Invalid, noDescription.Outcome);
        Assert.AreEqual(MaintenanceOutcome.Invalid, noLocation.Outcome);
    }
}
