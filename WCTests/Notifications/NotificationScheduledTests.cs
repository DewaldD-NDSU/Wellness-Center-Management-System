using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;
using WCTests.Infrastructure;

namespace WCTests.Notifications;

// Reminders and renewal notices the background worker creates, each exactly once.
[TestClass]
public sealed class NotificationScheduledTests : DbTestBase
{
    private async Task<int> GenerateAsync()
    {
        await using var db = NewContext();
        return await NotificationEvents.GenerateScheduledAsync(db);
    }

    private async Task<List<Notification>> AllNotificationsAsync()
    {
        await using var db = NewContext();
        return await db.Notifications.AsNoTracking().Include(n => n.Deliveries).OrderBy(n => n.NotificationId).ToListAsync();
    }

    private async Task<(Member Member, ProgramSession Session, Reservation Reservation)> SeedReservationAsync(
        DateTime start, ReservationStatus status = ReservationStatus.Confirmed, bool cancelledSession = false)
    {
        await using var db = NewContext();
        var member = await NotificationsTestData.AddMemberAsync(db);
        var (_, session, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId, serviceName: "Yoga", status: status, start: start, cancelledSession: cancelledSession);
        return (member, session, reservation);
    }

    [TestMethod]
    public void Settings_DefaultToADayOfLeadTimeAndThreeDaysOfRenewalNotice()
    {
        Assert.AreEqual(24, NotificationEvents.ReminderLeadHours);
        Assert.AreEqual(3, NotificationEvents.RenewalNoticeDays);
    }

    [TestMethod]
    public async Task Generate_WhenNothingIsDue_CreatesNothing()
    {
        Assert.AreEqual(0, await GenerateAsync());
        Assert.AreEqual(0, (await AllNotificationsAsync()).Count);
    }

    // ---- Session reminders ---------------------------------------------------------------------------------

    [TestMethod]
    public async Task Generate_RemindsConfirmedMembersOfSessionsStartingSoonExactlyOnce()
    {
        var (member, session, reservation) = await SeedReservationAsync(DateTime.Now.AddHours(5));

        var first = await GenerateAsync();
        var second = await GenerateAsync();

        Assert.AreEqual(1, first);
        Assert.AreEqual(0, second);
        var note = (await AllNotificationsAsync()).Single();
        Assert.AreEqual(member.UserId, note.UserId);
        Assert.AreEqual(NotificationCategory.Reminder, note.Category);
        Assert.AreEqual($"reminder:res:{reservation.ReservationId}", note.DedupeKey);
        Assert.AreEqual($"Reminder: Yoga {session.StartTime:ddd h:mm tt}", note.Subject);
        Assert.AreEqual($"Yoga starts on {NotificationsTestData.When(session.StartTime)} in Studio A.", note.Body);
        Assert.AreEqual("/my-reservations", note.LinkUrl);
    }

    [TestMethod]
    public async Task Generate_SkipsWaitlistedPastCancelledAndFarOffSessions()
    {
        await SeedReservationAsync(DateTime.Now.AddHours(5), ReservationStatus.Waitlisted);
        await SeedReservationAsync(DateTime.Now.AddHours(-1));
        await SeedReservationAsync(DateTime.Now.AddHours(30));
        await SeedReservationAsync(DateTime.Now.AddHours(5), cancelledSession: true);

        Assert.AreEqual(0, await GenerateAsync());
    }

