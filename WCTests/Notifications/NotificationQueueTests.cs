using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;
using WCTests.Infrastructure;

namespace WCTests.Notifications;

// Creating notifications: who gets which outside deliveries, de-duplication, and saving without ever failing the caller.
[TestClass]
public sealed class NotificationQueueTests : DbTestBase
{
    private async Task<Notification?> QueueAndSaveAsync(
        int userId, string subject = "Subject", string body = "Body", string? link = "/somewhere", string? dedupeKey = null,
        Routing? routing = null, NotificationCategory category = NotificationCategory.Reminder)
    {
        await using var db = NewContext();
        var note = await NotificationService.QueueAsync(db, userId, category, subject, body, link, dedupeKey, routing);
        await db.SaveChangesAsync();
        return note;
    }

    private async Task<List<NotificationDelivery>> DeliveriesAsync()
    {
        await using var db = NewContext();
        return await db.NotificationDeliveries.AsNoTracking().OrderBy(d => d.Channel).ToListAsync();
    }

    [TestMethod]
    public void StandardRouting_UsesEveryChannelWithoutOverride()
    {
        Assert.AreEqual(new Routing(true, true, true), Routing.Standard);
        Assert.IsFalse(Routing.Standard.Override);
        Assert.IsFalse(Routing.Standard.RecordSkipped);
    }

