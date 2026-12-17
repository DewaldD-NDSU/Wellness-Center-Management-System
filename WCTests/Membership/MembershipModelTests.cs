using Wellness_Center_Management_System.Models;

namespace WCTests.Membership;

// The small rules that live on the membership, plan, request and reservation models themselves.
[TestClass]
public sealed class MembershipModelTests
{
    // ---- MembershipPlan ------------------------------------------------------------------------------------

    [TestMethod]
    public void Plan_Defaults_AreActiveMonthlyWithNoCommitment()
    {
        var plan = new MembershipPlan();

        Assert.IsTrue(plan.ActiveStatus);
        Assert.AreEqual(PlanBillingFrequency.Monthly, plan.BillingFrequency);
        Assert.AreEqual(0, plan.MinimumCommitmentMonths);
        Assert.AreEqual(string.Empty, plan.PlanName);
        Assert.AreEqual(0, plan.IncludedBenefits.Count);
    }

    [TestMethod]
    public void CreatePlan_SetsEveryField()
    {
        var plan = new MembershipPlan();

        plan.CreatePlan("Platinum", 3, 89.99m, PlanBillingFrequency.Quarterly);

        Assert.AreEqual("Platinum", plan.PlanName);
        Assert.AreEqual(3, plan.TierLevel);
        Assert.AreEqual(89.99m, plan.Price);
        Assert.AreEqual(PlanBillingFrequency.Quarterly, plan.BillingFrequency);
    }

