using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;
using WCTests.Infrastructure;

namespace WCTests.Notifications;

// The messages the app sends when something happens: bookings, schedule changes, appointments, payments and membership decisions.
[TestClass]
public sealed class NotificationEventsTests : DbTestBase
{
    private static readonly DateTime ClassStart = new(2027, 3, 4, 14, 30, 0);

    private async Task<List<Notification>> RunAsync(Func<WellnessCenterContext, Task> queue)
    {
        await using (var db = NewContext())
        {
            await queue(db);
            await db.SaveChangesAsync();
        }

        await using var check = NewContext();
        return await check.Notifications.AsNoTracking().Include(n => n.Deliveries).OrderBy(n => n.NotificationId).ToListAsync();
    }

    private sealed record Scene(Member Member, ServiceCatalog Service, ProgramSession Session, Reservation Reservation);

    private async Task<Scene> SeedClassAsync(ReservationStatus status = ReservationStatus.Confirmed, string? name = null, int? householdId = null)
    {
        await using var db = NewContext();
        var member = await NotificationsTestData.AddMemberAsync(db, name ?? "Pat Member", householdId: householdId);
        var (service, session, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId, serviceName: "Yoga", status: status, start: ClassStart);
        return new Scene(member, service, session, reservation);
    }

    // ---- Reservations --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ReservationBooked_WhenConfirmed_SaysTheMemberIsRegistered()
    {
        var scene = await SeedClassAsync();

        var notes = await RunAsync(db => NotificationEvents.QueueReservationBookedAsync(db, scene.Reservation, scene.Session));

        var note = notes.Single();
        Assert.AreEqual(scene.Member.UserId, note.UserId);
        Assert.AreEqual(NotificationCategory.Reservation, note.Category);
        Assert.AreEqual("Reservation confirmed: Yoga", note.Subject);
        Assert.AreEqual($"You're registered for Yoga on {NotificationsTestData.When(ClassStart)} in Studio A.", note.Body);
        Assert.AreEqual("/my-reservations", note.LinkUrl);
    }

    [TestMethod]
    public async Task ReservationBooked_WhenWaitlisted_ReportsThePositionOnTheWaitlist()
    {
        var scene = await SeedClassAsync(ReservationStatus.Waitlisted);
        Reservation second;
        await using (var db = NewContext())
        {
            var other = await NotificationsTestData.AddMemberAsync(db, "Sam Member");
            second = new Reservation { MemberId = other.UserId, ProgramSessionId = scene.Session.SessionId, Status = ReservationStatus.Waitlisted };
            db.Reservations.Add(second);
            await db.SaveChangesAsync();
        }

        var notes = await RunAsync(db => NotificationEvents.QueueReservationBookedAsync(db, second, scene.Session));

        var note = notes.Single();
        Assert.AreEqual(NotificationCategory.Waitlist, note.Category);
        Assert.AreEqual("Added to the waitlist: Yoga", note.Subject);
        Assert.AreEqual(
            $"Yoga on {NotificationsTestData.When(ClassStart)} is full. You are number 2 on the waitlist, and we'll notify you if a spot opens.",
            note.Body);
    }

    [TestMethod]
    public async Task ReservationBooked_ForASessionWhoseServiceIsMissing_UsesAGenericName()
    {
        var scene = await SeedClassAsync();
        var orphan = new ProgramSession { SessionId = scene.Session.SessionId, ServiceId = 999999, RoomLocation = "Pool", StartTime = ClassStart };

        var notes = await RunAsync(db => NotificationEvents.QueueReservationBookedAsync(db, scene.Reservation, orphan));

        Assert.AreEqual("Reservation confirmed: your session", notes.Single().Subject);
    }

