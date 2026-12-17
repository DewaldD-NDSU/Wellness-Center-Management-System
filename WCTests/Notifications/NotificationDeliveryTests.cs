using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using Wellness_Center_Management_System.Services.Notifications;
using WCTests.Billing;
using WCTests.Infrastructure;

namespace WCTests.Notifications;

// Sending what is due (with retries), and a manager putting failed deliveries back in the queue.
[TestClass]
public sealed class NotificationDeliveryTests : DbTestBase
{
    private readonly NotificationsFakeChannel email = new(DeliveryChannel.Email);
    private readonly NotificationsFakeChannel sms = new(DeliveryChannel.Sms);
    private readonly NotificationsFakeChannel push = new(DeliveryChannel.Push);

    private INotificationChannel[] AllChannels => new INotificationChannel[] { email, sms, push };

    private async Task<(Notification Note, NotificationDelivery Delivery)> SeedAsync(
        DeliveryChannel channel = DeliveryChannel.Email, DeliveryStatus status = DeliveryStatus.Pending, string? destination = "pat@example.test",
        int attempts = 0, DateTime? nextAttemptAt = null, bool emergency = false, DateTime? createdAt = null)
    {
        await using var db = NewContext();
        var member = await NotificationsTestData.AddMemberAsync(db);
        var note = await NotificationsTestData.AddNotificationAsync(db, member.UserId, "Subject line", emergency: emergency);
        var delivery = await NotificationsTestData.AddDeliveryAsync(db, note.NotificationId, channel, status, destination, attempts, nextAttemptAt, createdAt);
        return (note, delivery);
    }

    private async Task<DeliveryRunSummary> RunAsync(IEnumerable<INotificationChannel>? channels = null, ILogger? logger = null, int batchSize = 200)
    {
        await using var db = NewContext();
        return await NotificationService.DeliverDueAsync(db, channels ?? AllChannels, logger, batchSize);
    }

    private async Task<NotificationDelivery> ReloadAsync(int deliveryId)
    {
        await using var db = NewContext();
        return await db.NotificationDeliveries.AsNoTracking().SingleAsync(d => d.DeliveryId == deliveryId);
    }

    [TestMethod]
    public async Task Deliver_WhenNothingIsDue_ReturnsAnEmptySummaryAndSendsNothing()
    {
        var summary = await RunAsync();

        Assert.AreEqual(new DeliveryRunSummary(0, 0, 0), summary);
        Assert.AreEqual(0, email.Messages.Count);
    }

    [TestMethod]
    public async Task Deliver_SendsAPendingDeliveryAndMarksItSent()
    {
        var (_, delivery) = await SeedAsync();
        var before = DateTime.UtcNow;

        var summary = await RunAsync();

        Assert.AreEqual(new DeliveryRunSummary(1, 0, 0), summary);
        var saved = await ReloadAsync(delivery.DeliveryId);
        Assert.AreEqual(DeliveryStatus.Sent, saved.Status);
        Assert.AreEqual(1, saved.Attempts);
        Assert.IsNotNull(saved.SentAt);
        Assert.IsTrue(saved.SentAt >= before.AddSeconds(-1));
        Assert.IsNotNull(saved.LastAttemptAt);
        Assert.IsNull(saved.LastError);
        Assert.IsNull(saved.NextAttemptAt);
    }

    [TestMethod]
    public async Task Deliver_PassesTheMessageDetailsToTheProvider()
    {
        await SeedAsync(DeliveryChannel.Sms, destination: "5551230000", emergency: true);

        await RunAsync();

        Assert.AreEqual(0, email.Messages.Count);
        var message = sms.Messages.Single();
        Assert.AreEqual("5551230000", message.Destination);
        Assert.AreEqual("Subject line", message.Subject);
        Assert.AreEqual("Body text", message.Body);
        Assert.AreEqual(1, message.Attempt);
        Assert.IsTrue(message.IsEmergency);
    }

    [TestMethod]
    public async Task Deliver_WithoutADestination_SendsAnEmptyAddress()
    {
        await SeedAsync(destination: null);

        await RunAsync();

        Assert.AreEqual(string.Empty, email.Messages.Single().Destination);
    }

