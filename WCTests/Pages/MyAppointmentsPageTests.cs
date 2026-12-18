using Bunit;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using WCTests.Infrastructure;
using static WCTests.Scheduling.SchedulingTestData;
using MyAppointmentsPage = Wellness_Center_Management_System.Components.Pages.CustomerPages.MyAppointments;

namespace WCTests.Pages;

[TestClass]
public sealed class MyAppointmentsPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<MyAppointmentsPage> Open(User? user)
    {
        if (user is null)
        {
            SignOut();
        }
        else
        {
            SignIn(user);
        }

        var cut = Ctx.Render<MyAppointmentsPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading your appointments"), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<MyAppointmentsPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<MyAppointmentsPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void PickSlot(IRenderedComponent<MyAppointmentsPage> cut, DateTime slot) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find("#reschedule-panel select").Change(slot.ToString("o")))
            .GetAwaiter().GetResult(), Patience);

    // A member with a one-hour appointment tomorrow at 09:00 inside a 09:00-12:00 availability window.
    private async Task<(Member Member, Staff Trainer, TrainerAppointment Appointment)> BookedAsync(int minutes = 60)
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db, "Tara Trainer");
        var member = await AddMemberAsync(db, name: "Mia Member");
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 12));
        var appointment = await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 9), minutes);
        return (member, trainer, appointment);
    }

    private async Task<TrainerAppointment> ReloadAsync(int id)
    {
        await using var db = NewContext();
        return await db.TrainerAppointments.AsNoTracking().SingleAsync(a => a.AppointmentId == id);
    }

    private async Task StartRescheduleAsync(IRenderedComponent<MyAppointmentsPage> cut, DateTime slot)
    {
        Press(cut, "Reschedule");
        WaitFor(cut, "Pick a new time");
        PickSlot(cut, slot);
        await Task.CompletedTask;
    }

    [TestMethod]
    public void SignedOut_ShowsNoAppointments()
    {
        var cut = Open(null);

        StringAssert.Contains(cut.Markup, "You have no upcoming appointments.");
        Assert.IsFalse(cut.Markup.Contains("Past &amp; Cancelled"));
    }

    [TestMethod]
    public async Task MemberWithoutAppointments_SeesTheEmptyMessage()
    {
        await using var db = NewContext();
        var member = await AddMemberAsync(db);

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "You have no upcoming appointments.");
    }

    [TestMethod]
    public async Task Upcoming_ShowsDetailsAndActions_AndOnlyTheMembersOwn()
    {
        var (member, trainer, _) = await BookedAsync();
        await using (var db = NewContext())
        {
            var other = await AddMemberAsync(db, name: "Other Person");
            await AddAppointmentAsync(db, other.UserId, trainer.UserId, Future(2, 9), sessionType: "Fitness Assessment");
        }

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Personal Training");
        StringAssert.Contains(cut.Markup, "Tara Trainer");
        StringAssert.Contains(cut.Markup, "(60 min)");
        StringAssert.Contains(cut.Markup, "Scheduled");
        Assert.IsFalse(cut.Markup.Contains("Fitness Assessment"));
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Reschedule"));
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Cancel Appointment"));
    }

    [TestMethod]
    public async Task PastAndCancelled_AreListedSeparately_WithoutActions()
    {
        var (member, trainer, _) = await BookedAsync();
        await using (var db = NewContext())
        {
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddDays(-3), 60);
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(3, 9), 30, TrainerAppointmentStatus.Cancelled);
            await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddDays(-6), 45, TrainerAppointmentStatus.Completed);
        }

        var cut = Open(member);

        StringAssert.Contains(cut.Markup, "Past &amp; Cancelled");
        StringAssert.Contains(cut.Markup, "Past");
        StringAssert.Contains(cut.Markup, "Cancelled");
        StringAssert.Contains(cut.Markup, "Completed");
        Assert.AreEqual(1, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Reschedule"));
    }

    [TestMethod]
    public async Task AnAppointmentThatHasStartedButNotEnded_HasNoActions()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var member = await AddMemberAsync(db);
        await AddAppointmentAsync(db, member.UserId, trainer.UserId, DateTime.Now.AddMinutes(-10), 60);

        var cut = Open(member);

        Assert.AreEqual(0, cut.FindAll("button").Count);
        Assert.IsFalse(cut.Markup.Contains("You have no upcoming appointments."));
    }

    [TestMethod]
    public async Task Cancel_KeepIt_ClosesTheConfirmation()
    {
        var (member, _, appointment) = await BookedAsync();
        var cut = Open(member);

        Press(cut, "Cancel Appointment");
        StringAssert.Contains(cut.Markup, "Cancel this appointment?");
        Press(cut, "Keep it");

        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains("Cancel this appointment?")));
        Assert.AreEqual(TrainerAppointmentStatus.Scheduled, (await ReloadAsync(appointment.AppointmentId)).Status);
    }

    [TestMethod]
    public async Task Cancel_Confirmed_CancelsTheAppointment()
    {
        var (member, _, appointment) = await BookedAsync();
        var cut = Open(member);

        Press(cut, "Cancel Appointment");
        Press(cut, "Yes, cancel");

        WaitFor(cut, "was cancelled.");
        StringAssert.Contains(cut.Markup, "alert-success");
        StringAssert.Contains(cut.Markup, "Past &amp; Cancelled");
        Assert.AreEqual(TrainerAppointmentStatus.Cancelled, (await ReloadAsync(appointment.AppointmentId)).Status);
    }

    [TestMethod]
    public async Task Cancel_WhenAlreadyCancelledElsewhere_SaysSo()
    {
        var (member, _, appointment) = await BookedAsync();
        var cut = Open(member);
        Press(cut, "Cancel Appointment");
        await using (var db = NewContext())
        {
            var row = await db.TrainerAppointments.SingleAsync(a => a.AppointmentId == appointment.AppointmentId);
            row.Status = TrainerAppointmentStatus.Cancelled;
            await db.SaveChangesAsync();
        }

        Press(cut, "Yes, cancel");

        WaitFor(cut, "was already cancelled or completed.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task Cancel_WhenTheAppointmentAlreadyStarted_SaysSo()
    {
        var (member, _, appointment) = await BookedAsync();
        var cut = Open(member);
        Press(cut, "Cancel Appointment");
        await using (var db = NewContext())
        {
            var row = await db.TrainerAppointments.SingleAsync(a => a.AppointmentId == appointment.AppointmentId);
            row.DateTime = DateTime.Now.AddMinutes(-5);
            await db.SaveChangesAsync();
        }

        Press(cut, "Yes, cancel");

        WaitFor(cut, "has already started");
    }

    [TestMethod]
    public async Task Cancel_WhenTheAppointmentBelongsToSomeoneElse_IsRefused()
    {
        var (member, _, appointment) = await BookedAsync();
        var cut = Open(member);
        Press(cut, "Cancel Appointment");
        await using (var db = NewContext())
        {
            var other = await AddMemberAsync(db, name: "Someone Else");
            var row = await db.TrainerAppointments.SingleAsync(a => a.AppointmentId == appointment.AppointmentId);
            row.MemberId = other.UserId;
            await db.SaveChangesAsync();
        }

        Press(cut, "Yes, cancel");

        WaitFor(cut, "You can only cancel your own appointments.");
    }

    [TestMethod]
    public async Task Cancel_WhenTheAppointmentWasDeleted_SaysItCouldNotBeFound()
    {
        var (member, _, appointment) = await BookedAsync();
        var cut = Open(member);
        Press(cut, "Cancel Appointment");
        await using (var db = NewContext())
        {
            db.TrainerAppointments.Remove(await db.TrainerAppointments.SingleAsync(a => a.AppointmentId == appointment.AppointmentId));
            await db.SaveChangesAsync();
        }

        Press(cut, "Yes, cancel");

        WaitFor(cut, "That appointment could not be found.");
    }

    [TestMethod]
    public async Task Reschedule_NeverMind_ClosesThePanel()
    {
        var (member, _, appointment) = await BookedAsync();
        var cut = Open(member);

        Press(cut, "Reschedule");
        WaitFor(cut, "Pick a new time");
        Assert.IsTrue(cut.Find("button.btn-primary").HasAttribute("disabled"));
        Press(cut, "Never mind");

        cut.WaitForAssertion(() => Assert.AreEqual(0, cut.FindAll("#reschedule-panel").Count));
        Assert.AreEqual(Future(1, 9), (await ReloadAsync(appointment.AppointmentId)).DateTime);
    }

    [TestMethod]
    public async Task Reschedule_WithNoOtherOpenTimes_SaysSo()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db, "Booked Solid");
        var member = await AddMemberAsync(db);
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 10));
        await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(1, 9), 60);
        var cut = Open(member);

        Press(cut, "Reschedule");

        WaitFor(cut, "Booked Solid has no other open times in the next two weeks.");
        Assert.AreEqual(0, cut.FindAll("#reschedule-panel select").Count);
    }

    [TestMethod]
    public async Task Reschedule_MovesTheAppointment()
    {
        var (member, _, appointment) = await BookedAsync();
        var cut = Open(member);

        await StartRescheduleAsync(cut, Future(1, 10, 30));
        Press(cut, "Move appointment");

        WaitFor(cut, "is now");
        StringAssert.Contains(cut.Markup, "alert-success");
        Assert.AreEqual(Future(1, 10, 30), (await ReloadAsync(appointment.AppointmentId)).DateTime);
    }

    [TestMethod]
    public async Task Reschedule_WhenTheTrainerGotBooked_IsRefused()
    {
        var (member, trainer, appointment) = await BookedAsync();
        var cut = Open(member);
        await StartRescheduleAsync(cut, Future(1, 10, 30));
        await using (var db = NewContext())
        {
            var other = await AddMemberAsync(db, name: "Fast Booker");
            await AddAppointmentAsync(db, other.UserId, trainer.UserId, Future(1, 10, 30), 60);
        }

        Press(cut, "Move appointment");

        WaitFor(cut, "The trainer was just booked for that time.");
        StringAssert.Contains(cut.Markup, "alert-danger");
        Assert.AreEqual(Future(1, 9), (await ReloadAsync(appointment.AppointmentId)).DateTime);
    }

    [TestMethod]
    public async Task Reschedule_WhenTheMemberHasAnotherAppointment_IsRefused()
    {
        var (member, _, _) = await BookedAsync();
        var cut = Open(member);
        await StartRescheduleAsync(cut, Future(1, 10, 30));
        await using (var db = NewContext())
        {
            var otherTrainer = await AddTrainerAsync(db, "Second Trainer");
            await AddAppointmentAsync(db, member.UserId, otherTrainer.UserId, Future(1, 10, 30), 60);
        }

        Press(cut, "Move appointment");

        WaitFor(cut, "You already have an appointment at that time.");
    }

    [TestMethod]
    public async Task Reschedule_WhenTheAvailabilityWasRemoved_IsRefused()
    {
        var (member, trainer, _) = await BookedAsync();
        var cut = Open(member);
        await StartRescheduleAsync(cut, Future(1, 10, 30));
        await using (var db = NewContext())
        {
            db.TrainerAvailabilities.RemoveRange(db.TrainerAvailabilities.Where(a => a.TrainerId == trainer.UserId));
            await db.SaveChangesAsync();
        }

        Press(cut, "Move appointment");

        WaitFor(cut, "The trainer is no longer available at that time.");
    }

    [TestMethod]
    public async Task Reschedule_WhenTheWindowWasShortened_SaysItRunsPastTheEnd()
    {
        var (member, trainer, _) = await BookedAsync();
        var cut = Open(member);
        await StartRescheduleAsync(cut, Future(1, 10, 30));
        await using (var db = NewContext())
        {
            var window = await db.TrainerAvailabilities.SingleAsync(a => a.TrainerId == trainer.UserId);
            window.EndTime = Future(1, 11);
            await db.SaveChangesAsync();
        }

        Press(cut, "Move appointment");

        WaitFor(cut, "run past the end of the trainer's availability");
    }

    [TestMethod]
    public async Task Reschedule_WhenAWaiverIsNowRequired_ExplainsWhy()
    {
        var (member, _, _) = await BookedAsync();
        var cut = Open(member);
        await StartRescheduleAsync(cut, Future(1, 10, 30));
        await using (var db = NewContext())
        {
            await AddRequiredWaiverAsync(db);
        }

        Press(cut, "Move appointment");

        WaitFor(cut, "A required waiver needs attention first:");
    }

    [TestMethod]
    public async Task Reschedule_WhenTheCenterIsClosedAtThatTime_ExplainsWhy()
    {
        var (member, _, _) = await BookedAsync();
        var cut = Open(member);
        await StartRescheduleAsync(cut, Future(1, 10, 30));
        await using (var db = NewContext())
        {
            await SetFacilityHoursAsync(db, 6, 9);
            await SetEnforceHoursAsync(db, true);
        }

        Press(cut, "Move appointment");

        WaitFor(cut, "The Wellness Center is closed then:");
    }

    [TestMethod]
    public async Task Reschedule_WhenTheAppointmentWasCancelledElsewhere_SaysItCannotBeMoved()
    {
        var (member, _, appointment) = await BookedAsync();
        var cut = Open(member);
        await StartRescheduleAsync(cut, Future(1, 10, 30));
        await using (var db = NewContext())
        {
            var row = await db.TrainerAppointments.SingleAsync(a => a.AppointmentId == appointment.AppointmentId);
            row.Status = TrainerAppointmentStatus.Cancelled;
            await db.SaveChangesAsync();
        }

        Press(cut, "Move appointment");

        WaitFor(cut, "This appointment can no longer be rescheduled.");
    }

    [TestMethod]
    public async Task Reschedule_OfAnOddLengthAppointment_FallsBackToAGenericMessage()
    {
        var (member, _, appointment) = await BookedAsync(minutes: 50);
        var cut = Open(member);
        await StartRescheduleAsync(cut, Future(1, 10, 30));

        Press(cut, "Move appointment");

        WaitFor(cut, "That appointment could not be rescheduled.");
        Assert.AreEqual(Future(1, 9), (await ReloadAsync(appointment.AppointmentId)).DateTime);
    }

    [TestMethod]
    public async Task Reschedule_WhenTheSelectedTimeHasPassed_SaysSo()
    {
        var (member, _, _) = await BookedAsync();
        var cut = Open(member);
        Press(cut, "Reschedule");
        WaitFor(cut, "Pick a new time");
        // The option list only offers future times, so a stale value is forced in directly.
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find("#reschedule-panel select").Change(DateTime.Now.AddHours(-1).ToString("o")))
            .GetAwaiter().GetResult(), Patience);

        Press(cut, "Move appointment");

        WaitFor(cut, "That time has already passed. Please pick another.");
    }
}
