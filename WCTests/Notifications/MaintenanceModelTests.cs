using Wellness_Center_Management_System.Models;

namespace WCTests.Notifications;

// The small bits of logic and defaults on the notification and maintenance models.
[TestClass]
public sealed class MaintenanceModelTests
{
    // ---- MaintenanceTicket ---------------------------------------------------------------------------------

    [TestMethod]
    public void Ticket_StartsOpenWithNormalPriority()
    {
        var before = DateTime.UtcNow;
        var ticket = new MaintenanceTicket();

        Assert.AreEqual(MaintenanceTicketStatus.Open, ticket.Status);
        Assert.AreEqual(MaintenancePriority.Normal, ticket.Priority);
        Assert.IsTrue(ticket.DateReported >= before.AddSeconds(-1) && ticket.DateReported <= DateTime.UtcNow.AddSeconds(1));
        Assert.IsFalse(ticket.TakenOutOfService);
        Assert.IsNull(ticket.EquipmentId);
        Assert.IsNull(ticket.AssignedTechnicianId);
        Assert.IsNull(ticket.DateResolved);
        Assert.AreEqual(string.Empty, ticket.Location);
        Assert.AreEqual(string.Empty, ticket.IssueDescription);
    }

    [TestMethod]
    public void CreateTicket_CopiesEveryValue()
    {
        var reported = new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        var ticket = new MaintenanceTicket();

        ticket.CreateTicket(7, 3, "Gym", "Belt is slipping", 9, MaintenancePriority.High, MaintenanceTicketStatus.InProgress, reported);

        Assert.AreEqual(7, ticket.EquipmentId);
        Assert.AreEqual(3, ticket.ReportedByStaffId);
        Assert.AreEqual("Gym", ticket.Location);
        Assert.AreEqual("Belt is slipping", ticket.IssueDescription);
        Assert.AreEqual(9, ticket.AssignedTechnicianId);
        Assert.AreEqual(MaintenancePriority.High, ticket.Priority);
        Assert.AreEqual(MaintenanceTicketStatus.InProgress, ticket.Status);
        Assert.AreEqual(reported, ticket.DateReported);
    }

    [TestMethod]
    public void CreateTicket_AllowsNoEquipmentAndNoTechnician()
    {
        var ticket = new MaintenanceTicket();

        ticket.CreateTicket(null, 3, "Lobby", "Broken light", null, MaintenancePriority.Low, MaintenanceTicketStatus.Open, DateTime.UtcNow);

        Assert.IsNull(ticket.EquipmentId);
        Assert.IsNull(ticket.AssignedTechnicianId);
    }

