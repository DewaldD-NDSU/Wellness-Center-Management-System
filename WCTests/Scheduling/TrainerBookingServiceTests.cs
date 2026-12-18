using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;
using static WCTests.Scheduling.SchedulingTestData;

namespace WCTests.Scheduling;

[TestClass]
public class TrainerSessionTypesTests
{
    [TestMethod]
    public void All_ListsTheFourSessionTypes()
    {
        CollectionAssert.AreEqual(
            new[] { "Personal Training", "Fitness Assessment", "Nutrition Consultation", "Mobility & Recovery" },
            TrainerSessionTypes.All.ToArray());
    }

    [TestMethod]
    public void Durations_AreThirtyFortyFiveAndSixty()
    {
        CollectionAssert.AreEqual(new[] { 30, 45, 60 }, TrainerSessionTypes.Durations.ToArray());
    }

    [TestMethod]
    public void MaxWindowHours_IsTwelve()
    {
        Assert.AreEqual(12, TrainerBookingService.MaxWindowHours);
    }
}

[TestClass]
public class TrainerBookingServiceTests : DbTestBase
{
    private const string Type = "Personal Training";

    // A trainer with an availability window tomorrow 09:00-12:00 and an active member.
    private static async Task<(Staff Trainer, Member Member, TrainerAvailability Window)> SetupAsync(WellnessCenterContext db)
    {
        var trainer = await AddTrainerAsync(db, "Tara");
        var member = await AddMemberAsync(db, name: "Mia");
        var window = await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 12));
        return (trainer, member, window);
    }

    private async Task<TrainerAppointment> LoadAppointmentAsync(int id)
    {
        await using var db = NewContext();
        return await db.TrainerAppointments.AsNoTracking().SingleAsync(a => a.AppointmentId == id);
    }

    // ---- permissions --------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task IsAdmin_OnlyTrueForAdministrator()
    {
        await using var db = NewContext();
        var admin = await AddAdminAsync(db);
        var manager = await AddManagerAsync(db);
        var trainer = await AddTrainerAsync(db);

        Assert.IsTrue(await TrainerBookingService.IsAdminAsync(db, admin.UserId));
        Assert.IsFalse(await TrainerBookingService.IsAdminAsync(db, manager.UserId));
        Assert.IsFalse(await TrainerBookingService.IsAdminAsync(db, trainer.UserId));
        Assert.IsFalse(await TrainerBookingService.IsAdminAsync(db, 987654));
    }

    [TestMethod]
    public async Task IsManager_TrueForManagerAndAdministratorOnly()
    {
        await using var db = NewContext();
        var admin = await AddAdminAsync(db);
        var manager = await AddManagerAsync(db);
        var trainer = await AddTrainerAsync(db);
        var member = await AddMemberAsync(db);

        Assert.IsTrue(await TrainerBookingService.IsManagerAsync(db, admin.UserId));
        Assert.IsTrue(await TrainerBookingService.IsManagerAsync(db, manager.UserId));
        Assert.IsFalse(await TrainerBookingService.IsManagerAsync(db, trainer.UserId));
        Assert.IsFalse(await TrainerBookingService.IsManagerAsync(db, member.UserId));
    }

    [TestMethod]
    public async Task CanManageTrainer_AllowsSelfAndManagersButNotOthers()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var other = await AddTrainerAsync(db);
        var manager = await AddManagerAsync(db);
        var member = await AddMemberAsync(db);

        Assert.IsTrue(await TrainerBookingService.CanManageTrainerAsync(db, trainer.UserId, trainer.UserId));
        Assert.IsTrue(await TrainerBookingService.CanManageTrainerAsync(db, manager.UserId, trainer.UserId));
        Assert.IsFalse(await TrainerBookingService.CanManageTrainerAsync(db, other.UserId, trainer.UserId));
        Assert.IsFalse(await TrainerBookingService.CanManageTrainerAsync(db, member.UserId, trainer.UserId));
        Assert.IsFalse(await TrainerBookingService.CanManageTrainerAsync(db, 987654, trainer.UserId));
    }

    [TestMethod]
    public async Task CanManageTrainer_FalseWhenTargetIsNotATrainer()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var instructor = await AddInstructorAsync(db);
        var frontDesk = await AddFrontDeskAsync(db);

        Assert.IsFalse(await TrainerBookingService.CanManageTrainerAsync(db, manager.UserId, instructor.UserId));
        Assert.IsFalse(await TrainerBookingService.CanManageTrainerAsync(db, frontDesk.UserId, frontDesk.UserId));
        Assert.IsFalse(await TrainerBookingService.CanManageTrainerAsync(db, manager.UserId, 987654));
    }

    // ---- BookAsync ----------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Book_Succeeds_SavesAppointmentAndNotifiesBothSides()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60, Type);

        Assert.AreEqual(BookingOutcome.Booked, result.Outcome);
        Assert.IsNotNull(result.AppointmentId);
        Assert.IsNull(result.Detail);

        var saved = await LoadAppointmentAsync(result.AppointmentId!.Value);
        Assert.AreEqual(member.UserId, saved.MemberId);
        Assert.AreEqual(trainer.UserId, saved.TrainerId);
        Assert.AreEqual(Future(1, 10), saved.DateTime);
        Assert.AreEqual(60, saved.DurationMinutes);
        Assert.AreEqual(Type, saved.SessionType);
        Assert.AreEqual(TrainerAppointmentStatus.Scheduled, saved.Status);

        var memberNotes = await NotificationsForAsync(db, member.UserId);
        Assert.IsTrue(memberNotes.Any(n => n.Subject == $"Appointment confirmed: {Type}"));
        var trainerNotes = await NotificationsForAsync(db, trainer.UserId);
        Assert.IsTrue(trainerNotes.Any(n => n.Subject == $"New appointment: {Type}"));
    }

    [TestMethod]
    [DataRow("Personal Training")]
    [DataRow("Fitness Assessment")]
    [DataRow("Nutrition Consultation")]
    [DataRow("Mobility & Recovery")]
    public async Task Book_AcceptsEverySessionType(string sessionType)
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 30, sessionType);

        Assert.AreEqual(BookingOutcome.Booked, result.Outcome);
    }

    [TestMethod]
    [DataRow(30)]
    [DataRow(45)]
    [DataRow(60)]
    public async Task Book_AcceptsEveryDuration(int minutes)
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 9), minutes, Type);

        Assert.AreEqual(BookingOutcome.Booked, result.Outcome);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("Yoga")]
    [DataRow("personal training")]
    public async Task Book_RejectsUnknownSessionType(string sessionType)
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60, sessionType);

        Assert.AreEqual(BookingOutcome.InvalidSessionType, result.Outcome);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(15)]
    [DataRow(90)]
    [DataRow(-30)]
    public async Task Book_RejectsUnsupportedDuration(int minutes)
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), minutes, Type);

        Assert.AreEqual(BookingOutcome.InvalidDuration, result.Outcome);
    }

    [TestMethod]
    public async Task Book_RejectsStartInThePast()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddMinutes(-5), 60, Type);

        Assert.AreEqual(BookingOutcome.InPast, result.Outcome);
    }

    [TestMethod]
    public async Task Book_ReportsUnknownMember()
    {
        await using var db = NewContext();
        var (trainer, _, _) = await SetupAsync(db);

        var result = await TrainerBookingService.BookAsync(db, 987654, trainer.UserId, Future(1, 10), 60, Type);

        Assert.AreEqual(BookingOutcome.NotAMember, result.Outcome);
    }

    [TestMethod]
    [DataRow(MemberMembershipStatus.Inactive)]
    [DataRow(MemberMembershipStatus.Holding)]
    public async Task Book_RejectsMemberWhoseMembershipIsNotActive(MemberMembershipStatus status)
    {
        await using var db = NewContext();
        var (trainer, _, _) = await SetupAsync(db);
        var member = await AddMemberAsync(db, status);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60, Type);

        Assert.AreEqual(BookingOutcome.MemberInactive, result.Outcome);
    }

    [TestMethod]
    public async Task Book_RequiresSignedWaiver_AndExplainsWhy()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        await AddRequiredWaiverAsync(db);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60, Type);

        Assert.AreEqual(BookingOutcome.WaiverRequired, result.Outcome);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Detail));
        Assert.IsNull(result.AppointmentId);
    }

    [TestMethod]
    public async Task Book_RejectsTimesOutsideOperatingHours()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        await SetFacilityHoursAsync(db, 6, 8);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60, Type);

        Assert.AreEqual(BookingOutcome.OutsideOperatingHours, result.Outcome);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Detail));
    }

    [TestMethod]
    public async Task Book_IgnoresOperatingHoursWhenEnforcementIsOff()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        await SetFacilityHoursAsync(db, 6, 8);
        await SetEnforceHoursAsync(db, false);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60, Type);

        Assert.AreEqual(BookingOutcome.Booked, result.Outcome);
    }

    [TestMethod]
    public async Task Book_RejectsInactiveTrainer()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db);
        var trainer = await AddTrainerAsync(db, status: StaffStatus.Inactive);
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 12));

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60, Type);

        Assert.AreEqual(BookingOutcome.TrainerUnavailable, result.Outcome);
    }

    [TestMethod]
    public async Task Book_RejectsTrainerOnLeave()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db);
        var trainer = await AddTrainerAsync(db, status: StaffStatus.OnLeave);
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 12));

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60, Type);

        Assert.AreEqual(BookingOutcome.TrainerUnavailable, result.Outcome);
    }

    [TestMethod]
    public async Task Book_RejectsStaffWhoAreNotTrainers_AndUnknownIds()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db);
        var instructor = await AddInstructorAsync(db);
        await AddAvailabilityAsync(db, instructor.UserId, Future(1, 9), Future(1, 12));

        var notTrainer = await TrainerBookingService.BookAsync(db, member.UserId, instructor.UserId, Future(1, 10), 60, Type);
        var unknown = await TrainerBookingService.BookAsync(db, member.UserId, 987654, Future(1, 10), 60, Type);

        Assert.AreEqual(BookingOutcome.TrainerUnavailable, notTrainer.Outcome);
        Assert.AreEqual(BookingOutcome.TrainerUnavailable, unknown.Outcome);
    }

    [TestMethod]
    public async Task Book_RejectsTimeWithNoAvailabilityWindow()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);

        var otherDay = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(2, 10), 60, Type);
        var beforeWindow = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 8), 60, Type);
        var afterWindow = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 12), 30, Type);

        Assert.AreEqual(BookingOutcome.OutsideAvailability, otherDay.Outcome);
        Assert.AreEqual(BookingOutcome.OutsideAvailability, beforeWindow.Outcome);
        Assert.AreEqual(BookingOutcome.OutsideAvailability, afterWindow.Outcome);
    }

    [TestMethod]
    public async Task Book_RejectsSessionThatRunsPastTheEndOfTheWindow()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 11, 30), 60, Type);

        Assert.AreEqual(BookingOutcome.ExceedsAvailability, result.Outcome);
    }

    [TestMethod]
    public async Task Book_AllowsSessionThatEndsExactlyAtTheEndOfTheWindow()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 11), 60, Type);

        Assert.AreEqual(BookingOutcome.Booked, result.Outcome);
    }

    [TestMethod]
    public async Task Book_RejectsSessionSpanningTwoAdjoiningWindows()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 12), Future(1, 14));

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 11, 30), 60, Type);

        Assert.AreEqual(BookingOutcome.ExceedsAvailability, result.Outcome);
    }

    [TestMethod]
    public async Task Book_RejectsWhenTrainerHasOverlappingAppointment()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var other = await AddMemberAsync(db);
        await AddAppointmentAsync(db, other.UserId, trainer.UserId, Future(1, 10), 60);

        var overlapping = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10, 30), 30, Type);
        var sameStart = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 30, Type);

        Assert.AreEqual(BookingOutcome.TrainerBusy, overlapping.Outcome);
        Assert.AreEqual(BookingOutcome.TrainerBusy, sameStart.Outcome);
    }

    [TestMethod]
    public async Task Book_AllowsBackToBackWithExistingAppointment()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var other = await AddMemberAsync(db);
        await AddAppointmentAsync(db, other.UserId, trainer.UserId, Future(1, 10), 60);

        var after = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 11), 30, Type);
        var before = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 9), 60, Type);

        Assert.AreEqual(BookingOutcome.Booked, after.Outcome);
        Assert.AreEqual(BookingOutcome.Booked, before.Outcome);
    }

    [TestMethod]
    public async Task Book_IgnoresCancelledAndCompletedAppointments()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var other = await AddMemberAsync(db);
        await AddAppointmentAsync(db, other.UserId, trainer.UserId, Future(1, 10), 60, TrainerAppointmentStatus.Cancelled);
        await AddAppointmentAsync(db, other.UserId, trainer.UserId, Future(1, 11), 60, TrainerAppointmentStatus.Completed);

        var first = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60, Type);
        var second = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 11), 60, Type);

        Assert.AreEqual(BookingOutcome.Booked, first.Outcome);
        Assert.AreEqual(BookingOutcome.MemberBusy == second.Outcome ? BookingOutcome.MemberBusy : BookingOutcome.Booked, second.Outcome);
        Assert.AreEqual(BookingOutcome.Booked, second.Outcome);
    }

    [TestMethod]
    public async Task Book_RejectsWhenTrainerIsTeachingAClass()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var program = await AddProgramAsync(db);
        await AddSessionAsync(db, program.ServiceId, trainer.UserId, Future(1, 10), hours: 1);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10, 30), 30, Type);

        Assert.AreEqual(BookingOutcome.TrainerBusy, result.Outcome);
    }

    [TestMethod]
    public async Task Book_RejectsWhenMemberAlreadyHasAnotherAppointment()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var otherTrainer = await AddTrainerAsync(db);
        await AddAppointmentAsync(db, member.UserId, otherTrainer.UserId, Future(1, 10), 60);

        var result = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10, 30), 30, Type);

        Assert.AreEqual(BookingOutcome.MemberBusy, result.Outcome);
    }

    [TestMethod]
    public async Task Book_SecondBookingForSameSlotIsRejected()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var other = await AddMemberAsync(db);

        var first = await TrainerBookingService.BookAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60, Type);
        var second = await TrainerBookingService.BookAsync(db, other.UserId, trainer.UserId, Future(1, 10), 60, Type);

        Assert.AreEqual(BookingOutcome.Booked, first.Outcome);
        Assert.AreEqual(BookingOutcome.TrainerBusy, second.Outcome);
    }

    // ---- open slots ---------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetOpenSlots_ListsHalfHourGridThatFitsTheDuration()
    {
        await using var db = NewContext();
        var (trainer, _, _) = await SetupAsync(db);

        var sixty = await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 60);
        var thirty = await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 30);
        var fortyFive = await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 45);

        CollectionAssert.AreEqual(new[] { Future(1, 9), Future(1, 9, 30), Future(1, 10), Future(1, 10, 30), Future(1, 11) }, sixty.ToArray());
        CollectionAssert.AreEqual(
            new[] { Future(1, 9), Future(1, 9, 30), Future(1, 10), Future(1, 10, 30), Future(1, 11), Future(1, 11, 30) },
            thirty.ToArray());
        CollectionAssert.AreEqual(new[] { Future(1, 9), Future(1, 9, 30), Future(1, 10), Future(1, 10, 30), Future(1, 11) }, fortyFive.ToArray());
    }

    [TestMethod]
    public async Task GetOpenSlots_EmptyWithoutWindows()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);

        var slots = await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 30);

        Assert.AreEqual(0, slots.Count);
    }

    [TestMethod]
    public async Task GetOpenSlots_EmptyWhenWindowIsShorterThanTheDuration()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 9, 30));

        Assert.AreEqual(0, (await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 60)).Count);
        Assert.AreEqual(1, (await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 30)).Count);
    }

    [TestMethod]
    public async Task GetOpenSlots_ExcludesScheduledAppointmentsAndClasses()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 9), 30);
        await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10), 30, TrainerAppointmentStatus.Cancelled);
        var program = await AddProgramAsync(db);
        await AddSessionAsync(db, program.ServiceId, trainer.UserId, Future(1, 11), hours: 1);

        var slots = await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 30);

        CollectionAssert.AreEqual(new[] { Future(1, 9, 30), Future(1, 10), Future(1, 10, 30) }, slots.ToArray());
    }

    [TestMethod]
    public async Task GetOpenSlots_SkipsSlotsThatAreAlreadyPast()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        await AddAvailabilityAsync(db, trainer.UserId, DateTime.Today, DateTime.Today.AddDays(1).AddHours(2));

        var slots = await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 30);

        Assert.IsTrue(slots.Count > 0);
        Assert.IsTrue(slots.All(s => s > DateTime.Now));
        Assert.IsTrue(slots.All(s => s.Minute % 30 == 0));
        Assert.IsTrue(slots.Contains(DateTime.Today.AddDays(1)));
    }

    [TestMethod]
    public async Task GetOpenSlots_IgnoresWindowsEntirelyInThePast()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        await AddAvailabilityAsync(db, trainer.UserId, Future(-1, 9), Future(-1, 12));

        var slots = await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 30);

        Assert.AreEqual(0, slots.Count);
    }

    [TestMethod]
    public async Task GetOpenSlots_RespectsTheDaysAheadHorizon()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 10));
        await AddAvailabilityAsync(db, trainer.UserId, Future(3, 9), Future(3, 10));

        var oneDay = await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 60, daysAhead: 1);
        var threeDays = await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 60, daysAhead: 3);
        var zeroDays = await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 60, daysAhead: 0);

        CollectionAssert.AreEqual(new[] { Future(1, 9) }, oneDay.ToArray());
        CollectionAssert.AreEqual(new[] { Future(1, 9), Future(3, 9) }, threeDays.ToArray());
        Assert.AreEqual(0, zeroDays.Count);
    }

    [TestMethod]
    public async Task GetOpenSlots_MergesOverlappingWindowsWithoutDuplicates()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 11));
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 10), Future(1, 12));

        var slots = await TrainerBookingService.GetOpenSlotsAsync(db, trainer.UserId, 60);

        CollectionAssert.AreEqual(
            new[] { Future(1, 9), Future(1, 9, 30), Future(1, 10), Future(1, 10, 30), Future(1, 11) },
            slots.ToArray());
    }

    [TestMethod]
    public async Task GetSlotLimits_MapsEachStartToTheLongestLengthThatFits()
    {
        await using var db = NewContext();
        var (trainer, _, _) = await SetupAsync(db);

        var limits = await TrainerBookingService.GetSlotLimitsAsync(db, trainer.UserId);

        Assert.AreEqual(6, limits.Count);
        Assert.AreEqual(60, limits[Future(1, 9)]);
        Assert.AreEqual(60, limits[Future(1, 10, 30)]);
        Assert.AreEqual(60, limits[Future(1, 11)]);
        Assert.AreEqual(30, limits[Future(1, 11, 30)]);
        CollectionAssert.AreEqual(limits.Keys.OrderBy(k => k).ToArray(), limits.Keys.ToArray());
    }

    [TestMethod]
    public async Task GetSlotLimits_EmptyWithoutAvailability()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);

        var limits = await TrainerBookingService.GetSlotLimitsAsync(db, trainer.UserId, 7);

        Assert.AreEqual(0, limits.Count);
    }

    // ---- cancel -------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Cancel_ByMemberCancelsAndNotifiesTrainer()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));

        var outcome = await TrainerBookingService.CancelAppointmentAsync(db, appointment.AppointmentId, member.UserId);

        Assert.AreEqual(AppointmentOutcome.Done, outcome);
        Assert.AreEqual(TrainerAppointmentStatus.Cancelled, (await LoadAppointmentAsync(appointment.AppointmentId)).Status);
        var trainerNotes = await NotificationsForAsync(db, trainer.UserId);
        Assert.IsTrue(trainerNotes.Any(n => n.Subject == $"Appointment cancelled: {Type}"));
    }

    [TestMethod]
    public async Task Cancel_ByTrainerNotifiesMemberOnly()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));

        var outcome = await TrainerBookingService.CancelAppointmentAsync(db, appointment.AppointmentId, trainer.UserId);

        Assert.AreEqual(AppointmentOutcome.Done, outcome);
        var memberNotes = await NotificationsForAsync(db, member.UserId);
        Assert.IsTrue(memberNotes.Any(n => n.Subject == $"Appointment cancelled: {Type}" && n.Body.Contains("by the center")));
        var trainerNotes = await NotificationsForAsync(db, trainer.UserId);
        Assert.AreEqual(0, trainerNotes.Count(n => n.Subject == $"Appointment cancelled: {Type}"));
    }

    [TestMethod]
    public async Task Cancel_ByManagerIsAllowed()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var manager = await AddManagerAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));

        var outcome = await TrainerBookingService.CancelAppointmentAsync(db, appointment.AppointmentId, manager.UserId);

        Assert.AreEqual(AppointmentOutcome.Done, outcome);
    }

    [TestMethod]
    public async Task Cancel_UnknownAppointmentIsNotFound()
    {
        await using var db = NewContext();

        var outcome = await TrainerBookingService.CancelAppointmentAsync(db, 987654, 1);

        Assert.AreEqual(AppointmentOutcome.NotFound, outcome);
    }

    [TestMethod]
    public async Task Cancel_ByStrangerIsNotAllowed()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var stranger = await AddMemberAsync(db);
        var otherTrainer = await AddTrainerAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));

        Assert.AreEqual(AppointmentOutcome.NotAllowed, await TrainerBookingService.CancelAppointmentAsync(db, appointment.AppointmentId, stranger.UserId));
        Assert.AreEqual(AppointmentOutcome.NotAllowed, await TrainerBookingService.CancelAppointmentAsync(db, appointment.AppointmentId, otherTrainer.UserId));
        Assert.AreEqual(TrainerAppointmentStatus.Scheduled, (await LoadAppointmentAsync(appointment.AppointmentId)).Status);
    }

    [TestMethod]
    [DataRow(TrainerAppointmentStatus.Cancelled)]
    [DataRow(TrainerAppointmentStatus.Completed)]
    public async Task Cancel_NonScheduledAppointmentIsRejected(TrainerAppointmentStatus status)
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10), status: status);

        var outcome = await TrainerBookingService.CancelAppointmentAsync(db, appointment.AppointmentId, member.UserId);

        Assert.AreEqual(AppointmentOutcome.NotScheduled, outcome);
    }

    [TestMethod]
    public async Task Cancel_AppointmentThatAlreadyStartedIsRejected()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(-1, 10));

        var outcome = await TrainerBookingService.CancelAppointmentAsync(db, appointment.AppointmentId, member.UserId);

        Assert.AreEqual(AppointmentOutcome.AlreadyStarted, outcome);
    }

    // ---- reschedule ---------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Reschedule_MovesAppointmentAndNotifiesBothSides()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60);

        var result = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, Future(1, 10, 30), 45);

        Assert.AreEqual(BookingOutcome.Booked, result.Outcome);
        Assert.AreEqual(appointment.AppointmentId, result.AppointmentId);
        var saved = await LoadAppointmentAsync(appointment.AppointmentId);
        Assert.AreEqual(Future(1, 10, 30), saved.DateTime);
        Assert.AreEqual(45, saved.DurationMinutes);
        var memberNotes = await NotificationsForAsync(db, member.UserId);
        Assert.IsTrue(memberNotes.Any(n => n.Subject == $"Appointment rescheduled: {Type}"));
        var trainerNotes = await NotificationsForAsync(db, trainer.UserId);
        Assert.IsTrue(trainerNotes.Any(n => n.Subject == $"Appointment rescheduled: {Type}"));
    }

    [TestMethod]
    public async Task Reschedule_TrainerAndManagerMayMoveIt()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var manager = await AddManagerAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10), 60);

        var byTrainer = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, trainer.UserId, Future(1, 9), 60);
        var byManager = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, manager.UserId, Future(1, 11), 60);

        Assert.AreEqual(BookingOutcome.Booked, byTrainer.Outcome);
        Assert.AreEqual(BookingOutcome.Booked, byManager.Outcome);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(50)]
    public async Task Reschedule_RejectsUnsupportedDuration(int minutes)
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));

        var result = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, Future(1, 11), minutes);

        Assert.AreEqual(BookingOutcome.InvalidDuration, result.Outcome);
    }

    [TestMethod]
    public async Task Reschedule_RejectsNewStartInThePast()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));

        var result = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, DateTime.Now.AddHours(-1), 60);

        Assert.AreEqual(BookingOutcome.InPast, result.Outcome);
    }

    [TestMethod]
    public async Task Reschedule_UnknownAppointmentIsNotRescheduable()
    {
        await using var db = NewContext();

        var result = await TrainerBookingService.RescheduleAsync(db, 987654, 1, Future(1, 10), 60);

        Assert.AreEqual(BookingOutcome.NotRescheduable, result.Outcome);
    }

    [TestMethod]
    [DataRow(TrainerAppointmentStatus.Cancelled)]
    [DataRow(TrainerAppointmentStatus.Completed)]
    public async Task Reschedule_NonScheduledAppointmentIsNotRescheduable(TrainerAppointmentStatus status)
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10), status: status);

        var result = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, Future(1, 11), 60);

        Assert.AreEqual(BookingOutcome.NotRescheduable, result.Outcome);
    }

    [TestMethod]
    public async Task Reschedule_StartedAppointmentIsNotRescheduable()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(-1, 10));

        var result = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, Future(1, 11), 60);

        Assert.AreEqual(BookingOutcome.NotRescheduable, result.Outcome);
    }

    [TestMethod]
    public async Task Reschedule_StrangerIsNotRescheduable()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var stranger = await AddMemberAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));

        var result = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, stranger.UserId, Future(1, 11), 60);

        Assert.AreEqual(BookingOutcome.NotRescheduable, result.Outcome);
    }

    [TestMethod]
    public async Task Reschedule_RequiresWaiver()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));
        await AddRequiredWaiverAsync(db);

        var result = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, Future(1, 11), 60);

        Assert.AreEqual(BookingOutcome.WaiverRequired, result.Outcome);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Detail));
    }

    [TestMethod]
    public async Task Reschedule_RejectsTimesOutsideOperatingHours()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));
        await SetFacilityHoursAsync(db, 6, 8);

        var result = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, Future(1, 11), 60);

        Assert.AreEqual(BookingOutcome.OutsideOperatingHours, result.Outcome);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Detail));
    }

    [TestMethod]
    public async Task Reschedule_RejectsTimesOutsideAvailability()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));

        var elsewhere = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, Future(2, 10), 60);
        var overrun = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, Future(1, 11, 30), 60);

        Assert.AreEqual(BookingOutcome.OutsideAvailability, elsewhere.Outcome);
        Assert.AreEqual(BookingOutcome.ExceedsAvailability, overrun.Outcome);
    }

    [TestMethod]
    public async Task Reschedule_RejectsWhenTrainerIsBusyWithAppointmentOrClass()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var other = await AddMemberAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 9), 30);
        await AddAppointmentAsync(db, other.UserId, trainer.UserId, Future(1, 10), 60);
        var program = await AddProgramAsync(db);
        await AddSessionAsync(db, program.ServiceId, trainer.UserId, Future(1, 11), hours: 1);

        var againstAppointment = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, Future(1, 10, 30), 30);
        var againstClass = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, Future(1, 11), 30);

        Assert.AreEqual(BookingOutcome.TrainerBusy, againstAppointment.Outcome);
        Assert.AreEqual(BookingOutcome.TrainerBusy, againstClass.Outcome);
    }

    [TestMethod]
    public async Task Reschedule_RejectsWhenMemberHasAnotherAppointment()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var otherTrainer = await AddTrainerAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 9), 30);
        await AddAppointmentAsync(db, member.UserId, otherTrainer.UserId, Future(1, 11), 60);

        var result = await TrainerBookingService.RescheduleAsync(db, appointment.AppointmentId, member.UserId, Future(1, 11), 30);

        Assert.AreEqual(BookingOutcome.MemberBusy, result.Outcome);
    }

    // ---- complete -----------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Complete_TrainerMarksStartedAppointmentCompleted()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(-1, 10));

        var outcome = await TrainerBookingService.CompleteAppointmentAsync(db, appointment.AppointmentId, trainer.UserId);

        Assert.AreEqual(AppointmentOutcome.Done, outcome);
        Assert.AreEqual(TrainerAppointmentStatus.Completed, (await LoadAppointmentAsync(appointment.AppointmentId)).Status);
    }

    [TestMethod]
    public async Task Complete_ManagerMayCompleteAnyAppointment()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var manager = await AddManagerAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(-1, 10));

        var outcome = await TrainerBookingService.CompleteAppointmentAsync(db, appointment.AppointmentId, manager.UserId);

        Assert.AreEqual(AppointmentOutcome.Done, outcome);
    }

    [TestMethod]
    public async Task Complete_UnknownAppointmentIsNotFound()
    {
        await using var db = NewContext();

        var outcome = await TrainerBookingService.CompleteAppointmentAsync(db, 987654, 1);

        Assert.AreEqual(AppointmentOutcome.NotFound, outcome);
    }

    [TestMethod]
    public async Task Complete_MemberOrOtherTrainerIsNotAllowed()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var otherTrainer = await AddTrainerAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(-1, 10));

        Assert.AreEqual(AppointmentOutcome.NotAllowed, await TrainerBookingService.CompleteAppointmentAsync(db, appointment.AppointmentId, member.UserId));
        Assert.AreEqual(AppointmentOutcome.NotAllowed, await TrainerBookingService.CompleteAppointmentAsync(db, appointment.AppointmentId, otherTrainer.UserId));
    }

    [TestMethod]
    [DataRow(TrainerAppointmentStatus.Cancelled)]
    [DataRow(TrainerAppointmentStatus.Completed)]
    public async Task Complete_NonScheduledAppointmentIsRejected(TrainerAppointmentStatus status)
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(-1, 10), status: status);

        var outcome = await TrainerBookingService.CompleteAppointmentAsync(db, appointment.AppointmentId, trainer.UserId);

        Assert.AreEqual(AppointmentOutcome.NotScheduled, outcome);
    }

    [TestMethod]
    public async Task Complete_FutureAppointmentHasNotStarted()
    {
        await using var db = NewContext();
        var (trainer, member, _) = await SetupAsync(db);
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));

        var outcome = await TrainerBookingService.CompleteAppointmentAsync(db, appointment.AppointmentId, trainer.UserId);

        Assert.AreEqual(AppointmentOutcome.NotStarted, outcome);
    }

    // ---- availability -------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task AddAvailability_TrainerSavesOwnWindow()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);

        var outcome = await TrainerBookingService.AddAvailabilityAsync(db, trainer.UserId, trainer.UserId, Future(1, 9), Future(1, 12));

        Assert.AreEqual(AvailabilityOutcome.Saved, outcome);
        await using var check = NewContext();
        var window = await check.TrainerAvailabilities.SingleAsync();
        Assert.AreEqual(trainer.UserId, window.TrainerId);
        Assert.AreEqual(Future(1, 9), window.StartTime);
        Assert.AreEqual(Future(1, 12), window.EndTime);
    }

    [TestMethod]
    public async Task AddAvailability_ManagerMaySaveForTrainer()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var manager = await AddManagerAsync(db);

        var outcome = await TrainerBookingService.AddAvailabilityAsync(db, manager.UserId, trainer.UserId, Future(1, 9), Future(1, 10));

        Assert.AreEqual(AvailabilityOutcome.Saved, outcome);
    }

    [TestMethod]
    public async Task AddAvailability_OtherTrainerOrNonTrainerIsNotAllowed()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var other = await AddTrainerAsync(db);
        var instructor = await AddInstructorAsync(db);

        Assert.AreEqual(AvailabilityOutcome.NotAllowed,
            await TrainerBookingService.AddAvailabilityAsync(db, other.UserId, trainer.UserId, Future(1, 9), Future(1, 10)));
        Assert.AreEqual(AvailabilityOutcome.NotAllowed,
            await TrainerBookingService.AddAvailabilityAsync(db, instructor.UserId, instructor.UserId, Future(1, 9), Future(1, 10)));
        Assert.AreEqual(0, await db.TrainerAvailabilities.CountAsync());
    }

    [TestMethod]
    public async Task AddAvailability_RejectsInvalidRanges()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);

        var equal = await TrainerBookingService.AddAvailabilityAsync(db, trainer.UserId, trainer.UserId, Future(1, 9), Future(1, 9));
        var reversed = await TrainerBookingService.AddAvailabilityAsync(db, trainer.UserId, trainer.UserId, Future(1, 10), Future(1, 9));
        var acrossDays = await TrainerBookingService.AddAvailabilityAsync(db, trainer.UserId, trainer.UserId, Future(1, 22), Future(2, 1));
        var tooLong = await TrainerBookingService.AddAvailabilityAsync(db, trainer.UserId, trainer.UserId, Future(1, 5), Future(1, 18));

        Assert.AreEqual(AvailabilityOutcome.InvalidRange, equal);
        Assert.AreEqual(AvailabilityOutcome.InvalidRange, reversed);
        Assert.AreEqual(AvailabilityOutcome.InvalidRange, acrossDays);
        Assert.AreEqual(AvailabilityOutcome.InvalidRange, tooLong);
    }

    [TestMethod]
    public async Task AddAvailability_AllowsExactlyTwelveHours()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);

        var outcome = await TrainerBookingService.AddAvailabilityAsync(db, trainer.UserId, trainer.UserId, Future(1, 6), Future(1, 18));

        Assert.AreEqual(AvailabilityOutcome.Saved, outcome);
    }

    [TestMethod]
    public async Task AddAvailability_RejectsWindowThatHasAlreadyEnded()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);

        var outcome = await TrainerBookingService.AddAvailabilityAsync(db, trainer.UserId, trainer.UserId, Future(-1, 9), Future(-1, 10));

        Assert.AreEqual(AvailabilityOutcome.InPast, outcome);
    }

    [TestMethod]
    public async Task AddAvailability_RejectsOverlapButAllowsAdjoiningWindows()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 11));

        var overlap = await TrainerBookingService.AddAvailabilityAsync(db, trainer.UserId, trainer.UserId, Future(1, 10), Future(1, 12));
        var inside = await TrainerBookingService.AddAvailabilityAsync(db, trainer.UserId, trainer.UserId, Future(1, 9, 30), Future(1, 10));
        var adjoining = await TrainerBookingService.AddAvailabilityAsync(db, trainer.UserId, trainer.UserId, Future(1, 11), Future(1, 12));

        Assert.AreEqual(AvailabilityOutcome.Overlaps, overlap);
        Assert.AreEqual(AvailabilityOutcome.Overlaps, inside);
        Assert.AreEqual(AvailabilityOutcome.Saved, adjoining);
    }

    [TestMethod]
    public async Task RemoveAvailability_TrainerRemovesOwnWindow()
    {
        await using var db = NewContext();
        var (trainer, _, window) = await SetupAsync(db);

        var outcome = await TrainerBookingService.RemoveAvailabilityAsync(db, trainer.UserId, window.AvailabilityId);

        Assert.AreEqual(AvailabilityOutcome.Saved, outcome);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.TrainerAvailabilities.CountAsync());
    }

    [TestMethod]
    public async Task RemoveAvailability_ManagerMayRemove()
    {
        await using var db = NewContext();
        var (_, _, window) = await SetupAsync(db);
        var manager = await AddManagerAsync(db);

        var outcome = await TrainerBookingService.RemoveAvailabilityAsync(db, manager.UserId, window.AvailabilityId);

        Assert.AreEqual(AvailabilityOutcome.Saved, outcome);
    }

    [TestMethod]
    public async Task RemoveAvailability_UnknownWindowIsNotFound()
    {
        await using var db = NewContext();

        var outcome = await TrainerBookingService.RemoveAvailabilityAsync(db, 1, 987654);

        Assert.AreEqual(AvailabilityOutcome.NotFound, outcome);
    }

    [TestMethod]
    public async Task RemoveAvailability_OtherTrainerIsNotAllowed()
    {
        await using var db = NewContext();
        var (_, _, window) = await SetupAsync(db);
        var other = await AddTrainerAsync(db);

        var outcome = await TrainerBookingService.RemoveAvailabilityAsync(db, other.UserId, window.AvailabilityId);

        Assert.AreEqual(AvailabilityOutcome.NotAllowed, outcome);
        Assert.AreEqual(1, await db.TrainerAvailabilities.CountAsync());
    }

    [TestMethod]
    public async Task RemoveAvailability_BlockedByScheduledAppointmentInsideWindow()
    {
        await using var db = NewContext();
        var (trainer, member, window) = await SetupAsync(db);
        await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10));

        var outcome = await TrainerBookingService.RemoveAvailabilityAsync(db, trainer.UserId, window.AvailabilityId);

        Assert.AreEqual(AvailabilityOutcome.HasAppointments, outcome);
    }

    [TestMethod]
    public async Task RemoveAvailability_IgnoresCancelledAppointments()
    {
        await using var db = NewContext();
        var (trainer, member, window) = await SetupAsync(db);
        await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 10), status: TrainerAppointmentStatus.Cancelled);

        var outcome = await TrainerBookingService.RemoveAvailabilityAsync(db, trainer.UserId, window.AvailabilityId);

        Assert.AreEqual(AvailabilityOutcome.Saved, outcome);
    }

    // ---- trainer info -------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task UpdateTrainerInfo_TrimsAndSavesValues()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);

        var ok = await TrainerBookingService.UpdateTrainerInfoAsync(db, trainer.UserId, trainer.UserId, "  Loves lifting  ", " Strength, Mobility ", "  NASM-CPT ");

        Assert.IsTrue(ok);
        await using var check = NewContext();
        var saved = await check.Staff.AsNoTracking().SingleAsync(s => s.UserId == trainer.UserId);
        Assert.AreEqual("Loves lifting", saved.Bio);
        Assert.AreEqual("Strength, Mobility", saved.Specialties);
        Assert.AreEqual("NASM-CPT", saved.Certification);
    }

    [TestMethod]
    public async Task UpdateTrainerInfo_BlankValuesBecomeNull()
    {
        await using var db = NewContext();
        var trainer = await AddStaffAsync(db, "Personal Trainer", certification: "Old cert");

        var ok = await TrainerBookingService.UpdateTrainerInfoAsync(db, trainer.UserId, trainer.UserId, "   ", null);

        Assert.IsTrue(ok);
        await using var check = NewContext();
        var saved = await check.Staff.AsNoTracking().SingleAsync(s => s.UserId == trainer.UserId);
        Assert.IsNull(saved.Bio);
        Assert.IsNull(saved.Specialties);
        Assert.IsNull(saved.Certification);
    }

    [TestMethod]
    public async Task UpdateTrainerInfo_ManagerMayEditButOthersMayNot()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var manager = await AddManagerAsync(db);
        var other = await AddTrainerAsync(db);

        Assert.IsTrue(await TrainerBookingService.UpdateTrainerInfoAsync(db, manager.UserId, trainer.UserId, "Bio by manager", null));
        Assert.IsFalse(await TrainerBookingService.UpdateTrainerInfoAsync(db, other.UserId, trainer.UserId, "Hijacked", null));

        await using var check = NewContext();
        var saved = await check.Staff.AsNoTracking().SingleAsync(s => s.UserId == trainer.UserId);
        Assert.AreEqual("Bio by manager", saved.Bio);
    }

    [TestMethod]
    public async Task UpdateTrainerInfo_FalseForNonTrainerTarget()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var instructor = await AddInstructorAsync(db);

        var ok = await TrainerBookingService.UpdateTrainerInfoAsync(db, manager.UserId, instructor.UserId, "Bio", "Spec");

        Assert.IsFalse(ok);
    }
}
