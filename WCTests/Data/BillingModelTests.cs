using Wellness_Center_Management_System.Models;

namespace WCTests.Data;

// The small rules that live on the billing models themselves: defaults, calculated amounts and the state changes on a charge.
[TestClass]
public sealed class BillingModelTests
{
    // ---- BillingRecord ------------------------------------------------------------------------------------

    [TestMethod]
    public void Record_Defaults_AreAPendingUsdMembershipCharge()
    {
        var record = new BillingRecord();

        Assert.AreEqual("USD", record.Currency);
        Assert.AreEqual(BillingPaymentStatus.Pending, record.PaymentStatus);
        Assert.AreEqual(BillingChargeType.Membership, record.ChargeType);
        Assert.AreEqual(string.Empty, record.PaymentToken);
        Assert.AreEqual(0m, record.RefundedAmount);
        Assert.AreEqual(0m, record.AdjustedAmount);
        Assert.IsNull(record.ReceiptUrl);
        Assert.IsNull(record.ReservationId);
        Assert.IsNull(record.AlertAcknowledgedAt);
        Assert.AreEqual(DateTimeKind.Utc, record.Timestamp.Kind);
    }

    [TestMethod]
    [DataRow(100, 0, 100)]
    [DataRow(100, 25, 125)]
    [DataRow(100, -40, 60)]
    [DataRow(100, -100, 0)]
    public void NetAmount_IsAmountPlusAdjustments(int amount, int adjusted, int expected)
    {
        var record = new BillingRecord { Amount = amount, AdjustedAmount = adjusted };

        Assert.AreEqual((decimal)expected, record.NetAmount);
    }

    [TestMethod]
    [DataRow(BillingPaymentStatus.Pending, true)]
    [DataRow(BillingPaymentStatus.Failed, true)]
    [DataRow(BillingPaymentStatus.Paid, false)]
    [DataRow(BillingPaymentStatus.Refunded, false)]
    [DataRow(BillingPaymentStatus.Waived, false)]
    public void IsOutstanding_OnlyForPendingAndFailed(BillingPaymentStatus status, bool expected)
    {
        Assert.AreEqual(expected, new BillingRecord { PaymentStatus = status }.IsOutstanding);
    }

    [TestMethod]
    public void AmountDue_Outstanding_IsTheNetAmount()
    {
        var record = new BillingRecord { Amount = 50m, AdjustedAmount = -20m, PaymentStatus = BillingPaymentStatus.Failed };

        Assert.AreEqual(30m, record.AmountDue);
    }

    [TestMethod]
    public void AmountDue_NeverGoesBelowZero()
    {
        var record = new BillingRecord { Amount = 50m, AdjustedAmount = -80m };

        Assert.AreEqual(0m, record.AmountDue);
    }

    [TestMethod]
    [DataRow(BillingPaymentStatus.Paid)]
    [DataRow(BillingPaymentStatus.Refunded)]
    [DataRow(BillingPaymentStatus.Waived)]
    public void AmountDue_SettledCharge_IsZero(BillingPaymentStatus status)
    {
        Assert.AreEqual(0m, new BillingRecord { Amount = 50m, PaymentStatus = status }.AmountDue);
    }

    [TestMethod]
    public void RefundableAmount_PaidCharge_IsNetMinusRefunded()
    {
        var record = new BillingRecord { Amount = 50m, AdjustedAmount = 10m, RefundedAmount = 15m, PaymentStatus = BillingPaymentStatus.Paid };

        Assert.AreEqual(45m, record.RefundableAmount);
    }

    [TestMethod]
    public void RefundableAmount_NeverGoesBelowZero()
    {
        var record = new BillingRecord { Amount = 50m, RefundedAmount = 70m, PaymentStatus = BillingPaymentStatus.Paid };

        Assert.AreEqual(0m, record.RefundableAmount);
    }

    [TestMethod]
    [DataRow(BillingPaymentStatus.Pending)]
    [DataRow(BillingPaymentStatus.Failed)]
    [DataRow(BillingPaymentStatus.Refunded)]
    [DataRow(BillingPaymentStatus.Waived)]
    public void RefundableAmount_UnpaidCharge_IsZero(BillingPaymentStatus status)
    {
        Assert.AreEqual(0m, new BillingRecord { Amount = 50m, PaymentStatus = status }.RefundableAmount);
    }