    [TestMethod]
    public void AssignTechnician_RecordsTheStaffMember()
    {
        var ticket = new MaintenanceTicket();

        ticket.AssignTechnician(12);

        Assert.AreEqual(12, ticket.AssignedTechnicianId);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-5)]
    public void AssignTechnician_RejectsNonPositiveIds(int staffId)
    {
        var ticket = new MaintenanceTicket();

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => ticket.AssignTechnician(staffId));
        Assert.IsNull(ticket.AssignedTechnicianId);
    }

    [TestMethod]
    public void UpdateStatus_SetsTheStatus()
    {
        var ticket = new MaintenanceTicket();

        ticket.UpdateStatus(MaintenanceTicketStatus.Resolved);

        Assert.AreEqual(MaintenanceTicketStatus.Resolved, ticket.Status);
    }

    [TestMethod]
    public void FlagOutOfOrder_MarksTheTicketOutOfOrder()
    {
        var ticket = new MaintenanceTicket();

        ticket.FlagOutOfOrder();

        Assert.AreEqual(MaintenanceTicketStatus.OutOfOrder, ticket.Status);
    }

    // ---- Equipment -----------------------------------------------------------------------------------------

    [TestMethod]
    public void Equipment_StartsAvailableAndDoesNotCloseItsLocation()
    {
        var before = DateTime.UtcNow;
        var equipment = new Equipment();

        Assert.AreEqual(EquipmentStatus.Available, equipment.Status);
        Assert.IsFalse(equipment.ClosesLocationWhenUnavailable);
        Assert.AreEqual(string.Empty, equipment.Name);
        Assert.AreEqual(string.Empty, equipment.Location);
        Assert.AreEqual(string.Empty, equipment.Category);
        Assert.IsTrue(equipment.StatusChangedAt >= before.AddSeconds(-1) && equipment.StatusChangedAt <= DateTime.UtcNow.AddSeconds(1));
    }

    [TestMethod]
    public void MaintenanceEvent_StartsWithEmptyTextAndACurrentTimestamp()
    {
        var before = DateTime.UtcNow;
        var maintenanceEvent = new MaintenanceEvent();

        Assert.AreEqual(string.Empty, maintenanceEvent.ActorName);
        Assert.AreEqual(string.Empty, maintenanceEvent.Summary);
        Assert.IsNull(maintenanceEvent.TicketId);
        Assert.IsNull(maintenanceEvent.EquipmentId);
        Assert.IsTrue(maintenanceEvent.Timestamp >= before.AddSeconds(-1));
    }

    // ---- Notification models -------------------------------------------------------------------------------

    [TestMethod]
    public void Notification_StartsUnreadWithNoDeliveries()
    {
        var note = new Notification();

        Assert.IsNull(note.ReadAt);
        Assert.IsFalse(note.IsEmergency);
        Assert.IsNull(note.DedupeKey);
        Assert.AreEqual(0, note.Deliveries.Count);
        Assert.AreEqual(string.Empty, note.Subject);
        Assert.AreEqual(string.Empty, note.Body);
    }

    [TestMethod]
    public void NotificationDelivery_StartsPendingWithNoAttempts()
    {
        var delivery = new NotificationDelivery();

        Assert.AreEqual(DeliveryStatus.Pending, delivery.Status);
        Assert.AreEqual(0, delivery.Attempts);
        Assert.AreEqual(4, NotificationDelivery.MaxAttempts);
        Assert.IsNull(delivery.NextAttemptAt);
        Assert.IsNull(delivery.SentAt);
    }

    [TestMethod]
    public void NotificationPreference_DefaultsToEmailAndPushOnly()
    {
        var preference = new NotificationPreference();

        Assert.IsTrue(preference.EmailEnabled);
        Assert.IsFalse(preference.SmsEnabled);
        Assert.IsTrue(preference.PushEnabled);
    }

    [TestMethod]
    public void Announcement_DefaultsToAMemberBannerByEmailAndPush()
    {
        var announcement = new Announcement();

        Assert.AreEqual(AnnouncementAudience.AllMembers, announcement.Audience);
        Assert.IsTrue(announcement.SendEmail);
        Assert.IsFalse(announcement.SendSms);
        Assert.IsTrue(announcement.SendPush);
        Assert.IsTrue(announcement.ShowBanner);
        Assert.IsFalse(announcement.IsEmergency);
    }

    [TestMethod]
    public void Announcement_IsActiveUntilRetractedOrExpired()
    {
        var now = new DateTime(2025, 6, 1, 12, 0, 0, DateTimeKind.Utc);

        Assert.IsTrue(new Announcement().IsActive(now));
        Assert.IsTrue(new Announcement { ExpiresAt = now.AddMinutes(1) }.IsActive(now));
        Assert.IsFalse(new Announcement { ExpiresAt = now }.IsActive(now));
        Assert.IsFalse(new Announcement { ExpiresAt = now.AddMinutes(-1) }.IsActive(now));
        Assert.IsFalse(new Announcement { RetractedAt = now.AddMinutes(-5) }.IsActive(now));
        Assert.IsFalse(new Announcement { RetractedAt = now.AddMinutes(-5), ExpiresAt = now.AddDays(1) }.IsActive(now));
    }
}
