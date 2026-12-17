using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;
using WCTests.Infrastructure;
using static WCTests.Membership.MembershipTestData;

namespace WCTests.Membership;

// A manager approving or rejecting a pending request.
[TestClass]
public sealed class MembershipDecisionTests : DbTestBase
{
    private const string ConflictMessage = "This request was changed by someone else. Reload and check its current state.";

    private sealed record Seed(MembershipPlan Plan, Member Member, Staff Manager);

    private async Task<Seed> SeedAsync(MemberMembershipStatus status = MemberMembershipStatus.Active, string managerName = "Maria Manager")
    {
        await using var db = NewContext();
        var plan = await AddPlanAsync(db, "Gold", 50m, tier: 2);
        var member = await AddMemberAsync(db, plan, status);
        var manager = await BillingTestData.AddManagerAsync(db, managerName);
        return new Seed(plan, member, manager);
    }

    private async Task<MembershipRequest> PendingAsync(
        Seed seed, MembershipRequestType type = MembershipRequestType.Hold, DateTime? effective = null, DateTime? end = null,
        int? toPlanId = null, decimal before = 0m, decimal after = 0m, decimal fee = 0m)
    {
        await using var db = NewContext();
        return await AddRequestAsync(db, seed.Member.UserId, type, MembershipRequestStatus.Pending, effective ?? Today.AddDays(5),
            end, seed.Plan.PlanId, toPlanId, before, after, fee);
    }

    private async Task<MembershipResult> DecideAsync(int actingId, int requestId, bool approve, string? note)
    {
        await using var db = NewContext();
        return await MembershipChangeService.DecideAsync(db, actingId, requestId, approve, note);
    }

    private async Task<MembershipRequest> ReloadAsync(int requestId)
    {
        await using var db = NewContext();
        return await db.MembershipRequests.AsNoTracking().SingleAsync(r => r.RequestId == requestId);
    }

    private async Task<Member> ReloadMemberAsync(int id)
    {
        await using var db = NewContext();
        return await db.Members.AsNoTracking().SingleAsync(m => m.UserId == id);
    }

    private async Task<List<Notification>> NoticesAsync(int userId)
    {
        await using var db = NewContext();
        return await NotificationsAsync(db, userId);
    }

    // ---- Authorization and lookups --------------------------------------------------------------------------