    [TestMethod]
    [DataRow(false, "Reservation cancelled: Yoga", "Your reservation")]
    [DataRow(true, "Waitlist spot cancelled: Yoga", "Your waitlist spot")]
    public async Task ReservationCancelled_NamesWhatWasCancelled(bool wasWaitlisted, string subject, string opening)
    {
        var scene = await SeedClassAsync();

        var notes = await RunAsync(db => NotificationEvents.QueueReservationCancelledAsync(db, scene.Reservation, scene.Session, wasWaitlisted));

        var note = notes.Single();
        Assert.AreEqual(NotificationCategory.Reservation, note.Category);
        Assert.AreEqual(subject, note.Subject);
        Assert.AreEqual($"{opening} for Yoga on {NotificationsTestData.When(ClassStart)} was cancelled.", note.Body);
        Assert.AreEqual("/my-reservations", note.LinkUrl);
    }

    [TestMethod]
    public async Task WaitlistPromoted_TellsTheMemberTheyAreNowConfirmed()
    {
        var scene = await SeedClassAsync();

        var notes = await RunAsync(db => NotificationEvents.QueueWaitlistPromotedAsync(db, scene.Reservation, scene.Session));

        var note = notes.Single();
        Assert.AreEqual(NotificationCategory.Waitlist, note.Category);
        Assert.AreEqual("A spot opened up: Yoga", note.Subject);
        StringAssert.Contains(note.Body, "now confirmed for Yoga");
        StringAssert.Contains(note.Body, "in Studio A.");
    }

    [TestMethod]
    public async Task SessionChanged_DescribesTheNewTimeAndWhatChanged()
    {
        var scene = await SeedClassAsync();
        var changed = new ProgramSession
        {
            SessionId = scene.Session.SessionId, ServiceId = scene.Service.ServiceId, RoomLocation = "Studio B",
            StartTime = ClassStart, EndTime = ClassStart.AddHours(1)
        };

        var notes = await RunAsync(db => NotificationEvents.QueueSessionChangedAsync(db, scene.Reservation, changed, "The room moved."));

        var note = notes.Single();
        Assert.AreEqual("Schedule change: Yoga", note.Subject);
        StringAssert.Contains(note.Body, $"Now: {NotificationsTestData.When(ClassStart)} – {ClassStart.AddHours(1):h:mm tt} in Studio B.");
        StringAssert.Contains(note.Body, "The room moved.");
        StringAssert.Contains(note.Body, "cancel it from My Reservations");
    }

    [TestMethod]
    [DataRow(false, "")]
    [DataRow(true, " Any payment you made is being refunded.")]
    public async Task SessionCancelled_GivesTheReasonAndMentionsRefundsWhenOneFollows(bool refundFollows, string refundText)
    {
        var scene = await SeedClassAsync();

        var notes = await RunAsync(db => NotificationEvents.QueueSessionCancelledAsync(db, scene.Reservation, scene.Session, "Instructor is ill", refundFollows));

        var note = notes.Single();
        Assert.AreEqual("Class cancelled: Yoga", note.Subject);
        Assert.AreEqual($"Yoga on {NotificationsTestData.When(ClassStart)} has been cancelled. Reason: Instructor is ill.{refundText}", note.Body);
        Assert.AreEqual("/classes", note.LinkUrl);
    }

    [TestMethod]
    public async Task ADependentsNotices_GoToTheGuardianAndNameTheDependent()
    {
        int guardianId, householdId;
        await using (var db = NewContext())
        {
            var guardian = await NotificationsTestData.AddMemberAsync(db, "Gail Guardian");
            var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
            guardian.LinkedHouseholdId = household.HouseholdId;
            await db.SaveChangesAsync();
            guardianId = guardian.UserId;
            householdId = household.HouseholdId;
        }

        var scene = await SeedClassAsync(name: "Dev Dependent", householdId: householdId);

        var notes = await RunAsync(db => NotificationEvents.QueueReservationBookedAsync(db, scene.Reservation, scene.Session));

        var note = notes.Single();
        Assert.AreEqual(guardianId, note.UserId);
        Assert.AreEqual("Dev Dependent: Reservation confirmed: Yoga", note.Subject);
        Assert.IsTrue(note.Body.StartsWith("This is about Dev Dependent. You're registered for Yoga"));
    }

