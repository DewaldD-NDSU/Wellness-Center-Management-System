using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Notifications;

// Equipment management, location closures, history and the list queries.
[TestClass]
public sealed class MaintenanceEquipmentAndQueryTests : DbTestBase
{
    // ---- AddEquipment ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task AddEquipment_ByAManager_AddsItAndRecordsHistory()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.AddEquipmentAsync(db, scene.Manager.UserId, "  Rower  ", " Studio B ", " Cardio ", true);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("Rower was added.", result.Message);
        await using var check = NewContext();
        var added = check.EquipmentItems.Single(e => e.Name == "Rower");
        Assert.AreEqual("Studio B", added.Location);
        Assert.AreEqual("Cardio", added.Category);
        Assert.IsTrue(added.ClosesLocationWhenUnavailable);
        var history = await MaintenanceService.GetEquipmentHistoryAsync(check, added.EquipmentId);
        Assert.AreEqual(MaintenanceEventType.EquipmentAdded, history.Single().Type);
        Assert.AreEqual("Rower was added in Studio B.", history.Single().Summary);
    }

    [TestMethod]
    public async Task AddEquipment_ByANonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.AddEquipmentAsync(db, scene.Technician.UserId, "Rower", "Studio", null, false);

        Assert.AreEqual(MaintenanceOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    [DataRow("R", "Studio", "")]
    [DataRow("Rower", "S", "")]
    [DataRow("", "Studio", "")]
    [DataRow("Rower", "", "")]
    public async Task AddEquipment_WithBadNameOrLocation_IsInvalid(string name, string location, string category)
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.AddEquipmentAsync(db, scene.Manager.UserId, name, location, category, false);

        Assert.AreEqual(MaintenanceOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task AddEquipment_WithOverlongFields_IsInvalid()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var longName = await MaintenanceService.AddEquipmentAsync(db, scene.Manager.UserId, new string('n', 101), "Studio", null, false);
        var longLocation = await MaintenanceService.AddEquipmentAsync(db, scene.Manager.UserId, "Rower", new string('l', 101), null, false);
        var longCategory = await MaintenanceService.AddEquipmentAsync(db, scene.Manager.UserId, "Rower", "Studio", new string('c', 51), false);
        var nulls = await MaintenanceService.AddEquipmentAsync(db, scene.Manager.UserId, null!, null!, null, false);

        Assert.AreEqual(MaintenanceOutcome.Invalid, longName.Outcome);
        Assert.AreEqual(MaintenanceOutcome.Invalid, longLocation.Outcome);
        Assert.AreEqual(MaintenanceOutcome.Invalid, longCategory.Outcome);
        Assert.AreEqual(MaintenanceOutcome.Invalid, nulls.Outcome);
    }

    [TestMethod]
    public async Task AddEquipment_Duplicate_IsInvalidUnlessTheOldOneIsRetired()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var duplicate = await MaintenanceService.AddEquipmentAsync(db, scene.Manager.UserId, "Treadmill 1", "Gym", null, false);
        var item = await db.EquipmentItems.FindAsync(scene.Treadmill.EquipmentId);
        item!.Status = EquipmentStatus.Retired;
        await db.SaveChangesAsync();
        var replacement = await MaintenanceService.AddEquipmentAsync(db, scene.Manager.UserId, "Treadmill 1", "Gym", null, false);

        Assert.AreEqual(MaintenanceOutcome.Invalid, duplicate.Outcome);
        Assert.AreEqual("That equipment is already listed for that location.", duplicate.Message);
        Assert.IsTrue(replacement.Succeeded);
    }

    // ---- SetClosesLocation ----------------------------------------------------------------------------------

    [TestMethod]
    public async Task SetClosesLocation_ByANonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.SetClosesLocationAsync(db, scene.Technician.UserId, scene.Treadmill.EquipmentId, true);

        Assert.AreEqual(MaintenanceOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    public async Task SetClosesLocation_ForUnknownEquipment_IsNotFound()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.SetClosesLocationAsync(db, scene.Manager.UserId, 9999, true);

        Assert.AreEqual(MaintenanceOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    public async Task SetClosesLocation_WithTheSameValue_ChangesNothing()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db, closesLocation: false);

        var result = await MaintenanceService.SetClosesLocationAsync(db, scene.Manager.UserId, scene.Treadmill.EquipmentId, false);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("No change was needed.", result.Message);
        Assert.AreEqual(0, (await NotificationsMaintenanceData.EventsAsync(db)).Count);
    }

    [TestMethod]
    public async Task SetClosesLocation_TurnedOnAndOff_RecordsBothMessages()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var on = await MaintenanceService.SetClosesLocationAsync(db, scene.Manager.UserId, scene.Treadmill.EquipmentId, true);
        var off = await MaintenanceService.SetClosesLocationAsync(db, scene.Manager.UserId, scene.Treadmill.EquipmentId, false);

        Assert.AreEqual("The setting was saved.", on.Message);
        Assert.AreEqual("The setting was saved.", off.Message);
        await using var check = NewContext();
        var events = await NotificationsMaintenanceData.EventsAsync(check);
        Assert.AreEqual("Sessions in Gym are now blocked while Treadmill 1 is out of order.", events[0].Summary);
        Assert.AreEqual("Sessions in Gym are no longer blocked when Treadmill 1 is out of order.", events[1].Summary);
    }

    // ---- RetireEquipment ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Retire_ByANonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.RetireEquipmentAsync(db, scene.Technician.UserId, scene.Treadmill.EquipmentId, "Worn out");

        Assert.AreEqual(MaintenanceOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    public async Task Retire_WithABadReason_IsInvalid()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var shortReason = await MaintenanceService.RetireEquipmentAsync(db, scene.Manager.UserId, scene.Treadmill.EquipmentId, "no");
        var longReason = await MaintenanceService.RetireEquipmentAsync(db, scene.Manager.UserId, scene.Treadmill.EquipmentId, new string('x', 401));
        var nullReason = await MaintenanceService.RetireEquipmentAsync(db, scene.Manager.UserId, scene.Treadmill.EquipmentId, null!);

        Assert.AreEqual(MaintenanceOutcome.Invalid, shortReason.Outcome);
        Assert.AreEqual(MaintenanceOutcome.Invalid, longReason.Outcome);
        Assert.AreEqual(MaintenanceOutcome.Invalid, nullReason.Outcome);
    }

    [TestMethod]
    public async Task Retire_ForUnknownEquipment_IsNotFound()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.RetireEquipmentAsync(db, scene.Manager.UserId, 9999, "Worn out");

        Assert.AreEqual(MaintenanceOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    public async Task Retire_TwiceIsInvalidState()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        await MaintenanceService.RetireEquipmentAsync(db, scene.Manager.UserId, scene.Treadmill.EquipmentId, "Worn out");

        var again = await MaintenanceService.RetireEquipmentAsync(db, scene.Manager.UserId, scene.Treadmill.EquipmentId, "Worn out");

        Assert.AreEqual(MaintenanceOutcome.InvalidState, again.Outcome);
        Assert.AreEqual("That equipment is already retired.", again.Message);
    }

    [TestMethod]
    public async Task Retire_WithoutTickets_JustRetires()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);

        var result = await MaintenanceService.RetireEquipmentAsync(db, scene.Manager.UserId, scene.Treadmill.EquipmentId, "Worn out");

        Assert.AreEqual("Treadmill 1 was retired.", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(EquipmentStatus.Retired, (await NotificationsMaintenanceData.EquipmentAsync(check, scene.Treadmill.EquipmentId)).Status);
    }

    [TestMethod]
    public async Task Retire_ClosesEveryOpenTicketForTheEquipment()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var open = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId);
        var withNotes = await NotificationsTestData.AddTicketAsync(
            db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, status: MaintenanceTicketStatus.PendingApproval, resolutionNotes: "Existing notes");
        var done = await NotificationsTestData.AddTicketAsync(
            db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, status: MaintenanceTicketStatus.Resolved, dateResolved: DateTime.UtcNow);

        var result = await MaintenanceService.RetireEquipmentAsync(db, scene.Manager.UserId, scene.Treadmill.EquipmentId, "Worn out");

        Assert.AreEqual("Treadmill 1 was retired and 2 open ticket(s) were closed.", result.Message);
        await using var check = NewContext();
        var first = await NotificationsMaintenanceData.TicketAsync(check, open.TicketId);
        Assert.AreEqual(MaintenanceTicketStatus.Unrepairable, first.Status);
        Assert.AreEqual("Closed because the equipment was retired.", first.ResolutionNotes);
        Assert.AreEqual("Existing notes", (await NotificationsMaintenanceData.TicketAsync(check, withNotes.TicketId)).ResolutionNotes);
        Assert.AreEqual(MaintenanceTicketStatus.Resolved, (await NotificationsMaintenanceData.TicketAsync(check, done.TicketId)).Status);
    }

    // ---- Closed locations -----------------------------------------------------------------------------------

    [TestMethod]
    public async Task ClosedLocations_ListsOnlyOutOfOrderEquipmentThatClosesItsRoom()
    {
        await using var db = NewContext();
        await NotificationsTestData.AddEquipmentAsync(db, "A", "Gym", EquipmentStatus.OutOfOrder, closesLocation: true);
        await NotificationsTestData.AddEquipmentAsync(db, "B", "Gym", EquipmentStatus.OutOfOrder, closesLocation: true);
        await NotificationsTestData.AddEquipmentAsync(db, "C", "Pool", EquipmentStatus.OutOfOrder, closesLocation: false);
        await NotificationsTestData.AddEquipmentAsync(db, "D", "Studio", EquipmentStatus.Available, closesLocation: true);

        var closed = await MaintenanceService.GetClosedLocationsAsync(db);

        Assert.AreEqual(1, closed.Count);
        Assert.IsTrue(closed.Contains("GYM"));
        Assert.IsTrue(await MaintenanceService.IsLocationClosedAsync(db, "gym"));
        Assert.IsFalse(await MaintenanceService.IsLocationClosedAsync(db, "Pool"));
        Assert.IsFalse(await MaintenanceService.IsLocationClosedAsync(db, "Studio"));
    }

    // ---- History --------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task TicketHistory_IsOldestFirst_AndEquipmentHistoryNewestFirstAndLimited()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var ticket = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId);
        var now = DateTime.UtcNow;
        for (var i = 0; i < 4; i++)
        {
            db.MaintenanceEvents.Add(new MaintenanceEvent
            {
                TicketId = ticket.TicketId,
                EquipmentId = scene.Treadmill.EquipmentId,
                ActorName = "Tester",
                Type = MaintenanceEventType.StatusChanged,
                Summary = $"Step {i}",
                Timestamp = now.AddMinutes(i)
            });
        }

        await db.SaveChangesAsync();

        var byTicket = await MaintenanceService.GetTicketHistoryAsync(db, ticket.TicketId);
        var byEquipment = await MaintenanceService.GetEquipmentHistoryAsync(db, scene.Treadmill.EquipmentId, 2);
        var other = await MaintenanceService.GetTicketHistoryAsync(db, 9999);

        CollectionAssert.AreEqual(new[] { "Step 0", "Step 1", "Step 2", "Step 3" }, byTicket.Select(e => e.Summary).ToArray());
        CollectionAssert.AreEqual(new[] { "Step 3", "Step 2" }, byEquipment.Select(e => e.Summary).ToArray());
        Assert.AreEqual(0, other.Count);
    }

    // ---- Queries --------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetTickets_Active_AreSortedByPriorityThenAge()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var now = DateTime.UtcNow;
        var lowOld = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, priority: MaintenancePriority.Low, dateReported: now.AddDays(-5));
        var highNew = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, priority: MaintenancePriority.High, dateReported: now.AddDays(-1));
        var highOld = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, priority: MaintenancePriority.High, dateReported: now.AddDays(-3));
        await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, status: MaintenanceTicketStatus.Resolved, dateResolved: now);

        var rows = await MaintenanceService.GetTicketsAsync(db, activeOnly: true);

        CollectionAssert.AreEqual(
            new[] { highOld.TicketId, highNew.TicketId, lowOld.TicketId }, rows.Select(r => r.Ticket.TicketId).ToArray());
    }

    [TestMethod]
    public async Task GetTickets_Closed_AreSortedByResolutionDate()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var now = DateTime.UtcNow;
        var older = await NotificationsTestData.AddTicketAsync(
            db, scene.Reporter.UserId, status: MaintenanceTicketStatus.Resolved, dateReported: now.AddDays(-9), dateResolved: now.AddDays(-4));
        var newer = await NotificationsTestData.AddTicketAsync(
            db, scene.Reporter.UserId, status: MaintenanceTicketStatus.Unrepairable, dateReported: now.AddDays(-8), dateResolved: now.AddDays(-1));
        var noResolvedDate = await NotificationsTestData.AddTicketAsync(
            db, scene.Reporter.UserId, status: MaintenanceTicketStatus.Resolved, dateReported: now.AddDays(-2));
        await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId);

        var rows = await MaintenanceService.GetTicketsAsync(db, activeOnly: false);

        CollectionAssert.AreEqual(
            new[] { newer.TicketId, noResolvedDate.TicketId, older.TicketId }, rows.Select(r => r.Ticket.TicketId).ToArray());
    }

    [TestMethod]
    public async Task GetTickets_ForAUser_ReturnsOnlyTicketsTheyReportedOrWereAssigned()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var reported = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId);
        var assigned = await NotificationsTestData.AddTicketAsync(db, scene.Manager.UserId, technicianId: scene.Reporter.UserId);
        await NotificationsTestData.AddTicketAsync(db, scene.Manager.UserId, technicianId: scene.Technician.UserId);

        var rows = await MaintenanceService.GetTicketsAsync(db, true, scene.Reporter.UserId);

        CollectionAssert.AreEquivalent(new[] { reported.TicketId, assigned.TicketId }, rows.Select(r => r.Ticket.TicketId).ToArray());
    }

    [TestMethod]
    public async Task GetTickets_FillsInNamesAndHandlesMissingEquipmentAndTechnician()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var full = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, scene.Technician.UserId);
        var bare = await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, location: "Lobby");

        var fullRow = await MaintenanceService.GetTicketAsync(db, full.TicketId);
        var bareRow = await MaintenanceService.GetTicketAsync(db, bare.TicketId);
        var missing = await MaintenanceService.GetTicketAsync(db, 9999);

        Assert.AreEqual("Treadmill 1", fullRow!.EquipmentName);
        Assert.AreEqual("Rita Reporter", fullRow.ReporterName);
        Assert.AreEqual("Tom Technician", fullRow.TechnicianName);
        Assert.IsNull(bareRow!.EquipmentName);
        Assert.IsNull(bareRow.TechnicianName);
        Assert.IsNull(missing);
    }

    [TestMethod]
    public async Task GetTicket_WithAnUnknownReporter_FallsBackToUnknown()
    {
        await using var db = NewContext();
        var ticket = await NotificationsTestData.AddTicketAsync(db, 424242);

        var row = await MaintenanceService.GetTicketAsync(db, ticket.TicketId);

        Assert.AreEqual("Unknown", row!.ReporterName);
    }

    [TestMethod]
    public async Task GetEquipment_CountsActiveTicketsAndOptionallyIncludesRetired()
    {
        await using var db = NewContext();
        var scene = await NotificationsMaintenanceData.SeedAsync(db);
        var retired = await NotificationsTestData.AddEquipmentAsync(db, "Old Bike", "Gym", EquipmentStatus.Retired);
        var pool = await NotificationsTestData.AddEquipmentAsync(db, "Pump", "Pool");
        await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId);
        await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, status: MaintenanceTicketStatus.PendingApproval);
        await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, scene.Treadmill.EquipmentId, status: MaintenanceTicketStatus.Resolved);
        await NotificationsTestData.AddTicketAsync(db, scene.Reporter.UserId, location: "Lobby");

        var active = await MaintenanceService.GetEquipmentAsync(db, includeRetired: false);
        var all = await MaintenanceService.GetEquipmentAsync(db, includeRetired: true);

        CollectionAssert.AreEqual(new[] { "Treadmill 1", "Pump" }, active.Select(r => r.Equipment.Name).ToArray());
        Assert.AreEqual(2, active.Single(r => r.Equipment.EquipmentId == scene.Treadmill.EquipmentId).ActiveTickets);
        Assert.AreEqual(0, active.Single(r => r.Equipment.EquipmentId == pool.EquipmentId).ActiveTickets);
        Assert.AreEqual(3, all.Count);
        Assert.IsTrue(all.Any(r => r.Equipment.EquipmentId == retired.EquipmentId));
    }

    [TestMethod]
    public void MaintenanceResult_Succeeded_ReflectsTheOutcome()
    {
        Assert.IsTrue(new MaintenanceResult(MaintenanceOutcome.Success, "ok").Succeeded);
        Assert.IsFalse(new MaintenanceResult(MaintenanceOutcome.Invalid, "no").Succeeded);
    }
}