    [TestMethod]
    public void RetryDelays_GrowFromOneToFifteenMinutes()
    {
        CollectionAssert.AreEqual(
            new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15) }, NotificationService.RetryDelays);
    }

    [TestMethod]
    public async Task Queue_ForUnknownUser_ReturnsNullAndAddsNothing()
    {
        await using var db = NewContext();

        var note = await NotificationService.QueueAsync(db, 98765, NotificationCategory.Reminder, "Subject", "Body");
        await db.SaveChangesAsync();

        Assert.IsNull(note);
        Assert.AreEqual(0, await db.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task Queue_WithoutPreferences_UsesTheDefaultsEmailAndPushOnly()
    {
        int memberId;
        await using (var db = NewContext())
        {
            var member = await NotificationsTestData.AddMemberAsync(db, phone: "5551230000");
            memberId = member.UserId;
        }

        var note = await QueueAndSaveAsync(memberId, "Hi there", "A body", "/link", category: NotificationCategory.Billing);

        Assert.IsNotNull(note);
        await using var check = NewContext();
        var saved = (await NotificationsTestData.NotificationsForAsync(check, memberId)).Single();
        Assert.AreEqual("Hi there", saved.Subject);
        Assert.AreEqual("A body", saved.Body);
        Assert.AreEqual("/link", saved.LinkUrl);
        Assert.AreEqual(NotificationCategory.Billing, saved.Category);
        Assert.IsFalse(saved.IsEmergency);
        Assert.IsNull(saved.ReadAt);
        Assert.IsNull(saved.AnnouncementId);

        var email = saved.Deliveries.Single(d => d.Channel == DeliveryChannel.Email);
        Assert.AreEqual(DeliveryStatus.Pending, email.Status);
        Assert.IsTrue(email.Destination!.EndsWith("@billing.test"));
        var push = saved.Deliveries.Single(d => d.Channel == DeliveryChannel.Push);
        Assert.AreEqual(DeliveryStatus.Pending, push.Status);
        Assert.AreEqual($"device-{memberId}", push.Destination);
        Assert.IsFalse(saved.Deliveries.Any(d => d.Channel == DeliveryChannel.Sms));
    }

    [TestMethod]
    public async Task Queue_WhenSmsIsEnabledAndThereIsAPhone_AddsAPendingSmsDelivery()
    {
        int memberId;
        await using (var db = NewContext())
        {
            var member = await NotificationsTestData.AddMemberAsync(db, phone: " 5551230000 ");
            memberId = member.UserId;
            await NotificationsTestData.AddPreferenceAsync(db, memberId, email: false, sms: true, push: false);
        }

        await QueueAndSaveAsync(memberId);

        var delivery = (await DeliveriesAsync()).Single();
        Assert.AreEqual(DeliveryChannel.Sms, delivery.Channel);
        Assert.AreEqual(DeliveryStatus.Pending, delivery.Status);
        Assert.AreEqual("5551230000", delivery.Destination);
        Assert.IsNull(delivery.LastError);
    }

    [TestMethod]
    public async Task Queue_WhenSmsIsEnabledButThereIsNoPhone_RecordsASkippedDelivery()
    {
        int memberId;
        await using (var db = NewContext())
        {
            var member = await NotificationsTestData.AddMemberAsync(db);
            memberId = member.UserId;
            await NotificationsTestData.AddPreferenceAsync(db, memberId, email: false, sms: true, push: false);
        }

        await QueueAndSaveAsync(memberId);

        var delivery = (await DeliveriesAsync()).Single();
        Assert.AreEqual(DeliveryStatus.Skipped, delivery.Status);
        Assert.IsNull(delivery.Destination);
        Assert.AreEqual("No phone number on file.", delivery.LastError);
    }

    [TestMethod]
    public async Task Queue_WhenTheEmailIsBlank_RecordsASkippedEmailDelivery()
    {
        int memberId;
        await using (var db = NewContext())
        {
            var member = await NotificationsTestData.AddMemberAsync(db);
            member.Email = "   ";
            await db.SaveChangesAsync();
            memberId = member.UserId;
        }

        await QueueAndSaveAsync(memberId);

        var email = (await DeliveriesAsync()).Single(d => d.Channel == DeliveryChannel.Email);
        Assert.AreEqual(DeliveryStatus.Skipped, email.Status);
        Assert.AreEqual("No email address on file.", email.LastError);
    }

    [TestMethod]
    public async Task Queue_WhenOptedOutOfEverything_AddsTheNotificationButNoDeliveries()
    {
        int memberId;
        await using (var db = NewContext())
        {
            var member = await NotificationsTestData.AddMemberAsync(db);
            memberId = member.UserId;
            await NotificationsTestData.AddPreferenceAsync(db, memberId, email: false, sms: false, push: false);
        }

        await QueueAndSaveAsync(memberId);

        Assert.AreEqual(0, (await DeliveriesAsync()).Count);
        await using var check = NewContext();
        Assert.AreEqual(1, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task Queue_WithRecordSkipped_KeepsASkippedRecordForOptedOutChannels()
    {
        int memberId;
        await using (var db = NewContext())
        {
            var member = await NotificationsTestData.AddMemberAsync(db);
            memberId = member.UserId;
            await NotificationsTestData.AddPreferenceAsync(db, memberId, email: false, sms: false, push: true);
        }

        await QueueAndSaveAsync(memberId, routing: new Routing(true, true, true, false, true));

        var deliveries = await DeliveriesAsync();
        Assert.AreEqual(3, deliveries.Count);
        var email = deliveries.Single(d => d.Channel == DeliveryChannel.Email);
        Assert.AreEqual(DeliveryStatus.Skipped, email.Status);
        Assert.AreEqual("Opted out of this channel.", email.LastError);
        Assert.AreEqual(DeliveryStatus.Skipped, deliveries.Single(d => d.Channel == DeliveryChannel.Sms).Status);
        Assert.AreEqual(DeliveryStatus.Pending, deliveries.Single(d => d.Channel == DeliveryChannel.Push).Status);
    }

    [TestMethod]
    public async Task Queue_WithOverride_SendsOnRequestedChannelsEvenWhenOptedOut()
    {
        int memberId;
        await using (var db = NewContext())
        {
            var member = await NotificationsTestData.AddMemberAsync(db, phone: "5551230000");
            memberId = member.UserId;
            await NotificationsTestData.AddPreferenceAsync(db, memberId, email: false, sms: false, push: false);
        }

        await QueueAndSaveAsync(memberId, routing: new Routing(true, true, false, true));

        var deliveries = await DeliveriesAsync();
        Assert.AreEqual(2, deliveries.Count);
        Assert.IsTrue(deliveries.All(d => d.Status == DeliveryStatus.Pending));
        Assert.IsTrue(deliveries.Any(d => d.Channel == DeliveryChannel.Email));
        Assert.IsTrue(deliveries.Any(d => d.Channel == DeliveryChannel.Sms));
    }

    [TestMethod]
    public async Task Queue_WithNoChannelsRequested_AddsNoDeliveries()
    {
        int memberId;
        await using (var db = NewContext())
        {
            memberId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
        }

        await QueueAndSaveAsync(memberId, routing: new Routing(false, false, false));

        Assert.AreEqual(0, (await DeliveriesAsync()).Count);
    }

    [TestMethod]
    public async Task Queue_TruncatesLongSubjectsAndBodies()
    {
        int memberId;
        await using (var db = NewContext())
        {
            memberId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
        }

        await QueueAndSaveAsync(memberId, new string('s', 200), new string('b', 1500));

        await using var check = NewContext();
        var saved = (await NotificationsTestData.NotificationsForAsync(check, memberId)).Single();
        Assert.AreEqual(150, saved.Subject.Length);
        Assert.AreEqual(1000, saved.Body.Length);
    }

    [TestMethod]
    public async Task Queue_ForEmergencyCategory_MarksTheNotificationAsAnEmergency()
    {
        int memberId;
        await using (var db = NewContext())
        {
            memberId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
        }

        var note = await QueueAndSaveAsync(memberId, category: NotificationCategory.Emergency);

        Assert.IsTrue(note!.IsEmergency);
    }

    [TestMethod]
    public async Task Queue_WithADedupeKeyAlreadyUsedForThePerson_ReturnsNull()
    {
        int memberId;
        await using (var db = NewContext())
        {
            memberId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
        }

        var first = await QueueAndSaveAsync(memberId, dedupeKey: "key-1");
        var second = await QueueAndSaveAsync(memberId, dedupeKey: "key-1");

        Assert.IsNotNull(first);
        Assert.AreEqual("key-1", first.DedupeKey);
        Assert.IsNull(second);
        await using var check = NewContext();
        Assert.AreEqual(1, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task Queue_WithADedupeKeyQueuedButNotYetSaved_ReturnsNull()
    {
        int memberId;
        await using (var db = NewContext())
        {
            memberId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
        }

        await using var context = NewContext();
        var first = await NotificationService.QueueAsync(context, memberId, NotificationCategory.Reminder, "A", "B", dedupeKey: "same");
        var second = await NotificationService.QueueAsync(context, memberId, NotificationCategory.Reminder, "A", "B", dedupeKey: "same");

        Assert.IsNotNull(first);
        Assert.IsNull(second);
    }

    [TestMethod]
    public async Task Queue_WithTheSameDedupeKeyForAnotherPerson_IsAllowed()
    {
        int firstId, secondId;
        await using (var db = NewContext())
        {
            firstId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
            secondId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
        }

        var first = await QueueAndSaveAsync(firstId, dedupeKey: "shared");
        var second = await QueueAndSaveAsync(secondId, dedupeKey: "shared");

        Assert.IsNotNull(first);
        Assert.IsNotNull(second);
    }

    [TestMethod]
    public async Task Queue_WithoutADedupeKey_AllowsRepeats()
    {
        int memberId;
        await using (var db = NewContext())
        {
            memberId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
        }

        await QueueAndSaveAsync(memberId);
        await QueueAndSaveAsync(memberId);

        await using var check = NewContext();
        Assert.AreEqual(2, await check.Notifications.CountAsync(n => n.UserId == memberId));
    }

    [TestMethod]
    public async Task Queue_DoesNotSaveByItself()
    {
        int memberId;
        await using (var db = NewContext())
        {
            memberId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
        }

        await using (var context = NewContext())
        {
            await NotificationService.QueueAsync(context, memberId, NotificationCategory.Reminder, "A", "B");
        }

        await using var check = NewContext();
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task SaveQuietly_SavesQueuedNotifications()
    {
        int memberId;
        await using (var db = NewContext())
        {
            memberId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
        }

        await using (var context = NewContext())
        {
            await NotificationService.QueueAsync(context, memberId, NotificationCategory.Reminder, "A", "B");
            await NotificationService.SaveQuietlyAsync(context);
        }

        await using var check = NewContext();
        Assert.AreEqual(1, await check.Notifications.CountAsync());
        Assert.AreEqual(2, await check.NotificationDeliveries.CountAsync());
    }

    [TestMethod]
    public async Task SaveQuietly_WhenTheSaveFails_DoesNotThrowAndDropsTheQueuedNotification()
    {
        int memberId;
        await using (var db = NewContext())
        {
            memberId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
            await NotificationsTestData.AddNotificationAsync(db, memberId, dedupeKey: "taken");
        }

        await using var context = NewContext();
        // Added directly, so the unique dedupe index rejects it when saved.
        var duplicate = new Notification { UserId = memberId, Subject = "Dup", Body = "Dup", DedupeKey = "taken" };
        duplicate.Deliveries.Add(new NotificationDelivery { Channel = DeliveryChannel.Email, Destination = "x@y.test" });
        context.Notifications.Add(duplicate);

        await NotificationService.SaveQuietlyAsync(context);

        Assert.AreEqual(0, context.ChangeTracker.Entries().Count(e => e.State == EntityState.Added));
        await using var check = NewContext();
        Assert.AreEqual(1, await check.Notifications.CountAsync());
        Assert.AreEqual(0, await check.NotificationDeliveries.CountAsync());
    }
}
