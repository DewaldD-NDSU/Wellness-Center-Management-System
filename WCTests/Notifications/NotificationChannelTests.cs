using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services.Notifications;

namespace WCTests.Notifications;

// The simulated email, SMS and push providers.
[TestClass]
public sealed class NotificationChannelTests
{
    private static ChannelMessage Message(string destination, int attempt = 1, bool emergency = false) =>
        new(destination, "Pool closed", "The pool is closed today.", attempt, emergency);

    [TestMethod]
    public void Channels_ReportTheirDeliveryChannel()
    {
        var logger = new NotificationsListLogger<SimulatedEmailChannel>();

        Assert.AreEqual(DeliveryChannel.Email, new SimulatedEmailChannel(logger).Channel);
        Assert.AreEqual(DeliveryChannel.Sms, new SimulatedSmsChannel(new NotificationsListLogger<SimulatedSmsChannel>()).Channel);
        Assert.AreEqual(DeliveryChannel.Push, new SimulatedPushChannel(new NotificationsListLogger<SimulatedPushChannel>()).Channel);
    }

    [TestMethod]
    public async Task Send_Succeeds_AndLogsTheSimulatedMessage()
    {
        var logger = new NotificationsListLogger<SimulatedEmailChannel>();
        var channel = new SimulatedEmailChannel(logger);

        var result = await channel.SendAsync(Message("pat@example.test"));

        Assert.IsTrue(result.Success);
        Assert.IsNull(result.Error);
        var entry = logger.Entries.Single();
        Assert.AreEqual(Microsoft.Extensions.Logging.LogLevel.Information, entry.Level);
        Assert.AreEqual("[SIMULATED EMAIL] to pat@example.test: Pool closed", entry.Message);
    }

    [TestMethod]
    public async Task Send_WithAnEmergency_MarksTheLogLine()
    {
        var logger = new NotificationsListLogger<SimulatedSmsChannel>();

        var result = await new SimulatedSmsChannel(logger).SendAsync(Message("555-0100", emergency: true));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("[SIMULATED SMS] to 555-0100 [EMERGENCY]: Pool closed", logger.Entries.Single().Message);
    }

    [TestMethod]
    public async Task Send_PushUsesItsOwnLabel()
    {
        var logger = new NotificationsListLogger<SimulatedPushChannel>();

        await new SimulatedPushChannel(logger).SendAsync(Message("device-1"));

        Assert.AreEqual("[SIMULATED PUSH] to device-1: Pool closed", logger.Entries.Single().Message);
    }

    [TestMethod]
    [DataRow("bounce@example.test")]
    [DataRow("BOUNCE@example.test")]
    [DataRow("will.bounce.back@example.test")]
    public async Task Send_ToABouncingAddress_AlwaysFails(string destination)
    {
        var logger = new NotificationsListLogger<SimulatedEmailChannel>();
        var channel = new SimulatedEmailChannel(logger);

        var first = await channel.SendAsync(Message(destination, attempt: 1));
        var later = await channel.SendAsync(Message(destination, attempt: 5));

        Assert.IsFalse(first.Success);
        Assert.AreEqual("EMAIL provider rejected the address (simulated).", first.Error);
        Assert.IsFalse(later.Success);
        Assert.AreEqual(0, logger.Entries.Count);
    }

    [TestMethod]
    public async Task Send_ToAFlakyAddress_FailsOnlyTheFirstAttempt()
    {
        var logger = new NotificationsListLogger<SimulatedSmsChannel>();
        var channel = new SimulatedSmsChannel(logger);

        var first = await channel.SendAsync(Message("flaky-phone", attempt: 1));
        var second = await channel.SendAsync(Message("FLAKY-phone", attempt: 2));

        Assert.IsFalse(first.Success);
        Assert.AreEqual("SMS provider timed out (simulated).", first.Error);
        Assert.IsTrue(second.Success);
        Assert.AreEqual(1, logger.Entries.Count);
    }

    [TestMethod]
    public async Task Send_BouncingBeatsFlaky()
    {
        var result = await new SimulatedPushChannel(new NotificationsListLogger<SimulatedPushChannel>()).SendAsync(Message("flaky-bounce", attempt: 3));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("PUSH provider rejected the address (simulated).", result.Error);
    }

    [TestMethod]
    public void ChannelResult_DefaultsToNoError()
    {
        var ok = new ChannelResult(true);

        Assert.IsTrue(ok.Success);
        Assert.IsNull(ok.Error);
        Assert.AreEqual(new ChannelResult(false, "x"), new ChannelResult(false, "x"));
    }
}
