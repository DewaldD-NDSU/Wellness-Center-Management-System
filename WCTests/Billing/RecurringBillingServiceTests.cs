using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using Wellness_Center_Management_System.Services.Payments;
using WCTests.Infrastructure;

namespace WCTests.Billing;

[TestClass]
public sealed class RecurringBillingServiceTests : DbTestBase
{
    private readonly FakeBillingGateway gateway = new();

    private static string Money(decimal value) => $"{value:C}";

    private async Task<BillingSchedule> ReloadScheduleAsync(int scheduleId)
    {
        await using var check = NewContext();
        return await check.BillingSchedules.SingleAsync(s => s.ScheduleId == scheduleId);
    }

    private async Task<Staff> AddManagerAsync()
    {
        await using var db = NewContext();
        return await BillingTestData.AddManagerAsync(db, "Mia Manager");
    }

    // A member on a plan with a billing schedule that is already due (yesterday) unless told otherwise.
    private async Task<(Member Member, BillingSchedule Schedule, MembershipPlan Plan)> AddDueAsync(
        decimal price = 50m, PlanBillingFrequency frequency = PlanBillingFrequency.Monthly,
        MemberMembershipStatus memberStatus = MemberMembershipStatus.Active, BillingScheduleStatus status = BillingScheduleStatus.Active,
        DateTime? next = null, int failures = 0, string token = "tok_visa_4242_ok", string planName = "Gold", string memberName = "Pat Member")
    {
        await using var db = NewContext();
        var plan = await BillingTestData.AddPlanAsync(db, planName, price, frequency);
        var member = await BillingTestData.AddMemberAsync(db, memberName, memberStatus, plan.PlanId);
        var schedule = await BillingTestData.AddScheduleAsync(db, member.UserId, plan.PlanId, price, frequency, status, next, failures, token);
        return (member, schedule, plan);
    }

    // ---- GetSchedulesAsync ---------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetSchedules_ListsLiveSchedulesBeforeCancelledOnesThenByNextDate()
    {
        var today = DateTime.Today;
        var (_, cancelled, _) = await AddDueAsync(status: BillingScheduleStatus.Cancelled, next: today.AddDays(-30));
        var (_, later, _) = await AddDueAsync(next: today.AddDays(10));
        var (_, sooner, _) = await AddDueAsync(status: BillingScheduleStatus.Paused, next: today.AddDays(2));

        await using var db = NewContext();
        var rows = await RecurringBillingService.GetSchedulesAsync(db);

        CollectionAssert.AreEqual(
            new[] { sooner.ScheduleId, later.ScheduleId, cancelled.ScheduleId },
            rows.Select(r => r.Schedule.ScheduleId).ToArray());
    }

    [TestMethod]
    public async Task GetSchedules_ShowsMemberPlanAndWhatTheMemberOwes()
    {
        var (member, schedule, plan) = await AddDueAsync(75m, PlanBillingFrequency.Quarterly, memberName: "Pat Member", planName: "Platinum");
        await using (var seed = NewContext())
        {
            await BillingTestData.AddRecordAsync(seed, member.UserId, 40m, BillingPaymentStatus.Pending, adjusted: -10m);
            await BillingTestData.AddRecordAsync(seed, member.UserId, 15m, BillingPaymentStatus.Failed);
            await BillingTestData.AddRecordAsync(seed, member.UserId, 500m, BillingPaymentStatus.Paid);
            await BillingTestData.AddRecordAsync(seed, member.UserId, 500m, BillingPaymentStatus.Waived);
        }

        await using var db = NewContext();
        var row = (await RecurringBillingService.GetSchedulesAsync(db)).Single();

        Assert.AreEqual(schedule.ScheduleId, row.Schedule.ScheduleId);
        Assert.AreEqual("Pat Member", row.MemberName);
        Assert.AreEqual("Platinum", row.PlanName);
        Assert.AreEqual(75m, row.PlanPrice);
        Assert.AreEqual(PlanBillingFrequency.Quarterly, row.PlanFrequency);
        Assert.AreEqual(45m, row.OutstandingDue);
        Assert.IsFalse(row.DiffersFromPlan);
        Assert.IsNotNull(plan);
    }

    [TestMethod]
    public async Task GetSchedules_RemovedPlanAndMemberFallBackToTheAgreementItself()
    {
        await using (var seed = NewContext())
        {
            await BillingTestData.AddScheduleAsync(seed, 424242, 515151, 33m, PlanBillingFrequency.Weekly);
        }

        await using var db = NewContext();
        var row = (await RecurringBillingService.GetSchedulesAsync(db)).Single();

        Assert.AreEqual("Unknown member", row.MemberName);
        Assert.AreEqual("Removed plan", row.PlanName);
        Assert.AreEqual(33m, row.PlanPrice);
        Assert.AreEqual(PlanBillingFrequency.Weekly, row.PlanFrequency);
        Assert.AreEqual(0m, row.OutstandingDue);
        Assert.IsFalse(row.DiffersFromPlan);
    }

    [TestMethod]
    public async Task GetSchedules_ReportsWhenTheAgreementNoLongerMatchesThePlan()
    {
        var (_, schedule, plan) = await AddDueAsync(50m, PlanBillingFrequency.Monthly);
        await using (var seed = NewContext())
        {
            var tracked = await seed.MembershipPlans.SingleAsync();
            tracked.Price = 60m;
            await seed.SaveChangesAsync();
        }

        await using var db = NewContext();
        var row = (await RecurringBillingService.GetSchedulesAsync(db)).Single();

        Assert.IsTrue(row.DiffersFromPlan);
        Assert.AreEqual(60m, row.PlanPrice);
        Assert.AreEqual(50m, row.Schedule.Amount);
        Assert.IsNotNull(schedule);
        Assert.IsNotNull(plan);
    }

    [TestMethod]
    public async Task GetSchedules_FrequencyChangeAlsoCountsAsDifferent()
    {
        await AddDueAsync(50m, PlanBillingFrequency.Monthly);
        await using (var seed = NewContext())
        {
            var tracked = await seed.MembershipPlans.SingleAsync();
            tracked.BillingFrequency = PlanBillingFrequency.Annually;
            await seed.SaveChangesAsync();
        }

        await using var db = NewContext();
        var row = (await RecurringBillingService.GetSchedulesAsync(db)).Single();

        Assert.IsTrue(row.DiffersFromPlan);
    }

