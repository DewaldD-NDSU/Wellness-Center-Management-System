using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Services;
using WCTests.Attendance;
using WCTests.Infrastructure;

namespace WCTests.Accounts;

[TestClass]
public sealed class FacilityRulesRefresherTests : DbTestBase
{
    [TestMethod]
    public async Task ExecuteAsync_ReloadsRulesAndStopsCleanly()
    {
        await using var db = NewContext();
        await AttendanceTestData.SetRuleAsync(db, SettingCatalog.GuestPrice, "19.25");
        var factory = new TrackingFactory(Factory);
        var refresher = new FacilityRulesRefresher(factory, NullLogger<FacilityRulesRefresher>.Instance);

        await refresher.StartAsync(CancellationToken.None);
        await factory.FirstRequest.WaitAsync(TimeSpan.FromSeconds(5));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (FacilityRules.Current.Text(SettingCatalog.GuestPrice) != "19.25")
        {
            await Task.Delay(10, timeout.Token);
        }

        await refresher.StopAsync(CancellationToken.None);

        Assert.AreEqual(1, factory.RequestCount);
    }

    [TestMethod]
    public async Task ExecuteAsync_LogsReloadFailuresAndKeepsRunningUntilStopped()
    {
        var factory = new FailingFactory();
        var provider = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(provider));
        var refresher = new FacilityRulesRefresher(factory, loggerFactory.CreateLogger<FacilityRulesRefresher>());

        await refresher.StartAsync(CancellationToken.None);
        await factory.FirstRequest.WaitAsync(TimeSpan.FromSeconds(5));
        await provider.WarningLogged.WaitAsync(TimeSpan.FromSeconds(5));
        await refresher.StopAsync(CancellationToken.None);

        Assert.AreEqual(1, factory.RequestCount);
        Assert.IsTrue(provider.Messages.Any(message => message.Contains("Could not reload the facility rules.", StringComparison.Ordinal)));
    }

    private sealed class TrackingFactory(IDbContextFactory<WellnessCenterContext> inner) : IDbContextFactory<WellnessCenterContext>
    {
        private int requestCount;
        private readonly TaskCompletionSource<bool> firstRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int RequestCount => Volatile.Read(ref requestCount);
        public Task FirstRequest => firstRequest.Task;

        public WellnessCenterContext CreateDbContext() => inner.CreateDbContext();

        public async Task<WellnessCenterContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref requestCount);
            firstRequest.TrySetResult(true);
            return await inner.CreateDbContextAsync(cancellationToken);
        }
    }

    private sealed class FailingFactory : IDbContextFactory<WellnessCenterContext>
    {
        private int requestCount;
        private readonly TaskCompletionSource<bool> firstRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int RequestCount => Volatile.Read(ref requestCount);
        public Task FirstRequest => firstRequest.Task;

        public WellnessCenterContext CreateDbContext() => throw new InvalidOperationException("Database unavailable.");

        public Task<WellnessCenterContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref requestCount);
            firstRequest.TrySetResult(true);
            throw new InvalidOperationException("Database unavailable.");
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> messages = new();
        private readonly TaskCompletionSource<bool> warningLogged = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyCollection<string> Messages => messages.ToArray();
        public Task WarningLogged => warningLogged.Task;

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(messages, warningLogged);

        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(ConcurrentQueue<string> messages, TaskCompletionSource<bool> warningLogged) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                messages.Enqueue(formatter(state, exception));
                warningLogged.TrySetResult(true);
            }
        }
    }
}
