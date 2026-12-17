using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;
using static WCTests.Membership.MembershipTestData;

namespace WCTests.Membership;

// Registrations are released once their session ended more than the attendance-recording window ago.
[TestClass]
public sealed class ReservationExpiryServiceTests : DbTestBase
{
    private TimeSpan originalInterval;

    [TestInitialize]
    public void ShortenTheInterval()
    {
        originalInterval = ReservationExpiryService.Interval;
        ReservationExpiryService.Interval = TimeSpan.FromMilliseconds(25);
    }

    [TestCleanup]
    public void RestoreTheInterval() => ReservationExpiryService.Interval = originalInterval;

    private static TimeSpan Grace => AttendanceService.RecordingGrace;

    private async Task<Member> MemberAsync()
    {
        await using var db = NewContext();
        return await AddMemberAsync(db);
    }

    // A session that ended the given time ago (negative: still to come) with one reservation in the given status.
    private async Task<(ProgramSession Session, Reservation Reservation)> EndedAsync(
        Member member, TimeSpan endedAgo, ReservationStatus status = ReservationStatus.Confirmed, int reserved = 1, bool cancelled = false)
    {
        await using var db = NewContext();
        var end = DateTime.Now - endedAgo;
        var (_, session) = await AddSessionAsync(db, end.AddHours(-1), end, 10, reserved, cancelled: cancelled);
        var reservation = await AddReservationAsync(db, session.SessionId, member.UserId, status);
        return (session, reservation);
    }

    private async Task<ReservationStatus> StatusAsync(int reservationId)
    {
        await using var db = NewContext();
        return await db.Reservations.AsNoTracking().Where(r => r.ReservationId == reservationId).Select(r => r.Status).SingleAsync();
    }

    private Task<int> ExpireAsync(CancellationToken token = default) => ReservationExpiryService.ExpireEndedSessionsAsync(Factory, token);

    private static bool Logged(ListLogger<ReservationExpiryService> logger, LogLevel level, string message) =>
        logger.Entries.Any(e => e.Level == level && e.Message == message);

    // ---- The sweep ------------------------------------------------------------------------------------------

    [TestMethod]
    public void RecordingGrace_IsSevenDays()
    {
        Assert.AreEqual(TimeSpan.FromDays(7), Grace);
        Assert.AreEqual(TimeSpan.FromMinutes(5), originalInterval);
    }

    [TestMethod]
    public async Task Expire_WithNoReservations_ReturnsZero()
    {
        Assert.AreEqual(0, await ExpireAsync());
    }

    [TestMethod]
    public async Task Expire_ConfirmedAndWaitlistedReservationsOfLongEndedSessions_BecomeExpired()
    {
        var member = await MemberAsync();
        var confirmed = await EndedAsync(member, Grace + TimeSpan.FromMinutes(1), ReservationStatus.Confirmed);
        var waitlisted = await EndedAsync(member, Grace + TimeSpan.FromDays(30), ReservationStatus.Waitlisted, reserved: 0);

        var count = await ExpireAsync();

        Assert.AreEqual(2, count);
        Assert.AreEqual(ReservationStatus.Expired, await StatusAsync(confirmed.Reservation.ReservationId));
        Assert.AreEqual(ReservationStatus.Expired, await StatusAsync(waitlisted.Reservation.ReservationId));
    }

    [TestMethod]
    public async Task Expire_SessionThatEndedJustInsideTheWindow_KeepsItsReservations()
    {
        var member = await MemberAsync();
        var confirmed = await EndedAsync(member, Grace - TimeSpan.FromMinutes(1), ReservationStatus.Confirmed);
        var waitlisted = await EndedAsync(member, Grace - TimeSpan.FromMinutes(1), ReservationStatus.Waitlisted, reserved: 0);

        Assert.AreEqual(0, await ExpireAsync());

        Assert.AreEqual(ReservationStatus.Confirmed, await StatusAsync(confirmed.Reservation.ReservationId));
        Assert.AreEqual(ReservationStatus.Waitlisted, await StatusAsync(waitlisted.Reservation.ReservationId));
    }

    [TestMethod]
    public async Task Expire_RecentlyEndedInProgressAndFutureSessions_AreLeftAlone()
    {
        var member = await MemberAsync();
        var justEnded = await EndedAsync(member, TimeSpan.FromMinutes(1));
        var inProgress = await EndedAsync(member, -TimeSpan.FromMinutes(30));
        var future = await EndedAsync(member, -TimeSpan.FromDays(3));

        Assert.AreEqual(0, await ExpireAsync());

        Assert.AreEqual(ReservationStatus.Confirmed, await StatusAsync(justEnded.Reservation.ReservationId));
        Assert.AreEqual(ReservationStatus.Confirmed, await StatusAsync(inProgress.Reservation.ReservationId));
        Assert.AreEqual(ReservationStatus.Confirmed, await StatusAsync(future.Reservation.ReservationId));
    }

