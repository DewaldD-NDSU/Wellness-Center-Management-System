using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using Wellness_Center_Management_System.Services.Notifications;
using WCTests.Infrastructure;

namespace WCTests.Notifications;

// The background worker: each run creates due reminders and sends what is waiting.
[TestClass]
public sealed class NotificationWorkerTests : DbTestBase
{
    private async Task<int> SeedDeliveryAsync(string destination = "pat@example.test", DeliveryChannel channel = DeliveryChannel.Email)
    {
        await using var db = NewContext();
        var member = await NotificationsTestData.AddMemberAsync(db);
        var note = await NotificationsTestData.AddNotificationAsync(db, member.UserId);
        var delivery = await NotificationsTestData.AddDeliveryAsync(db, note.NotificationId, channel, destination: destination);
        return delivery.DeliveryId;
    }

    private async Task<NotificationDelivery> DeliveryAsync(int id)
    {
        await using var db = NewContext();
        return await db.NotificationDeliveries.AsNoTracking().SingleAsync(d => d.DeliveryId == id);
    }

    private static bool Logged(NotificationsListLogger<NotificationWorker> logger, LogLevel level, string message) =>
        logger.Entries.Any(e => e.Level == level && e.Message == message);

    [TestMethod]
    public async Task Start_SendsWaitingDeliveriesAndLogsTheTotals()
    {
        var id = await SeedDeliveryAsync();
        var channel = new NotificationsFakeChannel(DeliveryChannel.Email);
        var factory = new NotificationsScriptedFactory(Factory);
        var logger = new NotificationsListLogger<NotificationWorker>();
        var worker = new NotificationWorker(factory, [channel], logger);

        await worker.StartAsync(CancellationToken.None);
        await NotificationsWait.UntilAsync(() => Task.FromResult(Logged(logger, LogLevel.Information, "Notifications: 1 sent, 0 to retry, 0 failed.")), "the delivery to be logged");
        await worker.StopAsync(CancellationToken.None);

        Assert.AreEqual(DeliveryStatus.Sent, (await DeliveryAsync(id)).Status);
        Assert.AreEqual(1, channel.Messages.Count);
        Assert.IsTrue(worker.ExecuteTask!.IsCompletedSuccessfully);
        Assert.AreEqual(0, logger.Entries.Count(e => e.Level == LogLevel.Warning));
    }

    [TestMethod]
    public async Task Start_WhenADeliveryFails_ReportsItAsRetrying()
    {
        var id = await SeedDeliveryAsync();
        var channel = new NotificationsFakeChannel(DeliveryChannel.Email) { Responder = _ => new ChannelResult(false, "mailbox full") };
        var logger = new NotificationsListLogger<NotificationWorker>();
        var worker = new NotificationWorker(new NotificationsScriptedFactory(Factory), [channel], logger);

        await worker.StartAsync(CancellationToken.None);
        await NotificationsWait.UntilAsync(() => Task.FromResult(Logged(logger, LogLevel.Information, "Notifications: 0 sent, 1 to retry, 0 failed.")), "the failure to be logged");
        await worker.StopAsync(CancellationToken.None);

        var delivery = await DeliveryAsync(id);
        Assert.AreEqual(DeliveryStatus.Pending, delivery.Status);
        Assert.AreEqual(1, delivery.Attempts);
        Assert.AreEqual("mailbox full", delivery.LastError);
    }

    [TestMethod]
    public async Task Start_CreatesDueRemindersBeforeSending()
    {
        await using (var db = NewContext())
        {
            var member = await NotificationsTestData.AddMemberAsync(db);
            await WCTests.Billing.BillingTestData.AddReservationAsync(db, member.UserId, start: DateTime.Now.AddHours(3));
        }

        var channel = new NotificationsFakeChannel(DeliveryChannel.Email);
        var logger = new NotificationsListLogger<NotificationWorker>();
        var worker = new NotificationWorker(new NotificationsScriptedFactory(Factory), [channel], logger);

        await worker.StartAsync(CancellationToken.None);
        await NotificationsWait.UntilAsync(() => Task.FromResult(channel.Messages.Count > 0), "the reminder to be sent");
        await worker.StopAsync(CancellationToken.None);

        await using var check = NewContext();
        Assert.AreEqual(1, await check.Notifications.CountAsync(n => n.Category == NotificationCategory.Reminder));
        StringAssert.StartsWith(channel.Messages[0].Subject, "Reminder: Yoga");
    }

