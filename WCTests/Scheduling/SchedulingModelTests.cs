using Wellness_Center_Management_System.Components;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;

namespace WCTests.Scheduling;

[TestClass]
public class ProgramSessionTests
{
    private static readonly DateTime Start = new(2030, 5, 1, 10, 0, 0);

    [TestMethod]
    public void CreateSession_SetsFieldsAndStartsWithEmptyRoster()
    {
        var session = new ProgramSession { ReservedCount = 7 };

        session.CreateSession(Start, Start.AddHours(1), "Studio A", 12);

        Assert.AreEqual(Start, session.StartTime);
        Assert.AreEqual(Start.AddHours(1), session.EndTime);
        Assert.AreEqual("Studio A", session.RoomLocation);
        Assert.AreEqual(12, session.MaxCapacity);
        Assert.AreEqual(0, session.ReservedCount);
        Assert.AreEqual(0, session.GetRoster().Count);
    }

    [TestMethod]
    public void CreateSession_ReplacesAnExistingRoster()
    {
        var session = new ProgramSession();
        session.AddToRoster(new User { UserId = 3 });

        session.CreateSession(Start, Start.AddHours(1), "Pool", 5);

        Assert.AreEqual(0, session.GetRoster().Count);
    }

    [TestMethod]
    public void UpdateSchedule_ChangesTimesAndRoomOnly()
    {
        var session = new ProgramSession { MaxCapacity = 9, ReservedCount = 4 };

        session.UpdateSchedule(Start, Start.AddMinutes(90), "Gym");

        Assert.AreEqual(Start, session.StartTime);
        Assert.AreEqual(Start.AddMinutes(90), session.EndTime);
        Assert.AreEqual("Gym", session.RoomLocation);
        Assert.AreEqual(9, session.MaxCapacity);
        Assert.AreEqual(4, session.ReservedCount);
    }

    [TestMethod]
    [DataRow(0, 5, true)]
    [DataRow(4, 5, true)]
    [DataRow(5, 5, false)]
    [DataRow(6, 5, false)]
    public void CheckCapacity_IsTrueOnlyWhileASpotRemains(int reserved, int max, bool expected)
    {
        var session = new ProgramSession { ReservedCount = reserved, MaxCapacity = max };

        Assert.AreEqual(expected, session.CheckCapacity());
    }

    [TestMethod]
    public void AddToRoster_StoresTheUserWithoutTouchingReservedCount()
    {
        var session = new ProgramSession { ReservedCount = 2, MaxCapacity = 10 };
        var user = new User { UserId = 8, Name = "Pat" };

        session.AddToRoster(user);

        Assert.AreSame(user, session.GetRoster()[8]);
        Assert.AreEqual(2, session.ReservedCount);
    }

    [TestMethod]
    public void AddToRoster_SameIdTwice_KeepsOneEntryWithTheLatestUser()
    {
        var session = new ProgramSession();
        var first = new User { UserId = 8, Name = "First" };
        var second = new User { UserId = 8, Name = "Second" };

        session.AddToRoster(first);
        session.AddToRoster(second);

        Assert.AreEqual(1, session.GetRoster().Count);
        Assert.AreSame(second, session.GetRoster()[8]);
    }

    [TestMethod]
    public void AddToRoster_Null_Throws()
    {
        var session = new ProgramSession();

        Assert.ThrowsExactly<ArgumentNullException>(() => session.AddToRoster(null!));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-4)]
    public void AddToRoster_NonPositiveId_Throws(int userId)
    {
        var session = new ProgramSession();

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => session.AddToRoster(new User { UserId = userId }));
    }

    [TestMethod]
    public void RemoveFromRoster_RemovesTheUser()
    {
        var session = new ProgramSession();
        var user = new User { UserId = 5 };
        session.AddToRoster(user);

        session.RemoveFromRoster(user);

        Assert.AreEqual(0, session.GetRoster().Count);
    }

    [TestMethod]
    public void RemoveFromRoster_UserNotOnRoster_IsANoOp()
    {
        var session = new ProgramSession();
        session.AddToRoster(new User { UserId = 5 });

        session.RemoveFromRoster(new User { UserId = 6 });

        Assert.AreEqual(1, session.GetRoster().Count);
    }

    [TestMethod]
    public void RemoveFromRoster_Null_Throws()
    {
        var session = new ProgramSession();

        Assert.ThrowsExactly<ArgumentNullException>(() => session.RemoveFromRoster(null!));
    }
}

