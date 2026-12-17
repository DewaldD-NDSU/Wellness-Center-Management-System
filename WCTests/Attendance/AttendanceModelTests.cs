using System.Text.RegularExpressions;
using Wellness_Center_Management_System.Models;

namespace WCTests.Attendance;

[TestClass]
public sealed class AttendanceModelTests
{
    // ---- AttendanceLog -------------------------------------------------------------------------------------

    [TestMethod]
    public void RecordAttendance_FillsEveryField()
    {
        var stamp = new DateTime(2026, 3, 4, 10, 0, 0, DateTimeKind.Utc);
        var log = new AttendanceLog();

        log.RecordAttendance(7, 9, stamp, "Instructor Roster", AttendanceStatus.Late);

        Assert.AreEqual(7, log.ParticipantId);
        Assert.AreEqual(9, log.SessionId);
        Assert.AreEqual(stamp, log.CheckInTimestamp);
        Assert.AreEqual("Instructor Roster", log.EntryMethod);
        Assert.AreEqual(AttendanceStatus.Late, log.Status);
    }

    [TestMethod]
    public void AttendanceLog_DefaultsToNotUnregisteredAndNoRecorder()
    {
        var log = new AttendanceLog();

        Assert.IsFalse(log.IsUnregistered);
        Assert.IsNull(log.RecordedByStaffId);
        Assert.AreEqual(string.Empty, log.EntryMethod);
    }

    [TestMethod]
    public void MarkNoShow_SetsStatusToNoShow()
    {
        var log = new AttendanceLog { Status = AttendanceStatus.Present };

        log.MarkNoShow();

        Assert.AreEqual(AttendanceStatus.NoShow, log.Status);
    }

    [TestMethod]
    public void GetAttendanceHistory_KeepsOnlyThisParticipantOldestFirstWithIdTieBreak()
    {
        var t = new DateTime(2026, 3, 4, 10, 0, 0);
        var late = new AttendanceLog { LogId = 1, ParticipantId = 5, CheckInTimestamp = t.AddHours(2) };
        var tieB = new AttendanceLog { LogId = 3, ParticipantId = 5, CheckInTimestamp = t };
        var tieA = new AttendanceLog { LogId = 2, ParticipantId = 5, CheckInTimestamp = t };
        var other = new AttendanceLog { LogId = 4, ParticipantId = 6, CheckInTimestamp = t.AddHours(-5) };

        var history = new AttendanceLog { ParticipantId = 5 }.GetAttendanceHistory(new[] { late, tieB, other, tieA });

        CollectionAssert.AreEqual(new[] { tieA, tieB, late }, history);
    }

    [TestMethod]
    public void GetAttendanceHistory_IsEmptyWhenNothingMatches()
    {
        var history = new AttendanceLog { ParticipantId = 5 }.GetAttendanceHistory(Array.Empty<AttendanceLog>());

        Assert.AreEqual(0, history.Count);
    }

    // ---- FacilityCheckIn and User.CheckIn ------------------------------------------------------------------

    [TestMethod]
    public void FacilityCheckIn_HasSensibleDefaults()
    {
        var before = DateTime.UtcNow.AddSeconds(-5);

        var entry = new FacilityCheckIn();

        Assert.AreEqual("Main entrance", entry.Station);
        Assert.IsFalse(entry.Granted);
        Assert.IsNull(entry.UserId);
        Assert.IsNull(entry.GuestDayPassId);
        Assert.IsNull(entry.DenialReason);
        Assert.IsTrue(entry.Timestamp >= before && entry.Timestamp <= DateTime.UtcNow.AddSeconds(5));
    }

    [TestMethod]
    public void UserCheckIn_BuildsAGrantedEntryForTheUser()
    {
        var member = new Member { UserId = 12 };

        var entry = member.CheckIn(CredentialType.KeyFob, "****1234", null, 3, "Front desk");

        Assert.IsTrue(entry.Granted);
        Assert.AreEqual(12, entry.UserId);
        Assert.AreEqual(CredentialType.KeyFob, entry.Credential);
        Assert.AreEqual("****1234", entry.CredentialHint);
        Assert.IsNull(entry.DenialReason);
        Assert.AreEqual(3, entry.StaffId);
        Assert.AreEqual("Front desk", entry.Station);
    }