    [TestMethod]
    public async Task Decide_ByAMember_IsNotAllowedAndNothingChanges()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(15));

        var result = await DecideAsync(seed.Member.UserId, request.RequestId, true, null);

        Assert.AreEqual(MembershipOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only a manager can approve or reject membership requests.", result.Message);
        Assert.AreEqual(MembershipRequestStatus.Pending, (await ReloadAsync(request.RequestId)).Status);
    }

    [TestMethod]
    public async Task Decide_ByFrontDeskStaff_IsNotAllowed()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(15));
        Staff frontDesk;
        await using (var db = NewContext())
        {
            frontDesk = await BillingTestData.AddFrontDeskAsync(db);
        }

        var result = await DecideAsync(frontDesk.UserId, request.RequestId, true, null);

        Assert.AreEqual(MembershipOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual(MembershipRequestStatus.Pending, (await ReloadAsync(request.RequestId)).Status);
    }

    [TestMethod]
    public async Task Decide_ByAnUnknownUser_IsNotAllowed()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(15));

        var result = await DecideAsync(987654, request.RequestId, false, "No thanks");

        Assert.AreEqual(MembershipOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    public async Task Decide_UnknownRequest_IsNotFound()
    {
        var seed = await SeedAsync();

        var result = await DecideAsync(seed.Manager.UserId, 555555, true, null);

        Assert.AreEqual(MembershipOutcome.NotFound, result.Outcome);
        Assert.AreEqual("That request could not be found.", result.Message);
    }

    [TestMethod]
    [DataRow(MembershipRequestStatus.Approved)]
    [DataRow(MembershipRequestStatus.InEffect)]
    [DataRow(MembershipRequestStatus.Completed)]
    [DataRow(MembershipRequestStatus.Rejected)]
    [DataRow(MembershipRequestStatus.Withdrawn)]
    public async Task Decide_RequestNotPending_IsInvalid(MembershipRequestStatus status)
    {
        var seed = await SeedAsync();
        MembershipRequest request;
        await using (var db = NewContext())
        {
            request = await AddRequestAsync(db, seed.Member.UserId, status: status, effective: Today.AddDays(5), end: Today.AddDays(15));
        }

        var result = await DecideAsync(seed.Manager.UserId, request.RequestId, true, "ok");

        Assert.AreEqual(MembershipOutcome.Invalid, result.Outcome);
        Assert.AreEqual("This request has already been decided or withdrawn.", result.Message);
        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(status, saved.Status);
        Assert.IsNull(saved.DecidedById);
        Assert.AreEqual(0, (await NoticesAsync(seed.Member.UserId)).Count);
    }

    [TestMethod]
    public async Task Decide_AnAdministrator_MayDecide()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(15));
        Staff admin;
        await using (var db = NewContext())
        {
            admin = await BillingTestData.AddStaffAsync(db, RoleCatalog.Administrator, name: "Ada Admin");
        }

        var result = await DecideAsync(admin.UserId, request.RequestId, true, null);

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(admin.UserId, saved.DecidedById);
        Assert.AreEqual("Ada Admin", saved.DecidedByName);
    }

    // ---- Rejecting ------------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("ab")]
    [DataRow("  ab  ")]
    public async Task Reject_WithoutARealReason_IsInvalidAndLeavesTheRequestPending(string? note)
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(15));

        var result = await DecideAsync(seed.Manager.UserId, request.RequestId, false, note);

        Assert.AreEqual(MembershipOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Give a short reason for rejecting the request.", result.Message);
        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Pending, saved.Status);
        Assert.IsNull(saved.DecidedById);
        Assert.IsNull(saved.DecidedByName);
        Assert.AreEqual(0, (await NoticesAsync(seed.Member.UserId)).Count);
    }

    [TestMethod]
    public async Task Reject_WithAThreeCharacterReason_IsRecordedAndTheMemberIsTold()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(15));
        var before = DateTime.UtcNow.AddMinutes(-1);

        var result = await DecideAsync(seed.Manager.UserId, request.RequestId, false, "  too  ");

        Assert.AreEqual(MembershipOutcome.Rejected, result.Outcome);
        Assert.AreEqual("Request rejected.", result.Message);
        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Rejected, saved.Status);
        Assert.AreEqual("too", saved.DecisionNote);
        Assert.AreEqual(seed.Manager.UserId, saved.DecidedById);
        Assert.AreEqual("Maria Manager", saved.DecidedByName);
        Assert.IsTrue(saved.DecidedAt >= before);
        Assert.IsNull(saved.AppliedAt);

        var notice = (await NoticesAsync(seed.Member.UserId)).Single();
        Assert.AreEqual(NotificationCategory.Membership, notice.Category);
        Assert.AreEqual("Membership hold not approved", notice.Subject);
        Assert.AreEqual("A manager did not approve your hold request. Reason: too", notice.Body);
        Assert.AreEqual("/my-membership", notice.LinkUrl);

        await using var check = NewContext();
        var modified = await check.AuditLogs.Where(a => a.Action == "MembershipRequestModified").ToListAsync();
        Assert.AreEqual(1, modified.Count);
        Assert.Contains("Status: Pending → Rejected", modified[0].Details!);
    }

    [TestMethod]
    public async Task Reject_ReasonLongerThan500Characters_IsCutTo500()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(15));

        await DecideAsync(seed.Manager.UserId, request.RequestId, false, new string('n', 650));

        Assert.AreEqual(500, (await ReloadAsync(request.RequestId)).DecisionNote!.Length);
    }

    [TestMethod]
    public async Task Reject_ReasonOfExactly500Characters_IsKeptWhole()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(15));
        var note = new string('n', 500);

        await DecideAsync(seed.Manager.UserId, request.RequestId, false, note);

        Assert.AreEqual(note, (await ReloadAsync(request.RequestId)).DecisionNote);
    }

    [TestMethod]
    public async Task Reject_Cancellation_UsesTheRequestKindInTheNotice()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, MembershipRequestType.Cancellation, Today);

        await DecideAsync(seed.Manager.UserId, request.RequestId, false, "Please stay");

        var notice = (await NoticesAsync(seed.Member.UserId)).Single();
        Assert.AreEqual("Membership cancellation not approved", notice.Subject);
    }

    [TestMethod]
    public async Task Reject_ChangedByAnotherUserMeanwhile_ReturnsConflict()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(15));
        await using var sample = NewContext();
        await using var db = BillingTestData.ContextWith(sample, EditRequestsBeforeFirstSave(NewContext));

        var result = await MembershipChangeService.DecideAsync(db, seed.Manager.UserId, request.RequestId, false, "Not now");

        Assert.AreEqual(MembershipOutcome.Conflict, result.Outcome);
        Assert.AreEqual(ConflictMessage, result.Message);
        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Pending, saved.Status);
        Assert.IsNull(saved.DecisionNote);
        Assert.AreEqual(0, (await NoticesAsync(seed.Member.UserId)).Count);
    }

    // ---- Approving ------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Approve_FutureHold_WaitsForItsDate()
    {
        var seed = await SeedAsync();
        var start = Today.AddDays(5);
        var end = Today.AddDays(50);
        var request = await PendingAsync(seed, effective: start, end: end);

        var result = await DecideAsync(seed.Manager.UserId, request.RequestId, true, null);

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual($"Request approved. The hold starts on {D(start)}.", result.Message);
        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Approved, saved.Status);
        Assert.AreEqual(start, saved.EffectiveDate);
        Assert.AreEqual(end, saved.EndDate);
        Assert.IsNull(saved.DecisionNote);
        Assert.AreEqual("Maria Manager", saved.DecidedByName);
        Assert.AreEqual(MemberMembershipStatus.Active, (await ReloadMemberAsync(seed.Member.UserId)).MembershipStatus);

        var notice = (await NoticesAsync(seed.Member.UserId)).Single();
        Assert.AreEqual("Membership hold approved", notice.Subject);
        Assert.AreEqual($"A manager approved your hold request. The hold starts on {D(start)}.", notice.Body);
    }

    [TestMethod]
    [DataRow("   ")]
    [DataRow("")]
    public async Task Approve_BlankNote_IsStoredAsNull(string note)
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(50));

        await DecideAsync(seed.Manager.UserId, request.RequestId, true, note);

        Assert.IsNull((await ReloadAsync(request.RequestId)).DecisionNote);
    }

    [TestMethod]
    public async Task Approve_ShortNote_IsAcceptedAndTrimmed()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(50));

        await DecideAsync(seed.Manager.UserId, request.RequestId, true, "  ok ");

        Assert.AreEqual("ok", (await ReloadAsync(request.RequestId)).DecisionNote);
    }

    [TestMethod]
    public async Task Approve_LongNote_IsCutTo500()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(50));

        await DecideAsync(seed.Manager.UserId, request.RequestId, true, new string('a', 700));

        Assert.AreEqual(500, (await ReloadAsync(request.RequestId)).DecisionNote!.Length);
    }

    [TestMethod]
    public async Task Approve_HoldDatedToday_StartsAtOnce()
    {
        var seed = await SeedAsync();
        BillingSchedule schedule;
        await using (var db = NewContext())
        {
            schedule = await BillingTestData.AddScheduleAsync(db, seed.Member.UserId, seed.Plan.PlanId, 50m, nextBillingDate: Today.AddDays(9));
        }

        var end = Today.AddDays(40);
        var request = await PendingAsync(seed, effective: Today, end: end);

        var result = await DecideAsync(seed.Manager.UserId, request.RequestId, true, "Fine");

        Assert.AreEqual($"Request approved. Your membership is on hold until {D(end)}.", result.Message);
        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.InEffect, saved.Status);
        Assert.AreEqual(Today, saved.EffectiveDate);
        Assert.AreEqual(end, saved.EndDate);
        Assert.AreEqual(MemberMembershipStatus.Holding, (await ReloadMemberAsync(seed.Member.UserId)).MembershipStatus);
        await using var check = NewContext();
        Assert.AreEqual(BillingScheduleStatus.Paused, (await check.BillingSchedules.AsNoTracking().SingleAsync(s => s.ScheduleId == schedule.ScheduleId)).Status);

        var notices = await NoticesAsync(seed.Member.UserId);
        Assert.AreEqual(2, notices.Count);
        Assert.AreEqual($"A manager approved your hold request. The hold starts on {D(Today)}.", notices[0].Body);
        Assert.AreEqual("Your membership hold has started", notices[1].Subject);
    }

    [TestMethod]
    public async Task Approve_HoldThatWaitedPastItsStart_ShiftsBothDatesByTheSameNumberOfDays()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, effective: Today.AddDays(-3), end: Today.AddDays(27));

        var result = await DecideAsync(seed.Manager.UserId, request.RequestId, true, null);

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(Today, saved.EffectiveDate);
        Assert.AreEqual(Today.AddDays(30), saved.EndDate);
        Assert.AreEqual(MembershipRequestStatus.InEffect, saved.Status);
        Assert.AreEqual($"Request approved. Your membership is on hold until {D(Today.AddDays(30))}.", result.Message);
    }

    [TestMethod]
    public async Task Approve_RequestDatedYesterday_ShiftsByExactlyOneDay()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, effective: Today.AddDays(-1), end: Today.AddDays(19));

        await DecideAsync(seed.Manager.UserId, request.RequestId, true, null);

        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(Today, saved.EffectiveDate);
        Assert.AreEqual(Today.AddDays(20), saved.EndDate);
    }

    [TestMethod]
    public async Task Approve_CancellationWithoutAnEndDate_ShiftsOnlyTheEffectiveDateAndCancelsWithTheFee()
    {
        var seed = await SeedAsync();
        BillingSchedule schedule;
        await using (var db = NewContext())
        {
            schedule = await BillingTestData.AddScheduleAsync(db, seed.Member.UserId, seed.Plan.PlanId, 50m);
        }

        var request = await PendingAsync(seed, MembershipRequestType.Cancellation, Today.AddDays(-2), fee: 25m);

        var result = await DecideAsync(seed.Manager.UserId, request.RequestId, true, "Agreed");

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual($"Request approved. Membership cancelled. An early termination fee of {Money(25m)} was added to the account.", result.Message);
        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(Today, saved.EffectiveDate);
        Assert.IsNull(saved.EndDate);
        Assert.AreEqual(MembershipRequestStatus.Completed, saved.Status);
        Assert.AreEqual(MemberMembershipStatus.Inactive, (await ReloadMemberAsync(seed.Member.UserId)).MembershipStatus);

        await using var check = NewContext();
        var fee = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(25m, fee.Amount);
        Assert.AreEqual("Early termination fee", fee.Description);
        Assert.AreEqual(BillingScheduleStatus.Cancelled, (await check.BillingSchedules.AsNoTracking().SingleAsync(s => s.ScheduleId == schedule.ScheduleId)).Status);
    }

    [TestMethod]
    public async Task Approve_PlanChange_AppliesTheNewPlanAndReportsTheOutcome()
    {
        var seed = await SeedAsync();
        MembershipPlan target;
        await using (var db = NewContext())
        {
            target = await AddPlanAsync(db, "Platinum", 100m, tier: 3);
            await BillingTestData.AddScheduleAsync(db, seed.Member.UserId, seed.Plan.PlanId, 50m, nextBillingDate: Today.AddDays(10));
        }

        var request = await PendingAsync(seed, MembershipRequestType.PlanChange, Today, toPlanId: target.PlanId, before: 50m, after: 100m);

        var result = await DecideAsync(seed.Manager.UserId, request.RequestId, true, null);

        Assert.AreEqual(
            $"Request approved. Plan changed to Platinum. Recurring billing updated and {Money(16.44m)} added for the rest of this period.",
            result.Message);
        Assert.AreEqual(target.PlanId, (await ReloadMemberAsync(seed.Member.UserId)).MembershipPlanId);
        var notices = await NoticesAsync(seed.Member.UserId);
        Assert.AreEqual("Membership plan change approved", notices[0].Subject);
        Assert.AreEqual("Your membership plan was changed", notices[1].Subject);
    }

    [TestMethod]
    public async Task Approve_WhenTheMemberIsNoLongerActive_ReportsThatItWasNotApplied()
    {
        var seed = await SeedAsync(MemberMembershipStatus.Inactive);
        var request = await PendingAsync(seed, effective: Today, end: Today.AddDays(30));

        var result = await DecideAsync(seed.Manager.UserId, request.RequestId, true, null);

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual("Request approved. Approved, but not applied: The membership was not active when the hold was due to start.", result.Message);
        Assert.AreEqual(MembershipRequestStatus.Withdrawn, (await ReloadAsync(request.RequestId)).Status);
        var notices = await NoticesAsync(seed.Member.UserId);
        Assert.AreEqual("Membership hold could not be completed", notices[1].Subject);
        Assert.AreEqual("Approved, but not applied: The membership was not active when the hold was due to start.", notices[1].Body);
    }

    [TestMethod]
    public async Task Approve_ChangedByAnotherUserMeanwhile_ReturnsConflict()
    {
        var seed = await SeedAsync();
        var request = await PendingAsync(seed, end: Today.AddDays(50));
        await using var sample = NewContext();
        await using var db = BillingTestData.ContextWith(sample, EditRequestsBeforeFirstSave(NewContext));

        var result = await MembershipChangeService.DecideAsync(db, seed.Manager.UserId, request.RequestId, true, null);

        Assert.AreEqual(MembershipOutcome.Conflict, result.Outcome);
        Assert.AreEqual(ConflictMessage, result.Message);
        Assert.AreEqual(MembershipRequestStatus.Pending, (await ReloadAsync(request.RequestId)).Status);
        Assert.AreEqual(0, (await NoticesAsync(seed.Member.UserId)).Count);
    }

    [TestMethod]
    public async Task Approve_WhenApplyingLosesARace_StillReportsTheApprovedState()
    {
        var seed = await SeedAsync();
        var end = Today.AddDays(30);
        var request = await PendingAsync(seed, effective: Today, end: end);
        var hook = new BillingSaveHook
        {
            Before = async (call, _) =>
            {
                // Saves: 1 decision, 2 notice, 3 apply.
                if (call == 3)
                {
                    await using var other = NewContext();
                    await other.MembershipRequests.ExecuteUpdateAsync(s => s.SetProperty(r => r.ResultNote, "raced"));
                }
            }
        };
        await using var sample = NewContext();
        await using var db = BillingTestData.ContextWith(sample, hook);

        var result = await MembershipChangeService.DecideAsync(db, seed.Manager.UserId, request.RequestId, true, null);

        Assert.AreEqual(MembershipOutcome.Approved, result.Outcome);
        Assert.AreEqual($"Request approved. The hold starts on {D(Today)}.", result.Message);
        var saved = await ReloadAsync(request.RequestId);
        Assert.AreEqual(MembershipRequestStatus.Approved, saved.Status);
        Assert.AreEqual(MemberMembershipStatus.Active, (await ReloadMemberAsync(seed.Member.UserId)).MembershipStatus);
    }
}