    [TestMethod]
    [DataRow(0, 1)]
    [DataRow(1, 5)]
    [DataRow(2, 15)]
    public async Task Deliver_WhenTheProviderFails_SchedulesTheNextAttemptAfterAGrowingDelay(int attemptsSoFar, int expectedMinutes)
    {
        var (_, delivery) = await SeedAsync(attempts: attemptsSoFar);
        email.Responder = _ => new ChannelResult(false, "Mailbox full");
        var logger = new NotificationsListLogger<NotificationDeliveryTests>();

        var before = DateTime.UtcNow;
        var summary = await RunAsync(logger: logger);
        var after = DateTime.UtcNow;

        Assert.AreEqual(new DeliveryRunSummary(0, 1, 0), summary);
        var saved = await ReloadAsync(delivery.DeliveryId);
        Assert.AreEqual(DeliveryStatus.Pending, saved.Status);
        Assert.AreEqual(attemptsSoFar + 1, saved.Attempts);
        Assert.AreEqual("Mailbox full", saved.LastError);
        var delay = TimeSpan.FromMinutes(expectedMinutes);
        Assert.IsTrue(saved.NextAttemptAt >= before.Add(delay).AddSeconds(-1) && saved.NextAttemptAt <= after.Add(delay).AddSeconds(1));
        Assert.IsNull(saved.SentAt);
        var warning = logger.Entries.Single();
        Assert.AreEqual(LogLevel.Warning, warning.Level);
        StringAssert.Contains(warning.Message, "retrying");
        StringAssert.Contains(warning.Message, "Mailbox full");
    }

    [TestMethod]
    public async Task Deliver_AfterTheLastAttempt_MarksTheDeliveryFailedForGood()
    {
        var (_, delivery) = await SeedAsync(attempts: NotificationDelivery.MaxAttempts - 1);
        email.Responder = _ => new ChannelResult(false, "Still bouncing");
        var logger = new NotificationsListLogger<NotificationDeliveryTests>();

        var summary = await RunAsync(logger: logger);

        Assert.AreEqual(new DeliveryRunSummary(0, 0, 1), summary);
        var saved = await ReloadAsync(delivery.DeliveryId);
        Assert.AreEqual(DeliveryStatus.Failed, saved.Status);
        Assert.AreEqual(NotificationDelivery.MaxAttempts, saved.Attempts);
        Assert.IsNull(saved.NextAttemptAt);
        Assert.AreEqual("Still bouncing", saved.LastError);
        StringAssert.Contains(logger.Entries.Single().Message, "failed for good");
    }

    [TestMethod]
    public async Task Deliver_WithoutALogger_StillRecordsFailures()
    {
        var (_, retry) = await SeedAsync(attempts: 0);
        var (_, last) = await SeedAsync(attempts: NotificationDelivery.MaxAttempts - 1);
        email.Responder = _ => new ChannelResult(false, "no");

        var summary = await RunAsync(logger: null);

        Assert.AreEqual(new DeliveryRunSummary(0, 1, 1), summary);
        Assert.AreEqual(DeliveryStatus.Pending, (await ReloadAsync(retry.DeliveryId)).Status);
        Assert.AreEqual(DeliveryStatus.Failed, (await ReloadAsync(last.DeliveryId)).Status);
    }

    [TestMethod]
    public async Task Deliver_WhenTheProviderGivesNoError_UsesADefaultMessage()
    {
        var (_, delivery) = await SeedAsync();
        email.Responder = _ => new ChannelResult(false);

        await RunAsync();

        Assert.AreEqual("Delivery failed.", (await ReloadAsync(delivery.DeliveryId)).LastError);
    }

    [TestMethod]
    public async Task Deliver_TruncatesVeryLongErrors()
    {
        var (_, delivery) = await SeedAsync();
        email.Responder = _ => new ChannelResult(false, new string('e', 500));

        await RunAsync();

        Assert.AreEqual(300, (await ReloadAsync(delivery.DeliveryId)).LastError!.Length);
    }

    [TestMethod]
    public async Task Deliver_WhenTheProviderThrows_TreatsItAsAFailedAttempt()
    {
        var (_, delivery) = await SeedAsync();
        email.Throws = new InvalidOperationException("Provider exploded");

        var summary = await RunAsync();

        Assert.AreEqual(new DeliveryRunSummary(0, 1, 0), summary);
        var saved = await ReloadAsync(delivery.DeliveryId);
        Assert.AreEqual("Provider exploded", saved.LastError);
        Assert.AreEqual(DeliveryStatus.Pending, saved.Status);
    }