[TestClass]
public class StaffScheduleModelTests
{
    private static readonly DateTime Nine = new(2030, 5, 1, 9, 0, 0);

    private static StaffSchedule Shift(int staffId, int startHour, int endHour, int scheduleId = 0)
    {
        var shift = new StaffSchedule { ScheduleId = scheduleId };
        shift.AssignShift(staffId, Nine.Date.AddHours(startHour), Nine.Date.AddHours(endHour), "Front Desk Associate", "Lobby");
        return shift;
    }

    [TestMethod]
    public void AssignShift_SetsEveryField()
    {
        var shift = new StaffSchedule();

        shift.AssignShift(4, Nine, Nine.AddHours(4), "Manager", "Office");

        Assert.AreEqual(4, shift.StaffId);
        Assert.AreEqual(Nine, shift.ShiftStart);
        Assert.AreEqual(Nine.AddHours(4), shift.ShiftEnd);
        Assert.AreEqual("Manager", shift.AssignedRole);
        Assert.AreEqual("Office", shift.LocationZone);
    }

    [TestMethod]
    [DataRow(1, true)]
    [DataRow(0, false)]
    [DataRow(-1, false)]
    public void HasTimes_RequiresEndAfterStart(int hours, bool expected)
    {
        var shift = new StaffSchedule { ShiftStart = Nine, ShiftEnd = Nine.AddHours(hours) };

        Assert.AreEqual(expected, shift.HasTimes);
    }

    [TestMethod]
    public void UpdateAvailability_MatchingKey_MovesTheShift()
    {
        var shift = Shift(4, 9, 13);
        var key = new StaffSchedule.DateRange(shift.ShiftStart, shift.ShiftEnd);

        shift.UpdateAvailability(4, Nine.AddHours(1), Nine.AddHours(6), key);

        Assert.AreEqual(Nine.AddHours(1), shift.ShiftStart);
        Assert.AreEqual(Nine.AddHours(6), shift.ShiftEnd);
    }

    [TestMethod]
    public void UpdateAvailability_WrongStaff_Throws()
    {
        var shift = Shift(4, 9, 13);
        var key = new StaffSchedule.DateRange(shift.ShiftStart, shift.ShiftEnd);

        Assert.ThrowsExactly<KeyNotFoundException>(() => shift.UpdateAvailability(5, Nine, Nine.AddHours(2), key));
    }

    [TestMethod]
    public void UpdateAvailability_WrongStart_Throws()
    {
        var shift = Shift(4, 9, 13);
        var key = new StaffSchedule.DateRange(shift.ShiftStart.AddMinutes(1), shift.ShiftEnd);

        Assert.ThrowsExactly<KeyNotFoundException>(() => shift.UpdateAvailability(4, Nine, Nine.AddHours(2), key));
    }

    [TestMethod]
    public void UpdateAvailability_WrongEnd_Throws()
    {
        var shift = Shift(4, 9, 13);
        var key = new StaffSchedule.DateRange(shift.ShiftStart, shift.ShiftEnd.AddMinutes(1));

        Assert.ThrowsExactly<KeyNotFoundException>(() => shift.UpdateAvailability(4, Nine, Nine.AddHours(2), key));
    }

    [TestMethod]
    public void DetectConflicts_ReturnsOnlyOverlappingShiftsOfTheSamePerson()
    {
        var mine = Shift(4, 9, 13, 1);
        var overlapping = Shift(4, 12, 15, 2);
        var otherPerson = Shift(5, 9, 13, 3);
        var later = Shift(4, 14, 18, 4);

        var conflicts = mine.DetectConflicts(new[] { mine, overlapping, otherPerson, later });

        Assert.AreEqual(1, conflicts.Count);
        Assert.AreSame(overlapping, conflicts[0]);
    }

    [TestMethod]
    public void DetectConflicts_BackToBackShifts_DoNotConflict()
    {
        var mine = Shift(4, 9, 13, 1);
        var before = Shift(4, 5, 9, 2);
        var after = Shift(4, 13, 17, 3);

        Assert.AreEqual(0, mine.DetectConflicts(new[] { before, after }).Count);
    }