    [TestMethod]
    public void UserCheckIn_UsesTheMainEntranceByDefault()
    {
        var entry = new Member { UserId = 1 }.CheckIn(CredentialType.Card);

        Assert.AreEqual("Main entrance", entry.Station);
        Assert.IsNull(entry.StaffId);
        Assert.IsNull(entry.CredentialHint);
    }

    [TestMethod]
    public void UserCheckIn_KeepsAShortNoteAndCutsALongOneToThreeHundredCharacters()
    {
        var member = new Member { UserId = 1 };

        Assert.AreEqual("Outside hours", member.CheckIn(CredentialType.Card, null, "Outside hours").DenialReason);
        Assert.AreEqual(300, member.CheckIn(CredentialType.Card, null, new string('x', 500)).DenialReason!.Length);
        Assert.AreEqual(300, member.CheckIn(CredentialType.Card, null, new string('x', 300)).DenialReason!.Length);
    }

    // ---- GuestDayPass --------------------------------------------------------------------------------------

    [TestMethod]
    public void NewPassCode_UsesTheReadableFormat()
    {
        for (var i = 0; i < 50; i++)
        {
            StringAssert.Matches(GuestDayPass.NewPassCode(), new Regex("^GP-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$"));
        }
    }

    [TestMethod]
    public void NewPassCode_GivesDifferentCodes()
    {
        var codes = Enumerable.Range(0, 20).Select(_ => GuestDayPass.NewPassCode()).Distinct().Count();

        Assert.IsGreaterThan(1, codes);
    }

    [TestMethod]
    public void NewGuestDayPass_StartsPendingAndUnsignedWithACode()
    {
        var pass = new GuestDayPass();

        Assert.AreEqual(GuestDayPassStatus.Pending, pass.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Pending, pass.PaymentStatus);
        Assert.IsFalse(pass.WaiverSigned);
        Assert.IsFalse(string.IsNullOrEmpty(pass.PassCode));
        Assert.IsNull(pass.WaiverSignedTimestamp);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow(null)]
    public void RecordWaiverSignature_RejectsABlankToken(string? token)
    {
        var pass = new GuestDayPass();

        Assert.ThrowsExactly<ArgumentException>(() => pass.RecordWaiverSignature(token!));

        Assert.IsFalse(pass.WaiverSigned);
        Assert.IsNull(pass.DigitalSignatureToken);
    }

    [TestMethod]
    public void RecordWaiverSignature_MarksTheWaiverSignedNow()
    {
        var pass = new GuestDayPass();
        var before = DateTime.UtcNow.AddSeconds(-5);

        pass.RecordWaiverSignature("Typed-name acknowledgment: Sam Guest");

        Assert.IsTrue(pass.WaiverSigned);
        Assert.AreEqual("Typed-name acknowledgment: Sam Guest", pass.DigitalSignatureToken);
        Assert.IsTrue(pass.WaiverSignedTimestamp >= before);
    }

    [TestMethod]
    public void ActivatePass_NeedsTheWaiver()
    {
        var pass = new GuestDayPass { PaymentStatus = BillingPaymentStatus.Paid };

        Assert.ThrowsExactly<InvalidOperationException>(() => pass.ActivatePass());

        Assert.AreEqual(GuestDayPassStatus.Pending, pass.PassStatus);
    }

    [TestMethod]
    [DataRow(BillingPaymentStatus.Pending)]
    [DataRow(BillingPaymentStatus.Failed)]
    [DataRow(BillingPaymentStatus.Refunded)]
    public void ActivatePass_NeedsPayment(BillingPaymentStatus status)
    {
        var pass = new GuestDayPass { WaiverSigned = true, PaymentStatus = status };

        Assert.ThrowsExactly<InvalidOperationException>(() => pass.ActivatePass());

        Assert.AreEqual(GuestDayPassStatus.Pending, pass.PassStatus);
    }

