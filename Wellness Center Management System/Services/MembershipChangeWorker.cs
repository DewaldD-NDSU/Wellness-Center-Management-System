using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;

namespace Wellness_Center_Management_System.Services
{
    // Carries out approved membership requests when their date arrives (and ends holds that have run their course):
    // runs at startup, then every few minutes.
    public class MembershipChangeWorker : BackgroundService
    {
        // Not readonly so the tests can shorten the wait between runs.
        internal static TimeSpan Interval = TimeSpan.FromMinutes(5);

        private readonly IDbContextFactory<WellnessCenterContext> _dbFactory;
        private readonly ILogger<MembershipChangeWorker> _logger;

        public MembershipChangeWorker(IDbContextFactory<WellnessCenterContext> dbFactory, ILogger<MembershipChangeWorker> logger)
        {
            _dbFactory = dbFactory;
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
                    var applied = await MembershipChangeService.ApplyDueAsync(db);
                    if (applied > 0)
                    {
                        _logger.LogInformation("Applied {Count} membership change(s).", applied);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Retried on the next tick, for example if the database is briefly unavailable.
                    _logger.LogWarning(ex, "Could not apply due membership changes.");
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