    [TestMethod]
    public void DetectConflicts_SameScheduleIdOnAnotherInstance_IsTheSameShift()
    {
        var mine = Shift(4, 9, 13, 7);
        var staleCopy = Shift(4, 9, 13, 7);

        Assert.AreEqual(0, mine.DetectConflicts(new[] { staleCopy }).Count);
    }

    [TestMethod]
    public void DetectConflicts_UnsavedShifts_AreComparedByTime()
    {
        var mine = Shift(4, 9, 13);
        var other = Shift(4, 10, 11);

        var conflicts = mine.DetectConflicts(new[] { mine, other });

        Assert.AreEqual(1, conflicts.Count);
        Assert.AreSame(other, conflicts[0]);
    }

    [TestMethod]
    public void VerifyCertifications_ListsRequirementsNotHeldOnTheShiftDay()
    {
        var shift = Shift(4, 9, 13);
        var held = new[]
        {
            new HeldCertification("CPR Level 2", null),
            new HeldCertification("First Aid", Nine.Date.AddDays(-1))
        };

        var gaps = shift.VerifyCertifications(new[] { "CPR", "First Aid", "Lifeguard" }, held);

        Assert.AreEqual(2, gaps.Count);
        StringAssert.StartsWith(gaps[0], "First Aid (expired");
        Assert.AreEqual("Lifeguard", gaps[1]);
    }
}

[TestClass]
public class StaffCertificationModelTests
{
    private static readonly DateTime Day = new(2030, 5, 10, 15, 30, 0);

    [TestMethod]
    public void IsExpiredOn_NoExpiry_NeverExpires()
    {
        Assert.IsFalse(new StaffCertification().IsExpiredOn(Day));
    }

    [TestMethod]
    public void IsExpiredOn_ExpiryBeforeDay_IsExpired()
    {
        Assert.IsTrue(new StaffCertification { ExpiresOn = Day.Date.AddDays(-1) }.IsExpiredOn(Day));
    }

    [TestMethod]
    public void IsExpiredOn_ExpiryOnTheSameDay_IsStillValidRegardlessOfTime()
    {
        Assert.IsFalse(new StaffCertification { ExpiresOn = Day.Date }.IsExpiredOn(Day));
        Assert.IsFalse(new StaffCertification { ExpiresOn = Day.Date.AddHours(1) }.IsExpiredOn(Day.Date.AddHours(23)));
    }

    [TestMethod]
    public void IsExpiredOn_ExpiryAfterDay_IsValid()
    {
        Assert.IsFalse(new StaffCertification { ExpiresOn = Day.Date.AddDays(1) }.IsExpiredOn(Day));
    }
}

[TestClass]
public class TrainerAppointmentModelTests
{
    private static readonly DateTime Start = new(2030, 5, 1, 10, 0, 0);

    [TestMethod]
    public void NewAppointment_StartsScheduled()
    {
        Assert.AreEqual(TrainerAppointmentStatus.Scheduled, new TrainerAppointment().Status);
    }

    [TestMethod]
    public void ScheduleAppointment_SetsFieldsAndResetsStatusToScheduled()
    {
        var appointment = new TrainerAppointment { Status = TrainerAppointmentStatus.Cancelled };

        appointment.ScheduleAppointment(3, 9, Start, 45, "Fitness Assessment");

        Assert.AreEqual(3, appointment.MemberId);
        Assert.AreEqual(9, appointment.TrainerId);
        Assert.AreEqual(Start, appointment.DateTime);
        Assert.AreEqual(45, appointment.DurationMinutes);
        Assert.AreEqual("Fitness Assessment", appointment.SessionType);
        Assert.AreEqual(TrainerAppointmentStatus.Scheduled, appointment.Status);
    }

    [TestMethod]
    public void Reschedule_ChangesTimeAndDurationOnly()
    {
        var appointment = new TrainerAppointment();
        appointment.ScheduleAppointment(3, 9, Start, 30, "Personal Training");

        appointment.Reschedule(Start.AddDays(1), 60);

        Assert.AreEqual(Start.AddDays(1), appointment.DateTime);
        Assert.AreEqual(60, appointment.DurationMinutes);
        Assert.AreEqual(3, appointment.MemberId);
        Assert.AreEqual(TrainerAppointmentStatus.Scheduled, appointment.Status);
    }