    [TestMethod]
    public async Task Generate_FollowsTheConfiguredLeadTime()
    {
        await SeedReservationAsync(DateTime.Now.AddHours(5));
        await using (var db = NewContext())
        {
            await NotificationsTestData.SetSettingAsync(db, SettingCatalog.ReminderLeadHours, 2);
        }

        Assert.AreEqual(2, NotificationEvents.ReminderLeadHours);
        Assert.AreEqual(0, await GenerateAsync());

        await using (var db = NewContext())
        {
            await db.FacilitySettings.Where(s => s.Key == SettingCatalog.ReminderLeadHours).ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, "6"));
            await FacilityRules.ReloadAsync(db);
        }

        Assert.AreEqual(1, await GenerateAsync());
    }

    [TestMethod]
    public async Task Generate_SendsAReminderAgainForAnotherReservation()
    {
        await SeedReservationAsync(DateTime.Now.AddHours(3));
        await SeedReservationAsync(DateTime.Now.AddHours(4));

        Assert.AreEqual(2, await GenerateAsync());
        Assert.AreEqual(2, (await AllNotificationsAsync()).Count);
    }

    [TestMethod]
    public async Task Generate_DoesNotRepeatAReminderThatWasAlreadyCreated()
    {
        var (member, _, reservation) = await SeedReservationAsync(DateTime.Now.AddHours(5));
        await using (var db = NewContext())
        {
            await NotificationsTestData.AddNotificationAsync(db, member.UserId, dedupeKey: $"reminder:res:{reservation.ReservationId}");
        }

        Assert.AreEqual(0, await GenerateAsync());
        Assert.AreEqual(1, (await AllNotificationsAsync()).Count);
    }

    // ---- Appointment reminders -----------------------------------------------------------------------------

    private async Task<TrainerAppointment> SeedAppointmentAsync(DateTime when, TrainerAppointmentStatus status = TrainerAppointmentStatus.Scheduled)
    {
        await using var db = NewContext();
        var member = await NotificationsTestData.AddMemberAsync(db);
        var trainer = await BillingTestData.AddStaffAsync(db, "Personal Trainer", name: "Tara Trainer");
        var appointment = new TrainerAppointment
        {
            MemberId = member.UserId, TrainerId = trainer.UserId, DateTime = when, DurationMinutes = 45, SessionType = "Strength", Status = status
        };
        db.TrainerAppointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment;
    }

    [TestMethod]
    public async Task Generate_RemindsMembersOfUpcomingAppointmentsExactlyOnce()
    {
        var appointment = await SeedAppointmentAsync(DateTime.Now.AddHours(6));

        var first = await GenerateAsync();
        var second = await GenerateAsync();

        Assert.AreEqual(1, first);
        Assert.AreEqual(0, second);
        var note = (await AllNotificationsAsync()).Single();
        Assert.AreEqual(appointment.MemberId, note.UserId);
        Assert.AreEqual($"reminder:appt:{appointment.AppointmentId}", note.DedupeKey);
        Assert.AreEqual($"Reminder: Strength {appointment.DateTime:ddd h:mm tt}", note.Subject);
        Assert.AreEqual($"Your Strength with Tara Trainer is on {NotificationsTestData.When(appointment.DateTime)}.", note.Body);
        Assert.AreEqual("/my-appointments", note.LinkUrl);
    }

    [TestMethod]
    public async Task Generate_SkipsCancelledCompletedPastAndFarOffAppointments()
    {
        await SeedAppointmentAsync(DateTime.Now.AddHours(6), TrainerAppointmentStatus.Cancelled);
        await SeedAppointmentAsync(DateTime.Now.AddHours(6), TrainerAppointmentStatus.Completed);
        await SeedAppointmentAsync(DateTime.Now.AddHours(-2));
        await SeedAppointmentAsync(DateTime.Now.AddDays(3));

        Assert.AreEqual(0, await GenerateAsync());
    }

    // ---- Renewal notices -----------------------------------------------------------------------------------

    private async Task<(Member Member, MembershipPlan Plan, BillingSchedule Schedule)> SeedScheduleAsync(
        DateTime nextBilling, BillingScheduleStatus status = BillingScheduleStatus.Active,
        MemberMembershipStatus memberStatus = MemberMembershipStatus.Active, string token = "tok_visa_4242_ok")
    {
        await using var db = NewContext();
        var plan = await BillingTestData.AddPlanAsync(db, "Gold", 50m);
        var member = await NotificationsTestData.AddMemberAsync(db, status: memberStatus);
        var schedule = await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, 50m, status: status, nextBillingDate: nextBilling, token: token);
        return (member, plan, schedule);
    }

    [TestMethod]
    public async Task Generate_SendsARenewalNoticeWithTheCardDetailsExactlyOnce()
    {
        var date = DateTime.Today.AddDays(2);
        var (member, _, schedule) = await SeedScheduleAsync(date);

        var first = await GenerateAsync();
        var second = await GenerateAsync();

        Assert.AreEqual(1, first);
        Assert.AreEqual(0, second);
        var note = (await AllNotificationsAsync()).Single();
        Assert.AreEqual(member.UserId, note.UserId);
        Assert.AreEqual(NotificationCategory.Billing, note.Category);
        Assert.AreEqual($"renewal:{schedule.ScheduleId}:{date:yyyyMMdd}", note.DedupeKey);
        Assert.AreEqual($"Membership renewal on {date:MMM d}", note.Subject);
        Assert.AreEqual($"Your Gold membership renews on {date:dddd, MMM d}. {50m:C} will be charged to your Visa card ending 4242.", note.Body);
        Assert.AreEqual("/billing", note.LinkUrl);
    }

    [TestMethod]
    public async Task Generate_RenewalNoticeWithoutACard_LeavesOutTheCardText()
    {
        var date = DateTime.Today.AddDays(1);
        var (_, _, schedule) = await SeedScheduleAsync(date);
        await using (var db = NewContext())
        {
            await db.BillingSchedules.Where(s => s.ScheduleId == schedule.ScheduleId).ExecuteUpdateAsync(s => s.SetProperty(x => x.CardLast4, ""));
        }

        await GenerateAsync();

        Assert.AreEqual($"Your Gold membership renews on {date:dddd, MMM d}. {50m:C} will be charged.", (await AllNotificationsAsync()).Single().Body);
    }

    [TestMethod]
    public async Task Generate_RenewalNoticesCoverTodayThroughTheNoticeWindow()
    {
        await SeedScheduleAsync(DateTime.Today);
        await SeedScheduleAsync(DateTime.Today.AddDays(3));

        Assert.AreEqual(2, await GenerateAsync());
    }

    [TestMethod]
    public async Task Generate_SkipsRenewalsOutsideTheWindowOrForInactiveSchedulesAndMembers()
    {
        await SeedScheduleAsync(DateTime.Today.AddDays(-1));
        await SeedScheduleAsync(DateTime.Today.AddDays(4));
        await SeedScheduleAsync(DateTime.Today.AddDays(2), BillingScheduleStatus.Paused);
        await SeedScheduleAsync(DateTime.Today.AddDays(2), BillingScheduleStatus.PastDue);
        await SeedScheduleAsync(DateTime.Today.AddDays(2), memberStatus: MemberMembershipStatus.Inactive);

        Assert.AreEqual(0, await GenerateAsync());
    }

    [TestMethod]
    public async Task Generate_FollowsTheConfiguredRenewalNoticeDays()
    {
        await SeedScheduleAsync(DateTime.Today.AddDays(2));
        await using (var db = NewContext())
        {
            await NotificationsTestData.SetSettingAsync(db, SettingCatalog.RenewalNoticeDays, 1);
        }

        Assert.AreEqual(1, NotificationEvents.RenewalNoticeDays);
        Assert.AreEqual(0, await GenerateAsync());

        await using (var db = NewContext())
        {
            await db.FacilitySettings.Where(s => s.Key == SettingCatalog.RenewalNoticeDays).ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, "2"));
            await FacilityRules.ReloadAsync(db);
        }

        Assert.AreEqual(1, await GenerateAsync());
    }

    [TestMethod]
    public async Task Generate_CountsEveryKindOfNoticeTogether()
    {
        await SeedReservationAsync(DateTime.Now.AddHours(5));
        await SeedAppointmentAsync(DateTime.Now.AddHours(6));
        await SeedScheduleAsync(DateTime.Today.AddDays(2));

        Assert.AreEqual(3, await GenerateAsync());
        Assert.AreEqual(3, (await AllNotificationsAsync()).Count);
    }
}
