using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Billing;

[TestClass]
public sealed class BillingAdjustmentServiceTests : DbTestBase
{
    private readonly FakeBillingGateway gateway = new();

    private static string Money(decimal value) => $"{value:C}";

    private sealed record Scene(Member Member, Staff Desk, Staff Manager, BillingRecord Record);

    private async Task<Scene> SeedAsync(
        decimal amount = 100m, BillingPaymentStatus status = BillingPaymentStatus.Paid, decimal adjusted = 0m, decimal refunded = 0m,
        int? guestPassId = null)
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db, "Pat Member");
        var desk = await BillingTestData.AddFrontDeskAsync(db, "Dana Desk");
        var manager = await BillingTestData.AddManagerAsync(db, "Mia Manager");
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, amount, status, adjusted: adjusted, refunded: refunded, guestPassId: guestPassId);
        return new Scene(member, desk, manager, record);
    }

    private async Task<AdjustmentResult> RequestAsync(
        int actingUserId, int transactionId, AdjustmentType type, decimal amount, string reason = "Customer asked for it")
    {
        await using var db = NewContext();
        return await BillingAdjustmentService.RequestAsync(db, gateway, actingUserId, transactionId, type, amount, reason);
    }

    private async Task<AdjustmentResult> DecideAsync(int actingUserId, int adjustmentId, bool approve, string? note = null)
    {
        await using var db = NewContext();
        return await BillingAdjustmentService.DecideAsync(db, gateway, actingUserId, adjustmentId, approve, note);
    }

    private async Task<BillingAdjustment> OnlyAdjustmentAsync()
    {
        await using var check = NewContext();
        return await check.BillingAdjustments.SingleAsync();
    }

    private async Task<BillingRecord> ReloadAsync(int transactionId)
    {
        await using var check = NewContext();
        return await check.BillingRecords.SingleAsync(b => b.TransactionId == transactionId);
    }

    // ---- Describe ------------------------------------------------------------------------------------------

    [TestMethod]
    public void Describe_NamesEachAdjustmentType()
    {
        Assert.AreEqual("Refund", BillingAdjustmentService.Describe(AdjustmentType.Refund));
        Assert.AreEqual("Credit", BillingAdjustmentService.Describe(AdjustmentType.Credit));
        Assert.AreEqual("Fee", BillingAdjustmentService.Describe(AdjustmentType.Fee));
        Assert.AreEqual("Fee", BillingAdjustmentService.Describe((AdjustmentType)42));
    }

    [TestMethod]
    public void MaxFee_IsTenThousand() => Assert.AreEqual(10000m, BillingAdjustmentService.MaxFee);

    // ---- RequestAsync: input validation --------------------------------------------------------------------

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("    ")]
    [DataRow("abcd")]
    [DataRow("  abcd  ")]
    public async Task Request_ReasonShorterThanFiveCharacters_IsInvalid(string? reason)
    {
        var scene = await SeedAsync();

        var result = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 10m, reason!);

        Assert.AreEqual(AdjustmentOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Give a reason of at least 5 characters (500 at most).", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingAdjustments.CountAsync());
    }

    [TestMethod]
    public async Task Request_ReasonOver500Characters_IsInvalid()
    {
        var scene = await SeedAsync();

        var result = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 10m, new string('r', 501));

        Assert.AreEqual(AdjustmentOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Give a reason of at least 5 characters (500 at most).", result.Message);
    }

    [TestMethod]
    public async Task Request_ReasonOfExactlyFiveAndExactly500Characters_IsAccepted()
    {
        var scene = await SeedAsync(1000m);

        var five = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 10m, "  12345  ");
        await using (var db = NewContext())
        {
            await db.BillingAdjustments.ExecuteDeleteAsync();
        }

        var max = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 10m, new string('r', 500));

        Assert.AreEqual(AdjustmentOutcome.Submitted, five.Outcome);
        Assert.AreEqual(AdjustmentOutcome.Submitted, max.Outcome);
        Assert.AreEqual(500, (await OnlyAdjustmentAsync()).Reason.Length);
    }

    [TestMethod]
    public async Task Request_ReasonIsStoredTrimmed()
    {
        var scene = await SeedAsync();

        await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 10m, "   Class was cancelled   ");

        Assert.AreEqual("Class was cancelled", (await OnlyAdjustmentAsync()).Reason);
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("-0.01")]
    [DataRow("0.004")]
    [DataRow("0.005")]
    public async Task Request_AmountThatIsZeroNegativeOrRoundsToZero_IsInvalid(string amountText)
    {
        var scene = await SeedAsync();

        var result = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, decimal.Parse(amountText));

        Assert.AreEqual(AdjustmentOutcome.Invalid, result.Outcome);
        Assert.AreEqual("The amount must be greater than zero.", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingAdjustments.CountAsync());
    }

    [TestMethod]
    [DataRow("0.006", "0.01")]
    [DataRow("0.01", "0.01")]
    [DataRow("10.126", "10.13")]
    [DataRow("10.124", "10.12")]
    [DataRow("2.345", "2.34")]
    [DataRow("2.355", "2.36")]
    public async Task Request_AmountIsRoundedToCents(string requested, string stored)
    {
        var scene = await SeedAsync();

        var result = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, decimal.Parse(requested));

        Assert.AreEqual(AdjustmentOutcome.Submitted, result.Outcome);
        Assert.AreEqual(decimal.Parse(stored), (await OnlyAdjustmentAsync()).Amount);
    }

    [TestMethod]
    public async Task Request_ReasonIsCheckedBeforeTheAmount()
    {
        var scene = await SeedAsync();

        var result = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 0m, "no");

        Assert.AreEqual("Give a reason of at least 5 characters (500 at most).", result.Message);
    }

    [TestMethod]
    public async Task Request_UnknownTransaction_IsNotFound()
    {
        var scene = await SeedAsync();

        var result = await RequestAsync(scene.Desk.UserId, 424242, AdjustmentType.Refund, 10m);

        Assert.AreEqual(AdjustmentOutcome.NotFound, result.Outcome);
        Assert.AreEqual("That transaction could not be found.", result.Message);
    }

    // ---- RequestAsync: who may ask -------------------------------------------------------------------------

    [TestMethod]
    public async Task Request_StaffWhoAreNotBillingStaff_AreNotAllowed()
    {
        var scene = await SeedAsync();
        int trainerId, inactiveManagerId;
        await using (var db = NewContext())
        {
            trainerId = (await BillingTestData.AddStaffAsync(db, "Personal Trainer")).UserId;
            inactiveManagerId = (await BillingTestData.AddStaffAsync(db, RoleCatalog.Manager, StaffStatus.Inactive)).UserId;
        }

        foreach (var staffId in new[] { trainerId, inactiveManagerId })
        {
            var result = await RequestAsync(staffId, scene.Record.TransactionId, AdjustmentType.Refund, 10m);

            Assert.AreEqual(AdjustmentOutcome.NotAllowed, result.Outcome);
            Assert.AreEqual("Only front-desk staff and managers can request adjustments.", result.Message);
        }

        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingAdjustments.CountAsync());
    }

    [TestMethod]
    public async Task Request_FrontDeskStaff_SubmitsAPendingRequestWithoutTouchingTheCharge()
    {
        var scene = await SeedAsync(100m);
        var before = DateTime.UtcNow.AddMinutes(-1);

        var result = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 25m, "Member was double charged");

        Assert.AreEqual(AdjustmentOutcome.Submitted, result.Outcome);
        Assert.AreEqual("Request sent. A manager will review it.", result.Message);
        var adjustment = await OnlyAdjustmentAsync();
        Assert.AreEqual(scene.Record.TransactionId, adjustment.TransactionId);
        Assert.AreEqual(scene.Member.UserId, adjustment.MemberId);
        Assert.AreEqual(AdjustmentType.Refund, adjustment.Type);
        Assert.AreEqual(25m, adjustment.Amount);
        Assert.AreEqual("Member was double charged", adjustment.Reason);
        Assert.AreEqual(AdjustmentStatus.Pending, adjustment.Status);
        Assert.AreEqual(scene.Desk.UserId, adjustment.RequestedById);
        Assert.AreEqual("Dana Desk", adjustment.RequestedByName);
        Assert.AreEqual("Front Desk Associate", adjustment.RequestedByRole);
        Assert.IsTrue(adjustment.RequestedAt >= before && adjustment.RequestedAt <= DateTime.UtcNow.AddMinutes(1));
        Assert.IsNull(adjustment.DecidedById);
        Assert.IsNull(adjustment.DecidedAt);
        Assert.IsNull(adjustment.GatewayReference);

        var record = await ReloadAsync(scene.Record.TransactionId);
        Assert.AreEqual(0m, record.RefundedAmount);
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
        Assert.AreEqual(0, gateway.Refunds.Count);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task Request_Submitted_IsWrittenToTheAuditTrail()
    {
        var scene = await SeedAsync();

        await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 25m);

        await using var check = NewContext();
        var row = await check.AuditLogs.SingleAsync(a => a.Action == "BillingAdjustmentAdded");
        Assert.AreEqual(AuditCategory.Financial, row.Category);
        Assert.AreEqual("BillingAdjustment", row.TargetType);
        Assert.Contains("Status: Pending", row.Details!);
    }

    [TestMethod]
    public async Task Request_Member_CanAskForARefundOfTheirOwnPaidCharge()
    {
        var scene = await SeedAsync(100m);

        var result = await RequestAsync(scene.Member.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 100m, "I never attended");

        Assert.AreEqual(AdjustmentOutcome.Submitted, result.Outcome);
        var adjustment = await OnlyAdjustmentAsync();
        Assert.AreEqual("Pat Member", adjustment.RequestedByName);
        Assert.AreEqual("Member", adjustment.RequestedByRole);
        Assert.AreEqual(scene.Member.UserId, adjustment.RequestedById);
        Assert.AreEqual(AdjustmentStatus.Pending, adjustment.Status);
    }

    [TestMethod]
    public async Task Request_HouseholdLogin_CanAskForARefundOnTheGuardiansCharge()
    {
        var scene = await SeedAsync(100m);
        int accountId;
        await using (var db = NewContext())
        {
            var household = await BillingTestData.AddHouseholdAsync(db, scene.Member.UserId);
            accountId = (await BillingTestData.AddHouseholdAccountAsync(db, household.HouseholdId, scene.Member.UserId)).UserId;
        }

        var result = await RequestAsync(accountId, scene.Record.TransactionId, AdjustmentType.Refund, 10m);

        Assert.AreEqual(AdjustmentOutcome.Submitted, result.Outcome);
        var adjustment = await OnlyAdjustmentAsync();
        Assert.AreEqual(accountId, adjustment.RequestedById);
        Assert.AreEqual("Member", adjustment.RequestedByRole);
        Assert.AreEqual(scene.Member.UserId, adjustment.MemberId);
    }

    [TestMethod]
    public async Task Request_MemberAskingAboutSomeoneElsesCharge_SeesItAsNotFound()
    {
        var scene = await SeedAsync();
        int strangerId;
        await using (var db = NewContext())
        {
            strangerId = (await BillingTestData.AddMemberAsync(db)).UserId;
        }

        var result = await RequestAsync(strangerId, scene.Record.TransactionId, AdjustmentType.Refund, 10m);

        Assert.AreEqual(AdjustmentOutcome.NotFound, result.Outcome);
        Assert.AreEqual("That transaction could not be found.", result.Message);
    }

    [TestMethod]
    public async Task Request_UnknownUser_SeesTheChargeAsNotFound()
    {
        var scene = await SeedAsync();

        var result = await RequestAsync(987654, scene.Record.TransactionId, AdjustmentType.Refund, 10m);

        Assert.AreEqual(AdjustmentOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    [DataRow(AdjustmentType.Credit)]
    [DataRow(AdjustmentType.Fee)]
    public async Task Request_MemberAskingForAnythingButARefund_IsNotAllowed(AdjustmentType type)
    {
        var scene = await SeedAsync(100m, BillingPaymentStatus.Pending);

        var result = await RequestAsync(scene.Member.UserId, scene.Record.TransactionId, type, 10m);

        Assert.AreEqual(AdjustmentOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Members can only request refunds.", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingAdjustments.CountAsync());
    }

    // ---- RequestAsync: validation against the charge -------------------------------------------------------

    [TestMethod]
    [DataRow(BillingPaymentStatus.Pending)]
    [DataRow(BillingPaymentStatus.Failed)]
    [DataRow(BillingPaymentStatus.Refunded)]
    [DataRow(BillingPaymentStatus.Waived)]
    public async Task Request_RefundOfAChargeThatIsNotPaid_IsInvalid(BillingPaymentStatus status)
    {
        var scene = await SeedAsync(100m, status);

        var result = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 10m);

        Assert.AreEqual(AdjustmentOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Only a paid charge can be refunded.", result.Message);
    }

    [TestMethod]
    public async Task Request_RefundMoreThanRefundable_IsInvalidButExactlyRefundableIsAccepted()
    {
        var scene = await SeedAsync(100m, refunded: 40m);

        var tooMuch = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 60.01m);
        var exact = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 60m);

        Assert.AreEqual(AdjustmentOutcome.Invalid, tooMuch.Outcome);
        Assert.AreEqual($"The refund is more than the {Money(60m)} still refundable.", tooMuch.Message);
        Assert.AreEqual(AdjustmentOutcome.Submitted, exact.Outcome);
    }

    [TestMethod]
    public async Task Request_RefundLimitFollowsAdjustedNetAmount()
    {
        var scene = await SeedAsync(100m, adjusted: -20m);

        var result = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 80.01m);

        Assert.AreEqual(AdjustmentOutcome.Invalid, result.Outcome);
        Assert.AreEqual($"The refund is more than the {Money(80m)} still refundable.", result.Message);
    }

    [TestMethod]
    [DataRow(BillingPaymentStatus.Paid)]
    [DataRow(BillingPaymentStatus.Refunded)]
    [DataRow(BillingPaymentStatus.Waived)]
    public async Task Request_CreditOnAChargeThatIsNotOutstanding_IsInvalid(BillingPaymentStatus status)
    {
        var scene = await SeedAsync(100m, status);

        var result = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Credit, 10m);

        Assert.AreEqual(AdjustmentOutcome.Invalid, result.Outcome);
        Assert.AreEqual("A credit can only reduce a charge that is still unpaid.", result.Message);
    }

    [TestMethod]
    public async Task Request_CreditMoreThanOwed_IsInvalidButExactlyOwedIsAccepted()
    {
        var scene = await SeedAsync(100m, BillingPaymentStatus.Failed, adjusted: -30m);

        var tooMuch = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Credit, 70.01m);
        var exact = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Credit, 70m);

        Assert.AreEqual(AdjustmentOutcome.Invalid, tooMuch.Outcome);
        Assert.AreEqual($"The credit is more than the {Money(70m)} still owed.", tooMuch.Message);
        Assert.AreEqual(AdjustmentOutcome.Submitted, exact.Outcome);
    }

    [TestMethod]
    [DataRow(BillingPaymentStatus.Paid)]
    [DataRow(BillingPaymentStatus.Refunded)]
    [DataRow(BillingPaymentStatus.Waived)]
    public async Task Request_FeeOnAChargeThatIsNotOutstanding_IsInvalid(BillingPaymentStatus status)
    {
        var scene = await SeedAsync(100m, status);

        var result = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Fee, 10m);

        Assert.AreEqual(AdjustmentOutcome.Invalid, result.Outcome);
        Assert.AreEqual("A fee can only be added to a charge that is still unpaid.", result.Message);
    }

    [TestMethod]
    public async Task Request_FeeAboveTheMaximum_IsInvalidButTheMaximumItselfIsAccepted()
    {
        var scene = await SeedAsync(100m, BillingPaymentStatus.Pending);

        var tooMuch = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Fee, 10000.01m);
        var exact = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Fee, 10000m);

        Assert.AreEqual(AdjustmentOutcome.Invalid, tooMuch.Outcome);
        Assert.AreEqual($"A fee can't be more than {Money(10000m)}.", tooMuch.Message);
        Assert.AreEqual(AdjustmentOutcome.Submitted, exact.Outcome);
    }

    [TestMethod]
    public async Task Request_SecondRequestWhileOneIsPending_IsInvalid()
    {
        var scene = await SeedAsync(100m);
        await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 10m);

        var second = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 5m);

        Assert.AreEqual(AdjustmentOutcome.Invalid, second.Outcome);
        Assert.AreEqual("This transaction already has a request waiting for approval.", second.Message);
        await using var check = NewContext();
        Assert.AreEqual(1, await check.BillingAdjustments.CountAsync());
    }

    [TestMethod]
    public async Task Request_AfterEarlierRequestsWereDecided_ANewOneIsAllowed()
    {
        var scene = await SeedAsync(100m);
        await using (var db = NewContext())
        {
            await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId, status: AdjustmentStatus.Approved);
            await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId, status: AdjustmentStatus.Rejected);
        }

        var result = await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 10m);

        Assert.AreEqual(AdjustmentOutcome.Submitted, result.Outcome);
    }

    [TestMethod]
    public async Task Request_PendingRequestOnAnotherChargeDoesNotBlock()
    {
        var scene = await SeedAsync(100m);
        int otherTransaction;
        await using (var db = NewContext())
        {
            otherTransaction = (await BillingTestData.AddRecordAsync(db, scene.Member.UserId, 50m)).TransactionId;
        }

        await RequestAsync(scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 10m);
        var result = await RequestAsync(scene.Desk.UserId, otherTransaction, AdjustmentType.Refund, 10m);

        Assert.AreEqual(AdjustmentOutcome.Submitted, result.Outcome);
    }

    [TestMethod]
    public async Task Request_SaveConflict_ReturnsConflictAndStoresNothing()
    {
        var scene = await SeedAsync();
        var hook = new BillingSaveHook { Before = (_, _) => throw new DbUpdateConcurrencyException("simulated") };
        await using var sample = NewContext();
        await using var db = BillingTestData.ContextWith(sample, hook);

        var result = await BillingAdjustmentService.RequestAsync(
            db, gateway, scene.Desk.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 10m, "Customer asked for it");

        Assert.AreEqual(AdjustmentOutcome.Conflict, result.Outcome);
        Assert.AreEqual(
            "The charge or request was changed by someone else. Reload and check its current state before trying again.",
            result.Message);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingAdjustments.CountAsync());
    }

    // ---- RequestAsync: managers approve their own requests -------------------------------------------------

    [TestMethod]
    public async Task Request_ManagerRefund_IsApprovedOnTheSpotAndSentToTheGateway()
    {
        var scene = await SeedAsync(100m);
        gateway.RefundResponse = new Wellness_Center_Management_System.Services.Payments.GatewayResult(true, "re_manager_ref", null);

        var result = await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 40m, "Goodwill refund");

        Assert.AreEqual(AdjustmentOutcome.Applied, result.Outcome);
        Assert.AreEqual($"Refund of {Money(40m)} approved and applied.", result.Message);
        Assert.AreEqual(("ch_seeded0000000001", 40m, "USD"), gateway.Refunds.Single());

        var adjustment = await OnlyAdjustmentAsync();
        Assert.AreEqual(AdjustmentStatus.Approved, adjustment.Status);
        Assert.AreEqual(scene.Manager.UserId, adjustment.RequestedById);
        Assert.AreEqual(scene.Manager.UserId, adjustment.DecidedById);
        Assert.AreEqual("Mia Manager", adjustment.DecidedByName);
        Assert.AreEqual("Raised and approved by a manager.", adjustment.DecisionNote);
        Assert.IsNotNull(adjustment.DecidedAt);
        Assert.AreEqual("re_manager_ref", adjustment.GatewayReference);
        Assert.AreEqual("Manager", adjustment.RequestedByRole);

        var record = await ReloadAsync(scene.Record.TransactionId);
        Assert.AreEqual(40m, record.RefundedAmount);
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
        Assert.AreEqual(60m, record.RefundableAmount);

        await using var check = NewContext();
        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual(scene.Member.UserId, notification.UserId);
        Assert.AreEqual($"Refund approved: {Money(40m)}", notification.Subject);
        Assert.AreEqual(
            $"A refund of {Money(40m)} for Gold membership (Monthly) was approved and returned to your original payment method.",
            notification.Body);
    }

    [TestMethod]
    public async Task Request_AdministratorIsTreatedAsAManager()
    {
        var scene = await SeedAsync(100m);
        int adminId;
        await using (var db = NewContext())
        {
            adminId = (await BillingTestData.AddStaffAsync(db, RoleCatalog.Administrator, name: "Ada Admin")).UserId;
        }

        var result = await RequestAsync(adminId, scene.Record.TransactionId, AdjustmentType.Refund, 10m);

        Assert.AreEqual(AdjustmentOutcome.Applied, result.Outcome);
        var adjustment = await OnlyAdjustmentAsync();
        Assert.AreEqual("Ada Admin", adjustment.DecidedByName);
        Assert.AreEqual("Administrator", adjustment.RequestedByRole);
    }

    [TestMethod]
    public async Task Request_ManagerFullRefundInTwoSteps_MovesTheChargeToRefunded()
    {
        var scene = await SeedAsync(100m);

        await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 40m);
        var tooMuch = await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 60.01m);
        var rest = await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 60m);
        var again = await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 1m);

        Assert.AreEqual(AdjustmentOutcome.Invalid, tooMuch.Outcome);
        Assert.AreEqual($"The refund is more than the {Money(60m)} still refundable.", tooMuch.Message);
        Assert.AreEqual(AdjustmentOutcome.Applied, rest.Outcome);
        Assert.AreEqual(AdjustmentOutcome.Invalid, again.Outcome);
        Assert.AreEqual("Only a paid charge can be refunded.", again.Message);
        var record = await ReloadAsync(scene.Record.TransactionId);
        Assert.AreEqual(100m, record.RefundedAmount);
        Assert.AreEqual(BillingPaymentStatus.Refunded, record.PaymentStatus);
        Assert.AreEqual(2, gateway.Refunds.Count);
    }

    [TestMethod]
    public async Task Request_ManagerFullRefundOfAGuestPassCharge_CancelsThePass()
    {
        int passId;
        await using (var db = NewContext())
        {
            var owner = await BillingTestData.AddMemberAsync(db);
            passId = (await BillingTestData.AddGuestPassAsync(db, owner.UserId, passStatus: GuestDayPassStatus.Active, payment: BillingPaymentStatus.Paid)).GuestDayPassId;
        }

        var scene = await SeedAsync(15m, guestPassId: passId);

        var result = await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 15m);

        Assert.AreEqual(AdjustmentOutcome.Applied, result.Outcome);
        await using var check = NewContext();
        var pass = await check.GuestDayPasses.SingleAsync();
        Assert.AreEqual(GuestDayPassStatus.Cancelled, pass.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Refunded, pass.PaymentStatus);
    }

    [TestMethod]
    public async Task Request_ManagerPartialRefundOfAGuestPassCharge_KeepsThePassActive()
    {
        int passId;
        await using (var db = NewContext())
        {
            var owner = await BillingTestData.AddMemberAsync(db);
            passId = (await BillingTestData.AddGuestPassAsync(db, owner.UserId, passStatus: GuestDayPassStatus.Active, payment: BillingPaymentStatus.Paid)).GuestDayPassId;
        }

        var scene = await SeedAsync(15m, guestPassId: passId);

        await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 5m);

        await using var check = NewContext();
        var pass = await check.GuestDayPasses.SingleAsync();
        Assert.AreEqual(GuestDayPassStatus.Active, pass.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Paid, pass.PaymentStatus);
    }

    [TestMethod]
    public async Task Request_ManagerRefundGatewayFailure_StoresNothingAndLeavesTheChargeAlone()
    {
        var scene = await SeedAsync(100m);
        gateway.RefundResponse = new Wellness_Center_Management_System.Services.Payments.GatewayResult(
            false, null, "The refund could not be matched to a payment.");

        var result = await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 40m);

        Assert.AreEqual(AdjustmentOutcome.GatewayFailed, result.Outcome);
        Assert.AreEqual(
            "The payment gateway couldn't process the refund: The refund could not be matched to a payment.", result.Message);
        var record = await ReloadAsync(scene.Record.TransactionId);
        Assert.AreEqual(0m, record.RefundedAmount);
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingAdjustments.CountAsync());
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task Request_ManagerPartialCredit_ReducesWhatIsOwed()
    {
        var scene = await SeedAsync(100m, BillingPaymentStatus.Pending);

        var result = await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Credit, 30m, "Loyalty discount");

        Assert.AreEqual(AdjustmentOutcome.Applied, result.Outcome);
        Assert.AreEqual($"Credit of {Money(30m)} approved and applied.", result.Message);
        var record = await ReloadAsync(scene.Record.TransactionId);
        Assert.AreEqual(-30m, record.AdjustedAmount);
        Assert.AreEqual(70m, record.AmountDue);
        Assert.AreEqual(BillingPaymentStatus.Pending, record.PaymentStatus);
        Assert.AreEqual(0, gateway.Refunds.Count);
        await using var check = NewContext();
        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual($"Credit applied: {Money(30m)}", notification.Subject);
        Assert.AreEqual($"A credit of {Money(30m)} was applied to Gold membership (Monthly).", notification.Body);
    }

    [TestMethod]
    public async Task Request_ManagerCreditThatClearsTheCharge_WaivesItAndActivatesItsGuestPass()
    {
        int passId;
        await using (var db = NewContext())
        {
            var owner = await BillingTestData.AddMemberAsync(db);
            passId = (await BillingTestData.AddGuestPassAsync(db, owner.UserId, waiverSigned: true)).GuestDayPassId;
        }

        var scene = await SeedAsync(15m, BillingPaymentStatus.Pending, guestPassId: passId);

        var result = await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Credit, 15m, "Comped pass");

        Assert.AreEqual(AdjustmentOutcome.Applied, result.Outcome);
        var record = await ReloadAsync(scene.Record.TransactionId);
        Assert.AreEqual(BillingPaymentStatus.Waived, record.PaymentStatus);
        await using var check = NewContext();
        var pass = await check.GuestDayPasses.SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Waived, pass.PaymentStatus);
        Assert.AreEqual(GuestDayPassStatus.Active, pass.PassStatus);
    }

    [TestMethod]
    public async Task Request_ManagerCreditThatClearsAChargeWithoutAGuestPass_JustWaivesIt()
    {
        var scene = await SeedAsync(20m, BillingPaymentStatus.Failed);

        var result = await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Credit, 20m);

        Assert.AreEqual(AdjustmentOutcome.Applied, result.Outcome);
        Assert.AreEqual(BillingPaymentStatus.Waived, (await ReloadAsync(scene.Record.TransactionId)).PaymentStatus);
    }

    [TestMethod]
    public async Task Request_ManagerPartialCreditOnAGuestPassCharge_LeavesThePassPending()
    {
        int passId;
        await using (var db = NewContext())
        {
            var owner = await BillingTestData.AddMemberAsync(db);
            passId = (await BillingTestData.AddGuestPassAsync(db, owner.UserId)).GuestDayPassId;
        }

        var scene = await SeedAsync(15m, BillingPaymentStatus.Pending, guestPassId: passId);

        await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Credit, 5m);

        await using var check = NewContext();
        var pass = await check.GuestDayPasses.SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Pending, pass.PaymentStatus);
        Assert.AreEqual(GuestDayPassStatus.Pending, pass.PassStatus);
    }

    [TestMethod]
    public async Task Request_ManagerFee_IncreasesWhatIsOwed()
    {
        var scene = await SeedAsync(100m, BillingPaymentStatus.Failed);

        var result = await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Fee, 12.5m, "Late fee");

        Assert.AreEqual(AdjustmentOutcome.Applied, result.Outcome);
        Assert.AreEqual($"Fee of {Money(12.5m)} approved and applied.", result.Message);
        var record = await ReloadAsync(scene.Record.TransactionId);
        Assert.AreEqual(12.5m, record.AdjustedAmount);
        Assert.AreEqual(112.5m, record.AmountDue);
        await using var check = NewContext();
        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual($"Fee added: {Money(12.5m)}", notification.Subject);
        Assert.AreEqual($"A fee of {Money(12.5m)} was added to Gold membership (Monthly).", notification.Body);
    }

    [TestMethod]
    public async Task Request_ManagerApprovalConflict_ReturnsConflictAndStoresNothing()
    {
        var scene = await SeedAsync(100m);
        gateway.OnRefund = async () =>
        {
            await using var other = NewContext();
            await other.BillingRecords.ExecuteUpdateAsync(s => s.SetProperty(b => b.Description, "changed elsewhere"));
        };

        var result = await RequestAsync(scene.Manager.UserId, scene.Record.TransactionId, AdjustmentType.Refund, 40m);

        Assert.AreEqual(AdjustmentOutcome.Conflict, result.Outcome);
        var record = await ReloadAsync(scene.Record.TransactionId);
        Assert.AreEqual(0m, record.RefundedAmount);
        Assert.AreEqual("changed elsewhere", record.Description);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingAdjustments.CountAsync());
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    // ---- DecideAsync: authorization and state --------------------------------------------------------------

    [TestMethod]
    public async Task Decide_NonManagers_AreNotAllowed()
    {
        var scene = await SeedAsync();
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        foreach (var userId in new[] { scene.Desk.UserId, scene.Member.UserId, 987654 })
        {
            var result = await DecideAsync(userId, adjustmentId, true);

            Assert.AreEqual(AdjustmentOutcome.NotAllowed, result.Outcome);
            Assert.AreEqual("Only a manager can approve or reject adjustments.", result.Message);
        }

        Assert.AreEqual(AdjustmentStatus.Pending, (await OnlyAdjustmentAsync()).Status);
        Assert.AreEqual(0, gateway.Refunds.Count);
    }

    [TestMethod]
    public async Task Decide_UnknownRequest_IsNotFound()
    {
        var scene = await SeedAsync();

        var result = await DecideAsync(scene.Manager.UserId, 424242, true);

        Assert.AreEqual(AdjustmentOutcome.NotFound, result.Outcome);
        Assert.AreEqual("That request could not be found.", result.Message);
    }

    [TestMethod]
    [DataRow(AdjustmentStatus.Approved)]
    [DataRow(AdjustmentStatus.Rejected)]
    public async Task Decide_AlreadyDecidedRequest_CannotBeDecidedAgain(AdjustmentStatus status)
    {
        var scene = await SeedAsync();
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId,
                status: status, requestedById: scene.Manager.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, true);

        Assert.AreEqual(AdjustmentOutcome.AlreadyDecided, result.Outcome);
        Assert.AreEqual("This request has already been decided.", result.Message);
        Assert.AreEqual(status, (await OnlyAdjustmentAsync()).Status);
    }

    [TestMethod]
    public async Task Decide_ManagerCannotDecideTheirOwnRequest()
    {
        var scene = await SeedAsync();
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId, requestedById: scene.Manager.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, true);

        Assert.AreEqual(AdjustmentOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("You can't decide a request you raised yourself.", result.Message);
        Assert.AreEqual(AdjustmentStatus.Pending, (await OnlyAdjustmentAsync()).Status);
        Assert.AreEqual(0, gateway.Refunds.Count);
    }

    // ---- DecideAsync: rejecting ----------------------------------------------------------------------------

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("  ")]
    [DataRow("ab")]
    [DataRow("  ab  ")]
    public async Task Decide_RejectWithoutARealReason_IsInvalid(string? note)
    {
        var scene = await SeedAsync();
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, false, note);

        Assert.AreEqual(AdjustmentOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Give a short reason for rejecting the request.", result.Message);
        Assert.AreEqual(AdjustmentStatus.Pending, (await OnlyAdjustmentAsync()).Status);
    }

    [TestMethod]
    public async Task Decide_RejectWithAThreeCharacterReason_RecordsTheDecision()
    {
        var scene = await SeedAsync();
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, false, "  nah  ");

        Assert.AreEqual(AdjustmentOutcome.Rejected, result.Outcome);
        Assert.AreEqual("Request rejected.", result.Message);
        var adjustment = await OnlyAdjustmentAsync();
        Assert.AreEqual(AdjustmentStatus.Rejected, adjustment.Status);
        Assert.AreEqual("nah", adjustment.DecisionNote);
        Assert.AreEqual(scene.Manager.UserId, adjustment.DecidedById);
        Assert.AreEqual("Mia Manager", adjustment.DecidedByName);
        Assert.IsNotNull(adjustment.DecidedAt);
        Assert.IsNull(adjustment.GatewayReference);

        var record = await ReloadAsync(scene.Record.TransactionId);
        Assert.AreEqual(0m, record.RefundedAmount);
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
        Assert.AreEqual(0, gateway.Refunds.Count);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task Decide_RejectionNoteLongerThan500Characters_IsCut()
    {
        var scene = await SeedAsync();
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        await DecideAsync(scene.Manager.UserId, adjustmentId, false, new string('n', 600));

        Assert.AreEqual(new string('n', 500), (await OnlyAdjustmentAsync()).DecisionNote);
    }

    [TestMethod]
    public async Task Decide_RejectConflict_ReturnsConflictAndLeavesTheRequestPending()
    {
        var scene = await SeedAsync();
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        var hook = new BillingSaveHook
        {
            Before = async (_, _) =>
            {
                await using var other = NewContext();
                await other.BillingAdjustments.ExecuteUpdateAsync(s => s.SetProperty(a => a.Reason, "edited by someone else"));
            }
        };
        await using var sample = NewContext();
        await using var db2 = BillingTestData.ContextWith(sample, hook);

        var result = await BillingAdjustmentService.DecideAsync(db2, gateway, scene.Manager.UserId, adjustmentId, false, "not justified");

        Assert.AreEqual(AdjustmentOutcome.Conflict, result.Outcome);
        var adjustment = await OnlyAdjustmentAsync();
        Assert.AreEqual(AdjustmentStatus.Pending, adjustment.Status);
        Assert.AreEqual("edited by someone else", adjustment.Reason);
        Assert.IsNull(adjustment.DecidedById);
    }

    // ---- DecideAsync: approving ----------------------------------------------------------------------------

    [TestMethod]
    public async Task Decide_ApproveRefund_CallsTheGatewayAndAppliesIt()
    {
        var scene = await SeedAsync(100m);
        gateway.RefundResponse = new Wellness_Center_Management_System.Services.Payments.GatewayResult(true, "re_decided_ref", null);
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId,
                AdjustmentType.Refund, 100m, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, true, "  Verified with member  ");

        Assert.AreEqual(AdjustmentOutcome.Applied, result.Outcome);
        Assert.AreEqual($"Refund of {Money(100m)} approved and applied.", result.Message);
        Assert.AreEqual(("ch_seeded0000000001", 100m, "USD"), gateway.Refunds.Single());
        var adjustment = await OnlyAdjustmentAsync();
        Assert.AreEqual(AdjustmentStatus.Approved, adjustment.Status);
        Assert.AreEqual("Verified with member", adjustment.DecisionNote);
        Assert.AreEqual("re_decided_ref", adjustment.GatewayReference);
        Assert.AreEqual(scene.Manager.UserId, adjustment.DecidedById);
        Assert.AreEqual("Mia Manager", adjustment.DecidedByName);
        Assert.IsNotNull(adjustment.DecidedAt);
        var record = await ReloadAsync(scene.Record.TransactionId);
        Assert.AreEqual(BillingPaymentStatus.Refunded, record.PaymentStatus);
        Assert.AreEqual(100m, record.RefundedAmount);
        await using var check = NewContext();
        Assert.AreEqual($"Refund approved: {Money(100m)}", (await check.Notifications.SingleAsync()).Subject);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public async Task Decide_ApproveWithoutANote_StoresNoNote(string? note)
    {
        var scene = await SeedAsync(100m, BillingPaymentStatus.Pending);
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId,
                AdjustmentType.Fee, 5m, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, true, note);

        Assert.AreEqual(AdjustmentOutcome.Applied, result.Outcome);
        Assert.IsNull((await OnlyAdjustmentAsync()).DecisionNote);
        Assert.AreEqual(5m, (await ReloadAsync(scene.Record.TransactionId)).AdjustedAmount);
    }

    [TestMethod]
    public async Task Decide_ApproveCredit_ReducesTheCharge()
    {
        var scene = await SeedAsync(100m, BillingPaymentStatus.Failed);
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId,
                AdjustmentType.Credit, 25m, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, true);

        Assert.AreEqual(AdjustmentOutcome.Applied, result.Outcome);
        Assert.AreEqual($"Credit of {Money(25m)} approved and applied.", result.Message);
        Assert.AreEqual(-25m, (await ReloadAsync(scene.Record.TransactionId)).AdjustedAmount);
        Assert.AreEqual(0, gateway.Refunds.Count);
    }

    [TestMethod]
    public async Task Decide_AdministratorCanDecideARequestRaisedByAManager()
    {
        var scene = await SeedAsync(100m);
        int adminId, adjustmentId;
        await using (var db = NewContext())
        {
            adminId = (await BillingTestData.AddStaffAsync(db, RoleCatalog.Administrator, name: "Ada Admin")).UserId;
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId,
                AdjustmentType.Refund, 10m, requestedById: scene.Manager.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(adminId, adjustmentId, true);

        Assert.AreEqual(AdjustmentOutcome.Applied, result.Outcome);
        Assert.AreEqual("Ada Admin", (await OnlyAdjustmentAsync()).DecidedByName);
    }

    [TestMethod]
    public async Task Decide_ApproveWhenTheChargeWasDeleted_IsNotFoundAndNothingIsSaved()
    {
        var scene = await SeedAsync(100m);
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId,
                requestedById: scene.Desk.UserId)).AdjustmentId;
            await db.BillingRecords.ExecuteDeleteAsync();
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, true);

        Assert.AreEqual(AdjustmentOutcome.NotFound, result.Outcome);
        Assert.AreEqual("The charge for this request no longer exists.", result.Message);
        var adjustment = await OnlyAdjustmentAsync();
        Assert.AreEqual(AdjustmentStatus.Pending, adjustment.Status);
        Assert.IsNull(adjustment.DecidedById);
        Assert.AreEqual(0, gateway.Refunds.Count);
    }

    [TestMethod]
    public async Task Decide_ApproveRefundBiggerThanWhatIsNowRefundable_IsInvalidAndNothingIsSaved()
    {
        var scene = await SeedAsync(100m, refunded: 80m);
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId,
                AdjustmentType.Refund, 50m, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, true, "ok");

        Assert.AreEqual(AdjustmentOutcome.Invalid, result.Outcome);
        Assert.AreEqual($"The refund is more than the {Money(20m)} still refundable. Reject this request instead.", result.Message);
        var adjustment = await OnlyAdjustmentAsync();
        Assert.AreEqual(AdjustmentStatus.Pending, adjustment.Status);
        Assert.IsNull(adjustment.DecidedById);
        Assert.IsNull(adjustment.DecisionNote);
        Assert.AreEqual(0, gateway.Refunds.Count);
        Assert.AreEqual(80m, (await ReloadAsync(scene.Record.TransactionId)).RefundedAmount);
    }

    [TestMethod]
    public async Task Decide_ApproveCreditAfterTheChargeWasPaid_IsInvalid()
    {
        var scene = await SeedAsync(100m, BillingPaymentStatus.Paid);
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId,
                AdjustmentType.Credit, 10m, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, true);

        Assert.AreEqual(AdjustmentOutcome.Invalid, result.Outcome);
        Assert.AreEqual("A credit can only reduce a charge that is still unpaid. Reject this request instead.", result.Message);
        Assert.AreEqual(AdjustmentStatus.Pending, (await OnlyAdjustmentAsync()).Status);
    }

    [TestMethod]
    public async Task Decide_ApproveRefundWhenTheGatewayFails_LeavesEverythingPending()
    {
        var scene = await SeedAsync(100m);
        gateway.RefundResponse = new Wellness_Center_Management_System.Services.Payments.GatewayResult(false, null, "Processor offline");
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId,
                AdjustmentType.Refund, 30m, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, true, "go ahead");

        Assert.AreEqual(AdjustmentOutcome.GatewayFailed, result.Outcome);
        Assert.AreEqual("The payment gateway couldn't process the refund: Processor offline", result.Message);
        var adjustment = await OnlyAdjustmentAsync();
        Assert.AreEqual(AdjustmentStatus.Pending, adjustment.Status);
        Assert.IsNull(adjustment.GatewayReference);
        Assert.IsNull(adjustment.DecidedById);
        Assert.AreEqual(0m, (await ReloadAsync(scene.Record.TransactionId)).RefundedAmount);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task Decide_ApproveRefundConflict_ReturnsConflictAndLeavesTheRequestPending()
    {
        var scene = await SeedAsync(100m);
        gateway.OnRefund = async () =>
        {
            await using var other = NewContext();
            await other.BillingRecords.ExecuteUpdateAsync(s => s.SetProperty(b => b.Description, "changed elsewhere"));
        };
        int adjustmentId;
        await using (var db = NewContext())
        {
            adjustmentId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId,
                AdjustmentType.Refund, 30m, requestedById: scene.Desk.UserId)).AdjustmentId;
        }

        var result = await DecideAsync(scene.Manager.UserId, adjustmentId, true);

        Assert.AreEqual(AdjustmentOutcome.Conflict, result.Outcome);
        Assert.AreEqual(AdjustmentStatus.Pending, (await OnlyAdjustmentAsync()).Status);
        var record = await ReloadAsync(scene.Record.TransactionId);
        Assert.AreEqual(0m, record.RefundedAmount);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    // ---- Log and counts ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetLog_ShowsEveryRequestNewestFirstWithReadableContext()
    {
        var scene = await SeedAsync(100m);
        var now = DateTime.UtcNow;
        int olderId, newerId, orphanId;
        await using (var db = NewContext())
        {
            olderId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId,
                requestedAt: now.AddHours(-5), status: AdjustmentStatus.Approved)).AdjustmentId;
            newerId = (await BillingTestData.AddAdjustmentAsync(db, scene.Record.TransactionId, scene.Member.UserId, requestedAt: now)).AdjustmentId;
            orphanId = (await BillingTestData.AddAdjustmentAsync(db, 424242, 565656, requestedAt: now.AddHours(-1), status: AdjustmentStatus.Rejected)).AdjustmentId;
        }

        await using var read = NewContext();
        var rows = await BillingAdjustmentService.GetLogAsync(read);

        CollectionAssert.AreEqual(new[] { newerId, orphanId, olderId }, rows.Select(r => r.Adjustment.AdjustmentId).ToArray());
        Assert.AreEqual("Pat Member", rows[0].MemberName);
        Assert.AreEqual("Gold membership (Monthly)", rows[0].ChargeDescription);
        Assert.AreEqual(100m, rows[0].ChargeAmount);
        Assert.AreEqual(BillingPaymentStatus.Paid, rows[0].ChargeStatus);
        Assert.AreEqual("Unknown member", rows[1].MemberName);
        Assert.AreEqual("Membership charge", rows[1].ChargeDescription);
        Assert.AreEqual(0m, rows[1].ChargeAmount);
        Assert.AreEqual(BillingPaymentStatus.Pending, rows[1].ChargeStatus);
    }

    [TestMethod]
    public async Task GetLog_ChargeWithoutADescription_ShowsAGenericOne()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, description: null);
        await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId);

        var rows = await BillingAdjustmentService.GetLogAsync(db);

        Assert.AreEqual("Membership charge", rows.Single().ChargeDescription);
    }

    [TestMethod]
    [DataRow(AdjustmentStatus.Pending, 1)]
    [DataRow(AdjustmentStatus.Approved, 2)]
    [DataRow(AdjustmentStatus.Rejected, 3)]
    public async Task GetLog_FiltersByStatus(AdjustmentStatus status, int expected)
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId);
        for (var i = 0; i < 1; i++) await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId, status: AdjustmentStatus.Pending);
        for (var i = 0; i < 2; i++) await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId, status: AdjustmentStatus.Approved);
        for (var i = 0; i < 3; i++) await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId, status: AdjustmentStatus.Rejected);

        var rows = await BillingAdjustmentService.GetLogAsync(db, status);

        Assert.AreEqual(expected, rows.Count);
        Assert.IsTrue(rows.All(r => r.Adjustment.Status == status));
        Assert.AreEqual(6, (await BillingAdjustmentService.GetLogAsync(db)).Count);
    }

    [TestMethod]
    public async Task GetLog_ReturnsAtMostThe300NewestRequests()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId);
        var start = DateTime.UtcNow.AddDays(-2);
        db.BillingAdjustments.AddRange(Enumerable.Range(0, 305).Select(i => new BillingAdjustment
        {
            TransactionId = record.TransactionId,
            MemberId = member.UserId,
            Type = AdjustmentType.Fee,
            Amount = 1m,
            Reason = "bulk entry",
            Status = AdjustmentStatus.Approved,
            RequestedByName = "Bulk",
            RequestedByRole = "Manager",
            RequestedAt = start.AddMinutes(i)
        }));
        await db.SaveChangesAsync();

        var rows = await BillingAdjustmentService.GetLogAsync(db);

        Assert.AreEqual(300, rows.Count);
        Assert.AreEqual(start.AddMinutes(304), rows[0].Adjustment.RequestedAt);
        Assert.AreEqual(start.AddMinutes(5), rows[^1].Adjustment.RequestedAt);
    }

    [TestMethod]
    public async Task GetLog_Empty_ReturnsEmptyList()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await BillingAdjustmentService.GetLogAsync(db)).Count);
    }

    [TestMethod]
    public async Task CountPending_CountsOnlyRequestsWaitingForADecision()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId);
        Assert.AreEqual(0, await BillingAdjustmentService.CountPendingAsync(db));

        await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId, status: AdjustmentStatus.Pending);
        await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId, status: AdjustmentStatus.Pending);
        await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId, status: AdjustmentStatus.Approved);
        await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId, status: AdjustmentStatus.Rejected);

        Assert.AreEqual(2, await BillingAdjustmentService.CountPendingAsync(db));
    }
}