    [TestMethod]
    public async Task Deliver_WhenNoProviderIsConfiguredForTheChannel_CountsAsAFailedAttempt()
    {
        var (_, delivery) = await SeedAsync(DeliveryChannel.Push);

        var summary = await RunAsync(new INotificationChannel[] { email });

        Assert.AreEqual(new DeliveryRunSummary(0, 1, 0), summary);
        var saved = await ReloadAsync(delivery.DeliveryId);
        Assert.AreEqual("No provider is configured for this channel.", saved.LastError);
        Assert.AreEqual(1, saved.Attempts);
    }

    [TestMethod]
    public async Task Deliver_RecoversWhenALaterAttemptSucceeds()
    {
        var (_, delivery) = await SeedAsync(attempts: 1);
        await using (var db = NewContext())
        {
            await db.NotificationDeliveries.Where(d => d.DeliveryId == delivery.DeliveryId)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastError, "old error").SetProperty(d => d.NextAttemptAt, DateTime.UtcNow.AddMinutes(-1)));
        }

        var summary = await RunAsync();

        Assert.AreEqual(1, summary.Sent);
        var saved = await ReloadAsync(delivery.DeliveryId);
        Assert.AreEqual(DeliveryStatus.Sent, saved.Status);
        Assert.IsNull(saved.LastError);
        Assert.IsNull(saved.NextAttemptAt);
        Assert.AreEqual(2, saved.Attempts);
        Assert.AreEqual(2, email.Messages.Single().Attempt);
    }

    [TestMethod]
    public async Task Deliver_SkipsDeliveriesWhoseRetryTimeHasNotArrived()
    {
        var (_, delivery) = await SeedAsync(attempts: 1, nextAttemptAt: DateTime.UtcNow.AddMinutes(10));

        var summary = await RunAsync();

        Assert.AreEqual(new DeliveryRunSummary(0, 0, 0), summary);
        Assert.AreEqual(1, (await ReloadAsync(delivery.DeliveryId)).Attempts);
    }

    [TestMethod]
    [DataRow(DeliveryStatus.Sent)]
    [DataRow(DeliveryStatus.Failed)]
    [DataRow(DeliveryStatus.Skipped)]
    public async Task Deliver_IgnoresDeliveriesThatAreNotPending(DeliveryStatus status)
    {
        await SeedAsync(status: status);

        var summary = await RunAsync();

        Assert.AreEqual(new DeliveryRunSummary(0, 0, 0), summary);
        Assert.AreEqual(0, email.Messages.Count);
    }

    [TestMethod]
    public async Task Deliver_SendsEmergenciesFirstThenOldestFirst()
    {
        var older = await SeedAsync(createdAt: DateTime.UtcNow.AddHours(-3));
        var newer = await SeedAsync(createdAt: DateTime.UtcNow.AddHours(-1));
        var emergency = await SeedAsync(createdAt: DateTime.UtcNow.AddMinutes(-5), emergency: true);

        await RunAsync();

        Assert.AreEqual(3, email.Messages.Count);
        Assert.IsTrue(email.Messages[0].IsEmergency);
        Assert.IsFalse(email.Messages[1].IsEmergency);
        var sentOrder = await ReloadAsync(older.Delivery.DeliveryId);
        var second = await ReloadAsync(newer.Delivery.DeliveryId);
        Assert.IsTrue(sentOrder.SentAt <= second.SentAt);
        Assert.AreEqual(DeliveryStatus.Sent, (await ReloadAsync(emergency.Delivery.DeliveryId)).Status);
    }

    [TestMethod]
    public async Task Deliver_RespectsTheBatchSize()
    {
        await SeedAsync(createdAt: DateTime.UtcNow.AddHours(-2));
        await SeedAsync(createdAt: DateTime.UtcNow.AddHours(-1));
        await SeedAsync(createdAt: DateTime.UtcNow);

        var first = await RunAsync(batchSize: 2);
        var second = await RunAsync(batchSize: 2);

        Assert.AreEqual(2, first.Sent);
        Assert.AreEqual(1, second.Sent);
    }

    // ---- Retrying failed deliveries -----------------------------------------------------------------------

    [TestMethod]
    public async Task RetryFailed_ByAnEmployeeWhoIsNotAManager_IsNotAllowed()
    {
        int deskId;
        await using (var db = NewContext())
        {
            deskId = (await BillingTestData.AddFrontDeskAsync(db)).UserId;
        }

        await using var context = NewContext();
        var result = await NotificationService.RetryFailedAsync(context, deskId);

        Assert.AreEqual(NotificationOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only a manager can retry deliveries.", result.Message);
    }

    [TestMethod]
    public async Task RetryFailed_WhenNothingHasFailed_ReportsNothingToRetry()
    {
        int managerId;
        await using (var db = NewContext())
        {
            managerId = (await BillingTestData.AddManagerAsync(db)).UserId;
        }
        await SeedAsync(status: DeliveryStatus.Sent);

        await using var context = NewContext();
        var result = await NotificationService.RetryFailedAsync(context, managerId);

        Assert.AreEqual(NotificationOutcome.NotFound, result.Outcome);
        Assert.AreEqual("There is nothing to retry.", result.Message);
    }

    [TestMethod]
    public async Task RetryFailed_PutsEveryFailedDeliveryBackInTheQueue()
    {
        int managerId;
        await using (var db = NewContext())
        {
            managerId = (await BillingTestData.AddManagerAsync(db)).UserId;
        }
        var failedOne = await SeedAsync(status: DeliveryStatus.Failed, attempts: 4, nextAttemptAt: DateTime.UtcNow.AddHours(1));
        var failedTwo = await SeedAsync(status: DeliveryStatus.Failed, attempts: 4);
        var sent = await SeedAsync(status: DeliveryStatus.Sent, attempts: 1);

        await using (var context = NewContext())
        {
            var result = await NotificationService.RetryFailedAsync(context, managerId);

            Assert.AreEqual(NotificationOutcome.Done, result.Outcome);
            Assert.AreEqual("2 delivery(ies) queued to be sent again.", result.Message);
        }

        foreach (var id in new[] { failedOne.Delivery.DeliveryId, failedTwo.Delivery.DeliveryId })
        {
            var saved = await ReloadAsync(id);
            Assert.AreEqual(DeliveryStatus.Pending, saved.Status);
            Assert.AreEqual(0, saved.Attempts);
            Assert.IsNull(saved.NextAttemptAt);
        }

        var untouched = await ReloadAsync(sent.Delivery.DeliveryId);
        Assert.AreEqual(DeliveryStatus.Sent, untouched.Status);
        Assert.AreEqual(1, untouched.Attempts);
    }

    [TestMethod]
    public async Task RetryFailed_ForOneDelivery_OnlyRequeuesThatOne()
    {
        int managerId;
        await using (var db = NewContext())
        {
            managerId = (await BillingTestData.AddManagerAsync(db)).UserId;
        }
        var target = await SeedAsync(status: DeliveryStatus.Failed, attempts: 4);
        var other = await SeedAsync(status: DeliveryStatus.Failed, attempts: 4);

        await using (var context = NewContext())
        {
            var result = await NotificationService.RetryFailedAsync(context, managerId, deliveryId: target.Delivery.DeliveryId);
            StringAssert.StartsWith(result.Message, "1 delivery");
        }

        Assert.AreEqual(DeliveryStatus.Pending, (await ReloadAsync(target.Delivery.DeliveryId)).Status);
        Assert.AreEqual(DeliveryStatus.Failed, (await ReloadAsync(other.Delivery.DeliveryId)).Status);
    }

    [TestMethod]
    public async Task RetryFailed_ForOneAnnouncement_OnlyRequeuesItsDeliveries()
    {
        int managerId, userId;
        await using (var db = NewContext())
        {
            managerId = (await BillingTestData.AddManagerAsync(db)).UserId;
            userId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
        }

        int inAnnouncement, outside;
        await using (var db = NewContext())
        {
            var announcement = await NotificationsTestData.AddAnnouncementAsync(db);
            var linked = await NotificationsTestData.AddNotificationAsync(db, userId, announcementId: announcement.AnnouncementId);
            var plain = await NotificationsTestData.AddNotificationAsync(db, userId);
            inAnnouncement = (await NotificationsTestData.AddDeliveryAsync(db, linked.NotificationId, status: DeliveryStatus.Failed, attempts: 4)).DeliveryId;
            outside = (await NotificationsTestData.AddDeliveryAsync(db, plain.NotificationId, status: DeliveryStatus.Failed, attempts: 4)).DeliveryId;

            var result = await NotificationService.RetryFailedAsync(db, managerId, announcementId: announcement.AnnouncementId);
            Assert.AreEqual(NotificationOutcome.Done, result.Outcome);
        }

        Assert.AreEqual(DeliveryStatus.Pending, (await ReloadAsync(inAnnouncement)).Status);
        Assert.AreEqual(DeliveryStatus.Failed, (await ReloadAsync(outside)).Status);
    }
}