    [TestMethod]
    public async Task AGuardiansOwnNotices_StayWithTheGuardian()
    {
        int householdId;
        Member guardian;
        await using (var db = NewContext())
        {
            guardian = await NotificationsTestData.AddMemberAsync(db, "Gail Guardian");
            var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
            guardian.LinkedHouseholdId = household.HouseholdId;
            await db.SaveChangesAsync();
            householdId = household.HouseholdId;
        }

        var reservation = new Reservation { MemberId = guardian.UserId, ProgramSessionId = 1 };
        var session = new ProgramSession { ServiceId = 1, RoomLocation = "Studio A", StartTime = ClassStart };

        var notes = await RunAsync(db => NotificationEvents.QueueReservationBookedAsync(db, reservation, session));

        var note = notes.Single();
        Assert.AreEqual(guardian.UserId, note.UserId);
        Assert.IsFalse(note.Body.StartsWith("This is about"));
        Assert.AreEqual(householdId, guardian.LinkedHouseholdId);
    }

    [TestMethod]
    public async Task ForAnUnknownMember_NothingIsQueued()
    {
        var scene = await SeedClassAsync();
        var ghost = new Reservation { MemberId = 424242, ProgramSessionId = scene.Session.SessionId };

        var notes = await RunAsync(db => NotificationEvents.QueueWaitlistPromotedAsync(db, ghost, scene.Session));

        Assert.AreEqual(0, notes.Count);
    }

    [TestMethod]
    public async Task StaffNotice_IsAReminderForTheStaffMember()
    {
        int staffId;
        await using (var db = NewContext())
        {
            staffId = (await BillingTestData.AddStaffAsync(db, "Instructor")).UserId;
        }

        var notes = await RunAsync(db => NotificationEvents.QueueStaffNoticeAsync(db, staffId, "You are teaching", "Yoga at 2pm", "/my-schedule"));

        var note = notes.Single();
        Assert.AreEqual(staffId, note.UserId);
        Assert.AreEqual(NotificationCategory.Reminder, note.Category);
        Assert.AreEqual("You are teaching", note.Subject);
        Assert.AreEqual("Yoga at 2pm", note.Body);
        Assert.AreEqual("/my-schedule", note.LinkUrl);
    }

    // ---- Trainer appointments ------------------------------------------------------------------------------

    private sealed record AppointmentScene(Member Member, Staff Trainer, Staff Manager, TrainerAppointment Appointment);

    private async Task<AppointmentScene> SeedAppointmentAsync()
    {
        await using var db = NewContext();
        var member = await NotificationsTestData.AddMemberAsync(db, "Pat Member");
        var trainer = await BillingTestData.AddStaffAsync(db, "Personal Trainer", name: "Tara Trainer");
        var manager = await BillingTestData.AddManagerAsync(db, "Mia Manager");
        var appointment = new TrainerAppointment
        {
            MemberId = member.UserId, TrainerId = trainer.UserId, DateTime = ClassStart, DurationMinutes = 45, SessionType = "Strength"
        };
        return new AppointmentScene(member, trainer, manager, appointment);
    }

    [TestMethod]
    public async Task AppointmentBooked_NotifiesTheMemberAndTheTrainer()
    {
        var scene = await SeedAppointmentAsync();

        var notes = await RunAsync(db => NotificationEvents.QueueAppointmentBookedAsync(db, scene.Appointment));

        Assert.AreEqual(2, notes.Count);
        var member = notes.Single(n => n.UserId == scene.Member.UserId);
        Assert.AreEqual(NotificationCategory.Appointment, member.Category);
        Assert.AreEqual("Appointment confirmed: Strength", member.Subject);
        Assert.AreEqual($"Your Strength on {NotificationsTestData.When(ClassStart)} (45 min) with Tara Trainer is booked.", member.Body);
        Assert.AreEqual("/my-appointments", member.LinkUrl);
        var trainer = notes.Single(n => n.UserId == scene.Trainer.UserId);
        Assert.AreEqual("New appointment: Strength", trainer.Subject);
        Assert.AreEqual($"Pat Member booked Strength on {NotificationsTestData.When(ClassStart)} (45 min).", trainer.Body);
        Assert.AreEqual("/trainer-schedule", trainer.LinkUrl);
    }

