using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using Wellness_Center_Management_System.Services.Payments;
using WCTests.Infrastructure;

namespace WCTests.Billing;

[TestClass]
public sealed class BillingServiceTests : DbTestBase
{
    private readonly FakeBillingGateway gateway = new();

    private static string Money(decimal value) => $"{value:C}";

    // ---- Small helpers -------------------------------------------------------------------------------------

    [TestMethod]
    public void ToLocal_TreatsStoredTimeAsUtcRegardlessOfKind()
    {
        var utc = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var expected = utc.ToLocalTime();

        var fromUnspecified = BillingService.ToLocal(new DateTime(utc.Ticks, DateTimeKind.Unspecified));
        var fromLocalKind = BillingService.ToLocal(new DateTime(utc.Ticks, DateTimeKind.Local));

        Assert.AreEqual(expected, fromUnspecified);
        Assert.AreEqual(expected, fromLocalKind);
        Assert.AreEqual(DateTimeKind.Local, fromUnspecified.Kind);
    }

    [TestMethod]
    [DataRow(BillingPaymentStatus.Paid, true)]
    [DataRow(BillingPaymentStatus.Refunded, true)]
    [DataRow(BillingPaymentStatus.Pending, false)]
    [DataRow(BillingPaymentStatus.Failed, false)]
    [DataRow(BillingPaymentStatus.Waived, false)]
    public void HasReceipt_OnlyPaidAndRefundedCharges(BillingPaymentStatus status, bool expected) =>
        Assert.AreEqual(expected, BillingService.HasReceipt(new BillingRecord { PaymentStatus = status }));

    [TestMethod]
    public void Truncate_KeepsShortAndExactLengthValuesAndCutsLongOnes()
    {
        Assert.AreEqual("abc", BillingService.Truncate("abc", 5));
        Assert.AreEqual("abcde", BillingService.Truncate("abcde", 5));
        Assert.AreEqual("abcde", BillingService.Truncate("abcdef", 5));
        Assert.AreEqual(string.Empty, BillingService.Truncate(string.Empty, 5));
        Assert.AreEqual(string.Empty, BillingService.Truncate("abc", 0));
    }

    [TestMethod]
    public void Currency_IsUsd() => Assert.AreEqual("USD", BillingService.Currency);

    // ---- History -------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetHistory_ReturnsOnlyTheOwnersChargesNewestFirstWithTransactionIdAsTieBreaker()
    {
        await using var db = NewContext();
        var owner = await BillingTestData.AddMemberAsync(db);
        var other = await BillingTestData.AddMemberAsync(db);
        var t = new DateTime(2026, 1, 10, 8, 0, 0, DateTimeKind.Utc);
        var oldest = await BillingTestData.AddRecordAsync(db, owner.UserId, timestamp: t.AddDays(-5));
        var tieA = await BillingTestData.AddRecordAsync(db, owner.UserId, timestamp: t);
        var tieB = await BillingTestData.AddRecordAsync(db, owner.UserId, timestamp: t);
        await BillingTestData.AddRecordAsync(db, other.UserId, timestamp: t.AddDays(1));

        var history = await BillingService.GetHistoryAsync(db, owner.UserId);

        CollectionAssert.AreEqual(
            new[] { tieB.TransactionId, tieA.TransactionId, oldest.TransactionId },
            history.Select(r => r.TransactionId).ToArray());
    }