    [TestMethod]
    public void ApplyAdjustment_Fee_RaisesTheNetAmountAndKeepsTheStatus()
    {
        var record = new BillingRecord { Amount = 40m };

        record.ApplyAdjustment(5m);

        Assert.AreEqual(5m, record.AdjustedAmount);
        Assert.AreEqual(45m, record.NetAmount);
        Assert.AreEqual(BillingPaymentStatus.Pending, record.PaymentStatus);
    }

    [TestMethod]
    public void ApplyAdjustment_PartialCredit_LowersTheNetAmountAndKeepsTheStatus()
    {
        var record = new BillingRecord { Amount = 40m };

        record.ApplyAdjustment(-15m);

        Assert.AreEqual(25m, record.NetAmount);
        Assert.AreEqual(BillingPaymentStatus.Pending, record.PaymentStatus);
    }

    [TestMethod]
    public void ApplyAdjustment_CreditThatClearsTheCharge_WaivesIt()
    {
        var record = new BillingRecord { Amount = 40m };

        record.ApplyAdjustment(-40m);

        Assert.AreEqual(0m, record.NetAmount);
        Assert.AreEqual(BillingPaymentStatus.Waived, record.PaymentStatus);
    }

    [TestMethod]
    public void ApplyAdjustment_CreditsAddUpUntilTheChargeIsCleared()
    {
        var record = new BillingRecord { Amount = 40m };

        record.ApplyAdjustment(-25m);
        Assert.AreEqual(BillingPaymentStatus.Pending, record.PaymentStatus);
        record.ApplyAdjustment(-20m);

        Assert.AreEqual(-45m, record.AdjustedAmount);
        Assert.AreEqual(BillingPaymentStatus.Waived, record.PaymentStatus);
    }

    [TestMethod]
    public void ApplyAdjustment_FeeOnAClearedCharge_DoesNotChangeTheStatus()
    {
        var record = new BillingRecord { Amount = 40m, AdjustedAmount = -50m, PaymentStatus = BillingPaymentStatus.Pending };

        record.ApplyAdjustment(2m);

        Assert.AreEqual(BillingPaymentStatus.Pending, record.PaymentStatus);
    }

    [TestMethod]
    public void RefundTransaction_PartialRefund_KeepsThePaidStatus()
    {
        var record = new BillingRecord { Amount = 50m, PaymentStatus = BillingPaymentStatus.Paid };

        record.RefundTransaction(20m);

        Assert.AreEqual(20m, record.RefundedAmount);
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
    }

    [TestMethod]
    public void RefundTransaction_FullRefund_MovesToRefunded()
    {
        var record = new BillingRecord { Amount = 50m, PaymentStatus = BillingPaymentStatus.Paid };

        record.RefundTransaction(50m);

        Assert.AreEqual(BillingPaymentStatus.Refunded, record.PaymentStatus);
        Assert.AreEqual(0m, record.RefundableAmount);
    }

    [TestMethod]
    public void RefundTransaction_RefundsInPartsEventuallyReachRefunded()
    {
        var record = new BillingRecord { Amount = 50m, PaymentStatus = BillingPaymentStatus.Paid };

        record.RefundTransaction(30m);
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
        record.RefundTransaction(20m);

        Assert.AreEqual(50m, record.RefundedAmount);
        Assert.AreEqual(BillingPaymentStatus.Refunded, record.PaymentStatus);
    }

    [TestMethod]
    public void RefundTransaction_ComparesAgainstTheNetAmount()
    {
        var record = new BillingRecord { Amount = 50m, AdjustedAmount = 10m, PaymentStatus = BillingPaymentStatus.Paid };

        record.RefundTransaction(50m);
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
        record.RefundTransaction(10m);

        Assert.AreEqual(BillingPaymentStatus.Refunded, record.PaymentStatus);
    }

    [TestMethod]
    public void GenerateReceipt_UsesTheTransactionId()
    {
        var record = new BillingRecord { TransactionId = 42 };

        record.GenerateReceipt();

        Assert.AreEqual("/receipts/42", record.ReceiptUrl);
    }