    [TestMethod]
    public async Task AppointmentRescheduled_ShowsTheOldAndNewTimes()
    {
        var scene = await SeedAppointmentAsync();
        var previous = ClassStart.AddDays(-1);
        var details = $"Strength moved from {NotificationsTestData.When(previous)} to {NotificationsTestData.When(ClassStart)} (45 min)";

        var notes = await RunAsync(db => NotificationEvents.QueueAppointmentRescheduledAsync(db, scene.Appointment, previous));

        Assert.AreEqual(2, notes.Count);
        var member = notes.Single(n => n.UserId == scene.Member.UserId);
        Assert.AreEqual("Appointment rescheduled: Strength", member.Subject);
        Assert.AreEqual($"Your {details} with Tara Trainer.", member.Body);
        var trainer = notes.Single(n => n.UserId == scene.Trainer.UserId);
        Assert.AreEqual($"Pat Member's {details}.", trainer.Body);
    }

    [TestMethod]
    public async Task AppointmentCancelled_ByTheMember_NotifiesBothWithoutBlamingTheCenter()
    {
        var scene = await SeedAppointmentAsync();
        var details = $"Strength on {NotificationsTestData.When(ClassStart)}";

        var notes = await RunAsync(db => NotificationEvents.QueueAppointmentCancelledAsync(db, scene.Appointment, scene.Member.UserId));

        Assert.AreEqual(2, notes.Count);
        var member = notes.Single(n => n.UserId == scene.Member.UserId);
        Assert.AreEqual("Appointment cancelled: Strength", member.Subject);
        Assert.AreEqual($"Your {details} with Tara Trainer was cancelled.", member.Body);
        var trainer = notes.Single(n => n.UserId == scene.Trainer.UserId);
        Assert.AreEqual($"The {details} with Pat Member was cancelled. The time is open again.", trainer.Body);
    }

    [TestMethod]
    public async Task AppointmentCancelled_ByTheTrainer_OnlyNotifiesTheMember()
    {
        var scene = await SeedAppointmentAsync();

        var notes = await RunAsync(db => NotificationEvents.QueueAppointmentCancelledAsync(db, scene.Appointment, scene.Trainer.UserId));

        var member = notes.Single();
        Assert.AreEqual(scene.Member.UserId, member.UserId);
        StringAssert.Contains(member.Body, "was cancelled by the center. You can book another time under Trainers.");
    }

    [TestMethod]
    public async Task AppointmentCancelled_ByAManager_NotifiesBothAndSaysTheCenterCancelled()
    {
        var scene = await SeedAppointmentAsync();

        var notes = await RunAsync(db => NotificationEvents.QueueAppointmentCancelledAsync(db, scene.Appointment, scene.Manager.UserId));

        Assert.AreEqual(2, notes.Count);
        StringAssert.Contains(notes.Single(n => n.UserId == scene.Member.UserId).Body, "cancelled by the center");
        Assert.IsTrue(notes.Any(n => n.UserId == scene.Trainer.UserId));
    }

    [TestMethod]
    public async Task AppointmentBooked_WhenTheTrainerRecordIsGone_FallsBackToAGenericName()
    {
        var scene = await SeedAppointmentAsync();
        var appointment = new TrainerAppointment
        {
            MemberId = scene.Member.UserId, TrainerId = 424242, DateTime = ClassStart, DurationMinutes = 30, SessionType = "Stretching"
        };

        var notes = await RunAsync(db => NotificationEvents.QueueAppointmentBookedAsync(db, appointment));

        var note = notes.Single();
        Assert.AreEqual(scene.Member.UserId, note.UserId);
        StringAssert.Contains(note.Body, "with your trainer is booked.");
    }

    // ---- Billing -------------------------------------------------------------------------------------------

    private async Task<Member> SeedMemberAsync()
    {
        await using var db = NewContext();
        return await NotificationsTestData.AddMemberAsync(db);
    }