    [TestMethod]
    public async Task GetHistory_NoCharges_ReturnsEmptyList()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await BillingService.GetHistoryAsync(db, 12345)).Count);
    }

    [TestMethod]
    public async Task GetAdjustmentsForMember_ReturnsOnlyThatMembersRequestsNewestFirst()
    {
        await using var db = NewContext();
        var owner = await BillingTestData.AddMemberAsync(db);
        var other = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, owner.UserId);
        var otherRecord = await BillingTestData.AddRecordAsync(db, other.UserId);
        var now = DateTime.UtcNow;
        var older = await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, owner.UserId, requestedAt: now.AddHours(-2));
        var newer = await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, owner.UserId, requestedAt: now);
        await BillingTestData.AddAdjustmentAsync(db, otherRecord.TransactionId, other.UserId);

        var list = await BillingService.GetAdjustmentsForMemberAsync(db, owner.UserId);

        CollectionAssert.AreEqual(new[] { newer.AdjustmentId, older.AdjustmentId }, list.Select(a => a.AdjustmentId).ToArray());
    }

    // ---- Receipts ------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetReceipt_UnknownTransaction_ReturnsNull()
    {
        await using var db = NewContext();
        var staff = await BillingTestData.AddManagerAsync(db);

        Assert.IsNull(await BillingService.GetReceiptAsync(db, staff.UserId, 424242));
    }

    [TestMethod]
    [DataRow(BillingPaymentStatus.Pending)]
    [DataRow(BillingPaymentStatus.Failed)]
    [DataRow(BillingPaymentStatus.Waived)]
    public async Task GetReceipt_ChargeWithoutReceipt_ReturnsNullEvenForTheOwner(BillingPaymentStatus status)
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, status: status);

        Assert.IsNull(await BillingService.GetReceiptAsync(db, member.UserId, record.TransactionId));
    }

    [TestMethod]
    public async Task GetReceipt_SomeoneElse_ReturnsNullLikeAMissingReceipt()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var stranger = await BillingTestData.AddMemberAsync(db);
        var trainer = await BillingTestData.AddStaffAsync(db, "Personal Trainer");
        var record = await BillingTestData.AddRecordAsync(db, member.UserId);

        Assert.IsNull(await BillingService.GetReceiptAsync(db, stranger.UserId, record.TransactionId));
        Assert.IsNull(await BillingService.GetReceiptAsync(db, trainer.UserId, record.TransactionId));
    }

    [TestMethod]
    public async Task GetReceipt_Owner_SeesMemberDetailsTakerAndOnlyApprovedAdjustmentsInDecisionOrder()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db, "Pat Member");
        var desk = await BillingTestData.AddFrontDeskAsync(db, "Dana Desk");
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, recordedByStaffId: desk.UserId);
        var now = DateTime.UtcNow;
        var second = await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId,
            status: AdjustmentStatus.Approved, decidedAt: now);
        var first = await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId,
            status: AdjustmentStatus.Approved, decidedAt: now.AddHours(-3));
        await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId, status: AdjustmentStatus.Pending);
        await BillingTestData.AddAdjustmentAsync(db, record.TransactionId, member.UserId, status: AdjustmentStatus.Rejected, decidedAt: now);

        var receipt = await BillingService.GetReceiptAsync(db, member.UserId, record.TransactionId);

        Assert.IsNotNull(receipt);
        Assert.AreEqual(record.TransactionId, receipt.Record.TransactionId);
        Assert.AreEqual("Pat Member", receipt.MemberName);
        Assert.AreEqual(member.Email, receipt.MemberEmail);
        Assert.AreEqual("Dana Desk", receipt.TakenBy);
        CollectionAssert.AreEqual(new[] { first.AdjustmentId, second.AdjustmentId }, receipt.Adjustments.Select(a => a.AdjustmentId).ToArray());
    }

    [TestMethod]
    public async Task GetReceipt_RefundedChargeStillHasAReceipt_ForBillingStaff()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var desk = await BillingTestData.AddFrontDeskAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, status: BillingPaymentStatus.Refunded, refunded: 100m);

        var receipt = await BillingService.GetReceiptAsync(db, desk.UserId, record.TransactionId);

        Assert.IsNotNull(receipt);
        Assert.AreEqual(BillingPaymentStatus.Refunded, receipt.Record.PaymentStatus);
        Assert.IsNull(receipt.TakenBy);
        Assert.AreEqual(0, receipt.Adjustments.Count);
    }

    [TestMethod]
    public async Task GetReceipt_HouseholdLogin_SeesTheGuardiansReceipt()
    {
        await using var db = NewContext();
        var guardian = await BillingTestData.AddMemberAsync(db);
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        var account = await BillingTestData.AddHouseholdAccountAsync(db, household.HouseholdId, guardian.UserId);
        var record = await BillingTestData.AddRecordAsync(db, guardian.UserId);

        var receipt = await BillingService.GetReceiptAsync(db, account.UserId, record.TransactionId);

        Assert.IsNotNull(receipt);
        Assert.AreEqual(guardian.Name, receipt.MemberName);
    }

    [TestMethod]
    public async Task GetReceipt_MissingMemberAndStaffRows_FallBackToDefaults()
    {
        await using var db = NewContext();
        var desk = await BillingTestData.AddFrontDeskAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, 777777, recordedByStaffId: 888888);

        var receipt = await BillingService.GetReceiptAsync(db, desk.UserId, record.TransactionId);

        Assert.IsNotNull(receipt);
        Assert.AreEqual("Member", receipt.MemberName);
        Assert.AreEqual(string.Empty, receipt.MemberEmail);
        Assert.IsNull(receipt.TakenBy);
    }

    // ---- QuoteAsync: membership ----------------------------------------------------------------------------

    [TestMethod]
    public async Task Quote_Membership_UsesThePlanPriceAndName()
    {
        await using var db = NewContext();
        var plan = await BillingTestData.AddPlanAsync(db, "Gold", 49.99m, PlanBillingFrequency.Quarterly);
        var member = await BillingTestData.AddMemberAsync(db, planId: plan.PlanId);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Membership));

        Assert.IsNull(error);
        Assert.IsNotNull(quote);
        Assert.AreEqual(49.99m, quote.Amount);
        Assert.AreEqual("Gold membership (Quarterly)", quote.Description);
        Assert.AreEqual(BillingChargeType.Membership, quote.Type);
        Assert.IsNull(quote.ReservationId);
        Assert.IsNull(quote.TransactionId);
        Assert.IsNull(quote.GuestDayPassId);
    }

    [TestMethod]
    public async Task Quote_Membership_UnknownMember_IsNotFound()
    {
        await using var db = NewContext();

        var (quote, error) = await BillingService.QuoteAsync(db, 31337, new PaySource(PayKind.Membership));

        Assert.IsNull(quote);
        Assert.AreEqual("That member could not be found.", error);
    }

    [TestMethod]
    public async Task Quote_Membership_Inactive_IsRefused()
    {
        await using var db = NewContext();
        var plan = await BillingTestData.AddPlanAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, status: MemberMembershipStatus.Inactive, planId: plan.PlanId);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Membership));

        Assert.IsNull(quote);
        Assert.AreEqual("This membership is inactive. Reactivate it before taking a payment.", error);
    }

    [TestMethod]
    public async Task Quote_Membership_Holding_IsRefused()
    {
        await using var db = NewContext();
        var plan = await BillingTestData.AddPlanAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, status: MemberMembershipStatus.Holding, planId: plan.PlanId);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Membership));

        Assert.IsNull(quote);
        Assert.AreEqual("This membership is on hold, so no dues are collected. The member can end the hold from My Membership.", error);
    }

    [TestMethod]
    public async Task Quote_Membership_NoPlan_IsRefused()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Membership));

        Assert.IsNull(quote);
        Assert.AreEqual("This member has no membership plan to bill.", error);
    }

    // ---- QuoteAsync: program -------------------------------------------------------------------------------

    [TestMethod]
    public async Task Quote_Program_WithoutAReservationId_AsksToChoose()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Program));

        Assert.IsNull(quote);
        Assert.AreEqual("Choose a program registration to pay for.", error);
    }

    [TestMethod]
    public async Task Quote_Program_OwnRegistration_UsesTheServicePrice()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var start = new DateTime(2031, 3, 7, 9, 30, 0);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId, 25.50m, "Pilates", start: start);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Program, reservation.ReservationId));

        Assert.IsNull(error);
        Assert.IsNotNull(quote);
        Assert.AreEqual(25.50m, quote.Amount);
        Assert.AreEqual($"Pilates on {start:MMM d}", quote.Description);
        Assert.AreEqual(BillingChargeType.Program, quote.Type);
        Assert.AreEqual(reservation.ReservationId, quote.ReservationId);
        Assert.IsNull(quote.TransactionId);
    }

    [TestMethod]
    public async Task Quote_Program_GuardianPayingForADependent_NamesTheDependent()
    {
        await using var db = NewContext();
        var guardian = await BillingTestData.AddMemberAsync(db);
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        var child = await BillingTestData.AddMemberAsync(db, "Sam Child", householdId: household.HouseholdId);
        var start = new DateTime(2031, 3, 7, 9, 30, 0);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, child.UserId, 12m, "Swim", start: start);

        var (quote, error) = await BillingService.QuoteAsync(db, guardian.UserId, new PaySource(PayKind.Program, reservation.ReservationId));

        Assert.IsNull(error);
        Assert.IsNotNull(quote);
        Assert.AreEqual($"Swim on {start:MMM d} for Sam Child", quote.Description);
        Assert.AreEqual(12m, quote.Amount);
    }

    [TestMethod]
    public async Task Quote_Program_UnknownReservation_IsNotActive()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Program, 987654));

        Assert.IsNull(quote);
        Assert.AreEqual("That registration is not active.", error);
    }

    [TestMethod]
    [DataRow(ReservationStatus.Waitlisted)]
    [DataRow(ReservationStatus.Cancelled)]
    [DataRow(ReservationStatus.Expired)]
    public async Task Quote_Program_NotConfirmedReservation_IsNotActive(ReservationStatus status)
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId, status: status);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Program, reservation.ReservationId));

        Assert.IsNull(quote);
        Assert.AreEqual("That registration is not active.", error);
    }

    [TestMethod]
    public async Task Quote_Program_ReservationForAnotherMember_IsRefused()
    {
        await using var db = NewContext();
        var payer = await BillingTestData.AddMemberAsync(db);
        var stranger = await BillingTestData.AddMemberAsync(db);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, stranger.UserId);

        var (quote, error) = await BillingService.QuoteAsync(db, payer.UserId, new PaySource(PayKind.Program, reservation.ReservationId));

        Assert.IsNull(quote);
        Assert.AreEqual("That registration doesn't belong to this member or their household.", error);
    }

    [TestMethod]
    public async Task Quote_Program_DependentOfADifferentHousehold_IsRefused()
    {
        await using var db = NewContext();
        var payer = await BillingTestData.AddMemberAsync(db);
        var otherGuardian = await BillingTestData.AddMemberAsync(db);
        var household = await BillingTestData.AddHouseholdAsync(db, otherGuardian.UserId);
        var child = await BillingTestData.AddMemberAsync(db, householdId: household.HouseholdId);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, child.UserId);

        var (quote, error) = await BillingService.QuoteAsync(db, payer.UserId, new PaySource(PayKind.Program, reservation.ReservationId));

        Assert.IsNull(quote);
        Assert.AreEqual("That registration doesn't belong to this member or their household.", error);
    }

    [TestMethod]
    public async Task Quote_Program_ReservationWhoseMemberRowIsGone_IsRefused()
    {
        await using var db = NewContext();
        var payer = await BillingTestData.AddMemberAsync(db);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, 555555);

        var (quote, error) = await BillingService.QuoteAsync(db, payer.UserId, new PaySource(PayKind.Program, reservation.ReservationId));

        Assert.IsNull(quote);
        Assert.AreEqual("That registration doesn't belong to this member or their household.", error);
    }

    [TestMethod]
    public async Task Quote_Program_AlreadyPaid_SaysSo()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId);
        await BillingTestData.AddRecordAsync(db, member.UserId, status: BillingPaymentStatus.Paid,
            type: BillingChargeType.Program, reservationId: reservation.ReservationId);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Program, reservation.ReservationId));

        Assert.IsNull(quote);
        Assert.AreEqual("This registration has already been paid.", error);
    }

    [TestMethod]
    [DataRow(BillingPaymentStatus.Pending)]
    [DataRow(BillingPaymentStatus.Failed)]
    [DataRow(BillingPaymentStatus.Refunded)]
    [DataRow(BillingPaymentStatus.Waived)]
    public async Task Quote_Program_AlreadyHasAnUnpaidOrClosedCharge_PointsToOutstandingBalances(BillingPaymentStatus status)
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId);
        await BillingTestData.AddRecordAsync(db, member.UserId, status: status,
            type: BillingChargeType.Program, reservationId: reservation.ReservationId);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Program, reservation.ReservationId));

        Assert.IsNull(quote);
        Assert.AreEqual("This registration already has a charge. Pay it from the outstanding balances.", error);
    }

    [TestMethod]
    public async Task Quote_Program_FreeService_HasNoFee()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId, price: 0m);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Program, reservation.ReservationId));

        Assert.IsNull(quote);
        Assert.AreEqual("This program has no fee to collect.", error);
    }

    [TestMethod]
    public async Task Quote_Program_CancelledSession_HasNoFee()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId, cancelledSession: true);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Program, reservation.ReservationId));

        Assert.IsNull(quote);
        Assert.AreEqual("This program has no fee to collect.", error);
    }

    // ---- QuoteAsync: outstanding ---------------------------------------------------------------------------

    [TestMethod]
    public async Task Quote_Outstanding_WithoutATransactionId_AsksToChoose()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Outstanding));

        Assert.IsNull(quote);
        Assert.AreEqual("Choose an outstanding charge to pay.", error);
    }

    [TestMethod]
    public async Task Quote_Outstanding_UsesTheAmountStillDueAfterAdjustments()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 100m, BillingPaymentStatus.Failed, "Spin class",
            BillingChargeType.Program, adjusted: -30m, reservationId: reservation.ReservationId);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Outstanding, TransactionId: record.TransactionId));

        Assert.IsNull(error);
        Assert.IsNotNull(quote);
        Assert.AreEqual(70m, quote.Amount);
        Assert.AreEqual("Spin class", quote.Description);
        Assert.AreEqual(BillingChargeType.Program, quote.Type);
        Assert.AreEqual(reservation.ReservationId, quote.ReservationId);
        Assert.AreEqual(record.TransactionId, quote.TransactionId);
    }

    [TestMethod]
    public async Task Quote_Outstanding_MissingDescription_FallsBackToAGenericOne()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 20m, BillingPaymentStatus.Pending, description: null);

        var (quote, _) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Outstanding, TransactionId: record.TransactionId));

        Assert.IsNotNull(quote);
        Assert.AreEqual("Outstanding balance", quote.Description);
    }

    [TestMethod]
    public async Task Quote_Outstanding_UnknownChargeOtherMembersChargePaidChargeOrZeroDue_AreAllNotOutstanding()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var other = await BillingTestData.AddMemberAsync(db);
        var others = await BillingTestData.AddRecordAsync(db, other.UserId, 20m, BillingPaymentStatus.Pending);
        var paid = await BillingTestData.AddRecordAsync(db, member.UserId, 20m, BillingPaymentStatus.Paid);
        var zeroDue = await BillingTestData.AddRecordAsync(db, member.UserId, 20m, BillingPaymentStatus.Pending, adjusted: -20m);

        foreach (var id in new[] { 999999, others.TransactionId, paid.TransactionId, zeroDue.TransactionId })
        {
            var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource(PayKind.Outstanding, TransactionId: id));

            Assert.IsNull(quote, $"transaction {id}");
            Assert.AreEqual("That charge is not outstanding.", error, $"transaction {id}");
        }
    }

    [TestMethod]
    public async Task Quote_UnknownKind_IsTreatedAsOutstanding()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);

        var (quote, error) = await BillingService.QuoteAsync(db, member.UserId, new PaySource((PayKind)99));

        Assert.IsNull(quote);
        Assert.AreEqual("Choose an outstanding charge to pay.", error);
    }

    // ---- GetPayablesAsync ----------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetPayables_UnknownMember_ReturnsNull()
    {
        await using var db = NewContext();

        Assert.IsNull(await BillingService.GetPayablesAsync(db, 31337));
    }

    [TestMethod]
    public async Task GetPayables_MemberWithNothingOwed_HasEmptyListsAndNoNote()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);

        var payables = await BillingService.GetPayablesAsync(db, member.UserId);

        Assert.IsNotNull(payables);
        Assert.AreEqual(member.UserId, payables.Member.UserId);
        Assert.IsNull(payables.Plan);
        Assert.IsNull(payables.MembershipNote);
        Assert.AreEqual(0, payables.Outstanding.Count);
        Assert.AreEqual(0, payables.Programs.Count);
    }

    [TestMethod]
    public async Task GetPayables_Outstanding_OnlyUnpaidChargesWithAnAmountDue_OldestFirst()
    {
        await using var db = NewContext();
        var plan = await BillingTestData.AddPlanAsync(db, "Silver", 30m);
        var member = await BillingTestData.AddMemberAsync(db, planId: plan.PlanId);
        var other = await BillingTestData.AddMemberAsync(db);
        var now = DateTime.UtcNow;
        var newer = await BillingTestData.AddRecordAsync(db, member.UserId, 10m, BillingPaymentStatus.Pending, timestamp: now);
        var older = await BillingTestData.AddRecordAsync(db, member.UserId, 10m, BillingPaymentStatus.Failed, timestamp: now.AddDays(-3));
        await BillingTestData.AddRecordAsync(db, member.UserId, 10m, BillingPaymentStatus.Pending, adjusted: -10m);
        await BillingTestData.AddRecordAsync(db, member.UserId, 10m, BillingPaymentStatus.Paid);
        await BillingTestData.AddRecordAsync(db, member.UserId, 10m, BillingPaymentStatus.Refunded);
        await BillingTestData.AddRecordAsync(db, member.UserId, 10m, BillingPaymentStatus.Waived);
        await BillingTestData.AddRecordAsync(db, other.UserId, 10m, BillingPaymentStatus.Pending);

        var payables = await BillingService.GetPayablesAsync(db, member.UserId);

        Assert.IsNotNull(payables);
        Assert.AreEqual("Silver", payables.Plan!.PlanName);
        CollectionAssert.AreEqual(new[] { older.TransactionId, newer.TransactionId }, payables.Outstanding.Select(r => r.TransactionId).ToArray());
    }

    [TestMethod]
    public async Task GetPayables_Programs_IncludeOwnAndHouseholdFeesThatAreConfirmedPricedAndUncharged()
    {
        await using var db = NewContext();
        var guardian = await BillingTestData.AddMemberAsync(db, "Gail Guardian");
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        var child = await BillingTestData.AddMemberAsync(db, "Sam Child", householdId: household.HouseholdId);
        var stranger = await BillingTestData.AddMemberAsync(db);
        var otherGuardian = await BillingTestData.AddMemberAsync(db);
        var otherHousehold = await BillingTestData.AddHouseholdAsync(db, otherGuardian.UserId);
        var otherChild = await BillingTestData.AddMemberAsync(db, householdId: otherHousehold.HouseholdId);
        var day = new DateTime(2031, 5, 1, 10, 0, 0);

        var (_, lateSession, lateOwn) = await BillingTestData.AddReservationAsync(db, guardian.UserId, 40m, "Late Yoga", start: day.AddDays(2));
        var (_, earlySession, earlyChild) = await BillingTestData.AddReservationAsync(db, child.UserId, 15m, "Early Swim", start: day);
        await BillingTestData.AddReservationAsync(db, guardian.UserId, 0m, "Free Walk", start: day);
        await BillingTestData.AddReservationAsync(db, guardian.UserId, 10m, "Waitlisted", ReservationStatus.Waitlisted, day);
        await BillingTestData.AddReservationAsync(db, guardian.UserId, 10m, "Cancelled Class", start: day, cancelledSession: true);
        var (_, _, charged) = await BillingTestData.AddReservationAsync(db, guardian.UserId, 10m, "Already Billed", start: day);
        await BillingTestData.AddRecordAsync(db, guardian.UserId, 10m, BillingPaymentStatus.Pending, reservationId: charged.ReservationId);
        await BillingTestData.AddReservationAsync(db, stranger.UserId, 10m, "Stranger Class", start: day);
        await BillingTestData.AddReservationAsync(db, otherChild.UserId, 10m, "Other Household", start: day);

        var payables = await BillingService.GetPayablesAsync(db, guardian.UserId);

        Assert.IsNotNull(payables);
        Assert.AreEqual(2, payables.Programs.Count);
        var first = payables.Programs[0];
        Assert.AreEqual(earlyChild.ReservationId, first.ReservationId);
        Assert.AreEqual(child.UserId, first.ParticipantId);
        Assert.AreEqual("Sam Child", first.ParticipantName);
        Assert.AreEqual("Early Swim", first.ServiceName);
        Assert.AreEqual(day, first.Start);
        Assert.AreEqual(15m, first.Price);
        var second = payables.Programs[1];
        Assert.AreEqual(lateOwn.ReservationId, second.ReservationId);
        Assert.AreEqual("Gail Guardian", second.ParticipantName);
        Assert.AreEqual(40m, second.Price);
        Assert.IsNotNull(lateSession);
        Assert.IsNotNull(earlySession);
    }

    [TestMethod]
    public async Task GetPayables_Dependent_DoesNotSeeTheGuardiansPrograms()
    {
        await using var db = NewContext();
        var guardian = await BillingTestData.AddMemberAsync(db);
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        var child = await BillingTestData.AddMemberAsync(db, householdId: household.HouseholdId);
        await BillingTestData.AddReservationAsync(db, guardian.UserId);

        var payables = await BillingService.GetPayablesAsync(db, child.UserId);

        Assert.IsNotNull(payables);
        Assert.AreEqual(0, payables.Programs.Count);
    }

    [TestMethod]
    public async Task GetPayables_Note_DescribesTheMostRecentPaidMembershipPayment()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var latest = new DateTime(2026, 4, 15, 18, 0, 0, DateTimeKind.Utc);
        await BillingTestData.AddRecordAsync(db, member.UserId, 40m, BillingPaymentStatus.Paid, timestamp: latest.AddDays(-30));
        await BillingTestData.AddRecordAsync(db, member.UserId, 55.25m, BillingPaymentStatus.Paid, timestamp: latest);
        await BillingTestData.AddRecordAsync(db, member.UserId, 99m, BillingPaymentStatus.Failed, timestamp: latest.AddDays(5));
        await BillingTestData.AddRecordAsync(db, member.UserId, 77m, BillingPaymentStatus.Paid, type: BillingChargeType.Program, timestamp: latest.AddDays(6));

        var payables = await BillingService.GetPayablesAsync(db, member.UserId);

        Assert.IsNotNull(payables);
        Assert.AreEqual(
            $"The last membership payment ({Money(55.25m)}) was recorded on {BillingService.ToLocal(latest):MMM d, yyyy}.",
            payables.MembershipNote);
    }

    // ---- ProcessPaymentAsync -------------------------------------------------------------------------------

    private async Task<(Member Member, Staff Desk, MembershipPlan Plan)> SeedMembershipAsync(decimal price = 50m)
    {
        await using var db = NewContext();
        var plan = await BillingTestData.AddPlanAsync(db, "Gold", price);
        var member = await BillingTestData.AddMemberAsync(db, "Pat Member", planId: plan.PlanId);
        var desk = await BillingTestData.AddFrontDeskAsync(db, "Dana Desk");
        return (member, desk, plan);
    }

    [TestMethod]
    public async Task ProcessPayment_Membership_Approved_RecordsPaidChargeAndNotifiesTheMember()
    {
        var (member, desk, _) = await SeedMembershipAsync(50m);
        gateway.ChargeResponse = new GatewayResult(true, "ch_approved_ref", null);
        PaymentResult result;
        await using (var db = NewContext())
        {
            result = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId,
                new PaySource(PayKind.Membership), BillingTestData.GoodCard());
        }

        Assert.AreEqual(PaymentOutcome.Approved, result.Outcome);
        Assert.AreEqual($"Payment of {Money(50m)} approved.", result.Message);
        Assert.IsNotNull(result.Record);

        await using var check = NewContext();
        var record = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(result.Record.TransactionId, record.TransactionId);
        Assert.AreEqual(member.UserId, record.MemberId);
        Assert.AreEqual(50m, record.Amount);
        Assert.AreEqual("USD", record.Currency);
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
        Assert.AreEqual("ch_approved_ref", record.PaymentToken);
        Assert.AreEqual($"/receipts/{record.TransactionId}", record.ReceiptUrl);
        Assert.AreEqual(BillingChargeType.Membership, record.ChargeType);
        Assert.AreEqual("Gold membership (Monthly)", record.Description);
        Assert.AreEqual("Visa", record.CardBrand);
        Assert.AreEqual("4242", record.CardLast4);
        Assert.AreEqual(desk.UserId, record.RecordedByStaffId);
        Assert.IsNull(record.FailureReason);
        Assert.IsNull(record.BillingScheduleId);
        Assert.IsNull(record.AlertAcknowledgedAt);

        Assert.AreEqual(1, gateway.Tokenized.Count);
        Assert.AreEqual(1, gateway.Charges.Count);
        Assert.AreEqual(("tok_visa_4242_ok", 50m, "USD", "Gold membership (Monthly)"), gateway.Charges[0]);

        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual(member.UserId, notification.UserId);
        Assert.AreEqual(NotificationCategory.Billing, notification.Category);
        Assert.AreEqual($"Payment received: {Money(50m)}", notification.Subject);
        Assert.AreEqual(
            $"We received your payment of {Money(50m)} for Gold membership (Monthly). A receipt is available in your billing history.",
            notification.Body);
        Assert.AreEqual("/billing", notification.LinkUrl);
    }

    [TestMethod]
    public async Task ProcessPayment_Approved_WritesFinancialAuditRows()
    {
        var (member, desk, _) = await SeedMembershipAsync();
        await using (var db = NewContext())
        {
            await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId, new PaySource(PayKind.Membership), BillingTestData.GoodCard());
        }

        await using var check = NewContext();
        var actions = await check.AuditLogs.Where(a => a.Category == AuditCategory.Financial).Select(a => a.Action).ToListAsync();
        CollectionAssert.Contains(actions, "BillingRecordAdded");
        CollectionAssert.Contains(actions, "BillingRecordModified");
    }

    [TestMethod]
    public async Task ProcessPayment_Declined_RecordsFailedChargeWithReasonAndNotifies()
    {
        var (member, desk, _) = await SeedMembershipAsync(50m);
        gateway.ChargeResponse = new GatewayResult(false, null, "The card has insufficient funds.");
        PaymentResult result;
        await using (var db = NewContext())
        {
            result = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId,
                new PaySource(PayKind.Membership), BillingTestData.GoodCard());
        }

        Assert.AreEqual(PaymentOutcome.Declined, result.Outcome);
        Assert.AreEqual("The card has insufficient funds.", result.Message);

        await using var check = NewContext();
        var record = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Failed, record.PaymentStatus);
        Assert.AreEqual("The card has insufficient funds.", record.FailureReason);
        Assert.AreEqual("pending", record.PaymentToken);
        Assert.IsNull(record.ReceiptUrl);
        Assert.AreEqual("Visa", record.CardBrand);
        Assert.AreEqual("4242", record.CardLast4);

        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual($"Payment failed: {Money(50m)}", notification.Subject);
        Assert.AreEqual(
            $"We couldn't process your payment of {Money(50m)} for Gold membership (Monthly): The card has insufficient funds..",
            notification.Body);
    }

    [TestMethod]
    public async Task ProcessPayment_DeclinedWithoutAReason_UsesADefaultMessage()
    {
        var (member, desk, _) = await SeedMembershipAsync();
        gateway.ChargeResponse = new GatewayResult(false, null, null);
        await using var db = NewContext();

        var result = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId,
            new PaySource(PayKind.Membership), BillingTestData.GoodCard());

        Assert.AreEqual(PaymentOutcome.Declined, result.Outcome);
        Assert.AreEqual("The payment was declined.", result.Message);
        Assert.AreEqual("The payment was declined.", result.Record!.FailureReason);
    }

    [TestMethod]
    public async Task ProcessPayment_VeryLongFailureReason_IsCutTo200Characters()
    {
        var (member, desk, _) = await SeedMembershipAsync();
        gateway.ChargeResponse = new GatewayResult(false, null, new string('x', 250));
        await using var db = NewContext();

        var result = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId,
            new PaySource(PayKind.Membership), BillingTestData.GoodCard());

        Assert.AreEqual(new string('x', 200), result.Message);
        await using var check = NewContext();
        Assert.AreEqual(200, (await check.BillingRecords.SingleAsync()).FailureReason!.Length);
    }

    [TestMethod]
    public async Task ProcessPayment_ExactlyTwoHundredCharacterReason_IsKeptWhole()
    {
        var (member, desk, _) = await SeedMembershipAsync();
        gateway.ChargeResponse = new GatewayResult(false, null, new string('y', 200));
        await using var db = NewContext();

        var result = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId,
            new PaySource(PayKind.Membership), BillingTestData.GoodCard());

        Assert.AreEqual(new string('y', 200), result.Message);
    }

    [TestMethod]
    public async Task ProcessPayment_NotBillingStaff_IsNotAllowedAndNothingHappens()
    {
        var (member, _, _) = await SeedMembershipAsync();
        int trainerId;
        await using (var db = NewContext())
        {
            trainerId = (await BillingTestData.AddStaffAsync(db, "Personal Trainer")).UserId;
        }

        await using var context = NewContext();
        var asTrainer = await BillingService.ProcessPaymentAsync(context, gateway, trainerId, member.UserId, new PaySource(PayKind.Membership), BillingTestData.GoodCard());
        var asMember = await BillingService.ProcessPaymentAsync(context, gateway, member.UserId, member.UserId, new PaySource(PayKind.Membership), BillingTestData.GoodCard());

        foreach (var result in new[] { asTrainer, asMember })
        {
            Assert.AreEqual(PaymentOutcome.NotAllowed, result.Outcome);
            Assert.IsNull(result.Record);
            Assert.AreEqual("Only front-desk staff and managers can take payments.", result.Message);
        }

        Assert.AreEqual(0, gateway.Tokenized.Count);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingRecords.CountAsync());
    }

    [TestMethod]
    public async Task ProcessPayment_NothingToCollect_IsNotPayableWithoutCallingTheGateway()
    {
        await using var db = NewContext();
        var desk = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db);

        var result = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId,
            new PaySource(PayKind.Membership), BillingTestData.GoodCard());

        Assert.AreEqual(PaymentOutcome.NotPayable, result.Outcome);
        Assert.IsNull(result.Record);
        Assert.AreEqual("This member has no membership plan to bill.", result.Message);
        Assert.AreEqual(0, gateway.Tokenized.Count);
    }

    [TestMethod]
    public async Task ProcessPayment_InvalidCard_ReturnsTheTokenizerError()
    {
        var (member, desk, _) = await SeedMembershipAsync();
        gateway.TokenizeResponse = new TokenizeResult(false, null, null, null, "The card number is not valid.");
        await using var db = NewContext();

        var result = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId,
            new PaySource(PayKind.Membership), BillingTestData.GoodCard());

        Assert.AreEqual(PaymentOutcome.InvalidCard, result.Outcome);
        Assert.IsNull(result.Record);
        Assert.AreEqual("The card number is not valid.", result.Message);
        Assert.AreEqual(0, gateway.Charges.Count);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.BillingRecords.CountAsync());
    }

    [TestMethod]
    public async Task ProcessPayment_InvalidCardWithoutAnError_UsesADefaultMessage()
    {
        var (member, desk, _) = await SeedMembershipAsync();
        gateway.TokenizeResponse = new TokenizeResult(false, null, null, null, null);
        await using var db = NewContext();

        var result = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId,
            new PaySource(PayKind.Membership), BillingTestData.GoodCard());

        Assert.AreEqual(PaymentOutcome.InvalidCard, result.Outcome);
        Assert.AreEqual("The card could not be read.", result.Message);
    }

    [TestMethod]
    public async Task ProcessPayment_Program_RecordsTheReservationAndRejectsAPaymentTwice()
    {
        await using var db = NewContext();
        var desk = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db);
        var (_, _, reservation) = await BillingTestData.AddReservationAsync(db, member.UserId, 25m, "Yoga");
        var source = new PaySource(PayKind.Program, reservation.ReservationId);

        var first = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId, source, BillingTestData.GoodCard());
        var second = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId, source, BillingTestData.GoodCard());

        Assert.AreEqual(PaymentOutcome.Approved, first.Outcome);
        Assert.AreEqual(PaymentOutcome.NotPayable, second.Outcome);
        Assert.AreEqual("This registration has already been paid.", second.Message);
        await using var check = NewContext();
        var record = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(reservation.ReservationId, record.ReservationId);
        Assert.AreEqual(BillingChargeType.Program, record.ChargeType);
        Assert.AreEqual(25m, record.Amount);
        Assert.AreEqual(1, gateway.Charges.Count);
    }

    [TestMethod]
    public async Task ProcessPayment_Outstanding_PaysTheExistingChargeForTheReducedAmountAndClearsTheAlert()
    {
        await using var db = NewContext();
        var firstDesk = await BillingTestData.AddFrontDeskAsync(db);
        var secondDesk = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 100m, BillingPaymentStatus.Failed, adjusted: -30m,
            recordedByStaffId: firstDesk.UserId, failureReason: "The card has expired.");
        record.AlertAcknowledgedAt = DateTime.UtcNow;
        record.AlertAcknowledgedByStaffId = firstDesk.UserId;
        await db.SaveChangesAsync();

        var result = await BillingService.ProcessPaymentAsync(db, gateway, secondDesk.UserId, member.UserId,
            new PaySource(PayKind.Outstanding, TransactionId: record.TransactionId), BillingTestData.GoodCard());

        Assert.AreEqual(PaymentOutcome.Approved, result.Outcome);
        Assert.AreEqual($"Payment of {Money(70m)} approved.", result.Message);
        Assert.AreEqual(70m, gateway.Charges.Single().Amount);

        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Paid, saved.PaymentStatus);
        Assert.AreEqual(100m, saved.Amount);
        Assert.AreEqual(70m, saved.NetAmount);
        Assert.IsNull(saved.FailureReason);
        Assert.IsNull(saved.AlertAcknowledgedAt);
        Assert.IsNull(saved.AlertAcknowledgedByStaffId);
        Assert.AreEqual(secondDesk.UserId, saved.RecordedByStaffId);
        Assert.AreEqual($"/receipts/{saved.TransactionId}", saved.ReceiptUrl);
    }

    [TestMethod]
    public async Task ProcessPayment_OutstandingThatDeclinesAgain_RaisesAFreshAlert()
    {
        await using var db = NewContext();
        var desk = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 40m, BillingPaymentStatus.Failed, failureReason: "Old failure");
        record.AlertAcknowledgedAt = DateTime.UtcNow;
        record.AlertAcknowledgedByStaffId = desk.UserId;
        await db.SaveChangesAsync();
        gateway.ChargeResponse = new GatewayResult(false, null, "The card was declined by the issuing bank.");

        var result = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId,
            new PaySource(PayKind.Outstanding, TransactionId: record.TransactionId), BillingTestData.GoodCard());

        Assert.AreEqual(PaymentOutcome.Declined, result.Outcome);
        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Failed, saved.PaymentStatus);
        Assert.AreEqual("The card was declined by the issuing bank.", saved.FailureReason);
        Assert.IsNull(saved.AlertAcknowledgedAt);
        Assert.AreEqual(1, (await BillingService.GetFailedAlertsAsync(check)).Count);
    }

    [TestMethod]
    public async Task ProcessPayment_ConcurrentChangeWhilePaying_ReturnsConflictAndSavesNothing()
    {
        var (member, desk, _) = await SeedMembershipAsync();
        gateway.OnCharge = async () =>
        {
            await using var other = NewContext();
            await other.BillingRecords.ExecuteUpdateAsync(s => s.SetProperty(b => b.Description, "changed elsewhere"));
        };
        PaymentResult result;
        await using (var db = NewContext())
        {
            result = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, member.UserId,
                new PaySource(PayKind.Membership), BillingTestData.GoodCard());
        }

        Assert.AreEqual(PaymentOutcome.Conflict, result.Outcome);
        Assert.IsNotNull(result.Record);
        Assert.AreEqual(
            "This charge was changed by someone else while the payment was processed. Check the billing history before trying again.",
            result.Message);

        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Pending, saved.PaymentStatus);
        Assert.AreEqual("changed elsewhere", saved.Description);
        Assert.AreEqual("pending", saved.PaymentToken);
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task ProcessPayment_DependentsOwnMembership_NotifiesTheGuardianNamingTheDependent()
    {
        await using var db = NewContext();
        var desk = await BillingTestData.AddFrontDeskAsync(db);
        var plan = await BillingTestData.AddPlanAsync(db, "Junior", 20m);
        var guardian = await BillingTestData.AddMemberAsync(db, "Gail Guardian");
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        var child = await BillingTestData.AddMemberAsync(db, "Sam Child", planId: plan.PlanId, householdId: household.HouseholdId);

        var result = await BillingService.ProcessPaymentAsync(db, gateway, desk.UserId, child.UserId,
            new PaySource(PayKind.Membership), BillingTestData.GoodCard());

        Assert.AreEqual(PaymentOutcome.Approved, result.Outcome);
        await using var check = NewContext();
        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual(guardian.UserId, notification.UserId);
        Assert.AreEqual($"Sam Child: Payment received: {Money(20m)}", notification.Subject);
        Assert.StartsWith("This is about Sam Child. ", notification.Body);
    }

    [TestMethod]
    public async Task ProcessPayment_WithTheSimulatedGateway_ApprovesATestCardAndDeclinesTheDeclineCard()
    {
        var (member, desk, _) = await SeedMembershipAsync(50m);
        var simulated = new SimulatedPaymentGateway();
        await using var db = NewContext();

        var declined = await BillingService.ProcessPaymentAsync(db, simulated, desk.UserId, member.UserId,
            new PaySource(PayKind.Membership), BillingTestData.GoodCard("4000000000000002"));
        var approved = await BillingService.ProcessPaymentAsync(db, simulated, desk.UserId, member.UserId,
            new PaySource(PayKind.Membership), BillingTestData.GoodCard());

        Assert.AreEqual(PaymentOutcome.Declined, declined.Outcome);
        Assert.AreEqual("The card was declined by the issuing bank.", declined.Message);
        Assert.AreEqual(PaymentOutcome.Approved, approved.Outcome);
        Assert.StartsWith("ch_", approved.Record!.PaymentToken);
        Assert.AreEqual("4242", approved.Record.CardLast4);
    }

    // ---- ChargeAndRecordAsync (internal) -------------------------------------------------------------------

    [TestMethod]
    public async Task ChargeAndRecord_ExistingChargeNoLongerOutstanding_IsNotPayableAndDoesNotCharge()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var paid = await BillingTestData.AddRecordAsync(db, member.UserId, 10m, BillingPaymentStatus.Paid);
        var quote = new ChargeQuote(10m, "x", BillingChargeType.Membership, null, paid.TransactionId);

        var result = await BillingService.ChargeAndRecordAsync(db, gateway, member.UserId, quote, "tok_visa_4242_ok", "Visa", "4242", null, null);

        Assert.AreEqual(PaymentOutcome.NotPayable, result.Outcome);
        Assert.AreEqual("That charge is no longer outstanding.", result.Message);
        Assert.AreEqual(paid.TransactionId, result.Record!.TransactionId);
        Assert.AreEqual(0, gateway.Charges.Count);
    }

    [TestMethod]
    public async Task ChargeAndRecord_ExistingChargeOfAnotherMember_Throws()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var other = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, other.UserId, 10m, BillingPaymentStatus.Pending);
        var quote = new ChargeQuote(10m, "x", BillingChargeType.Membership, null, record.TransactionId);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            BillingService.ChargeAndRecordAsync(db, gateway, member.UserId, quote, "tok_visa_4242_ok", "Visa", "4242", null, null));
        Assert.AreEqual(0, gateway.Charges.Count);
    }

    [TestMethod]
    public async Task ChargeAndRecord_SystemPaymentOnAnExistingCharge_KeepsTheOriginalStaffMember()
    {
        await using var db = NewContext();
        var desk = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, 10m, BillingPaymentStatus.Pending, recordedByStaffId: desk.UserId);
        var quote = new ChargeQuote(10m, "x", BillingChargeType.Membership, null, record.TransactionId);

        var result = await BillingService.ChargeAndRecordAsync(db, gateway, member.UserId, quote, "tok_visa_4242_ok", "Visa", "4242", null, null);

        Assert.AreEqual(PaymentOutcome.Approved, result.Outcome);
        await using var check = NewContext();
        Assert.AreEqual(desk.UserId, (await check.BillingRecords.SingleAsync()).RecordedByStaffId);
    }

    [TestMethod]
    public async Task ChargeAndRecord_PaymentWithNoStaffAndNoSchedule_HasNoRecorder()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var quote = new ChargeQuote(12m, "Online dues", BillingChargeType.Membership, null, null);

        var result = await BillingService.ChargeAndRecordAsync(db, gateway, member.UserId, quote, "tok_visa_4242_ok", null, null, null, null);

        Assert.AreEqual(PaymentOutcome.Approved, result.Outcome);
        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync();
        Assert.IsNull(saved.RecordedByStaffId);
        Assert.IsNull(saved.CardBrand);
        Assert.IsNull(saved.CardLast4);
        Assert.IsNull(saved.BillingScheduleId);
    }

    [TestMethod]
    public async Task ChargeAndRecord_GuestPassFee_ActivatesThePassWhenPaid()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var pass = await BillingTestData.AddGuestPassAsync(db, member.UserId, waiverSigned: true);
        var quote = new ChargeQuote(15m, "Guest day pass", BillingChargeType.GuestPass, null, null, pass.GuestDayPassId);

        var result = await BillingService.ChargeAndRecordAsync(db, gateway, member.UserId, quote, "tok_visa_4242_ok", "Visa", "4242", null, null);

        Assert.AreEqual(PaymentOutcome.Approved, result.Outcome);
        await using var check = NewContext();
        var savedPass = await check.GuestDayPasses.SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Paid, savedPass.PaymentStatus);
        Assert.AreEqual(GuestDayPassStatus.Active, savedPass.PassStatus);
        Assert.AreEqual(pass.GuestDayPassId, (await check.BillingRecords.SingleAsync()).GuestDayPassId);
    }

    [TestMethod]
    public async Task ChargeAndRecord_GuestPassFeeDeclined_LeavesThePassPending()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var pass = await BillingTestData.AddGuestPassAsync(db, member.UserId);
        var quote = new ChargeQuote(15m, "Guest day pass", BillingChargeType.GuestPass, null, null, pass.GuestDayPassId);
        gateway.ChargeResponse = new GatewayResult(false, null, "The card has expired.");

        var result = await BillingService.ChargeAndRecordAsync(db, gateway, member.UserId, quote, "tok_visa_4242_ok", "Visa", "4242", null, null);

        Assert.AreEqual(PaymentOutcome.Declined, result.Outcome);
        await using var check = NewContext();
        var savedPass = await check.GuestDayPasses.SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Pending, savedPass.PaymentStatus);
        Assert.AreEqual(GuestDayPassStatus.Pending, savedPass.PassStatus);
    }

    [TestMethod]
    public async Task ChargeAndRecord_ConflictOnAGuestPassCharge_RollsBackThePassToo()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db);
        var pass = await BillingTestData.AddGuestPassAsync(db, member.UserId);
        var quote = new ChargeQuote(15m, "Guest day pass", BillingChargeType.GuestPass, null, null, pass.GuestDayPassId);
        gateway.OnCharge = async () =>
        {
            await using var other = NewContext();
            await other.BillingRecords.ExecuteUpdateAsync(s => s.SetProperty(b => b.Description, "changed elsewhere"));
        };

        var result = await BillingService.ChargeAndRecordAsync(db, gateway, member.UserId, quote, "tok_visa_4242_ok", "Visa", "4242", null, null);

        Assert.AreEqual(PaymentOutcome.Conflict, result.Outcome);
        await using var check = NewContext();
        var savedPass = await check.GuestDayPasses.SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Pending, savedPass.PaymentStatus);
        Assert.AreEqual(GuestDayPassStatus.Pending, savedPass.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Pending, (await check.BillingRecords.SingleAsync()).PaymentStatus);
    }

    // ---- Balances ------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetOutstanding_GroupsUnpaidChargesPerMemberLargestBalanceFirst()
    {
        await using var db = NewContext();
        var big = await BillingTestData.AddMemberAsync(db, "Big Debtor");
        var small = await BillingTestData.AddMemberAsync(db, "Small Debtor");
        var clean = await BillingTestData.AddMemberAsync(db, "Clean Slate");
        var now = DateTime.UtcNow;
        await BillingTestData.AddRecordAsync(db, small.UserId, 20m, BillingPaymentStatus.Pending, timestamp: now);
        await BillingTestData.AddRecordAsync(db, big.UserId, 100m, BillingPaymentStatus.Failed, adjusted: -10m, timestamp: now.AddDays(-9));
        await BillingTestData.AddRecordAsync(db, big.UserId, 60m, BillingPaymentStatus.Pending, adjusted: 5m, timestamp: now.AddDays(-2));
        await BillingTestData.AddRecordAsync(db, big.UserId, 30m, BillingPaymentStatus.Pending, adjusted: -30m, timestamp: now.AddDays(-20));
        await BillingTestData.AddRecordAsync(db, big.UserId, 500m, BillingPaymentStatus.Paid);
        await BillingTestData.AddRecordAsync(db, clean.UserId, 500m, BillingPaymentStatus.Refunded);
        await BillingTestData.AddRecordAsync(db, clean.UserId, 500m, BillingPaymentStatus.Waived);

        var balances = await BillingService.GetOutstandingAsync(db);

        Assert.AreEqual(2, balances.Count);
        var first = balances[0];
        Assert.AreEqual(big.UserId, first.MemberId);
        Assert.AreEqual("Big Debtor", first.MemberName);
        Assert.AreEqual(2, first.Charges);
        Assert.AreEqual(155m, first.TotalDue);
        Assert.AreEqual(1, first.Failed);
        Assert.AreEqual(now.AddDays(-9), first.Oldest);
        var second = balances[1];
        Assert.AreEqual(small.UserId, second.MemberId);
        Assert.AreEqual(1, second.Charges);
        Assert.AreEqual(20m, second.TotalDue);
        Assert.AreEqual(0, second.Failed);
    }

    [TestMethod]
    public async Task GetOutstanding_ChargeForAMissingMember_IsLabelledUnknown()
    {
        await using var db = NewContext();
        await BillingTestData.AddRecordAsync(db, 424242, 20m, BillingPaymentStatus.Pending);

        var balances = await BillingService.GetOutstandingAsync(db);

        Assert.AreEqual(1, balances.Count);
        Assert.AreEqual("Unknown member", balances[0].MemberName);
    }

    [TestMethod]
    public async Task GetOutstanding_NoUnpaidCharges_IsEmpty()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await BillingService.GetOutstandingAsync(db)).Count);
    }

    // ---- Failed alerts -------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetFailedAlerts_OnlyUnacknowledgedFailuresNewestFirstWithMemberNames()
    {
        await using var db = NewContext();
        var member = await BillingTestData.AddMemberAsync(db, "Pat Member");
        var now = DateTime.UtcNow;
        var older = await BillingTestData.AddRecordAsync(db, member.UserId, status: BillingPaymentStatus.Failed, timestamp: now.AddDays(-1));
        var newer = await BillingTestData.AddRecordAsync(db, member.UserId, status: BillingPaymentStatus.Failed, timestamp: now);
        var ghost = await BillingTestData.AddRecordAsync(db, 424242, status: BillingPaymentStatus.Failed, timestamp: now.AddDays(-2));
        var acknowledged = await BillingTestData.AddRecordAsync(db, member.UserId, status: BillingPaymentStatus.Failed);
        acknowledged.AlertAcknowledgedAt = now;
        await db.SaveChangesAsync();
        await BillingTestData.AddRecordAsync(db, member.UserId, status: BillingPaymentStatus.Pending);
        await BillingTestData.AddRecordAsync(db, member.UserId, status: BillingPaymentStatus.Paid);

        var alerts = await BillingService.GetFailedAlertsAsync(db);

        CollectionAssert.AreEqual(
            new[] { newer.TransactionId, older.TransactionId, ghost.TransactionId },
            alerts.Select(a => a.Record.TransactionId).ToArray());
        CollectionAssert.AreEqual(new[] { "Pat Member", "Pat Member", "Unknown member" }, alerts.Select(a => a.MemberName).ToArray());
        Assert.AreEqual(3, await BillingService.CountFailedAlertsAsync(db));
    }

    [TestMethod]
    public async Task CountFailedAlerts_NoneRaised_IsZero()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, await BillingService.CountFailedAlertsAsync(db));
    }

    [TestMethod]
    public async Task AcknowledgeAlert_BillingStaffOnAFailedCharge_RecordsWhoAndWhen()
    {
        await using var db = NewContext();
        var desk = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, status: BillingPaymentStatus.Failed);
        var before = DateTime.UtcNow.AddMinutes(-1);

        var ok = await BillingService.AcknowledgeAlertAsync(db, desk.UserId, record.TransactionId);

        Assert.IsTrue(ok);
        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync();
        Assert.AreEqual(desk.UserId, saved.AlertAcknowledgedByStaffId);
        Assert.IsNotNull(saved.AlertAcknowledgedAt);
        Assert.IsTrue(saved.AlertAcknowledgedAt >= before && saved.AlertAcknowledgedAt <= DateTime.UtcNow.AddMinutes(1));
        Assert.AreEqual(0, await BillingService.CountFailedAlertsAsync(check));
    }

    [TestMethod]
    public async Task AcknowledgeAlert_NotBillingStaff_ReturnsFalseAndChangesNothing()
    {
        await using var db = NewContext();
        var trainer = await BillingTestData.AddStaffAsync(db, "Personal Trainer");
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, status: BillingPaymentStatus.Failed);

        Assert.IsFalse(await BillingService.AcknowledgeAlertAsync(db, trainer.UserId, record.TransactionId));
        Assert.IsFalse(await BillingService.AcknowledgeAlertAsync(db, member.UserId, record.TransactionId));

        await using var check = NewContext();
        Assert.IsNull((await check.BillingRecords.SingleAsync()).AlertAcknowledgedAt);
    }

    [TestMethod]
    [DataRow(BillingPaymentStatus.Pending)]
    [DataRow(BillingPaymentStatus.Paid)]
    [DataRow(BillingPaymentStatus.Refunded)]
    [DataRow(BillingPaymentStatus.Waived)]
    public async Task AcknowledgeAlert_ChargeThatHasNotFailed_ReturnsFalse(BillingPaymentStatus status)
    {
        await using var db = NewContext();
        var desk = await BillingTestData.AddFrontDeskAsync(db);
        var member = await BillingTestData.AddMemberAsync(db);
        var record = await BillingTestData.AddRecordAsync(db, member.UserId, status: status);

        Assert.IsFalse(await BillingService.AcknowledgeAlertAsync(db, desk.UserId, record.TransactionId));
    }

    [TestMethod]
    public async Task AcknowledgeAlert_UnknownTransaction_ReturnsFalse()
    {
        await using var db = NewContext();
        var desk = await BillingTestData.AddFrontDeskAsync(db);

        Assert.IsFalse(await BillingService.AcknowledgeAlertAsync(db, desk.UserId, 424242));
    }

    [TestMethod]
    public async Task AcknowledgeAlert_ChargeChangedByAnotherUserMeanwhile_ReturnsFalse()
    {
        int deskId, transactionId;
        await using (var seed = NewContext())
        {
            deskId = (await BillingTestData.AddFrontDeskAsync(seed)).UserId;
            var member = await BillingTestData.AddMemberAsync(seed);
            transactionId = (await BillingTestData.AddRecordAsync(seed, member.UserId, status: BillingPaymentStatus.Failed)).TransactionId;
        }

        var hook = new BillingSaveHook
        {
            Before = async (_, _) =>
            {
                await using var other = NewContext();
                await other.BillingRecords.ExecuteUpdateAsync(s => s.SetProperty(b => b.Description, "someone else"));
            }
        };
        await using var db = BillingTestData.ContextWith(NewContext(), hook);

        Assert.IsFalse(await BillingService.AcknowledgeAlertAsync(db, deskId, transactionId));
        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync();
        Assert.IsNull(saved.AlertAcknowledgedAt);
        Assert.AreEqual("someone else", saved.Description);
    }

    // ---- Member directory ----------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetMemberDirectory_ListsMembersAlphabeticallyWithPlanAndAmountOwed()
    {
        await using var db = NewContext();
        var plan = await BillingTestData.AddPlanAsync(db, "Gold");
        var zed = await BillingTestData.AddMemberAsync(db, "Zed Zimmer", planId: plan.PlanId);
        var amy = await BillingTestData.AddMemberAsync(db, "Amy Adams", MemberMembershipStatus.Holding);
        await BillingTestData.AddStaffAsync(db, "Manager", name: "Aaron Staff");
        await BillingTestData.AddRecordAsync(db, zed.UserId, 80m, BillingPaymentStatus.Pending, adjusted: -5m);
        await BillingTestData.AddRecordAsync(db, zed.UserId, 20m, BillingPaymentStatus.Failed);
        await BillingTestData.AddRecordAsync(db, amy.UserId, 99m, BillingPaymentStatus.Paid);

        var rows = await BillingService.GetMemberDirectoryAsync(db);

        Assert.AreEqual(2, rows.Count);
        Assert.AreEqual("Amy Adams", rows[0].Name);
        Assert.AreEqual(amy.Email, rows[0].Email);
        Assert.AreEqual(MemberMembershipStatus.Holding, rows[0].Status);
        Assert.IsNull(rows[0].PlanName);
        Assert.AreEqual(0m, rows[0].OwesAmount);
        Assert.AreEqual("Zed Zimmer", rows[1].Name);
        Assert.AreEqual(zed.UserId, rows[1].UserId);
        Assert.AreEqual("Gold", rows[1].PlanName);
        Assert.AreEqual(95m, rows[1].OwesAmount);
    }

    [TestMethod]
    public async Task GetMemberDirectory_NoMembers_IsEmpty()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await BillingService.GetMemberDirectoryAsync(db)).Count);
    }
}