    [TestMethod]
    [DataRow(ReservationStatus.Cancelled)]
    [DataRow(ReservationStatus.Expired)]
    public async Task Expire_ReservationsThatAreAlreadyClosed_AreNotTouchedOrCounted(ReservationStatus status)
    {
        var member = await MemberAsync();
        var closed = await EndedAsync(member, Grace + TimeSpan.FromDays(2), status, reserved: 0);

        Assert.AreEqual(0, await ExpireAsync());

        Assert.AreEqual(status, await StatusAsync(closed.Reservation.ReservationId));
    }

    [TestMethod]
    public async Task Expire_ReservationWhoseSessionNoLongerExists_IsLeftAlone()
    {
        var member = await MemberAsync();
        int orphanId;
        await using (var db = NewContext())
        {
            orphanId = (await AddReservationAsync(db, 987654, member.UserId)).ReservationId;
        }

        Assert.AreEqual(0, await ExpireAsync());

        Assert.AreEqual(ReservationStatus.Confirmed, await StatusAsync(orphanId));
    }

    [TestMethod]
    public async Task Expire_OnlyTouchesEndedSessions_AndDoesNotChangeTheSessions()
    {
        var member = await MemberAsync();
        var other = await MemberAsync();
        var old = await EndedAsync(member, Grace + TimeSpan.FromDays(1), reserved: 4);
        var recent = await EndedAsync(other, TimeSpan.FromDays(1), reserved: 2);
        var cancelledClass = await EndedAsync(other, Grace + TimeSpan.FromDays(3), reserved: 0, cancelled: true);

        Assert.AreEqual(1, await ExpireAsync());

        Assert.AreEqual(ReservationStatus.Expired, await StatusAsync(old.Reservation.ReservationId));
        Assert.AreEqual(ReservationStatus.Confirmed, await StatusAsync(recent.Reservation.ReservationId));
        // Cancelled sessions are hidden by the context's query filter, so a leftover live reservation on one is not swept
        // (cancelling a session cancels its reservations, so this only matters for inconsistent data).
        Assert.AreEqual(ReservationStatus.Confirmed, await StatusAsync(cancelledClass.Reservation.ReservationId));
        await using var check = NewContext();
        var sessions = await check.ProgramSessions.IgnoreQueryFilters().AsNoTracking().OrderBy(s => s.SessionId).ToListAsync();
        Assert.AreEqual(4, sessions[0].ReservedCount);
        Assert.AreEqual(2, sessions[1].ReservedCount);
        Assert.IsTrue(sessions[2].IsCancelled);
    }

    [TestMethod]
    public async Task Expire_SeveralReservationsOnOneSession_AreAllExpiredAndRunningAgainFindsNothing()
    {
        var first = await MemberAsync();
        var second = await MemberAsync();
        var third = await MemberAsync();
        var (session, reservation) = await EndedAsync(first, Grace + TimeSpan.FromHours(3), reserved: 2);
        int secondId, thirdId;
        await using (var db = NewContext())
        {
            secondId = (await AddReservationAsync(db, session.SessionId, second.UserId, ReservationStatus.Confirmed)).ReservationId;
            thirdId = (await AddReservationAsync(db, session.SessionId, third.UserId, ReservationStatus.Waitlisted)).ReservationId;
        }

        Assert.AreEqual(3, await ExpireAsync());
        Assert.AreEqual(0, await ExpireAsync());

        foreach (var id in new[] { reservation.ReservationId, secondId, thirdId })
        {
            Assert.AreEqual(ReservationStatus.Expired, await StatusAsync(id));
        }
    }

    [TestMethod]
    public async Task Expire_WithACancelledToken_ThrowsAndChangesNothing()
    {
        var member = await MemberAsync();
        var old = await EndedAsync(member, Grace + TimeSpan.FromDays(1));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => ExpireAsync(cts.Token));