    [TestMethod]
    public async Task PaymentResult_WhenPaid_SendsAReceiptNotice()
    {
        var member = await SeedMemberAsync();
        var record = new BillingRecord
        {
            MemberId = member.UserId, Amount = 100m, AdjustedAmount = -10m, Description = "Gold membership", PaymentStatus = BillingPaymentStatus.Paid
        };

        var notes = await RunAsync(db => NotificationEvents.QueuePaymentResultAsync(db, record, null));

        var note = notes.Single();
        Assert.AreEqual(NotificationCategory.Billing, note.Category);
        Assert.AreEqual($"Payment received: {90m:C}", note.Subject);
        Assert.AreEqual($"We received your payment of {90m:C} for Gold membership. A receipt is available in your billing history.", note.Body);
        Assert.AreEqual("/billing", note.LinkUrl);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("   ")]
    public async Task PaymentResult_WithoutADescription_SaysYourCharge(string? description)
    {
        var member = await SeedMemberAsync();
        var record = new BillingRecord { MemberId = member.UserId, Amount = 20m, Description = description, PaymentStatus = BillingPaymentStatus.Paid };

        var notes = await RunAsync(db => NotificationEvents.QueuePaymentResultAsync(db, record, null));

        StringAssert.Contains(notes.Single().Body, "for your charge.");
    }

    [TestMethod]
    public async Task PaymentResult_WhenFailed_GivesTheReason()
    {
        var member = await SeedMemberAsync();
        var record = new BillingRecord
        {
            MemberId = member.UserId, Amount = 20m, Description = "Day pass", PaymentStatus = BillingPaymentStatus.Failed, FailureReason = "Card expired"
        };

        var notes = await RunAsync(db => NotificationEvents.QueuePaymentResultAsync(db, record, new BillingSchedule { Status = BillingScheduleStatus.PastDue }));

        var note = notes.Single();
        Assert.AreEqual($"Payment failed: {20m:C}", note.Subject);
        Assert.AreEqual($"We couldn't process your payment of {20m:C} for Day pass: Card expired.", note.Body);
    }

    [TestMethod]
    public async Task PaymentResult_WhenFailedWithoutAReason_SaysItWasDeclined()
    {
        var member = await SeedMemberAsync();
        var record = new BillingRecord { MemberId = member.UserId, Amount = 20m, Description = "Day pass", PaymentStatus = BillingPaymentStatus.Failed };

        var notes = await RunAsync(db => NotificationEvents.QueuePaymentResultAsync(db, record, null));

        StringAssert.Contains(notes.Single().Body, "the payment was declined.");
    }

    [TestMethod]
    public async Task PaymentResult_WhenTheScheduleWasPaused_WarnsAboutAutomaticBilling()
    {
        var member = await SeedMemberAsync();
        var record = new BillingRecord { MemberId = member.UserId, Amount = 20m, Description = "Gold", PaymentStatus = BillingPaymentStatus.Failed, FailureReason = "Declined" };

        var notes = await RunAsync(db => NotificationEvents.QueuePaymentResultAsync(db, record, new BillingSchedule { Status = BillingScheduleStatus.Paused }));

        StringAssert.EndsWith(notes.Single().Body, "Declined. Automatic billing has been paused after repeated failures, so please contact the front desk.");
    }

    [TestMethod]
    [DataRow(AdjustmentType.Refund, "Refund approved", "A refund of {0} for Gold was approved and returned to your original payment method.")]
    [DataRow(AdjustmentType.Credit, "Credit applied", "A credit of {0} was applied to Gold.")]
    [DataRow(AdjustmentType.Fee, "Fee added", "A fee of {0} was added to Gold.")]
    public async Task AdjustmentApplied_DescribesEachKindOfAdjustment(AdjustmentType type, string subjectStart, string bodyFormat)
    {
        var member = await SeedMemberAsync();
        var record = new BillingRecord { MemberId = member.UserId, Amount = 50m, Description = "Gold" };
        var adjustment = new BillingAdjustment { Type = type, Amount = 12.5m };

        var notes = await RunAsync(db => NotificationEvents.QueueAdjustmentAppliedAsync(db, adjustment, record));

        var note = notes.Single();
        Assert.AreEqual($"{subjectStart}: {12.5m:C}", note.Subject);
        Assert.AreEqual(string.Format(bodyFormat, $"{12.5m:C}"), note.Body);
    }