    [TestMethod]
    public void ProcessPayment_Success_MarksPaidKeepsTheReferenceAndWritesAReceipt()
    {
        var record = new BillingRecord
        {
            TransactionId = 7,
            PaymentToken = "tok_old",
            PaymentStatus = BillingPaymentStatus.Failed,
            FailureReason = "Declined",
            AlertAcknowledgedAt = DateTime.UtcNow,
            AlertAcknowledgedByStaffId = 3
        };

        record.ProcessPayment(true, "ch_123", null);

        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
        Assert.AreEqual("ch_123", record.PaymentToken);
        Assert.IsNull(record.FailureReason);
        Assert.AreEqual("/receipts/7", record.ReceiptUrl);
        Assert.IsNull(record.AlertAcknowledgedAt);
        Assert.IsNull(record.AlertAcknowledgedByStaffId);
    }

    [TestMethod]
    public void ProcessPayment_SuccessWithoutAReference_KeepsTheOldToken()
    {
        var record = new BillingRecord { PaymentToken = "tok_old" };

        record.ProcessPayment(true, null, null);

        Assert.AreEqual("tok_old", record.PaymentToken);
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
    }

    [TestMethod]
    public void ProcessPayment_Failure_MarksFailedAndClearsAnEarlierAcknowledgement()
    {
        var record = new BillingRecord
        {
            PaymentToken = "tok",
            AlertAcknowledgedAt = DateTime.UtcNow,
            AlertAcknowledgedByStaffId = 9
        };

        record.ProcessPayment(false, "ignored", "Card declined");

        Assert.AreEqual(BillingPaymentStatus.Failed, record.PaymentStatus);
        Assert.AreEqual("Card declined", record.FailureReason);
        Assert.AreEqual("tok", record.PaymentToken);
        Assert.IsNull(record.ReceiptUrl);
        Assert.IsNull(record.AlertAcknowledgedAt);
        Assert.IsNull(record.AlertAcknowledgedByStaffId);
    }

    // ---- BillingSchedule ----------------------------------------------------------------------------------

    [TestMethod]
    public void Schedule_Defaults_AreActiveAndMonthly()
    {
        var schedule = new BillingSchedule();

        Assert.AreEqual(BillingScheduleStatus.Active, schedule.Status);
        Assert.AreEqual(PlanBillingFrequency.Monthly, schedule.Frequency);
        Assert.AreEqual(0, schedule.ConsecutiveFailures);
        Assert.AreEqual(DateTime.Today, schedule.StartDate);
        Assert.AreEqual(string.Empty, schedule.PaymentToken);
        Assert.AreEqual(3, BillingSchedule.MaxFailedAttempts);
    }

    [TestMethod]
    [DataRow(BillingScheduleStatus.Active, true)]
    [DataRow(BillingScheduleStatus.PastDue, true)]
    [DataRow(BillingScheduleStatus.Paused, false)]
    [DataRow(BillingScheduleStatus.Cancelled, false)]
    public void Schedule_IsLive_OnlyWhenActiveOrPastDue(BillingScheduleStatus status, bool expected)
    {
        Assert.AreEqual(expected, new BillingSchedule { Status = status }.IsLive);
    }

    [TestMethod]
    [DataRow(PlanBillingFrequency.Weekly, "2026-03-10", "2026-03-17")]
    [DataRow(PlanBillingFrequency.Monthly, "2026-03-10", "2026-04-10")]
    [DataRow(PlanBillingFrequency.Quarterly, "2026-03-10", "2026-06-10")]
    [DataRow(PlanBillingFrequency.Annually, "2026-03-10", "2027-03-10")]
    [DataRow(PlanBillingFrequency.Monthly, "2026-01-31", "2026-02-28")]
    [DataRow(PlanBillingFrequency.Annually, "2028-02-29", "2029-02-28")]
    [DataRow(PlanBillingFrequency.Quarterly, "2026-11-30", "2027-02-28")]
    public void Schedule_AddPeriod_AdvancesByOneBillingPeriod(PlanBillingFrequency frequency, string from, string expected)
    {
        var result = BillingSchedule.AddPeriod(DateTime.Parse(from), frequency);

        Assert.AreEqual(DateTime.Parse(expected), result);
    }