    [TestMethod]
    public async Task GetSchedules_IsDueOnlyForLiveSchedulesWhoseDateHasArrived()
    {
        var today = DateTime.Today;
        var (_, active, _) = await AddDueAsync(next: today);
        var (_, pastDue, _) = await AddDueAsync(status: BillingScheduleStatus.PastDue, next: today.AddDays(-4));
        var (_, future, _) = await AddDueAsync(next: today.AddDays(1));
        var (_, paused, _) = await AddDueAsync(status: BillingScheduleStatus.Paused, next: today.AddDays(-4));
        var (_, cancelled, _) = await AddDueAsync(status: BillingScheduleStatus.Cancelled, next: today.AddDays(-4));
        var (_, laterToday, _) = await AddDueAsync(next: today.AddHours(15));

        await using var db = NewContext();
        var rows = (await RecurringBillingService.GetSchedulesAsync(db)).ToDictionary(r => r.Schedule.ScheduleId, r => r.IsDue);

        Assert.IsTrue(rows[active.ScheduleId]);
        Assert.IsTrue(rows[pastDue.ScheduleId]);
        Assert.IsFalse(rows[future.ScheduleId]);
        Assert.IsFalse(rows[paused.ScheduleId]);
        Assert.IsFalse(rows[cancelled.ScheduleId]);
        Assert.IsTrue(rows[laterToday.ScheduleId]);
    }

