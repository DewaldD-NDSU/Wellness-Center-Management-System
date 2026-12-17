using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Services.Notifications;

namespace Wellness_Center_Management_System.Services
{
    // Every half minute: creates reminders and renewal notices that have come due, then sends whatever is waiting
    // (including deliveries whose retry time has arrived).
    public class NotificationWorker : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

        private readonly IDbContextFactory<WellnessCenterContext> _dbFactory;
        private readonly IEnumerable<INotificationChannel> _channels;
        private readonly ILogger<NotificationWorker> _logger;

        public NotificationWorker(
            IDbContextFactory<WellnessCenterContext> dbFactory, IEnumerable<INotificationChannel> channels, ILogger<NotificationWorker> logger)
        {
            _dbFactory = dbFactory;
            _channels = channels;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(Interval);

            do
            {
                try
                {
                    await using var db = await _dbFactory.CreateDbContextAsync(stoppingToken);
                    await NotificationEvents.GenerateScheduledAsync(db);
                    var run = await NotificationService.DeliverDueAsync(db, _channels, _logger);
                    if (run.Sent + run.Retrying + run.Failed > 0)
                    {
                        _logger.LogInformation("Notifications: {Sent} sent, {Retrying} to retry, {Failed} failed.", run.Sent, run.Retrying, run.Failed);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Tried again on the next tick, for example if the database is briefly unavailable.
                    _logger.LogWarning(ex, "Could not process notifications.");
                }
            }
            while (await WaitForNextTickAsync(timer, stoppingToken));
        }

        private static async Task<bool> WaitForNextTickAsync(PeriodicTimer timer, CancellationToken token)
        {
            try
            {
                return await timer.WaitForNextTickAsync(token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }
    }
}
