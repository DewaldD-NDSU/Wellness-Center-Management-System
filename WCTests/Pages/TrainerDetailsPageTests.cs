using Bunit;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using WCTests.Infrastructure;
using static WCTests.Scheduling.SchedulingTestData;
using TrainerDetailsPage = Wellness_Center_Management_System.Components.Pages.TrainerDetails;

namespace WCTests.Pages;

[TestClass]
public sealed class TrainerDetailsPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<TrainerDetailsPage> Open(User? user, int trainerId)
    {
        if (user is null)
        {
            SignOut();
        }
        else
        {
            SignIn(user);
        }

        var cut = Ctx.Render<TrainerDetailsPage>(p => p.Add(x => x.TrainerId, trainerId));
        cut.WaitForState(() => !cut.Markup.Contains("Loading trainer"), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<TrainerDetailsPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<TrainerDetailsPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void PickSlot(IRenderedComponent<TrainerDetailsPage> cut, DateTime slot)
    {
        var label = slot.ToString("h:mm tt");
        var day = slot.ToString("dddd, MMMM d");
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("div.mb-2")
            .First(d => d.TextContent.Contains(day))
            .QuerySelectorAll("button")
            .First(b => b.TextContent.Trim().StartsWith(label)).Click()).GetAwaiter().GetResult(), Patience);
    }

    private static string Summary(IRenderedComponent<TrainerDetailsPage> cut) =>
        string.Join(' ', cut.Find("div.alert-secondary p").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // A trainer with one three-hour window tomorrow morning and a member who can book it.
    private async Task<(Staff Trainer, Member Member)> BookableAsync(int windowHours = 2)
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db, "Tara Trainer");
        var member = await AddMemberAsync(db, name: "Mia Member");
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 9 + windowHours));
        return (trainer, member);
    }

    private async Task<List<TrainerAppointment>> AppointmentsAsync(int trainerId)
    {
        await using var db = NewContext();
        return await db.TrainerAppointments.AsNoTracking().Where(a => a.TrainerId == trainerId).ToListAsync();
    }

    [TestMethod]
    public void UnknownTrainer_SaysNotFound()
    {
        var cut = Open(null, 987654);

        StringAssert.Contains(cut.Markup, "Trainer not found");
        StringAssert.Contains(cut.Markup, "not taking appointments");
    }

    [TestMethod]
    public async Task InactiveTrainer_IsNotFound()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db, status: StaffStatus.Inactive);

        var cut = Open(null, trainer.UserId);

        StringAssert.Contains(cut.Markup, "Trainer not found");
    }

    [TestMethod]
    public async Task StaffWhoIsNotATrainer_IsNotFound()
    {
        await using var db = NewContext();
        var instructor = await AddInstructorAsync(db);

        var cut = Open(null, instructor.UserId);

        StringAssert.Contains(cut.Markup, "Trainer not found");
    }

    [TestMethod]
    public async Task Profile_ShowsRoleCertificationSpecialtiesAndBio()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db, "Tara Trainer");
        trainer.Certification = "NASM-CPT";
        trainer.Specialties = "Mobility, strength";
        trainer.Bio = "Ten years coaching.";
        await db.SaveChangesAsync();

        var cut = Open(null, trainer.UserId);

        StringAssert.Contains(cut.Markup, "Tara Trainer");
        StringAssert.Contains(cut.Markup, "Personal Trainer");
        StringAssert.Contains(cut.Markup, "NASM-CPT");
        StringAssert.Contains(cut.Markup, "Mobility, strength");
        StringAssert.Contains(cut.Markup, "Ten years coaching.");
    }

    [TestMethod]
    public async Task Profile_WithoutOptionalDetails_OmitsThem()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        trainer.Specialties = "   ";
        await db.SaveChangesAsync();

        var cut = Open(null, trainer.UserId);

        Assert.IsFalse(cut.Markup.Contains("Certification:"));
        Assert.IsFalse(cut.Markup.Contains("Specialties:"));
    }

    [TestMethod]
    public async Task NonMember_SeesTheNoticeInsteadOfTheBookingPanel_AndTheAvailabilityList()
    {
        var (trainer, _) = await BookableAsync();
        await using var db = NewContext();
        var staff = await AddFrontDeskAsync(db);

        var cut = Open(staff, trainer.UserId);

        StringAssert.Contains(cut.Markup, "Only members can book appointments");
        Assert.AreEqual(0, cut.FindAll("#session-type").Count);
        StringAssert.Contains(cut.Markup, "Upcoming availability");
        StringAssert.Contains(cut.Markup, "Times already booked are removed");
    }

    [TestMethod]
    public async Task TrainerWithoutAvailability_ShowsNoOpeningsAndNothingPosted()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var member = await AddMemberAsync(db);

        var cut = Open(member, trainer.UserId);

        StringAssert.Contains(cut.Markup, "No openings in the next two weeks.");
        StringAssert.Contains(cut.Markup, "has not posted any upcoming availability");
    }

    [TestMethod]
    public async Task Member_SeesOpenSlotsGroupedByDay_WithShortenedLengthsMarked()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var member = await AddMemberAsync(db);
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 10, 30));
        await AddAvailabilityAsync(db, trainer.UserId, Future(2, 9), Future(2, 10));

        var cut = Open(member, trainer.UserId);

        StringAssert.Contains(cut.Markup, Future(1, 9).ToString("dddd, MMMM d"));
        StringAssert.Contains(cut.Markup, Future(2, 9).ToString("dddd, MMMM d"));
        var slots = cut.FindAll("button[data-focus='duration']");
        Assert.IsTrue(slots.Count >= 5);
        var last = slots.First(b => b.TextContent.Trim().StartsWith("10:00 AM") && b.GetAttribute("title") == "Up to 30 minutes");
        StringAssert.Contains(last.TextContent, "up to 30 min");
        var full = slots.First(b => b.TextContent.Trim() == "9:00 AM");
        Assert.AreEqual("Up to 60 minutes", full.GetAttribute("title"));
    }

    [TestMethod]
    public async Task PickingASlot_ShowsTheSummary_AndClearHidesIt()
    {
        var (trainer, member) = await BookableAsync();
        var cut = Open(member, trainer.UserId);

        PickSlot(cut, Future(1, 9));

        StringAssert.Contains(Summary(cut), "Personal Training with Tara Trainer");
        StringAssert.Contains(Summary(cut), "from 9:00 AM to 10:00 AM");
        Assert.IsTrue(cut.Find("button.btn-primary").TextContent.Contains("9:00 AM"));

        Press(cut, "Clear");

        Assert.AreEqual(0, cut.FindAll("div.alert-secondary").Count);
    }

    [TestMethod]
    public async Task PickingASlotNearTheEndOfTheWindow_ShrinksTheLength()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var member = await AddMemberAsync(db);
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 10, 15));
        var cut = Open(member, trainer.UserId);

        // 9:30 only fits 45 minutes, so the default 60 steps down to the longest length that fits.
        PickSlot(cut, Future(1, 9, 30));

        StringAssert.Contains(Summary(cut), "from 9:30 AM to 10:15 AM");
    }

    [TestMethod]
    public async Task ChangingTheLength_UpdatesTheSummary_AndIgnoresLengthsThatDoNotFit()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var member = await AddMemberAsync(db);
        await AddAvailabilityAsync(db, trainer.UserId, Future(1, 9), Future(1, 10, 15));
        var cut = Open(member, trainer.UserId);
        PickSlot(cut, Future(1, 9));

        cut.InvokeAsync(() => cut.Find("#duration").Change("30")).GetAwaiter().GetResult();
        StringAssert.Contains(Summary(cut), "from 9:00 AM to 9:30 AM");

        cut.InvokeAsync(() => cut.Find("#duration").Change("not a number")).GetAwaiter().GetResult();
        StringAssert.Contains(Summary(cut), "from 9:00 AM to 9:30 AM");

        // 9:30 only has room for 45 minutes, so 60 is refused.
        PickSlot(cut, Future(1, 9, 30));
        StringAssert.Contains(Summary(cut), "from 9:30 AM to 10:00 AM");
        cut.InvokeAsync(() => cut.Find("#duration").Change("60")).GetAwaiter().GetResult();
        StringAssert.Contains(Summary(cut), "from 9:30 AM to 10:00 AM");
        cut.InvokeAsync(() => cut.Find("#duration").Change("45")).GetAwaiter().GetResult();
        StringAssert.Contains(Summary(cut), "from 9:30 AM to 10:15 AM");
    }

    [TestMethod]
    public async Task Booking_SavesTheAppointment_ShowsConfirmation_AndRemovesTheSlot()
    {
        var (trainer, member) = await BookableAsync();
        var cut = Open(member, trainer.UserId);
        cut.InvokeAsync(() => cut.Find("#session-type").Change("Fitness Assessment")).GetAwaiter().GetResult();
        PickSlot(cut, Future(1, 9));
        cut.InvokeAsync(() => cut.Find("#duration").Change("45")).GetAwaiter().GetResult();

        Press(cut, "Confirm booking");

        WaitFor(cut, "Booked! Fitness Assessment with Tara Trainer");
        StringAssert.Contains(cut.Markup, "View my appointments");
        StringAssert.Contains(cut.Markup, "alert-success");
        var saved = (await AppointmentsAsync(trainer.UserId)).Single();
        Assert.AreEqual(member.UserId, saved.MemberId);
        Assert.AreEqual(45, saved.DurationMinutes);
        Assert.AreEqual("Fitness Assessment", saved.SessionType);
        Assert.AreEqual(0, cut.FindAll("div.alert-secondary").Count);
        Assert.IsFalse(cut.FindAll("button[data-focus='duration']").Any(b => b.TextContent.Trim() == "9:00 AM"));
    }

    private async Task BreakThenBookAsync(Func<Staff, Member, Task> sabotage, string expectedMessage, bool expectError = true)
    {
        var (trainer, member) = await BookableAsync();
        var cut = Open(member, trainer.UserId);
        PickSlot(cut, Future(1, 9));

        await sabotage(trainer, member);
        Press(cut, "Confirm booking");

        WaitFor(cut, expectedMessage);
        Assert.AreEqual(expectError, cut.Markup.Contains("alert-danger"));
        Assert.AreEqual(0, (await AppointmentsAsync(trainer.UserId)).Count(a => a.MemberId == member.UserId && a.DateTime == Future(1, 9)));
        Assert.AreEqual(0, cut.FindAll("div.alert-secondary").Count);
    }

    [TestMethod]
    public Task Booking_WhenSomeoneElseTookTheSlot_Refuses() =>
        BreakThenBookAsync(async (trainer, _) =>
        {
            await using var db = NewContext();
            var other = await AddMemberAsync(db, name: "Other Person");
            await AddAppointmentAsync(db, other.UserId, trainer.UserId, Future(1, 9));
        }, "just taken or is no longer available");

    [TestMethod]
    public Task Booking_WhenTheAvailabilityWasRemoved_Refuses() =>
        BreakThenBookAsync(async (trainer, _) =>
        {
            await using var db = NewContext();
            await db.TrainerAvailabilities.Where(a => a.TrainerId == trainer.UserId).ExecuteDeleteAsync();
        }, "just taken or is no longer available");

    [TestMethod]
    public Task Booking_WhenTheWindowWasShortened_SaysItRunsPastTheEnd() =>
        BreakThenBookAsync(async (trainer, _) =>
        {
            await using var db = NewContext();
            await db.TrainerAvailabilities.Where(a => a.TrainerId == trainer.UserId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.EndTime, Future(1, 9, 30)));
        }, "run past the end of the trainer's availability");

    [TestMethod]
    public Task Booking_WhenTheMemberHasAnOverlappingAppointment_Refuses() =>
        BreakThenBookAsync(async (_, member) =>
        {
            await using var db = NewContext();
            var other = await AddTrainerAsync(db, "Other Trainer");
            await AddAppointmentAsync(db, member.UserId, other.UserId, Future(1, 9, 30), 30);
        }, "already have an appointment that overlaps");

    [TestMethod]
    public Task Booking_WhenTheMembershipIsNoLongerActive_Refuses() =>
        BreakThenBookAsync(async (_, member) =>
        {
            await using var db = NewContext();
            await db.Members.Where(m => m.UserId == member.UserId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.MembershipStatus, MemberMembershipStatus.Inactive));
        }, "membership must be active");

    [TestMethod]
    public Task Booking_WhenTheTrainerWasDeactivated_Refuses() =>
        BreakThenBookAsync(async (trainer, _) =>
        {
            await using var db = NewContext();
            await db.Staff.Where(s => s.UserId == trainer.UserId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, StaffStatus.Inactive));
        }, "not taking appointments right now");

    [TestMethod]
    public Task Booking_WhenTheMemberRecordIsGone_SaysOnlyMembersCanBook() =>
        BreakThenBookAsync(async (_, member) =>
        {
            await using var db = NewContext();
            db.Members.Remove(await db.Members.SingleAsync(m => m.UserId == member.UserId));
            await db.SaveChangesAsync();
        }, "Only members can book appointments.");

    [TestMethod]
    public Task Booking_WhenAWaiverIsNowRequired_NamesIt() =>
        BreakThenBookAsync(async (_, _) =>
        {
            await using var db = NewContext();
            await AddRequiredWaiverAsync(db);
        }, "you need a current signature on");

    [TestMethod]
    public Task Booking_WhenTheFacilityIsClosed_ExplainsWhy() =>
        BreakThenBookAsync(async (_, _) =>
        {
            await using var db = NewContext();
            await SetFacilityHoursAsync(db, 5, 7);
            await SetEnforceHoursAsync(db, true);
        }, "The facility is closed then.");

    [TestMethod]
    public async Task Booking_WithAnUnknownSessionType_ShowsTheGenericMessage()
    {
        var (trainer, member) = await BookableAsync();
        var cut = Open(member, trainer.UserId);
        cut.InvokeAsync(() => cut.Find("#session-type").Change("Bogus session")).GetAwaiter().GetResult();
        PickSlot(cut, Future(1, 9));

        Press(cut, "Confirm booking");

        WaitFor(cut, "That booking could not be made");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task Booking_ASlotThatHasJustPassed_SaysSo()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var member = await AddMemberAsync(db);
        var start = DateTime.Now.AddSeconds(10);
        await AddAvailabilityAsync(db, trainer.UserId, start, start.AddHours(2));
        var cut = Open(member, trainer.UserId);
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button[data-focus='duration']").First().Click()).GetAwaiter().GetResult(), Patience);

        await Task.Delay(TimeSpan.FromSeconds(11));
        Press(cut, "Confirm booking");

        WaitFor(cut, "That time has already passed.");
    }

    [TestMethod]
    public async Task Rerendering_KeepsTheChosenSlotAndTrimsTheLengthToWhatStillFits()
    {
        var (trainer, member) = await BookableAsync();
        var cut = Open(member, trainer.UserId);
        PickSlot(cut, Future(1, 9));
        await using (var db = NewContext())
        {
            await db.TrainerAvailabilities.Where(a => a.TrainerId == trainer.UserId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.EndTime, Future(1, 9, 30)));
        }

        cut.Render(p => p.Add(x => x.TrainerId, trainer.UserId));

        cut.WaitForAssertion(() => StringAssert.Contains(Summary(cut), "from 9:00 AM to 9:30 AM"), Patience);
    }

    [TestMethod]
    public async Task Rerendering_AfterTheSlotDisappears_ClearsTheSelection()
    {
        var (trainer, member) = await BookableAsync();
        var cut = Open(member, trainer.UserId);
        PickSlot(cut, Future(1, 9));
        await using (var db = NewContext())
        {
            await AddAppointmentAsync(db, (await AddMemberAsync(db)).UserId, trainer.UserId, Future(1, 9), 30);
        }

        cut.Render(p => p.Add(x => x.TrainerId, trainer.UserId));

        cut.WaitForAssertion(() => Assert.AreEqual(0, cut.FindAll("div.alert-secondary").Count), Patience);
    }

    [TestMethod]
    public async Task ConfirmingTwiceQuickly_OnlyBooksOnce()
    {
        var (trainer, member) = await BookableAsync();
        var cut = Open(member, trainer.UserId);
        PickSlot(cut, Future(1, 9));

        var confirm = cut.FindAll("button").First(b => b.TextContent.Trim() == "Confirm booking");
        await cut.InvokeAsync(() => confirm.Click());
        WaitFor(cut, "Booked!");

        Assert.AreEqual(1, (await AppointmentsAsync(trainer.UserId)).Count);
    }
}