    [TestMethod]
    public void CancelAppointment_SetsCancelled()
    {
        var appointment = new TrainerAppointment();

        appointment.CancelAppointment();

        Assert.AreEqual(TrainerAppointmentStatus.Cancelled, appointment.Status);
    }

    [TestMethod]
    public void CompleteSession_SetsCompleted()
    {
        var appointment = new TrainerAppointment();

        appointment.CompleteSession();

        Assert.AreEqual(TrainerAppointmentStatus.Completed, appointment.Status);
    }
}

[TestClass]
public class StaffModelTests
{
    [TestMethod]
    [DataRow("Personal Trainer", true)]
    [DataRow("Strength Trainer", true)]
    [DataRow("personal TRAINER", true)]
    [DataRow("Fitness Instructor", false)]
    [DataRow("Manager", false)]
    [DataRow("", false)]
    public void IsTrainer_MatchesTheWordTrainerInTheRole(string role, bool expected)
    {
        Assert.AreEqual(expected, new Staff { Role = role }.IsTrainer);
    }

    [TestMethod]
    public void UpdateCertification_SetsAndClears()
    {
        var staff = new Staff { Role = "Personal Trainer" };

        staff.UpdateCertification("NASM");
        Assert.AreEqual("NASM", staff.Certification);

        staff.UpdateCertification(null);
        Assert.IsNull(staff.Certification);
    }

    [TestMethod]
    public void UpdateRole_ChangesTheRole()
    {
        var staff = new Staff { Role = "Personal Trainer" };

        staff.UpdateRole("Manager");

        Assert.AreEqual("Manager", staff.Role);
    }

    [TestMethod]
    public void NewStaff_IsActive()
    {
        Assert.AreEqual(StaffStatus.Active, new Staff().Status);
    }

    [TestMethod]
    public void DeactivateStaff_MarksInactive()
    {
        var staff = new Staff { Role = "Personal Trainer" };

        staff.DeactivateStaff();

        Assert.AreEqual(StaffStatus.Inactive, staff.Status);
    }

    [TestMethod]
    public void DeactivateAccount_ThroughTheUserBase_MarksInactive()
    {
        User user = new Staff { Role = "Personal Trainer" };

        user.DeactivateAccount();

        Assert.AreEqual(StaffStatus.Inactive, ((Staff)user).Status);
    }
}

[TestClass]
public class CalendarEventTests
{
    private static readonly DateTime Start = new(2030, 5, 1, 10, 0, 0);

    [TestMethod]
    public void Defaults_AreAppliedWhenOnlyRequiredValuesAreGiven()
    {
        var item = new CalendarEvent("k1", Start, Start.AddHours(1), "Yoga");

        Assert.AreEqual("k1", item.Key);
        Assert.AreEqual(Start, item.Start);
        Assert.AreEqual(Start.AddHours(1), item.End);
        Assert.AreEqual("Yoga", item.Title);
        Assert.IsNull(item.Detail);
        Assert.AreEqual("primary", item.Color);
        Assert.IsFalse(item.Muted);
        Assert.IsNull(item.Data);
        Assert.IsTrue(item.Actionable);
    }

    [TestMethod]
    public void OptionalValues_AreKept()
    {
        var payload = new object();

        var item = new CalendarEvent("k2", Start, Start.AddHours(2), "Spin", "Studio B", "danger", true, payload, false);

        Assert.AreEqual("Studio B", item.Detail);
        Assert.AreEqual("danger", item.Color);
        Assert.IsTrue(item.Muted);
        Assert.AreSame(payload, item.Data);
        Assert.IsFalse(item.Actionable);
    }

    [TestMethod]
    public void RecordEquality_AndWithExpression_Work()
    {
        var a = new CalendarEvent("k", Start, Start.AddHours(1), "Yoga");
        var b = new CalendarEvent("k", Start, Start.AddHours(1), "Yoga");
        var changed = a with { Muted = true };

        Assert.AreEqual(a, b);
        Assert.AreEqual(a.GetHashCode(), b.GetHashCode());
        Assert.AreNotEqual(a, changed);
        Assert.IsTrue(changed.Muted);
    }

    [TestMethod]
    public void LegendItem_HoldsColorAndLabel()
    {
        var legend = new CalendarLegendItem("success", "Open");

        Assert.AreEqual("success", legend.Color);
        Assert.AreEqual("Open", legend.Label);
        Assert.AreEqual(new CalendarLegendItem("success", "Open"), legend);
    }
}
