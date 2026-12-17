using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services.Notifications
{
    public readonly record struct ChannelMessage(string Destination, string Subject, string Body, int Attempt, bool IsEmergency);

    public readonly record struct ChannelResult(bool Success, string? Error = null);

    // A way of reaching people outside the app. The real versions would call an email provider, an SMS gateway and a push service;
    // this project uses the simulated ones below, which only write to the log.
    public interface INotificationChannel
    {
        DeliveryChannel Channel { get; }

        Task<ChannelResult> SendAsync(ChannelMessage message);
    }

    // Stands in for a real provider. To see failures and retries, give a member an email address containing
    // "bounce" (always fails) or "flaky" (fails the first attempt, then works).
    public abstract class SimulatedChannel : INotificationChannel
    {
        private readonly ILogger _logger;

        protected SimulatedChannel(ILogger logger) => _logger = logger;

        public abstract DeliveryChannel Channel { get; }

        protected abstract string Label { get; }

        public Task<ChannelResult> SendAsync(ChannelMessage message)
        {
            var destination = message.Destination;

            if (destination.Contains("bounce", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new ChannelResult(false, $"{Label} provider rejected the address (simulated)."));
            }

            if (destination.Contains("flaky", StringComparison.OrdinalIgnoreCase) && message.Attempt < 2)
            {
                return Task.FromResult(new ChannelResult(false, $"{Label} provider timed out (simulated)."));
            }

            _logger.LogInformation("[SIMULATED {Label}] to {Destination}{Emergency}: {Subject}",
                Label, destination, message.IsEmergency ? " [EMERGENCY]" : string.Empty, message.Subject);
            return Task.FromResult(new ChannelResult(true));
        }
    }

    public sealed class SimulatedEmailChannel : SimulatedChannel
    {
        public SimulatedEmailChannel(ILogger<SimulatedEmailChannel> logger) : base(logger) { }

        public override DeliveryChannel Channel => DeliveryChannel.Email;

        protected override string Label => "EMAIL";
    }

    public sealed class SimulatedSmsChannel : SimulatedChannel
    {
        public SimulatedSmsChannel(ILogger<SimulatedSmsChannel> logger) : base(logger) { }

        public override DeliveryChannel Channel => DeliveryChannel.Sms;

        protected override string Label => "SMS";
    }

    public sealed class SimulatedPushChannel : SimulatedChannel
    {
        public SimulatedPushChannel(ILogger<SimulatedPushChannel> logger) : base(logger) { }

        public override DeliveryChannel Channel => DeliveryChannel.Push;

        protected override string Label => "PUSH";
    }
}