    [TestMethod]
    public async Task Start_WhenNothingIsDue_KeepsRunningQuietlyUntilStopped()
    {
        var factory = new NotificationsScriptedFactory(Factory);
        var logger = new NotificationsListLogger<NotificationWorker>();
        var worker = new NotificationWorker(factory, [new NotificationsFakeChannel(DeliveryChannel.Email)], logger);

        await worker.StartAsync(CancellationToken.None);
        await NotificationsWait.UntilAsync(() => Task.FromResult(factory.Calls >= 1), "the first run to happen");
        await Task.Delay(100);
        await worker.StopAsync(CancellationToken.None);

        Assert.AreEqual(0, logger.Entries.Count);
        Assert.IsFalse(worker.ExecuteTask!.IsFaulted);
    }

    [TestMethod]
    public async Task Start_WhenARunFails_LogsAWarningAndStaysAlive()
    {
        var factory = new NotificationsScriptedFactory(Factory) { Before = _ => throw new InvalidOperationException("database is down") };
        var logger = new NotificationsListLogger<NotificationWorker>();
        var worker = new NotificationWorker(factory, [new NotificationsFakeChannel(DeliveryChannel.Email)], logger);

        await worker.StartAsync(CancellationToken.None);
        await NotificationsWait.UntilAsync(() => Task.FromResult(logger.Entries.Any(e => e.Level == LogLevel.Warning)), "the warning to be logged");
        await worker.StopAsync(CancellationToken.None);

        var warning = logger.Entries.Single(e => e.Level == LogLevel.Warning);
        Assert.AreEqual("Could not process notifications.", warning.Message);
        Assert.AreEqual("database is down", warning.Error!.Message);
        Assert.IsFalse(worker.ExecuteTask!.IsFaulted);
    }

    [TestMethod]
    public async Task Start_WhenARunIsCancelled_StopsInsteadOfLoggingAWarning()
    {
        var factory = new NotificationsScriptedFactory(Factory) { Before = _ => throw new OperationCanceledException() };
        var logger = new NotificationsListLogger<NotificationWorker>();
        var worker = new NotificationWorker(factory, [new NotificationsFakeChannel(DeliveryChannel.Email)], logger);

        await worker.StartAsync(CancellationToken.None);
        await NotificationsWait.UntilAsync(() => Task.FromResult(worker.ExecuteTask!.IsCompleted), "the worker to stop");
        await worker.StopAsync(CancellationToken.None);

        Assert.IsTrue(worker.ExecuteTask!.IsCanceled);
        Assert.AreEqual(1, factory.Calls);
        Assert.AreEqual(0, logger.Entries.Count);
    }

    [TestMethod]
    public async Task Stop_WhileARunIsInProgress_CancelsItQuietly()
    {
        var factory = new NotificationsScriptedFactory(Factory) { Before = token => Task.Delay(Timeout.Infinite, token) };
        var logger = new NotificationsListLogger<NotificationWorker>();
        var worker = new NotificationWorker(factory, [new NotificationsFakeChannel(DeliveryChannel.Email)], logger);

        await worker.StartAsync(CancellationToken.None);
        await NotificationsWait.UntilAsync(() => Task.FromResult(factory.Calls == 1), "the run to begin");
        await worker.StopAsync(CancellationToken.None);

        Assert.IsTrue(worker.ExecuteTask!.IsCanceled);
        Assert.AreEqual(0, logger.Entries.Count);
    }
}