    [TestMethod]
    public void ActivatePass_ActivatesASignedAndPaidPass()
    {
        var pass = new GuestDayPass { WaiverSigned = true, PaymentStatus = BillingPaymentStatus.Paid };

        pass.ActivatePass();

        Assert.AreEqual(GuestDayPassStatus.Active, pass.PassStatus);
    }

    // ---- Reservation ---------------------------------------------------------------------------------------

    [TestMethod]
    public void NewReservation_IsConfirmedAndDatedNow()
    {
        var reservation = new Reservation();

        Assert.AreEqual(ReservationStatus.Confirmed, reservation.Status);
        Assert.IsTrue(reservation.ReservationDate > DateTime.UtcNow.AddMinutes(-1));
    }

    [TestMethod]
    public void BookSession_RejectsNoSession() =>
        Assert.ThrowsExactly<ArgumentNullException>(() => new Reservation().BookSession(null!));

    [TestMethod]
    public void BookSession_TakesASpotWhenThereIsRoom()
    {
        var session = new ProgramSession { SessionId = 4, MaxCapacity = 2, ReservedCount = 1 };
        var reservation = new Reservation { Status = ReservationStatus.Cancelled };

        reservation.BookSession(session);

        Assert.AreEqual(ReservationStatus.Confirmed, reservation.Status);
        Assert.AreEqual(4, reservation.ProgramSessionId);
        Assert.AreEqual(2, session.ReservedCount);
    }

    [TestMethod]
    public void BookSession_JoinsTheWaitlistWhenFullWithoutCounting()
    {
        var session = new ProgramSession { SessionId = 4, MaxCapacity = 2, ReservedCount = 2 };
        var reservation = new Reservation();

        reservation.BookSession(session);

        Assert.AreEqual(ReservationStatus.Waitlisted, reservation.Status);
        Assert.AreEqual(4, reservation.ProgramSessionId);
        Assert.AreEqual(2, session.ReservedCount);
    }

    [TestMethod]
    public void CancelReservation_SetsCancelled()
    {
        var reservation = new Reservation();

        reservation.CancelReservation();

        Assert.AreEqual(ReservationStatus.Cancelled, reservation.Status);
    }

    [TestMethod]
    public void PromoteWaitlist_RejectsNoSession() =>
        Assert.ThrowsExactly<ArgumentNullException>(() => new Reservation().PromoteWaitlist(null!));

    [TestMethod]
    [DataRow(ReservationStatus.Confirmed)]
    [DataRow(ReservationStatus.Cancelled)]
    [DataRow(ReservationStatus.Expired)]
    public void PromoteWaitlist_OnlyMovesWaitlistedReservations(ReservationStatus status)
    {
        var session = new ProgramSession { MaxCapacity = 5, ReservedCount = 0 };
        var reservation = new Reservation { Status = status };

        Assert.IsFalse(reservation.PromoteWaitlist(session));

        Assert.AreEqual(status, reservation.Status);
        Assert.AreEqual(0, session.ReservedCount);
    }

    [TestMethod]
    public void PromoteWaitlist_FailsWhileTheSessionIsStillFull()
    {
        var session = new ProgramSession { MaxCapacity = 1, ReservedCount = 1 };
        var reservation = new Reservation { Status = ReservationStatus.Waitlisted };

        Assert.IsFalse(reservation.PromoteWaitlist(session));

        Assert.AreEqual(ReservationStatus.Waitlisted, reservation.Status);
        Assert.AreEqual(1, session.ReservedCount);
    }

    [TestMethod]
    public void PromoteWaitlist_ConfirmsAndCountsWhenASpotIsFree()
    {
        var session = new ProgramSession { MaxCapacity = 2, ReservedCount = 1 };
        var reservation = new Reservation { Status = ReservationStatus.Waitlisted };

        Assert.IsTrue(reservation.PromoteWaitlist(session));

        Assert.AreEqual(ReservationStatus.Confirmed, reservation.Status);
        Assert.AreEqual(2, session.ReservedCount);
    }
}