    [TestMethod]
    public async Task AdjustmentApplied_WithoutADescription_SaysACharge()
    {
        var member = await SeedMemberAsync();
        var record = new BillingRecord { MemberId = member.UserId, Amount = 50m, Description = null };
        var adjustment = new BillingAdjustment { Type = AdjustmentType.Credit, Amount = 5m };

        var notes = await RunAsync(db => NotificationEvents.QueueAdjustmentAppliedAsync(db, adjustment, record));

        StringAssert.EndsWith(notes.Single().Body, "was applied to a charge.");
    }

    [TestMethod]
    public async Task ScheduleChange_SendsTheGivenMessageToTheMember()
    {
        var member = await SeedMemberAsync();

        var notes = await RunAsync(db => NotificationEvents.QueueScheduleChangeAsync(db, new BillingSchedule { MemberId = member.UserId }, "Plan updated", "Your plan changed."));

        var note = notes.Single();
        Assert.AreEqual(NotificationCategory.Billing, note.Category);
        Assert.AreEqual("Plan updated", note.Subject);
        Assert.AreEqual("Your plan changed.", note.Body);
        Assert.AreEqual("/billing", note.LinkUrl);
    }

    // ---- Membership requests -------------------------------------------------------------------------------

    private static MembershipRequest Request(
        int memberId, MembershipRequestType type = MembershipRequestType.Hold, MembershipRequestStatus status = MembershipRequestStatus.Pending) => new()
    {
        MemberId = memberId,
        Type = type,
        Status = status,
        EffectiveDate = new DateTime(2027, 5, 1),
        EndDate = new DateTime(2027, 5, 31)
    };

    private async Task<Notification> StageAsync(MembershipRequest request, MembershipStage stage)
    {
        var notes = await RunAsync(db => NotificationEvents.QueueMembershipRequestAsync(db, request, stage));
        return notes.Last();
    }

    [TestMethod]
    [DataRow(MembershipRequestType.Hold, "hold")]
    [DataRow(MembershipRequestType.Cancellation, "cancellation")]
    [DataRow(MembershipRequestType.PlanChange, "plan change")]
    public async Task MembershipRequest_SubmittedWithdrawnAndRejected_UseTheKindOfRequest(MembershipRequestType type, string kind)
    {
        var member = await SeedMemberAsync();
        var request = Request(member.UserId, type);

        var submitted = await StageAsync(request, MembershipStage.Submitted);

        Assert.AreEqual(NotificationCategory.Membership, submitted.Category);
        Assert.AreEqual($"Membership {kind} request received", submitted.Subject);
        Assert.AreEqual($"Your {kind} request was sent to a manager for approval. We'll let you know the decision.", submitted.Body);
        Assert.AreEqual("/my-membership", submitted.LinkUrl);
    }

    [TestMethod]
    public async Task MembershipRequest_Withdrawn_SaysSo()
    {
        var member = await SeedMemberAsync();

        var note = await StageAsync(Request(member.UserId, MembershipRequestType.Cancellation), MembershipStage.Withdrawn);

        Assert.AreEqual("Membership cancellation request withdrawn", note.Subject);
        Assert.AreEqual("Your cancellation request was withdrawn.", note.Body);
    }

    [TestMethod]
    public async Task MembershipRequest_Rejected_IncludesTheDecisionNoteWhenThereIsOne()
    {
        var member = await SeedMemberAsync();
        var withNote = Request(member.UserId);
        withNote.DecisionNote = "Too many holds this year";

        var note = await StageAsync(withNote, MembershipStage.Rejected);

        Assert.AreEqual("Membership hold not approved", note.Subject);
        Assert.AreEqual("A manager did not approve your hold request. Reason: Too many holds this year", note.Body);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("  ")]
    public async Task MembershipRequest_Rejected_WithoutANote_LeavesOutTheReason(string? decisionNote)
    {
        var member = await SeedMemberAsync();
        var request = Request(member.UserId, MembershipRequestType.PlanChange);
        request.DecisionNote = decisionNote;

        var note = await StageAsync(request, MembershipStage.Rejected);

        Assert.AreEqual("A manager did not approve your plan change request.", note.Body);
    }