    [TestMethod]
    public void Schedule_AddPeriod_UnknownFrequency_FallsBackToMonthly()
    {
        var result = BillingSchedule.AddPeriod(new DateTime(2026, 3, 10), (PlanBillingFrequency)99);

        Assert.AreEqual(new DateTime(2026, 4, 10), result);
    }

    // ---- BillingAdjustment --------------------------------------------------------------------------------

    [TestMethod]
    public void Adjustment_Defaults_AreAPendingRequestStampedNow()
    {
        var before = DateTime.UtcNow.AddMinutes(-1);

        var adjustment = new BillingAdjustment();

        Assert.AreEqual(AdjustmentStatus.Pending, adjustment.Status);
        Assert.AreEqual(string.Empty, adjustment.Reason);
        Assert.AreEqual(string.Empty, adjustment.RequestedByName);
        Assert.AreEqual(string.Empty, adjustment.RequestedByRole);
        Assert.IsTrue(adjustment.RequestedAt > before);
        Assert.IsNull(adjustment.DecidedAt);
        Assert.IsNull(adjustment.DecidedById);
        Assert.IsNull(adjustment.GatewayReference);
    }

    [TestMethod]
    public void Adjustment_TypesAndStatuses_KeepTheirStoredOrder()
    {
        Assert.AreEqual(0, (int)AdjustmentType.Refund);
        Assert.AreEqual(1, (int)AdjustmentType.Credit);
        Assert.AreEqual(2, (int)AdjustmentType.Fee);
        Assert.AreEqual(0, (int)AdjustmentStatus.Pending);
        Assert.AreEqual(1, (int)AdjustmentStatus.Approved);
        Assert.AreEqual(2, (int)AdjustmentStatus.Rejected);
    }

    [TestMethod]
    public void BillingEnums_NewValuesWereAppendedSoStoredValuesDoNotChange()
    {
        Assert.AreEqual(4, (int)BillingPaymentStatus.Waived);
        Assert.AreEqual(2, (int)BillingChargeType.GuestPass);
    }

    // ---- MembershipRequest --------------------------------------------------------------------------------

    [TestMethod]
    public void Request_Defaults_AreAPendingRequestWithNoFees()
    {
        var request = new MembershipRequest();

        Assert.AreEqual(MembershipRequestStatus.Pending, request.Status);
        Assert.AreEqual(0m, request.EarlyTerminationFee);
        Assert.AreEqual(0m, request.ProrationCharge);
        Assert.IsFalse(request.NeededApproval);
        Assert.IsNull(request.DecidedAt);
        Assert.IsNull(request.AppliedAt);
        Assert.AreEqual(DateTimeKind.Utc, request.RequestedAt.Kind);
    }

    [TestMethod]
    public void Request_HoldDays_OnlyCountsHoldsWithAnEndDate()
    {
        var start = new DateTime(2026, 5, 1);

        Assert.AreEqual(14, new MembershipRequest { Type = MembershipRequestType.Hold, EffectiveDate = start, EndDate = start.AddDays(14) }.HoldDays);
        Assert.AreEqual(0, new MembershipRequest { Type = MembershipRequestType.Hold, EffectiveDate = start }.HoldDays);
        Assert.AreEqual(0, new MembershipRequest { Type = MembershipRequestType.Cancellation, EffectiveDate = start, EndDate = start.AddDays(14) }.HoldDays);
        Assert.AreEqual(0, new MembershipRequest { Type = MembershipRequestType.Hold, EffectiveDate = start, EndDate = start.AddDays(-3) }.HoldDays);
    }

    [TestMethod]
    [DataRow(MembershipRequestStatus.Pending, true)]
    [DataRow(MembershipRequestStatus.Approved, true)]
    [DataRow(MembershipRequestStatus.InEffect, true)]
    [DataRow(MembershipRequestStatus.Completed, false)]
    [DataRow(MembershipRequestStatus.Rejected, false)]
    [DataRow(MembershipRequestStatus.Withdrawn, false)]
    public void Request_IsOpen_UntilItIsFinished(MembershipRequestStatus status, bool expected)
    {
        Assert.AreEqual(expected, new MembershipRequest { Status = status }.IsOpen);
    }
}