        Assert.AreEqual(ReservationStatus.Confirmed, await StatusAsync(old.Reservation.ReservationId));
    }

    // ---- The hosted service ---------------------------------------------------------------------------------

    [TestMethod]
    public async Task Start_ExpiresAtStartupAndLogsHowManyWereExpired()
    {
        // A long wait between sweeps, so the only sweep is the one at startup and the stop lands while waiting for the next.
        ReservationExpiryService.Interval = TimeSpan.FromMinutes(30);
        var member = await MemberAsync();
        var old = await EndedAsync(member, Grace + TimeSpan.FromDays(1));
        var factory = new ScriptedFactory(Factory);
        var logger = new ListLogger<ReservationExpiryService>();
        var service = new ReservationExpiryService(factory, logger);

        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => Task.FromResult(Logged(logger, LogLevel.Information, "Expired 1 reservation(s) for sessions that have ended.")), "the startup sweep to be logged");
        await service.StopAsync(CancellationToken.None);

        Assert.AreEqual(ReservationStatus.Expired, await StatusAsync(old.Reservation.ReservationId));
        Assert.IsTrue(service.ExecuteTask!.IsCompletedSuccessfully);
        Assert.AreEqual(1, logger.Entries.Count);
    }

    [TestMethod]
    public async Task Start_WhenNothingHasEnded_KeepsRunningQuietlyUntilStopped()
    {
        var factory = new ScriptedFactory(Factory);
        var logger = new ListLogger<ReservationExpiryService>();
        var service = new ReservationExpiryService(factory, logger);

        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => Task.FromResult(factory.Calls >= 3), "several sweeps to happen");
        await service.StopAsync(CancellationToken.None);

        Assert.AreEqual(0, logger.Entries.Count);
        Assert.IsFalse(service.ExecuteTask!.IsFaulted);
        var callsAtStop = factory.Calls;
        await Task.Delay(100);
        Assert.AreEqual(callsAtStop, factory.Calls);
    }

    [TestMethod]
    public async Task Start_PicksUpSessionsThatEndBetweenSweeps()
    {
        var member = await MemberAsync();
        var factory = new ScriptedFactory(Factory);
        var logger = new ListLogger<ReservationExpiryService>();
        var service = new ReservationExpiryService(factory, logger);

        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => Task.FromResult(factory.Calls >= 2), "the first sweeps");
        var old = await EndedAsync(member, Grace + TimeSpan.FromDays(1));
        await Wait.UntilAsync(async () => await StatusAsync(old.Reservation.ReservationId) == ReservationStatus.Expired, "the reservation to expire");
        await service.StopAsync(CancellationToken.None);
    }

    [TestMethod]
    public async Task Start_WhenASweepFails_LogsAWarningAndTriesAgain()
    {
        var member = await MemberAsync();
        var old = await EndedAsync(member, Grace + TimeSpan.FromDays(1));
        var factory = new ScriptedFactory(Factory);
        var attempts = 0;
        factory.Before = _ =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                throw new InvalidOperationException("database is down");
            }

            return Task.CompletedTask;
        };
        var logger = new ListLogger<ReservationExpiryService>();
        var service = new ReservationExpiryService(factory, logger);

        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(async () => await StatusAsync(old.Reservation.ReservationId) == ReservationStatus.Expired, "the retry to expire the reservation");
        await service.StopAsync(CancellationToken.None);

        var warning = logger.Entries.Single(e => e.Level == LogLevel.Warning);
        Assert.AreEqual("Could not expire ended reservations.", warning.Message);
        Assert.AreEqual("database is down", warning.Error!.Message);
    }

    [TestMethod]
    public async Task Start_WhenASweepIsCancelled_StopsInsteadOfLoggingAWarning()
    {
        var factory = new ScriptedFactory(Factory) { Before = _ => throw new OperationCanceledException() };
        var logger = new ListLogger<ReservationExpiryService>();
        var service = new ReservationExpiryService(factory, logger);

        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => Task.FromResult(service.ExecuteTask!.IsCompleted), "the service to stop");
        await service.StopAsync(CancellationToken.None);

        Assert.IsTrue(service.ExecuteTask!.IsCanceled);
        Assert.AreEqual(1, factory.Calls);
        Assert.AreEqual(0, logger.Entries.Count);
    }

    [TestMethod]
    public async Task Stop_WhileASweepIsInProgress_CancelsItQuietly()
    {
        var factory = new ScriptedFactory(Factory) { Before = token => Task.Delay(Timeout.Infinite, token) };
        var logger = new ListLogger<ReservationExpiryService>();
        var service = new ReservationExpiryService(factory, logger);

        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => Task.FromResult(factory.Calls == 1), "the sweep to begin");
        await service.StopAsync(CancellationToken.None);

        Assert.IsTrue(service.ExecuteTask!.IsCanceled);
        Assert.AreEqual(0, logger.Entries.Count);
    }
}
