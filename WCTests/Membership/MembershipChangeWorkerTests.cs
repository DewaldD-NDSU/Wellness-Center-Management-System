using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;
using static WCTests.Membership.MembershipTestData;

namespace WCTests.Membership;

// The background worker that applies due membership changes. The wait between runs is shortened so several runs fit in a test.
[TestClass]
public sealed class MembershipChangeWorkerTests : DbTestBase
{
    private TimeSpan originalInterval;

    [TestInitialize]
    public void ShortenTheInterval()
    {
        originalInterval = MembershipChangeWorker.Interval;
        MembershipChangeWorker.Interval = TimeSpan.FromMilliseconds(25);
    }

    [TestCleanup]
    public void RestoreTheInterval() => MembershipChangeWorker.Interval = originalInterval;

    private async Task<int> SeedDueHoldAsync()
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db);
        var member = await AddMemberAsync(db, plan);
        var request = await AddRequestAsync(db, member.UserId, MembershipRequestType.Hold, MembershipRequestStatus.Approved,
            Today, Today.AddDays(10), plan.PlanId);
        return request.RequestId;
    }

    private async Task<MembershipRequestStatus> StatusOfAsync(int requestId)
    {
        await using var db = NewContext();
        return await db.MembershipRequests.AsNoTracking().Where(r => r.RequestId == requestId).Select(r => r.Status).SingleAsync();
    }

    private static bool Logged(ListLogger<MembershipChangeWorker> logger, LogLevel level, string message) =>
        logger.Entries.Any(e => e.Level == level && e.Message == message);

    [TestMethod]
    public void Interval_DefaultsToFiveMinutes()
    {
        MembershipChangeWorker.Interval = originalInterval;

        Assert.AreEqual(TimeSpan.FromMinutes(5), MembershipChangeWorker.Interval);
    }

    [TestMethod]
    public async Task Start_AppliesDueChangesAtStartupAndLogsHowManyWereApplied()
    {
        // A long wait between runs, so the only run is the one at startup and the stop lands while waiting for the next.
        MembershipChangeWorker.Interval = TimeSpan.FromMinutes(30);
        var requestId = await SeedDueHoldAsync();
        var factory = new ScriptedFactory(Factory);
        var logger = new ListLogger<MembershipChangeWorker>();
        var worker = new MembershipChangeWorker(factory, logger);

        await worker.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => Task.FromResult(Logged(logger, LogLevel.Information, "Applied 1 membership change(s).")), "the startup run to be logged");
        await worker.StopAsync(CancellationToken.None);

        Assert.AreEqual(MembershipRequestStatus.InEffect, await StatusOfAsync(requestId));
        Assert.IsTrue(worker.ExecuteTask!.IsCompletedSuccessfully);
        Assert.AreEqual(0, logger.Entries.Count(e => e.Level == LogLevel.Warning));
        Assert.AreEqual(1, logger.Entries.Count(e => e.Level == LogLevel.Information));
    }

    [TestMethod]
    public async Task Start_WhenNothingIsDue_KeepsRunningQuietlyUntilStopped()
    {
        var factory = new ScriptedFactory(Factory);
        var logger = new ListLogger<MembershipChangeWorker>();
        var worker = new MembershipChangeWorker(factory, logger);

        await worker.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => Task.FromResult(factory.Calls >= 3), "several runs to happen");
        await worker.StopAsync(CancellationToken.None);

        Assert.AreEqual(0, logger.Entries.Count);
        Assert.IsFalse(worker.ExecuteTask!.IsFaulted);
        var callsAtStop = factory.Calls;
        await Task.Delay(100);
        Assert.AreEqual(callsAtStop, factory.Calls);
    }

    [TestMethod]
    public async Task Start_PicksUpChangesThatFallDueBetweenRuns()
    {
        var factory = new ScriptedFactory(Factory);
        var logger = new ListLogger<MembershipChangeWorker>();
        var worker = new MembershipChangeWorker(factory, logger);

        await worker.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => Task.FromResult(factory.Calls >= 2), "the first runs to finish");
        var requestId = await SeedDueHoldAsync();
        await Wait.UntilAsync(async () => await StatusOfAsync(requestId) == MembershipRequestStatus.InEffect, "the new request to be applied");
        await worker.StopAsync(CancellationToken.None);

        Assert.AreEqual(1, logger.Entries.Count(e => e.Level == LogLevel.Information && e.Message == "Applied 1 membership change(s)."));
    }

    [TestMethod]
    public async Task Start_WhenARunFails_LogsAWarningAndTriesAgainOnTheNextRun()
    {
        var requestId = await SeedDueHoldAsync();
        var factory = new ScriptedFactory(Factory);
        var failures = 0;
        factory.Before = _ =>
        {
            if (Interlocked.Increment(ref failures) == 1)
            {
                throw new InvalidOperationException("database is down");
            }

            return Task.CompletedTask;
        };
        var logger = new ListLogger<MembershipChangeWorker>();
        var worker = new MembershipChangeWorker(factory, logger);

        await worker.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(async () => await StatusOfAsync(requestId) == MembershipRequestStatus.InEffect, "the retry to apply the request");
        await worker.StopAsync(CancellationToken.None);

        var warning = logger.Entries.Single(e => e.Level == LogLevel.Warning);
        Assert.AreEqual("Could not apply due membership changes.", warning.Message);
        Assert.AreEqual("database is down", warning.Error!.Message);
        Assert.IsFalse(worker.ExecuteTask!.IsFaulted);
    }

    [TestMethod]
    public async Task Start_WhenARunIsCancelled_StopsInsteadOfLoggingAWarning()
    {
        var factory = new ScriptedFactory(Factory) { Before = _ => throw new OperationCanceledException() };
        var logger = new ListLogger<MembershipChangeWorker>();
        var worker = new MembershipChangeWorker(factory, logger);

        await worker.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => Task.FromResult(worker.ExecuteTask!.IsCompleted), "the worker to stop");
        await worker.StopAsync(CancellationToken.None);

        Assert.IsTrue(worker.ExecuteTask!.IsCanceled);
        Assert.AreEqual(1, factory.Calls);
        Assert.AreEqual(0, logger.Entries.Count);
    }

    [TestMethod]
    public async Task Stop_WhileARunIsInProgress_CancelsItQuietly()
    {
        var factory = new ScriptedFactory(Factory) { Before = token => Task.Delay(Timeout.Infinite, token) };
        var logger = new ListLogger<MembershipChangeWorker>();
        var worker = new MembershipChangeWorker(factory, logger);

        await worker.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => Task.FromResult(factory.Calls == 1), "the run to begin");
        await worker.StopAsync(CancellationToken.None);

        Assert.IsTrue(worker.ExecuteTask!.IsCanceled);
        Assert.AreEqual(0, logger.Entries.Count);
    }
}