    [TestMethod]
    public void UpdatePricing_PositivePrice_ReplacesPrice()
    {
        var plan = new MembershipPlan { Price = 10m };

        plan.UpdatePricing(0.01m);

        Assert.AreEqual(0.01m, plan.Price);
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-0.01")]
    [DataRow("-50")]
    public void UpdatePricing_ZeroOrNegative_ThrowsAndKeepsOldPrice(string price)
    {
        var plan = new MembershipPlan { Price = 10m };

        var error = Assert.Throws<ArgumentOutOfRangeException>(() => plan.UpdatePricing(decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.AreEqual("price", error.ParamName);
        Assert.Contains("Price must be greater than zero.", error.Message);
        Assert.AreEqual(10m, plan.Price);
    }

    [TestMethod]
    public void CheckEntitlement_MatchesBenefitsIgnoringCase()
    {
        var plan = new MembershipPlan { IncludedBenefits = new List<string> { "Pool", "Sauna" } };

        Assert.IsTrue(plan.CheckEntitlement("Pool"));
        Assert.IsTrue(plan.CheckEntitlement("sAuNa"));
        Assert.IsFalse(plan.CheckEntitlement("Towel service"));
        Assert.IsFalse(plan.CheckEntitlement(string.Empty));
        Assert.IsFalse(new MembershipPlan().CheckEntitlement("Pool"));
    }

    [TestMethod]
    public void DeactivatePlan_TurnsActiveStatusOff()
    {
        var plan = new MembershipPlan();

        plan.DeactivatePlan();

        Assert.IsFalse(plan.ActiveStatus);
    }

    // ---- Member ---------------------------------------------------------------------------------------------

    [TestMethod]
    public void Member_Defaults_AreActiveWithNoPlan()
    {
        var member = new Member();

        Assert.AreEqual(MemberMembershipStatus.Active, member.MembershipStatus);
        Assert.IsNull(member.MembershipPlanId);
        Assert.IsNull(member.ContractStartDate);
        Assert.AreEqual("Member", member.UserType);
    }

    [TestMethod]
    public void Member_DeactivateAccount_MarksMembershipInactive()
    {
        var member = new Member { MembershipStatus = MemberMembershipStatus.Holding };

        member.DeactivateAccount();

        Assert.AreEqual(MemberMembershipStatus.Inactive, member.MembershipStatus);
    }

    [TestMethod]
    public void RequestCancellation_WithPlan_CopiesPlanAndMonthlyPrice()
    {
        var plan = new MembershipPlan { PlanId = 7, Price = 120m, BillingFrequency = PlanBillingFrequency.Quarterly };
        var member = new Member { UserId = 42, MembershipPlanId = 7, MembershipPlan = plan };

        var request = member.RequestCancellation();

        Assert.AreEqual(42, request.MemberId);
        Assert.AreEqual(MembershipRequestType.Cancellation, request.Type);
        Assert.AreEqual(7, request.FromPlanId);
        Assert.AreEqual(40m, request.MonthlyPriceBefore);
        Assert.AreEqual(MembershipRequestStatus.Pending, request.Status);
        Assert.IsNull(request.ToPlanId);
    }

    [TestMethod]
    public void RequestCancellation_PlanNotLoaded_RecordsZeroPrice()
    {
        var member = new Member { UserId = 5, MembershipPlanId = 9 };

        var request = member.RequestCancellation();

        Assert.AreEqual(9, request.FromPlanId);
        Assert.AreEqual(0m, request.MonthlyPriceBefore);
    }

    [TestMethod]
    public void RequestCancellation_NoPlanAtAll_HasNoFromPlan()
    {
        var request = new Member { UserId = 5 }.RequestCancellation();

        Assert.IsNull(request.FromPlanId);
        Assert.AreEqual(0m, request.MonthlyPriceBefore);
    }

    // ---- MembershipRequest ----------------------------------------------------------------------------------

    [TestMethod]
    public void HoldDays_IsTheNumberOfDaysBetweenEffectiveAndEndDates()
    {
        var request = new MembershipRequest
        {
            Type = MembershipRequestType.Hold,
            EffectiveDate = new DateTime(2026, 2, 20, 15, 30, 0),
            EndDate = new DateTime(2026, 3, 6, 1, 0, 0)
        };

        // Times of day are ignored: Feb 20 to Mar 6 in 2026 is 14 days.
        Assert.AreEqual(14, request.HoldDays);
    }

    [TestMethod]
    public void HoldDays_SpanningLeapDay_CountsFeb29()
    {
        var request = new MembershipRequest
        {
            Type = MembershipRequestType.Hold,
            EffectiveDate = new DateTime(2028, 2, 20),
            EndDate = new DateTime(2028, 3, 6)
        };

        Assert.AreEqual(15, request.HoldDays);
    }

    [TestMethod]
    public void HoldDays_EndBeforeStart_IsZeroNotNegative()
    {
        var request = new MembershipRequest
        {
            Type = MembershipRequestType.Hold,
            EffectiveDate = new DateTime(2026, 5, 10),
            EndDate = new DateTime(2026, 5, 1)
        };

        Assert.AreEqual(0, request.HoldDays);
    }

    [TestMethod]
    public void HoldDays_SameDay_IsZero()
    {
        var day = new DateTime(2026, 5, 10);

        Assert.AreEqual(0, new MembershipRequest { Type = MembershipRequestType.Hold, EffectiveDate = day, EndDate = day }.HoldDays);
    }

    [TestMethod]
    public void HoldDays_HoldWithoutEndDate_IsZero() =>
        Assert.AreEqual(0, new MembershipRequest { Type = MembershipRequestType.Hold, EffectiveDate = DateTime.Today }.HoldDays);

    [TestMethod]
    [DataRow(MembershipRequestType.Cancellation)]
    [DataRow(MembershipRequestType.PlanChange)]
    public void HoldDays_NonHoldRequests_AreZeroEvenWithAnEndDate(MembershipRequestType type)
    {
        var request = new MembershipRequest { Type = type, EffectiveDate = new DateTime(2026, 5, 1), EndDate = new DateTime(2026, 5, 20) };

        Assert.AreEqual(0, request.HoldDays);
    }

    [TestMethod]
    [DataRow(MembershipRequestStatus.Pending, true)]
    [DataRow(MembershipRequestStatus.Approved, true)]
    [DataRow(MembershipRequestStatus.InEffect, true)]
    [DataRow(MembershipRequestStatus.Completed, false)]
    [DataRow(MembershipRequestStatus.Rejected, false)]
    [DataRow(MembershipRequestStatus.Withdrawn, false)]
    public void IsOpen_OnlyForPendingApprovedAndInEffect(MembershipRequestStatus status, bool expected) =>
        Assert.AreEqual(expected, new MembershipRequest { Status = status }.IsOpen);

    [TestMethod]
    public void NewRequest_DefaultsToPendingAndRequestedNow()
    {
        var before = DateTime.UtcNow;

        var request = new MembershipRequest();

        Assert.AreEqual(MembershipRequestStatus.Pending, request.Status);
        Assert.IsTrue(request.RequestedAt >= before && request.RequestedAt <= DateTime.UtcNow);
    }

    // ---- Reservation ----------------------------------------------------------------------------------------

    [TestMethod]
    public void BookSession_NullSession_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new Reservation().BookSession(null!));

    [TestMethod]
    public void BookSession_SessionWithRoom_ConfirmsAndCountsTheSpot()
    {
        var session = new ProgramSession { SessionId = 11, MaxCapacity = 5, ReservedCount = 4 };
        var reservation = new Reservation();
        var before = DateTime.UtcNow;

        reservation.BookSession(session);

        Assert.AreEqual(ReservationStatus.Confirmed, reservation.Status);
        Assert.AreEqual(11, reservation.ProgramSessionId);
        Assert.AreEqual(5, session.ReservedCount);
        Assert.IsTrue(reservation.ReservationDate >= before && reservation.ReservationDate <= DateTime.UtcNow);
    }

    [TestMethod]
    public void BookSession_FullSession_JoinsWaitlistWithoutCounting()
    {
        var session = new ProgramSession { SessionId = 12, MaxCapacity = 5, ReservedCount = 5 };
        var reservation = new Reservation();

        reservation.BookSession(session);

        Assert.AreEqual(ReservationStatus.Waitlisted, reservation.Status);
        Assert.AreEqual(12, reservation.ProgramSessionId);
        Assert.AreEqual(5, session.ReservedCount);
    }

    [TestMethod]
    public void BookSession_LastSpot_IsConfirmedThenNextPersonIsWaitlisted()
    {
        var session = new ProgramSession { SessionId = 13, MaxCapacity = 1, ReservedCount = 0 };
        var first = new Reservation();
        var second = new Reservation();

        first.BookSession(session);
        second.BookSession(session);

        Assert.AreEqual(ReservationStatus.Confirmed, first.Status);
        Assert.AreEqual(ReservationStatus.Waitlisted, second.Status);
        Assert.AreEqual(1, session.ReservedCount);
    }

    [TestMethod]
    public void CancelReservation_SetsCancelled()
    {
        var reservation = new Reservation { Status = ReservationStatus.Confirmed };

        reservation.CancelReservation();

        Assert.AreEqual(ReservationStatus.Cancelled, reservation.Status);
    }

    [TestMethod]
    public void PromoteWaitlist_NullSession_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new Reservation().PromoteWaitlist(null!));

    [TestMethod]
    public void PromoteWaitlist_WaitlistedWithRoom_ConfirmsAndCounts()
    {
        var session = new ProgramSession { MaxCapacity = 3, ReservedCount = 2 };
        var reservation = new Reservation { Status = ReservationStatus.Waitlisted };

        Assert.IsTrue(reservation.PromoteWaitlist(session));

        Assert.AreEqual(ReservationStatus.Confirmed, reservation.Status);
        Assert.AreEqual(3, session.ReservedCount);
    }

    [TestMethod]
    public void PromoteWaitlist_SessionStillFull_ReturnsFalseAndChangesNothing()
    {
        var session = new ProgramSession { MaxCapacity = 3, ReservedCount = 3 };
        var reservation = new Reservation { Status = ReservationStatus.Waitlisted };

        Assert.IsFalse(reservation.PromoteWaitlist(session));

        Assert.AreEqual(ReservationStatus.Waitlisted, reservation.Status);
        Assert.AreEqual(3, session.ReservedCount);
    }

    [TestMethod]
    [DataRow(ReservationStatus.Confirmed)]
    [DataRow(ReservationStatus.Cancelled)]
    [DataRow(ReservationStatus.Expired)]
    public void PromoteWaitlist_NotWaitlisted_ReturnsFalseAndChangesNothing(ReservationStatus status)
    {
        var session = new ProgramSession { MaxCapacity = 3, ReservedCount = 0 };
        var reservation = new Reservation { Status = status };

        Assert.IsFalse(reservation.PromoteWaitlist(session));

        Assert.AreEqual(status, reservation.Status);
        Assert.AreEqual(0, session.ReservedCount);
    }

    [TestMethod]
    public void ReservationStatus_StoredValuesAreStable()
    {
        Assert.AreEqual(0, (int)ReservationStatus.Confirmed);
        Assert.AreEqual(1, (int)ReservationStatus.Waitlisted);
        Assert.AreEqual(2, (int)ReservationStatus.Cancelled);
        Assert.AreEqual(3, (int)ReservationStatus.Expired);
    }

    [TestMethod]
    public void NewReservation_DefaultsToConfirmed() =>
        Assert.AreEqual(ReservationStatus.Confirmed, new Reservation().Status);

    // ---- ProgramSession capacity ----------------------------------------------------------------------------

    [TestMethod]
    [DataRow(0, 1, true)]
    [DataRow(4, 5, true)]
    [DataRow(5, 5, false)]
    [DataRow(6, 5, false)]
    public void CheckCapacity_IsTrueOnlyWhileBelowMaximum(int reserved, int max, bool expected) =>
        Assert.AreEqual(expected, new ProgramSession { ReservedCount = reserved, MaxCapacity = max }.CheckCapacity());
}
