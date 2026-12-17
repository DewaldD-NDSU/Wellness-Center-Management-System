using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    // Releases registrations once their session has ended: runs at startup, then every few minutes.
    public class ReservationExpiryService : BackgroundService
    {
        // Not readonly so the tests can shorten the wait between runs.
        internal static TimeSpan Interval = TimeSpan.FromMinutes(5);

        private readonly IDbContextFactory<WellnessCenterContext> _dbFactory;
        private readonly ILogger<ReservationExpiryService> _logger;

        public ReservationExpiryService(
            IDbContextFactory<WellnessCenterContext> dbFactory,
            ILogger<ReservationExpiryService> logger)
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
                    var expired = await ExpireEndedSessionsAsync(_dbFactory, stoppingToken);
                    if (expired > 0)
                    {
                        _logger.LogInformation("Expired {Count} reservation(s) for sessions that have ended.", expired);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A failed sweep (e.g. the database is briefly unavailable) is simply retried on the next tick.
                    _logger.LogWarning(ex, "Could not expire ended reservations.");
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

        // Confirmed and waitlisted reservations become Expired once the session ended more than the attendance-recording
        // window ago. Until then staff still need the confirmed reservations as the class roster; members already see
        // those registrations as Expired the moment the session ends (see MyRegistrations).
        public static async Task<int> ExpireEndedSessionsAsync(
            IDbContextFactory<WellnessCenterContext> dbFactory,
            CancellationToken cancellationToken = default)
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var cutoff = DateTime.Now - AttendanceService.RecordingGrace;

            return await db.Reservations
                .Where(r => (r.Status == ReservationStatus.Confirmed || r.Status == ReservationStatus.Waitlisted)
                    && db.ProgramSessions.Any(s => s.SessionId == r.ProgramSessionId && s.EndTime < cutoff))
                .ExecuteUpdateAsync(
                    set => set.SetProperty(r => r.Status, ReservationStatus.Expired),
                    cancellationToken);
        }
    }
}
