using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Attendance;

[TestClass]
public sealed class ReservationServiceTests : DbTestBase
{
    private static readonly DateTime FutureStart = DateTime.Now.AddDays(3);

    // A future session and a member holding a confirmed spot in it.
    private async Task<(Member Member, ProgramSession Session, Reservation Reservation)> SeedBookedAsync(
        int capacity = 5, int reserved = 1, string room = "Studio A")
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, FutureStart, room: room, capacity: capacity, reserved: reserved);
        var member = await AttendanceTestData.AddMemberAsync(db);
        var reservation = await AttendanceTestData.AddReservationAsync(db, member.UserId, session.SessionId);
        return (member, session, reservation);
    }

    private async Task<Reservation> AddWaitlistedAsync(int sessionId, MemberMembershipStatus status = MemberMembershipStatus.Active, DateTime? joined = null)
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, status: status);
        return await AttendanceTestData.AddReservationAsync(db, member.UserId, sessionId, ReservationStatus.Waitlisted, joined ?? DateTime.UtcNow);
    }

    private async Task<Reservation> ReloadAsync(int reservationId)
    {
        await using var db = NewContext();
        return await db.Reservations.AsNoTracking().FirstAsync(r => r.ReservationId == reservationId);
    }

    private async Task<int> ReservedCountAsync(int sessionId)
    {
        await using var db = NewContext();
        return (await db.ProgramSessions.AsNoTracking().FirstAsync(s => s.SessionId == sessionId)).ReservedCount;
    }

    // ---- CancelAsync ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Cancel_UnknownReservation_IsNotFound()
    {
        await using var db = NewContext();

        var result = await ReservationService.CancelAsync(db, 9999, 1);

        Assert.AreEqual(CancelOutcome.NotFound, result.Outcome);
        Assert.IsFalse(result.WasWaitlisted);
        Assert.IsFalse(result.PromotedFromWaitlist);
    }

    [TestMethod]
    public async Task Cancel_BySomeoneElse_IsNotAllowedAndChangesNothing()
    {
        var (_, session, reservation) = await SeedBookedAsync();
        await using var db = NewContext();
        var stranger = await AttendanceTestData.AddMemberAsync(db);

        var result = await ReservationService.CancelAsync(db, reservation.ReservationId, stranger.UserId);

        Assert.AreEqual(CancelOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual(ReservationStatus.Confirmed, (await ReloadAsync(reservation.ReservationId)).Status);
        Assert.AreEqual(1, await ReservedCountAsync(session.SessionId));
    }

    [TestMethod]
    [DataRow(ReservationStatus.Cancelled)]
    [DataRow(ReservationStatus.Expired)]
    public async Task Cancel_ReservationThatIsNotActive_IsNotActive(ReservationStatus status)
    {
        var (member, session, reservation) = await SeedBookedAsync();
        await using (var setup = NewContext())
        {
            var tracked = await setup.Reservations.FirstAsync(r => r.ReservationId == reservation.ReservationId);
            tracked.Status = status;
            await setup.SaveChangesAsync();
        }

        await using var db = NewContext();
        var result = await ReservationService.CancelAsync(db, reservation.ReservationId, member.UserId);

        Assert.AreEqual(CancelOutcome.NotActive, result.Outcome);
        Assert.AreEqual(1, await ReservedCountAsync(session.SessionId));
    }

    [TestMethod]
    public async Task Cancel_SessionAlreadyStarted_IsAlreadyStarted()
    {
        Member member;
        Reservation reservation;
        await using (var setup = NewContext())
        {
            var instructor = await AttendanceTestData.AddInstructorAsync(setup);
            var service = await AttendanceTestData.AddServiceAsync(setup);
            var session = await AttendanceTestData.AddSessionAsync(setup, service.ServiceId, instructor.UserId, DateTime.Now.AddMinutes(-5), reserved: 1);
            member = await AttendanceTestData.AddMemberAsync(setup);
            reservation = await AttendanceTestData.AddReservationAsync(setup, member.UserId, session.SessionId);
        }

        await using var db = NewContext();
        var result = await ReservationService.CancelAsync(db, reservation.ReservationId, member.UserId);

        Assert.AreEqual(CancelOutcome.AlreadyStarted, result.Outcome);
        Assert.AreEqual(ReservationStatus.Confirmed, (await ReloadAsync(reservation.ReservationId)).Status);
    }

    [TestMethod]
    public async Task Cancel_ReservationOfACancelledSession_IsAlreadyStartedBecauseTheSessionIsHidden()
    {
        Member member;
        Reservation reservation;
        await using (var setup = NewContext())
        {
            var instructor = await AttendanceTestData.AddInstructorAsync(setup);
            var service = await AttendanceTestData.AddServiceAsync(setup);
            var session = await AttendanceTestData.AddSessionAsync(setup, service.ServiceId, instructor.UserId, FutureStart, cancelled: true);
            member = await AttendanceTestData.AddMemberAsync(setup);
            reservation = await AttendanceTestData.AddReservationAsync(setup, member.UserId, session.SessionId);
        }

        await using var db = NewContext();
        var result = await ReservationService.CancelAsync(db, reservation.ReservationId, member.UserId);

        Assert.AreEqual(CancelOutcome.AlreadyStarted, result.Outcome);
    }

    [TestMethod]
    public async Task Cancel_Confirmed_FreesTheSpotAndNotifiesTheMember()
    {
        var (member, session, reservation) = await SeedBookedAsync(reserved: 3);
        await using var db = NewContext();

        var result = await ReservationService.CancelAsync(db, reservation.ReservationId, member.UserId);

        Assert.AreEqual(CancelOutcome.Cancelled, result.Outcome);
        Assert.IsFalse(result.WasWaitlisted);
        Assert.IsFalse(result.PromotedFromWaitlist);
        Assert.AreEqual(ReservationStatus.Cancelled, (await ReloadAsync(reservation.ReservationId)).Status);
        Assert.AreEqual(2, await ReservedCountAsync(session.SessionId));

        await using var check = NewContext();
        var notice = await check.Notifications.SingleAsync(n => n.UserId == member.UserId);
        StringAssert.StartsWith(notice.Subject, "Reservation cancelled");
    }

    [TestMethod]
    public async Task Cancel_Confirmed_NeverTakesReservedCountBelowZero()
    {
        var (member, session, reservation) = await SeedBookedAsync(reserved: 0);
        await using var db = NewContext();

        var result = await ReservationService.CancelAsync(db, reservation.ReservationId, member.UserId);

        Assert.AreEqual(CancelOutcome.Cancelled, result.Outcome);
        Assert.AreEqual(0, await ReservedCountAsync(session.SessionId));
    }

    [TestMethod]
    public async Task Cancel_Waitlisted_DoesNotChangeTheCountOrPromoteAnyone()
    {
        var (_, session, _) = await SeedBookedAsync(capacity: 2, reserved: 1);
        var waiting = await AddWaitlistedAsync(session.SessionId);
        var behind = await AddWaitlistedAsync(session.SessionId);
        await using var db = NewContext();

        var result = await ReservationService.CancelAsync(db, waiting.ReservationId, waiting.MemberId);

        Assert.AreEqual(CancelOutcome.Cancelled, result.Outcome);
        Assert.IsTrue(result.WasWaitlisted);
        Assert.IsFalse(result.PromotedFromWaitlist);
        Assert.AreEqual(ReservationStatus.Cancelled, (await ReloadAsync(waiting.ReservationId)).Status);
        Assert.AreEqual(ReservationStatus.Waitlisted, (await ReloadAsync(behind.ReservationId)).Status);
        Assert.AreEqual(1, await ReservedCountAsync(session.SessionId));

        await using var check = NewContext();
        var notice = await check.Notifications.SingleAsync(n => n.UserId == waiting.MemberId);
        StringAssert.StartsWith(notice.Subject, "Waitlist spot cancelled");
    }

    [TestMethod]
    public async Task Cancel_Confirmed_PromotesTheLongestWaitingMemberAndKeepsTheCount()
    {
        var (member, session, reservation) = await SeedBookedAsync(capacity: 1, reserved: 1);
        var second = await AddWaitlistedAsync(session.SessionId, joined: DateTime.UtcNow.AddMinutes(-10));
        var first = await AddWaitlistedAsync(session.SessionId, joined: DateTime.UtcNow.AddMinutes(-30));
        await using var db = NewContext();

        var result = await ReservationService.CancelAsync(db, reservation.ReservationId, member.UserId);

        Assert.AreEqual(CancelOutcome.Cancelled, result.Outcome);
        Assert.IsTrue(result.PromotedFromWaitlist);
        Assert.AreEqual(ReservationStatus.Confirmed, (await ReloadAsync(first.ReservationId)).Status);
        Assert.AreEqual(ReservationStatus.Waitlisted, (await ReloadAsync(second.ReservationId)).Status);
        Assert.AreEqual(1, await ReservedCountAsync(session.SessionId));

        await using var check = NewContext();
        var notice = await check.Notifications.SingleAsync(n => n.UserId == first.MemberId);
        StringAssert.StartsWith(notice.Subject, "A spot opened up");
    }

    [TestMethod]
    public async Task Cancel_Confirmed_WithNobodyWaitingReportsNoPromotion()
    {
        var (member, session, reservation) = await SeedBookedAsync(capacity: 1, reserved: 1);
        await using var db = NewContext();

        var result = await ReservationService.CancelAsync(db, reservation.ReservationId, member.UserId);

        Assert.IsFalse(result.PromotedFromWaitlist);
        Assert.AreEqual(0, await ReservedCountAsync(session.SessionId));
    }

    [TestMethod]
    public async Task Cancel_GuardianCancelsADependentsReservation_AndTheNoticeGoesToTheGuardian()
    {
        int sessionId;
        Member guardian;
        Member dependent;
        Reservation reservation;
        await using (var setup = NewContext())
        {
            var instructor = await AttendanceTestData.AddInstructorAsync(setup);
            var service = await AttendanceTestData.AddYouthServiceAsync(setup);
            var session = await AttendanceTestData.AddSessionAsync(setup, service.ServiceId, instructor.UserId, FutureStart, reserved: 1);
            (guardian, _, dependent) = await AttendanceTestData.AddFamilyAsync(setup, dependentName: "Kid Dependent");
            reservation = await AttendanceTestData.AddReservationAsync(setup, dependent.UserId, session.SessionId);
            sessionId = session.SessionId;
        }

        await using var db = NewContext();
        var result = await ReservationService.CancelAsync(db, reservation.ReservationId, guardian.UserId);

        Assert.AreEqual(CancelOutcome.Cancelled, result.Outcome);
        Assert.AreEqual(0, await ReservedCountAsync(sessionId));

        await using var check = NewContext();
        var notice = await check.Notifications.SingleAsync();
        Assert.AreEqual(guardian.UserId, notice.UserId);
        StringAssert.StartsWith(notice.Subject, "Kid Dependent:");
    }

    [TestMethod]
    public async Task Cancel_PromotionSkipsInactiveMembersAndThoseWhoseWaiverLapsed()
    {
        var (member, session, reservation) = await SeedBookedAsync(capacity: 1, reserved: 1);
        var inactive = await AddWaitlistedAsync(session.SessionId, MemberMembershipStatus.Inactive, DateTime.UtcNow.AddMinutes(-60));
        var unsigned = await AddWaitlistedAsync(session.SessionId, joined: DateTime.UtcNow.AddMinutes(-50));
        PolicyDocument waiver;
        Reservation eligible;
        await using (var setup = NewContext())
        {
            waiver = await AttendanceTestData.AddRequiredWaiverAsync(setup);
            var signedMember = await AttendanceTestData.AddMemberAsync(setup);
            await AttendanceTestData.SignAsync(setup, signedMember.UserId, waiver);
            eligible = await AttendanceTestData.AddReservationAsync(setup, signedMember.UserId, session.SessionId, ReservationStatus.Waitlisted, DateTime.UtcNow.AddMinutes(-40));
        }

        await using var db = NewContext();
        var result = await ReservationService.CancelAsync(db, reservation.ReservationId, member.UserId);

        Assert.IsTrue(result.PromotedFromWaitlist);
        Assert.AreEqual(ReservationStatus.Waitlisted, (await ReloadAsync(inactive.ReservationId)).Status);
        Assert.AreEqual(ReservationStatus.Waitlisted, (await ReloadAsync(unsigned.ReservationId)).Status);
        Assert.AreEqual(ReservationStatus.Confirmed, (await ReloadAsync(eligible.ReservationId)).Status);
    }

    // ---- CanManageAsync ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task CanManage_AMemberCanManageTheirOwnReservations()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);

        Assert.IsTrue(await ReservationService.CanManageAsync(db, member.UserId, member.UserId));
    }

    [TestMethod]
    public async Task CanManage_APrimaryGuardianCanManageADependentButNotTheOtherWayAround()
    {
        await using var db = NewContext();
        var (guardian, _, dependent) = await AttendanceTestData.AddFamilyAsync(db);

        Assert.IsTrue(await ReservationService.CanManageAsync(db, guardian.UserId, dependent.UserId));
        Assert.IsFalse(await ReservationService.CanManageAsync(db, dependent.UserId, guardian.UserId));
    }

    [TestMethod]
    public async Task CanManage_AnotherHouseholdsGuardianCannot()
    {
        await using var db = NewContext();
        var (_, _, dependent) = await AttendanceTestData.AddFamilyAsync(db);
        var (otherGuardian, _, _) = await AttendanceTestData.AddFamilyAsync(db);

        Assert.IsFalse(await ReservationService.CanManageAsync(db, otherGuardian.UserId, dependent.UserId));
    }

    [TestMethod]
    public async Task CanManage_AMemberWithoutAHouseholdCannotBeManagedByOthers()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var other = await AttendanceTestData.AddMemberAsync(db);

        Assert.IsFalse(await ReservationService.CanManageAsync(db, other.UserId, member.UserId));
    }

    [TestMethod]
    public async Task CanManage_UnknownMemberCannotBeManaged()
    {
        await using var db = NewContext();
        var other = await AttendanceTestData.AddMemberAsync(db);

        Assert.IsFalse(await ReservationService.CanManageAsync(db, other.UserId, 424242));
    }

    // ---- PromoteNextOnWaitlistAsync ------------------------------------------------------------------------

    [TestMethod]
    public async Task Promote_WhenTheSessionIsFull_ReturnsNull()
    {
        var (_, session, _) = await SeedBookedAsync(capacity: 1, reserved: 1);
        var waiting = await AddWaitlistedAsync(session.SessionId);
        await using var db = NewContext();
        var tracked = await db.ProgramSessions.FirstAsync(s => s.SessionId == session.SessionId);

        Assert.IsNull(await ReservationService.PromoteNextOnWaitlistAsync(db, tracked));

        Assert.AreEqual(ReservationStatus.Waitlisted, (await ReloadAsync(waiting.ReservationId)).Status);
    }

    [TestMethod]
    public async Task Promote_WhenTheRoomIsClosedForRepairs_ReturnsNull()
    {
        var (_, session, _) = await SeedBookedAsync(capacity: 3, reserved: 1, room: "Studio A");
        await AddWaitlistedAsync(session.SessionId);
        await using var db = NewContext();
        await AttendanceTestData.AddClosingEquipmentAsync(db, "studio a");
        var tracked = await db.ProgramSessions.FirstAsync(s => s.SessionId == session.SessionId);

        Assert.IsNull(await ReservationService.PromoteNextOnWaitlistAsync(db, tracked));
    }

    [TestMethod]
    public async Task Promote_WithNobodyWaiting_ReturnsNull()
    {
        var (_, session, _) = await SeedBookedAsync(capacity: 3, reserved: 1);
        await using var db = NewContext();
        var tracked = await db.ProgramSessions.FirstAsync(s => s.SessionId == session.SessionId);

        Assert.IsNull(await ReservationService.PromoteNextOnWaitlistAsync(db, tracked));
    }

    [TestMethod]
    public async Task Promote_WhenNoCandidateIsAllowedToParticipate_ReturnsNull()
    {
        var (_, session, _) = await SeedBookedAsync(capacity: 3, reserved: 1);
        var waiting = await AddWaitlistedAsync(session.SessionId);
        await using var db = NewContext();
        await AttendanceTestData.AddRequiredWaiverAsync(db);
        var tracked = await db.ProgramSessions.FirstAsync(s => s.SessionId == session.SessionId);

        Assert.IsNull(await ReservationService.PromoteNextOnWaitlistAsync(db, tracked));

        Assert.AreEqual(ReservationStatus.Waitlisted, (await ReloadAsync(waiting.ReservationId)).Status);
    }

    [TestMethod]
    public async Task Promote_ConfirmsTheEarliestJoinerAndCountsItWhenTheCallerSaves()
    {
        var (_, session, _) = await SeedBookedAsync(capacity: 3, reserved: 1);
        var later = await AddWaitlistedAsync(session.SessionId, joined: DateTime.UtcNow.AddMinutes(-5));
        var earlier = await AddWaitlistedAsync(session.SessionId, joined: DateTime.UtcNow.AddMinutes(-20));
        await using var db = NewContext();
        var tracked = await db.ProgramSessions.FirstAsync(s => s.SessionId == session.SessionId);

        var promoted = await ReservationService.PromoteNextOnWaitlistAsync(db, tracked);

        Assert.IsNotNull(promoted);
        Assert.AreEqual(earlier.ReservationId, promoted.ReservationId);
        Assert.AreEqual(ReservationStatus.Confirmed, promoted.Status);
        Assert.AreEqual(2, tracked.ReservedCount);
        await db.SaveChangesAsync();
        Assert.AreEqual(ReservationStatus.Confirmed, (await ReloadAsync(earlier.ReservationId)).Status);
        Assert.AreEqual(ReservationStatus.Waitlisted, (await ReloadAsync(later.ReservationId)).Status);
        Assert.AreEqual(2, await ReservedCountAsync(session.SessionId));
    }

    [TestMethod]
    public async Task Promote_TiesOnJoinTimeGoToTheLowerReservationId()
    {
        var (_, session, _) = await SeedBookedAsync(capacity: 3, reserved: 1);
        var joined = DateTime.UtcNow.AddMinutes(-15);
        var first = await AddWaitlistedAsync(session.SessionId, joined: joined);
        await AddWaitlistedAsync(session.SessionId, joined: joined);
        await using var db = NewContext();
        var tracked = await db.ProgramSessions.FirstAsync(s => s.SessionId == session.SessionId);

        var promoted = await ReservationService.PromoteNextOnWaitlistAsync(db, tracked);

        Assert.AreEqual(first.ReservationId, promoted!.ReservationId);
    }
}