    [TestMethod]
    public async Task MembershipRequest_AutoApprovedAndApproved_DescribeTheProgress()
    {
        var member = await SeedMemberAsync();
        var request = Request(member.UserId, MembershipRequestType.Cancellation, MembershipRequestStatus.Approved);
        var progress = MembershipChangeService.DescribeProgress(request);

        var auto = await StageAsync(request, MembershipStage.AutoApproved);
        var manual = await StageAsync(request, MembershipStage.Approved);

        Assert.AreEqual("Membership cancellation approved", auto.Subject);
        Assert.AreEqual($"Your cancellation request was approved. {progress}", auto.Body);
        Assert.AreEqual("Membership cancellation approved", manual.Subject);
        Assert.AreEqual($"A manager approved your cancellation request. {progress}", manual.Body);
        StringAssert.Contains(progress, "takes effect on May 1, 2027");
    }

    [TestMethod]
    public async Task MembershipRequest_AppliedHoldInEffect_SaysTheHoldStarted()
    {
        var member = await SeedMemberAsync();

        var note = await StageAsync(Request(member.UserId, MembershipRequestType.Hold, MembershipRequestStatus.InEffect), MembershipStage.Applied);

        Assert.AreEqual("Your membership hold has started", note.Subject);
        Assert.AreEqual("Your membership is on hold until May 31, 2027, and billing is paused.", note.Body);
    }

    [TestMethod]
    public async Task MembershipRequest_AppliedCompletedHold_WelcomesTheMemberBack()
    {
        var member = await SeedMemberAsync();
        var request = Request(member.UserId, MembershipRequestType.Hold, MembershipRequestStatus.Completed);
        request.ResultNote = "Your hold ended.";

        var note = await StageAsync(request, MembershipStage.Applied);

        Assert.AreEqual("Your membership hold has ended", note.Subject);
        Assert.AreEqual("Your hold ended. Welcome back!", note.Body);
    }

    [TestMethod]
    [DataRow(MembershipRequestType.Cancellation, "Your membership was cancelled", "Cancelled by you.", "Cancelled by you.")]
    [DataRow(MembershipRequestType.Cancellation, "Your membership was cancelled", null, "Your membership was cancelled.")]
    [DataRow(MembershipRequestType.PlanChange, "Your membership plan was changed", "Moved to Gold.", "Moved to Gold.")]
    [DataRow(MembershipRequestType.PlanChange, "Your membership plan was changed", null, "Your membership plan was changed.")]
    public async Task MembershipRequest_AppliedCompleted_UsesTheResultNoteOrADefault(
        MembershipRequestType type, string subject, string? resultNote, string body)
    {
        var member = await SeedMemberAsync();
        var request = Request(member.UserId, type, MembershipRequestStatus.Completed);
        request.ResultNote = resultNote;

        var note = await StageAsync(request, MembershipStage.Applied);

        Assert.AreEqual(subject, note.Subject);
        Assert.AreEqual(body, note.Body);
    }

    [TestMethod]
    [DataRow("It failed.", "It failed.")]
    [DataRow(null, "The request could not be carried out.")]
    public async Task MembershipRequest_AppliedInAnyOtherState_SaysItCouldNotBeCompleted(string? resultNote, string body)
    {
        var member = await SeedMemberAsync();
        var request = Request(member.UserId, MembershipRequestType.PlanChange, MembershipRequestStatus.Rejected);
        request.ResultNote = resultNote;

        var note = await StageAsync(request, MembershipStage.Applied);

        Assert.AreEqual("Membership plan change could not be completed", note.Subject);
        Assert.AreEqual(body, note.Body);
    }
}