    [TestMethod]
    public async Task GetSchedules_NoSchedules_ReturnsEmptyList()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await RecurringBillingService.GetSchedulesAsync(db)).Count);
    }

    // ---- GetEnrollableMembersAsync -------------------------------------------------------------------------

    [TestMethod]
    public async Task GetEnrollable_ListsActiveAndHoldingMembersWithAPlanAndNoLiveSchedule_ByName()
    {
        await using (var seed = NewContext())
        {
            var plan = await BillingTestData.AddPlanAsync(seed);
            await BillingTestData.AddMemberAsync(seed, "Zoe Zane", planId: plan.PlanId);
            await BillingTestData.AddMemberAsync(seed, "Abe Able", MemberMembershipStatus.Holding, plan.PlanId);
            await BillingTestData.AddMemberAsync(seed, "No Plan Nick");
            await BillingTestData.AddMemberAsync(seed, "Inactive Ian", MemberMembershipStatus.Inactive, plan.PlanId);
            var enrolled = await BillingTestData.AddMemberAsync(seed, "Enrolled Eve", planId: plan.PlanId);
            var paused = await BillingTestData.AddMemberAsync(seed, "Paused Pam", planId: plan.PlanId);
            var pastDue = await BillingTestData.AddMemberAsync(seed, "PastDue Pete", planId: plan.PlanId);
            var cancelled = await BillingTestData.AddMemberAsync(seed, "Cancelled Cal", planId: plan.PlanId);
            await BillingTestData.AddScheduleAsync(seed, enrolled.UserId, plan.PlanId);
            await BillingTestData.AddScheduleAsync(seed, paused.UserId, plan.PlanId, status: BillingScheduleStatus.Paused);
            await BillingTestData.AddScheduleAsync(seed, pastDue.UserId, plan.PlanId, status: BillingScheduleStatus.PastDue);
            await BillingTestData.AddScheduleAsync(seed, cancelled.UserId, plan.PlanId, status: BillingScheduleStatus.Cancelled);
        }

        await using var db = NewContext();
        var members = await RecurringBillingService.GetEnrollableMembersAsync(db);

        CollectionAssert.AreEqual(new[] { "Abe Able", "Cancelled Cal", "Zoe Zane" }, members.Select(m => m.Name).ToArray());
        Assert.IsTrue(members.All(m => m.MembershipPlan is not null));
    }

    // ---- EnrollAsync ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Enroll_NonManagers_AreNotAllowed()
    {
        var (member, _, _) = await AddDueAsync(status: BillingScheduleStatus.Cancelled);
        int deskId;
        await using (var seed = NewContext())
        {
            deskId = (await BillingTestData.AddFrontDeskAsync(seed)).UserId;
        }

        await using var db = NewContext();
        foreach (var userId in new[] { deskId, member.UserId, 987654 })
        {
            var result = await RecurringBillingService.EnrollAsync(db, gateway, userId, member.UserId, BillingTestData.GoodCard());

            Assert.AreEqual(ScheduleOutcome.NotAllowed, result.Outcome);
            Assert.AreEqual("Only a manager can set up recurring billing.", result.Message);
        }

        Assert.AreEqual(0, gateway.Tokenized.Count);
    }

    [TestMethod]
    public async Task Enroll_UnknownMember_IsNotFound()
    {
        var manager = await AddManagerAsync();
        await using var db = NewContext();

        var result = await RecurringBillingService.EnrollAsync(db, gateway, manager.UserId, 424242, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.NotFound, result.Outcome);
        Assert.AreEqual("That member could not be found.", result.Message);
    }

    [TestMethod]
    public async Task Enroll_MemberWithoutAPlan_IsInvalid()
    {
        var manager = await AddManagerAsync();
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db, status: MemberMembershipStatus.Inactive);

        var result = await RecurringBillingService.EnrollAsync(db, gateway, manager.UserId, member.UserId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.Invalid, result.Outcome);
        Assert.AreEqual("The member has no membership plan to bill.", result.Message);
    }

    [TestMethod]
    public async Task Enroll_InactiveMembership_IsInvalid()
    {
        var manager = await AddManagerAsync();
        await using var db = NewContext();
        var plan = await BillingTestData.AddPlanAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, status: MemberMembershipStatus.Inactive, planId: plan.PlanId);

        var result = await RecurringBillingService.EnrollAsync(db, gateway, manager.UserId, member.UserId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.Invalid, result.Outcome);
        Assert.AreEqual("The membership is inactive.", result.Message);
    }

    [TestMethod]
    [DataRow(BillingScheduleStatus.Active)]
    [DataRow(BillingScheduleStatus.PastDue)]
    [DataRow(BillingScheduleStatus.Paused)]
    public async Task Enroll_MemberWithALiveSchedule_IsInvalid(BillingScheduleStatus existing)
    {
        var manager = await AddManagerAsync();
        var (member, _, _) = await AddDueAsync(status: existing);
        await using var db = NewContext();

        var result = await RecurringBillingService.EnrollAsync(db, gateway, manager.UserId, member.UserId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.Invalid, result.Outcome);
        Assert.AreEqual("This member already has a recurring billing schedule.", result.Message);
        Assert.AreEqual(0, gateway.Tokenized.Count);
        Assert.AreEqual(1, await db.BillingSchedules.CountAsync());
    }

    [TestMethod]
    public async Task Enroll_InvalidCard_ReturnsTheTokenizerErrorAndStoresNothing()
    {
        var manager = await AddManagerAsync();
        gateway.TokenizeResponse = new TokenizeResult(false, null, null, null, "The card number is not valid.");
        await using var db = NewContext();
        var plan = await BillingTestData.AddPlanAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, planId: plan.PlanId);

        var result = await RecurringBillingService.EnrollAsync(db, gateway, manager.UserId, member.UserId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.InvalidCard, result.Outcome);
        Assert.AreEqual("The card number is not valid.", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingSchedules.CountAsync());
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task Enroll_InvalidCardWithoutAnError_UsesADefaultMessage()
    {
        var manager = await AddManagerAsync();
        gateway.TokenizeResponse = new TokenizeResult(false, null, null, null, null);
        await using var db = NewContext();
        var plan = await BillingTestData.AddPlanAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, planId: plan.PlanId);

        var result = await RecurringBillingService.EnrollAsync(db, gateway, manager.UserId, member.UserId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.InvalidCard, result.Outcome);
        Assert.AreEqual("The card could not be read.", result.Message);
    }

    [TestMethod]
    [DataRow(PlanBillingFrequency.Weekly)]
    [DataRow(PlanBillingFrequency.Monthly)]
    [DataRow(PlanBillingFrequency.Quarterly)]
    [DataRow(PlanBillingFrequency.Annually)]
    public async Task Enroll_CreatesAnActiveScheduleWhoseFirstChargeIsOnePeriodAway(PlanBillingFrequency frequency)
    {
        var manager = await AddManagerAsync();
        var today = DateTime.Today;
        int memberId;
        await using (var seed = NewContext())
        {
            var plan = await BillingTestData.AddPlanAsync(seed, "Gold", 49.5m, frequency);
            memberId = (await BillingTestData.AddMemberAsync(seed, "Pat Member", planId: plan.PlanId)).UserId;
        }

        await using var db = NewContext();
        var result = await RecurringBillingService.EnrollAsync(db, gateway, manager.UserId, memberId, BillingTestData.GoodCard());

        var firstCharge = BillingSchedule.AddPeriod(today, frequency);
        Assert.AreEqual(ScheduleOutcome.Done, result.Outcome);
        Assert.AreEqual($"Pat Member is now billed {Money(49.5m)} {frequency.ToString().ToLowerInvariant()}, starting {firstCharge:MMM d, yyyy}.", result.Message);

        await using var check = NewContext();
        var schedule = await check.BillingSchedules.SingleAsync();
        Assert.AreEqual(memberId, schedule.MemberId);
        Assert.AreEqual(frequency, schedule.Frequency);
        Assert.AreEqual(49.5m, schedule.Amount);
        Assert.AreEqual(today, schedule.StartDate);
        Assert.AreEqual(firstCharge, schedule.NextBillingDate);
        Assert.AreEqual(BillingScheduleStatus.Active, schedule.Status);
        Assert.AreEqual(0, schedule.ConsecutiveFailures);
        Assert.AreEqual("tok_visa_4242_ok", schedule.PaymentToken);
        Assert.AreEqual("Visa", schedule.CardBrand);
        Assert.AreEqual("4242", schedule.CardLast4);
        Assert.AreEqual(manager.UserId, schedule.CreatedByStaffId);

        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual(memberId, notification.UserId);
        Assert.AreEqual("Recurring billing set up", notification.Subject);
        Assert.AreEqual(
            $"Your Gold membership will be billed {Money(49.5m)} {frequency.ToString().ToLowerInvariant()} to your Visa card ending 4242. The first charge is on {firstCharge:MMM d, yyyy}.",
            notification.Body);
        Assert.AreEqual(0, gateway.Charges.Count);
    }

    [TestMethod]
    public async Task Enroll_HoldingMembersAndMembersWithOnlyACancelledScheduleCanEnroll()
    {
        var manager = await AddManagerAsync();
        var (cancelledMember, _, _) = await AddDueAsync(status: BillingScheduleStatus.Cancelled);
        int holdingId;
        await using (var seed = NewContext())
        {
            var plan = await BillingTestData.AddPlanAsync(seed, "Silver");
            holdingId = (await BillingTestData.AddMemberAsync(seed, status: MemberMembershipStatus.Holding, planId: plan.PlanId)).UserId;
        }

        await using var db = NewContext();
        var holding = await RecurringBillingService.EnrollAsync(db, gateway, manager.UserId, holdingId, BillingTestData.GoodCard());
        var again = await RecurringBillingService.EnrollAsync(db, gateway, manager.UserId, cancelledMember.UserId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.Done, holding.Outcome);
        Assert.AreEqual(ScheduleOutcome.Done, again.Outcome);
        Assert.AreEqual(3, await db.BillingSchedules.CountAsync());
    }

    [TestMethod]
    public async Task Enroll_Administrator_IsAllowed()
    {
        int adminId, memberId;
        await using (var seed = NewContext())
        {
            adminId = (await BillingTestData.AddStaffAsync(seed, RoleCatalog.Administrator)).UserId;
            var plan = await BillingTestData.AddPlanAsync(seed);
            memberId = (await BillingTestData.AddMemberAsync(seed, planId: plan.PlanId)).UserId;
        }

        await using var db = NewContext();
        var result = await RecurringBillingService.EnrollAsync(db, gateway, adminId, memberId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.Done, result.Outcome);
    }

    // ---- RunDueAsync ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task RunDue_NonManagers_AreNotAllowedAndNothingIsCharged()
    {
        await AddDueAsync();
        int deskId;
        await using (var seed = NewContext())
        {
            deskId = (await BillingTestData.AddFrontDeskAsync(seed)).UserId;
        }

        await using var db = NewContext();
        var (result, summary) = await RecurringBillingService.RunDueAsync(db, gateway, deskId);

        Assert.AreEqual(ScheduleOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only a manager can run recurring billing.", result.Message);
        Assert.AreEqual(new BillingRunSummary(0, 0, 0, 0m), summary);
        Assert.AreEqual(0, gateway.Charges.Count);
        Assert.AreEqual(0, await db.BillingRecords.CountAsync());
    }

    [TestMethod]
    public async Task RunDue_NothingDue_SaysSo()
    {
        var manager = await AddManagerAsync();
        await AddDueAsync(next: DateTime.Today.AddDays(1));
        await using var db = NewContext();

        var (result, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        Assert.AreEqual(ScheduleOutcome.Done, result.Outcome);
        Assert.AreEqual("No schedules are due.", result.Message);
        Assert.AreEqual(new BillingRunSummary(0, 0, 0, 0m), summary);
        Assert.AreEqual(0, gateway.Charges.Count);
    }

    [TestMethod]
    public async Task RunDue_ChargesADueScheduleRecordsItAndMovesTheDateOnePeriod()
    {
        var manager = await AddManagerAsync();
        var due = DateTime.Today.AddDays(-1);
        var (member, schedule, _) = await AddDueAsync(50m, next: due, token: "tok_visa_4242_ok");
        gateway.ChargeResponse = new GatewayResult(true, "ch_recurring_ref", null);
        await using var db = NewContext();

        var (result, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        Assert.AreEqual(ScheduleOutcome.Done, result.Outcome);
        Assert.AreEqual($"Billing run finished: 1 approved ({Money(50m)}), 0 failed.", result.Message);
        Assert.AreEqual(new BillingRunSummary(1, 1, 0, 50m), summary);
        Assert.AreEqual(("tok_visa_4242_ok", 50m, "USD", "Gold membership (Monthly)"), gateway.Charges.Single());

        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(due.AddMonths(1), saved.NextBillingDate);
        Assert.AreEqual(BillingScheduleStatus.Active, saved.Status);
        Assert.AreEqual(0, saved.ConsecutiveFailures);
        Assert.AreEqual("Paid", saved.LastResult);
        Assert.IsNotNull(saved.LastBilledAt);

        await using var check = NewContext();
        var record = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(member.UserId, record.MemberId);
        Assert.AreEqual(schedule.ScheduleId, record.BillingScheduleId);
        Assert.AreEqual(50m, record.Amount);
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
        Assert.AreEqual("ch_recurring_ref", record.PaymentToken);
        Assert.AreEqual(BillingChargeType.Membership, record.ChargeType);
        Assert.AreEqual("Visa", record.CardBrand);
        Assert.AreEqual("4242", record.CardLast4);
        Assert.AreEqual(manager.UserId, record.RecordedByStaffId);
        Assert.AreEqual($"Payment received: {Money(50m)}", (await check.Notifications.SingleAsync()).Subject);
    }

    [TestMethod]
    public async Task RunDue_ADueTodayScheduleIsIncludedAndTomorrowsIsNot()
    {
        var manager = await AddManagerAsync();
        var (_, today, _) = await AddDueAsync(next: DateTime.Today);
        var (_, tomorrow, _) = await AddDueAsync(next: DateTime.Today.AddDays(1));
        await using var db = NewContext();

        var (_, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        Assert.AreEqual(1, summary.Due);
        Assert.AreEqual(DateTime.Today.AddMonths(1), (await ReloadScheduleAsync(today.ScheduleId)).NextBillingDate);
        Assert.AreEqual(DateTime.Today.AddDays(1), (await ReloadScheduleAsync(tomorrow.ScheduleId)).NextBillingDate);
    }

    [TestMethod]
    public async Task RunDue_SkipsPausedCancelledAndMembersWhoAreNotActive()
    {
        var manager = await AddManagerAsync();
        await AddDueAsync(status: BillingScheduleStatus.Paused);
        await AddDueAsync(status: BillingScheduleStatus.Cancelled);
        await AddDueAsync(memberStatus: MemberMembershipStatus.Holding);
        await AddDueAsync(memberStatus: MemberMembershipStatus.Inactive);
        await using (var seed = NewContext())
        {
            await BillingTestData.AddScheduleAsync(seed, 424242, 1);
        }

        await using var db = NewContext();

        var (result, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        Assert.AreEqual("No schedules are due.", result.Message);
        Assert.AreEqual(0, summary.Due);
        Assert.AreEqual(0, gateway.Charges.Count);
        Assert.AreEqual(0, await db.BillingRecords.CountAsync());
    }

    [TestMethod]
    public async Task RunDue_PastDueSchedulesAreRetried()
    {
        var manager = await AddManagerAsync();
        var (_, schedule, _) = await AddDueAsync(status: BillingScheduleStatus.PastDue, failures: 1);
        await using var db = NewContext();

        var (_, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        Assert.AreEqual(new BillingRunSummary(1, 1, 0, 50m), summary);
        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Active, saved.Status);
        Assert.AreEqual(0, saved.ConsecutiveFailures);
    }

    [TestMethod]
    public async Task RunDue_ASchedulesSeveralPeriodsBehind_CatchesUpOnePeriodPerRun()
    {
        var manager = await AddManagerAsync();
        var start = DateTime.Today.AddMonths(-3).AddDays(-1);
        var (_, schedule, _) = await AddDueAsync(next: start);

        await using (var first = NewContext())
        {
            await RecurringBillingService.RunDueAsync(first, gateway, manager.UserId);
        }

        Assert.AreEqual(start.AddMonths(1), (await ReloadScheduleAsync(schedule.ScheduleId)).NextBillingDate);

        await using (var second = NewContext())
        {
            await RecurringBillingService.RunDueAsync(second, gateway, manager.UserId);
        }

        await using (var third = NewContext())
        {
            await RecurringBillingService.RunDueAsync(third, gateway, manager.UserId);
        }

        Assert.AreEqual(start.AddMonths(3), (await ReloadScheduleAsync(schedule.ScheduleId)).NextBillingDate);
        await using var check = NewContext();
        Assert.AreEqual(3, await check.BillingRecords.CountAsync());
        Assert.AreEqual(3, gateway.Charges.Count);
    }

    [TestMethod]
    public async Task RunDue_ChargesInDateOrderAndEachScheduleAtMostOncePerRun()
    {
        var manager = await AddManagerAsync();
        var today = DateTime.Today;
        await AddDueAsync(next: today.AddDays(-1), token: "tok_visa_1111_ok");
        await AddDueAsync(next: today.AddDays(-10), token: "tok_visa_2222_ok");
        await AddDueAsync(next: today.AddDays(-5), token: "tok_visa_3333_ok");
        await using var db = NewContext();

        var (result, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        CollectionAssert.AreEqual(
            new[] { "tok_visa_2222_ok", "tok_visa_3333_ok", "tok_visa_1111_ok" },
            gateway.Charges.Select(c => c.Token).ToArray());
        Assert.AreEqual(new BillingRunSummary(3, 3, 0, 150m), summary);
        Assert.AreEqual($"Billing run finished: 3 approved ({Money(150m)}), 0 failed.", result.Message);
    }

    [TestMethod]
    public async Task RunDue_OnlyScheduleId_ChargesJustThatSchedule()
    {
        var manager = await AddManagerAsync();
        var (_, target, _) = await AddDueAsync(token: "tok_visa_1111_ok");
        var (_, other, _) = await AddDueAsync(token: "tok_visa_2222_ok");
        await using var db = NewContext();

        var (_, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId, target.ScheduleId);

        Assert.AreEqual(new BillingRunSummary(1, 1, 0, 50m), summary);
        Assert.AreEqual("tok_visa_1111_ok", gateway.Charges.Single().Token);
        Assert.AreEqual("Paid", (await ReloadScheduleAsync(target.ScheduleId)).LastResult);
        Assert.IsNull((await ReloadScheduleAsync(other.ScheduleId)).LastResult);
    }

    [TestMethod]
    public async Task RunDue_OnlyScheduleIdThatIsNotDue_ChargesNothing()
    {
        var manager = await AddManagerAsync();
        var (_, notDue, _) = await AddDueAsync(next: DateTime.Today.AddDays(5));
        await AddDueAsync();
        await using var db = NewContext();

        var (result, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId, notDue.ScheduleId);

        Assert.AreEqual("No schedules are due.", result.Message);
        Assert.AreEqual(0, summary.Due);
        Assert.AreEqual(0, gateway.Charges.Count);
    }

    [TestMethod]
    public async Task RunDue_Decline_KeepsTheScheduleDueAndCountsTheFailure()
    {
        var manager = await AddManagerAsync();
        var due = DateTime.Today.AddDays(-2);
        var (_, schedule, _) = await AddDueAsync(next: due);
        gateway.ChargeResponse = new GatewayResult(false, null, "The card has insufficient funds.");
        await using var db = NewContext();

        var (result, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        Assert.AreEqual($"Billing run finished: 0 approved ({Money(0m)}), 1 failed.", result.Message);
        Assert.AreEqual(new BillingRunSummary(1, 0, 1, 0m), summary);
        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(due, saved.NextBillingDate);
        Assert.AreEqual(BillingScheduleStatus.PastDue, saved.Status);
        Assert.AreEqual(1, saved.ConsecutiveFailures);
        Assert.AreEqual("Failed: The card has insufficient funds.", saved.LastResult);

        await using var check = NewContext();
        var record = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Failed, record.PaymentStatus);
        Assert.AreEqual(schedule.ScheduleId, record.BillingScheduleId);
        Assert.AreEqual(1, await BillingService.CountFailedAlertsAsync(check));
        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual($"Payment failed: {Money(50m)}", notification.Subject);
        Assert.DoesNotContain("paused", notification.Body);
    }

    [TestMethod]
    public async Task RunDue_ThirdFailureInARow_PausesTheScheduleAndTellsTheMember()
    {
        var manager = await AddManagerAsync();
        var (_, schedule, _) = await AddDueAsync(status: BillingScheduleStatus.PastDue, failures: BillingSchedule.MaxFailedAttempts - 1);
        gateway.ChargeResponse = new GatewayResult(false, null, "The card has expired.");
        await using var db = NewContext();

        await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Paused, saved.Status);
        Assert.AreEqual(BillingSchedule.MaxFailedAttempts, saved.ConsecutiveFailures);
        await using var check = NewContext();
        var notification = await check.Notifications.SingleAsync();
        StringAssert.EndsWith(notification.Body, " Automatic billing has been paused after repeated failures, so please contact the front desk.");

        // A paused schedule is not picked up by the next run.
        var (_, again) = await RecurringBillingService.RunDueAsync(check, gateway, manager.UserId);
        Assert.AreEqual(0, again.Due);
    }

    [TestMethod]
    public async Task RunDue_FailureReasonLongerThanTheColumn_IsCutInLastResult()
    {
        var manager = await AddManagerAsync();
        var (_, schedule, _) = await AddDueAsync();
        gateway.ChargeResponse = new GatewayResult(false, null, new string('z', 200));
        await using var db = NewContext();

        await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(200, saved.LastResult!.Length);
        Assert.StartsWith("Failed: zzz", saved.LastResult);
    }

    [TestMethod]
    public async Task RunDue_MixedResults_AreSummarisedSeparately()
    {
        var manager = await AddManagerAsync();
        var today = DateTime.Today;
        await AddDueAsync(price: 30m, next: today.AddDays(-3), token: "tok_visa_4242_ok");
        await AddDueAsync(price: 45m, next: today.AddDays(-2), token: "tok_visa_0002_declined");
        gateway.ChargeResponder = (token, _) => token.EndsWith("declined")
            ? new GatewayResult(false, null, "The card was declined by the issuing bank.")
            : new GatewayResult(true, "ch_ok", null);
        await using var db = NewContext();

        var (result, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        Assert.AreEqual(new BillingRunSummary(2, 1, 1, 30m), summary);
        Assert.AreEqual($"Billing run finished: 1 approved ({Money(30m)}), 1 failed.", result.Message);
    }

    [TestMethod]
    public async Task RunDue_PlanThatNoLongerExists_StillBillsUnderAGenericDescription()
    {
        var manager = await AddManagerAsync();
        await using (var seed = NewContext())
        {
            var member = await BillingTestData.AddMemberAsync(seed);
            await BillingTestData.AddScheduleAsync(seed, member.UserId, 515151, 20m, PlanBillingFrequency.Weekly);
        }

        await using var db = NewContext();
        var (_, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        Assert.AreEqual(new BillingRunSummary(1, 1, 0, 20m), summary);
        Assert.AreEqual("Membership membership (Weekly)", gateway.Charges.Single().Description);
    }

    [TestMethod]
    public async Task RunDue_ScheduleClaimedByAnotherRunMeanwhile_IsSkippedWithoutCharging()
    {
        var manager = await AddManagerAsync();
        var today = DateTime.Today;
        var (_, first, _) = await AddDueAsync(next: today.AddDays(-5), token: "tok_visa_1111_ok");
        var (_, second, _) = await AddDueAsync(next: today.AddDays(-1), token: "tok_visa_2222_ok");
        var bumped = false;
        gateway.OnCharge = async () =>
        {
            if (bumped)
            {
                return;
            }

            bumped = true;
            await using var other = NewContext();
            await other.BillingSchedules.Where(s => s.ScheduleId == second.ScheduleId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastResult, "Processing elsewhere"));
        };
        await using var db = NewContext();

        var (result, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        Assert.AreEqual(new BillingRunSummary(2, 1, 0, 50m), summary);
        Assert.AreEqual($"Billing run finished: 1 approved ({Money(50m)}), 0 failed, 1 skipped because another run had them.", result.Message);
        Assert.AreEqual(1, gateway.Charges.Count);
        Assert.AreEqual("tok_visa_1111_ok", gateway.Charges[0].Token);
        Assert.AreEqual("Paid", (await ReloadScheduleAsync(first.ScheduleId)).LastResult);
        var skipped = await ReloadScheduleAsync(second.ScheduleId);
        Assert.AreEqual("Processing elsewhere", skipped.LastResult);
        Assert.AreEqual(today.AddDays(-1), skipped.NextBillingDate);
        await using var check = NewContext();
        Assert.AreEqual(1, await check.BillingRecords.CountAsync());
    }

    [TestMethod]
    public async Task RunDue_ScheduleChangedDuringTheCharge_IsCountedFailedAndNothingIsMarkedPaid()
    {
        var manager = await AddManagerAsync();
        var due = DateTime.Today.AddDays(-1);
        var (_, schedule, _) = await AddDueAsync(next: due);
        gateway.OnCharge = async () =>
        {
            await using var other = NewContext();
            await other.BillingSchedules.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastResult, "edited elsewhere"));
        };
        await using var db = NewContext();

        var (result, summary) = await RecurringBillingService.RunDueAsync(db, gateway, manager.UserId);

        Assert.AreEqual(new BillingRunSummary(1, 0, 1, 0m), summary);
        Assert.AreEqual($"Billing run finished: 0 approved ({Money(0m)}), 1 failed.", result.Message);
        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(due, saved.NextBillingDate);
        Assert.AreEqual("edited elsewhere", saved.LastResult);
        await using var check = NewContext();
        var record = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Pending, record.PaymentStatus);
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    // ---- ApplyResult (internal) ----------------------------------------------------------------------------

    [TestMethod]
    [DataRow(PlanBillingFrequency.Weekly)]
    [DataRow(PlanBillingFrequency.Monthly)]
    [DataRow(PlanBillingFrequency.Quarterly)]
    [DataRow(PlanBillingFrequency.Annually)]
    public void ApplyResult_Success_AdvancesFromTheDatePartAndResetsFailures(PlanBillingFrequency frequency)
    {
        var next = new DateTime(2026, 1, 31, 15, 30, 0);
        var schedule = new BillingSchedule
        {
            Frequency = frequency,
            NextBillingDate = next,
            Status = BillingScheduleStatus.PastDue,
            ConsecutiveFailures = 2,
            LastResult = "Failed: x"
        };

        RecurringBillingService.ApplyResult(schedule, true, null);

        Assert.AreEqual(BillingSchedule.AddPeriod(next.Date, frequency), schedule.NextBillingDate);
        Assert.AreEqual(TimeSpan.Zero, schedule.NextBillingDate.TimeOfDay);
        Assert.AreEqual(0, schedule.ConsecutiveFailures);
        Assert.AreEqual(BillingScheduleStatus.Active, schedule.Status);
        Assert.AreEqual("Paid", schedule.LastResult);
        Assert.IsTrue(schedule.LastBilledAt >= DateTime.UtcNow.AddMinutes(-1) && schedule.LastBilledAt <= DateTime.UtcNow.AddMinutes(1));
    }

    [TestMethod]
    [DataRow(0, 1, BillingScheduleStatus.PastDue)]
    [DataRow(1, 2, BillingScheduleStatus.PastDue)]
    [DataRow(2, 3, BillingScheduleStatus.Paused)]
    [DataRow(7, 8, BillingScheduleStatus.Paused)]
    public void ApplyResult_Failure_CountsFailuresAndPausesAtTheLimit(int before, int after, BillingScheduleStatus status)
    {
        var next = new DateTime(2026, 3, 1);
        var schedule = new BillingSchedule { NextBillingDate = next, ConsecutiveFailures = before };

        RecurringBillingService.ApplyResult(schedule, false, "Card declined");

        Assert.AreEqual(after, schedule.ConsecutiveFailures);
        Assert.AreEqual(status, schedule.Status);
        Assert.AreEqual("Failed: Card declined", schedule.LastResult);
        Assert.AreEqual(next, schedule.NextBillingDate);
        Assert.IsNotNull(schedule.LastBilledAt);
    }

    [TestMethod]
    public void ApplyResult_FailureWithoutAReason_HasAnEmptyReason()
    {
        var schedule = new BillingSchedule();

        RecurringBillingService.ApplyResult(schedule, false, null);

        Assert.AreEqual("Failed: ", schedule.LastResult);
    }

    [TestMethod]
    public void ApplyResult_LongFailureReason_IsCutTo200Characters()
    {
        var schedule = new BillingSchedule();

        RecurringBillingService.ApplyResult(schedule, false, new string('q', 500));

        Assert.AreEqual(200, schedule.LastResult!.Length);
    }

    // ---- SetStatusAsync ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task SetStatus_NonManagers_AreNotAllowed()
    {
        var (member, schedule, _) = await AddDueAsync();
        await using var db = NewContext();

        var result = await RecurringBillingService.SetStatusAsync(db, member.UserId, schedule.ScheduleId, BillingScheduleStatus.Paused);

        Assert.AreEqual(ScheduleOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only a manager can change a billing schedule.", result.Message);
        Assert.AreEqual(BillingScheduleStatus.Active, (await ReloadScheduleAsync(schedule.ScheduleId)).Status);
    }

    [TestMethod]
    public async Task SetStatus_UnknownSchedule_IsNotFound()
    {
        var manager = await AddManagerAsync();
        await using var db = NewContext();

        var result = await RecurringBillingService.SetStatusAsync(db, manager.UserId, 424242, BillingScheduleStatus.Paused);

        Assert.AreEqual(ScheduleOutcome.NotFound, result.Outcome);
        Assert.AreEqual("That schedule could not be found.", result.Message);
    }

    [TestMethod]
    [DataRow(BillingScheduleStatus.Active)]
    [DataRow(BillingScheduleStatus.Paused)]
    [DataRow(BillingScheduleStatus.Cancelled)]
    public async Task SetStatus_CancelledSchedule_CannotBeChanged(BillingScheduleStatus target)
    {
        var manager = await AddManagerAsync();
        var (_, schedule, _) = await AddDueAsync(status: BillingScheduleStatus.Cancelled);
        await using var db = NewContext();

        var result = await RecurringBillingService.SetStatusAsync(db, manager.UserId, schedule.ScheduleId, target);

        Assert.AreEqual(ScheduleOutcome.Invalid, result.Outcome);
        Assert.AreEqual("A cancelled schedule can't be changed. Set up a new one instead.", result.Message);
        Assert.AreEqual(BillingScheduleStatus.Cancelled, (await ReloadScheduleAsync(schedule.ScheduleId)).Status);
    }

    [TestMethod]
    public async Task SetStatus_Pause_PausesAndNotifiesTheMember()
    {
        var manager = await AddManagerAsync();
        var (member, schedule, _) = await AddDueAsync(failures: 1);
        await using var db = NewContext();

        var result = await RecurringBillingService.SetStatusAsync(db, manager.UserId, schedule.ScheduleId, BillingScheduleStatus.Paused);

        Assert.AreEqual(ScheduleOutcome.Done, result.Outcome);
        Assert.AreEqual("Schedule updated.", result.Message);
        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Paused, saved.Status);
        Assert.AreEqual(1, saved.ConsecutiveFailures);
        await using var check = NewContext();
        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual(member.UserId, notification.UserId);
        Assert.AreEqual("Recurring billing paused", notification.Subject);
        Assert.AreEqual("Automatic billing for your membership has been paused. Contact the front desk with any questions.", notification.Body);
    }

    [TestMethod]
    public async Task SetStatus_Cancel_CancelsAndNotifiesTheMember()
    {
        var manager = await AddManagerAsync();
        var (_, schedule, _) = await AddDueAsync();
        await using var db = NewContext();

        var result = await RecurringBillingService.SetStatusAsync(db, manager.UserId, schedule.ScheduleId, BillingScheduleStatus.Cancelled);

        Assert.AreEqual(ScheduleOutcome.Done, result.Outcome);
        Assert.AreEqual(BillingScheduleStatus.Cancelled, (await ReloadScheduleAsync(schedule.ScheduleId)).Status);
        await using var check = NewContext();
        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual("Recurring billing stopped", notification.Subject);
        Assert.AreEqual("Automatic billing for your membership has been cancelled.", notification.Body);
    }

    [TestMethod]
    public async Task SetStatus_Resume_ReactivatesClearsFailuresAndNamesTheNextChargeDate()
    {
        var manager = await AddManagerAsync();
        var next = DateTime.Today.AddDays(9);
        var (_, schedule, _) = await AddDueAsync(status: BillingScheduleStatus.Paused, failures: 3, next: next);
        await using var db = NewContext();

        var result = await RecurringBillingService.SetStatusAsync(db, manager.UserId, schedule.ScheduleId, BillingScheduleStatus.Active);

        Assert.AreEqual(ScheduleOutcome.Done, result.Outcome);
        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Active, saved.Status);
        Assert.AreEqual(0, saved.ConsecutiveFailures);
        await using var check = NewContext();
        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual("Recurring billing resumed", notification.Subject);
        Assert.AreEqual($"Automatic billing for your membership has resumed. The next charge is on {next:MMM d, yyyy}.", notification.Body);
    }

    [TestMethod]
    public async Task SetStatus_PastDueCannotBeSetDirectly_AndNothingChanges()
    {
        var manager = await AddManagerAsync();
        var (_, schedule, _) = await AddDueAsync();
        await using var db = NewContext();

        var result = await RecurringBillingService.SetStatusAsync(db, manager.UserId, schedule.ScheduleId, BillingScheduleStatus.PastDue);

        Assert.AreEqual(ScheduleOutcome.Invalid, result.Outcome);
        Assert.AreEqual("That status can't be set directly.", result.Message);
        Assert.AreEqual(BillingScheduleStatus.Active, (await ReloadScheduleAsync(schedule.ScheduleId)).Status);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task SetStatus_ChangedByAnotherUserMeanwhile_ReturnsConflict()
    {
        var manager = await AddManagerAsync();
        var (_, schedule, _) = await AddDueAsync();
        var hook = new BillingSaveHook
        {
            Before = async (_, _) =>
            {
                await using var other = NewContext();
                await other.BillingSchedules.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastResult, "edited elsewhere"));
            }
        };
        await using var sample = NewContext();
        await using var db = BillingTestData.ContextWith(sample, hook);

        var result = await RecurringBillingService.SetStatusAsync(db, manager.UserId, schedule.ScheduleId, BillingScheduleStatus.Paused);

        Assert.AreEqual(ScheduleOutcome.Conflict, result.Outcome);
        Assert.AreEqual("The schedule was changed by someone else. Reload and try again.", result.Message);
        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(BillingScheduleStatus.Active, saved.Status);
        Assert.AreEqual("edited elsewhere", saved.LastResult);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    // ---- SyncToPlanAsync -----------------------------------------------------------------------------------

    [TestMethod]
    public async Task SyncToPlan_NonManagers_AreNotAllowed()
    {
        var (member, schedule, _) = await AddDueAsync();
        await using var db = NewContext();

        var result = await RecurringBillingService.SyncToPlanAsync(db, member.UserId, schedule.ScheduleId);

        Assert.AreEqual(ScheduleOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only a manager can change a billing schedule.", result.Message);
    }

    [TestMethod]
    public async Task SyncToPlan_UnknownOrCancelledSchedule_IsNotFound()
    {
        var manager = await AddManagerAsync();
        var (_, cancelled, _) = await AddDueAsync(status: BillingScheduleStatus.Cancelled);
        await using var db = NewContext();

        var missing = await RecurringBillingService.SyncToPlanAsync(db, manager.UserId, 424242);
        var gone = await RecurringBillingService.SyncToPlanAsync(db, manager.UserId, cancelled.ScheduleId);

        Assert.AreEqual(ScheduleOutcome.NotFound, missing.Outcome);
        Assert.AreEqual("That schedule could not be found.", missing.Message);
        Assert.AreEqual(ScheduleOutcome.NotFound, gone.Outcome);
    }

    [TestMethod]
    public async Task SyncToPlan_MemberWithoutAPlan_IsInvalid()
    {
        var manager = await AddManagerAsync();
        BillingSchedule schedule;
        await using (var seed = NewContext())
        {
            var member = await BillingTestData.AddMemberAsync(seed);
            schedule = await BillingTestData.AddScheduleAsync(seed, member.UserId, 515151);
        }

        await using var db = NewContext();
        var result = await RecurringBillingService.SyncToPlanAsync(db, manager.UserId, schedule.ScheduleId);

        Assert.AreEqual(ScheduleOutcome.Invalid, result.Outcome);
        Assert.AreEqual("The member no longer has a membership plan.", result.Message);
    }

    [TestMethod]
    public async Task SyncToPlan_ScheduleForAMissingMember_IsInvalid()
    {
        var manager = await AddManagerAsync();
        BillingSchedule schedule;
        await using (var seed = NewContext())
        {
            schedule = await BillingTestData.AddScheduleAsync(seed, 424242, 515151);
        }

        await using var db = NewContext();
        var result = await RecurringBillingService.SyncToPlanAsync(db, manager.UserId, schedule.ScheduleId);

        Assert.AreEqual(ScheduleOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task SyncToPlan_CopiesTheCurrentPlanAndNotifiesTheMember()
    {
        var manager = await AddManagerAsync();
        var next = DateTime.Today.AddDays(4);
        var (member, schedule, oldPlan) = await AddDueAsync(50m, PlanBillingFrequency.Monthly, status: BillingScheduleStatus.Paused, next: next);
        int newPlanId;
        await using (var seed = NewContext())
        {
            var newPlan = await BillingTestData.AddPlanAsync(seed, "Platinum", 99.99m, PlanBillingFrequency.Annually);
            newPlanId = newPlan.PlanId;
            var tracked = await seed.Members.SingleAsync(m => m.UserId == member.UserId);
            tracked.MembershipPlanId = newPlanId;
            await seed.SaveChangesAsync();
        }

        await using var db = NewContext();
        var result = await RecurringBillingService.SyncToPlanAsync(db, manager.UserId, schedule.ScheduleId);

        Assert.AreEqual(ScheduleOutcome.Done, result.Outcome);
        Assert.AreEqual($"Schedule now follows the Platinum plan: {Money(99.99m)} annually.", result.Message);
        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual(newPlanId, saved.PlanId);
        Assert.AreNotEqual(oldPlan.PlanId, saved.PlanId);
        Assert.AreEqual(99.99m, saved.Amount);
        Assert.AreEqual(PlanBillingFrequency.Annually, saved.Frequency);
        Assert.AreEqual(BillingScheduleStatus.Paused, saved.Status);
        Assert.AreEqual(next, saved.NextBillingDate);

        await using var check = NewContext();
        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual("Your billing amount changed", notification.Subject);
        Assert.AreEqual(
            $"Your recurring billing now follows the Platinum plan: {Money(99.99m)} annually, starting with the charge on {next:MMM d, yyyy}.",
            notification.Body);
    }

    [TestMethod]
    public async Task SyncToPlan_ChangedByAnotherUserMeanwhile_ReturnsConflict()
    {
        var manager = await AddManagerAsync();
        var (_, schedule, _) = await AddDueAsync();
        await using (var seed = NewContext())
        {
            (await seed.MembershipPlans.SingleAsync()).Price = 60m;
            await seed.SaveChangesAsync();
        }

        var hook = new BillingSaveHook
        {
            Before = async (_, _) =>
            {
                await using var other = NewContext();
                await other.BillingSchedules.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastResult, "edited elsewhere"));
            }
        };
        await using var sample = NewContext();
        await using var db = BillingTestData.ContextWith(sample, hook);

        var result = await RecurringBillingService.SyncToPlanAsync(db, manager.UserId, schedule.ScheduleId);

        Assert.AreEqual(ScheduleOutcome.Conflict, result.Outcome);
        Assert.AreEqual("The schedule was changed by someone else. Reload and try again.", result.Message);
    }

    // ---- UpdatePaymentMethodAsync --------------------------------------------------------------------------

    [TestMethod]
    public async Task UpdatePaymentMethod_NonManagers_AreNotAllowed()
    {
        var (member, schedule, _) = await AddDueAsync();
        await using var db = NewContext();

        var result = await RecurringBillingService.UpdatePaymentMethodAsync(db, gateway, member.UserId, schedule.ScheduleId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only a manager can change a billing schedule.", result.Message);
        Assert.AreEqual(0, gateway.Tokenized.Count);
    }

    [TestMethod]
    public async Task UpdatePaymentMethod_UnknownOrCancelledSchedule_IsNotFound()
    {
        var manager = await AddManagerAsync();
        var (_, cancelled, _) = await AddDueAsync(status: BillingScheduleStatus.Cancelled);
        await using var db = NewContext();

        var missing = await RecurringBillingService.UpdatePaymentMethodAsync(db, gateway, manager.UserId, 424242, BillingTestData.GoodCard());
        var gone = await RecurringBillingService.UpdatePaymentMethodAsync(db, gateway, manager.UserId, cancelled.ScheduleId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.NotFound, missing.Outcome);
        Assert.AreEqual("That schedule could not be found.", missing.Message);
        Assert.AreEqual(ScheduleOutcome.NotFound, gone.Outcome);
        Assert.AreEqual(0, gateway.Tokenized.Count);
    }

    [TestMethod]
    public async Task UpdatePaymentMethod_InvalidCard_ReturnsTheErrorAndKeepsTheOldCard()
    {
        var manager = await AddManagerAsync();
        var (_, schedule, _) = await AddDueAsync(status: BillingScheduleStatus.Paused, failures: 3, token: "tok_visa_1111_ok");
        gateway.TokenizeResponse = new TokenizeResult(false, null, null, null, "The expiry date is not valid.");
        await using var db = NewContext();

        var result = await RecurringBillingService.UpdatePaymentMethodAsync(db, gateway, manager.UserId, schedule.ScheduleId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.InvalidCard, result.Outcome);
        Assert.AreEqual("The expiry date is not valid.", result.Message);
        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual("tok_visa_1111_ok", saved.PaymentToken);
        Assert.AreEqual(BillingScheduleStatus.Paused, saved.Status);
        Assert.AreEqual(3, saved.ConsecutiveFailures);
    }

    [TestMethod]
    public async Task UpdatePaymentMethod_InvalidCardWithoutAnError_UsesADefaultMessage()
    {
        var manager = await AddManagerAsync();
        var (_, schedule, _) = await AddDueAsync();
        gateway.TokenizeResponse = new TokenizeResult(false, null, null, null, null);
        await using var db = NewContext();

        var result = await RecurringBillingService.UpdatePaymentMethodAsync(db, gateway, manager.UserId, schedule.ScheduleId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.InvalidCard, result.Outcome);
        Assert.AreEqual("The card could not be read.", result.Message);
    }

    [TestMethod]
    public async Task UpdatePaymentMethod_ReplacesTheCardClearsFailuresAndResumesBilling()
    {
        var manager = await AddManagerAsync();
        var (member, schedule, _) = await AddDueAsync(status: BillingScheduleStatus.Paused, failures: 3, token: "tok_visa_1111_ok");
        gateway.TokenizeResponse = new TokenizeResult(true, "tok_mastercard_4444_ok", "Mastercard", "4444", null);
        await using var db = NewContext();

        var result = await RecurringBillingService.UpdatePaymentMethodAsync(db, gateway, manager.UserId, schedule.ScheduleId, BillingTestData.GoodCard("5555555555554444"));

        Assert.AreEqual(ScheduleOutcome.Done, result.Outcome);
        Assert.AreEqual("Payment method updated to Mastercard ending 4444.", result.Message);
        var saved = await ReloadScheduleAsync(schedule.ScheduleId);
        Assert.AreEqual("tok_mastercard_4444_ok", saved.PaymentToken);
        Assert.AreEqual("Mastercard", saved.CardBrand);
        Assert.AreEqual("4444", saved.CardLast4);
        Assert.AreEqual(0, saved.ConsecutiveFailures);
        Assert.AreEqual(BillingScheduleStatus.Active, saved.Status);
        Assert.AreEqual("Payment method updated", saved.LastResult);

        await using var check = NewContext();
        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual(member.UserId, notification.UserId);
        Assert.AreEqual("Payment method updated", notification.Subject);
        Assert.AreEqual("The card used for your membership billing is now your Mastercard card ending 4444.", notification.Body);
    }

    [TestMethod]
    public async Task UpdatePaymentMethod_ChangedByAnotherUserMeanwhile_ReturnsConflict()
    {
        var manager = await AddManagerAsync();
        var (_, schedule, _) = await AddDueAsync(token: "tok_visa_1111_ok");
        var hook = new BillingSaveHook
        {
            Before = async (_, _) =>
            {
                await using var other = NewContext();
                await other.BillingSchedules.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastResult, "edited elsewhere"));
            }
        };
        await using var sample = NewContext();
        await using var db = BillingTestData.ContextWith(sample, hook);

        var result = await RecurringBillingService.UpdatePaymentMethodAsync(db, gateway, manager.UserId, schedule.ScheduleId, BillingTestData.GoodCard());

        Assert.AreEqual(ScheduleOutcome.Conflict, result.Outcome);
        Assert.AreEqual("The schedule was changed by someone else. Reload and try again.", result.Message);
        Assert.AreEqual("tok_visa_1111_ok", (await ReloadScheduleAsync(schedule.ScheduleId)).PaymentToken);
    }
}
