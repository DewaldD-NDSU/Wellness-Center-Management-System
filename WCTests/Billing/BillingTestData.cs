using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using Wellness_Center_Management_System.Services.Payments;

namespace WCTests.Billing;

// Builders for the rows the billing tests need. Every builder saves with its own short-lived change and returns the saved entity.
internal static class BillingTestData
{
    private static int counter;

    public static int Next() => Interlocked.Increment(ref counter);

    public static async Task<MembershipPlan> AddPlanAsync(
        WellnessCenterContext db, string name = "Gold", decimal price = 50m, PlanBillingFrequency frequency = PlanBillingFrequency.Monthly)
    {
        var plan = new MembershipPlan { PlanName = name, Price = price, BillingFrequency = frequency, TierLevel = 1 };
        db.MembershipPlans.Add(plan);
        await db.SaveChangesAsync();
        return plan;
    }

    public static async Task<Member> AddMemberAsync(
        WellnessCenterContext db, string? name = null, MemberMembershipStatus status = MemberMembershipStatus.Active,
        int? planId = null, int? householdId = null)
    {
        var n = Next();
        var member = new Member
        {
            Name = name ?? $"Member {n}",
            Email = $"member{n}@billing.test",
            MembershipStatus = status,
            MembershipPlanId = planId,
            LinkedHouseholdId = householdId,
            DateOfBirth = new DateTime(1990, 1, 1)
        };
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member;
    }

    public static async Task<Staff> AddStaffAsync(
        WellnessCenterContext db, string role, StaffStatus status = StaffStatus.Active, string? name = null)
    {
        var n = Next();
        var staff = new Staff { Name = name ?? $"Staff {n}", Email = $"staff{n}@billing.test", Role = role, Status = status, UserType = "Staff" };
        db.Staff.Add(staff);
        await db.SaveChangesAsync();
        return staff;
    }

    public static Task<Staff> AddManagerAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, RoleCatalog.Manager, name: name);

    public static Task<Staff> AddFrontDeskAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, "Front Desk Associate", name: name);

    public static async Task<Household> AddHouseholdAsync(WellnessCenterContext db, int guardianId)
    {
        var household = new Household
        {
            PrimaryGuardianId = guardianId,
            Address = "1 Main Street",
            EmergencyContactName = "Contact",
            EmergencyContactPhone = "5555550100"
        };
        db.Households.Add(household);
        await db.SaveChangesAsync();
        return household;
    }

    public static async Task<HouseholdAccount> AddHouseholdAccountAsync(
        WellnessCenterContext db, int householdId, int guardianId, HouseholdAccountStatus status = HouseholdAccountStatus.Active)
    {
        var n = Next();
        var account = new HouseholdAccount
        {
            Name = $"Household {n}",
            Email = $"household{n}@billing.test",
            HouseholdId = householdId,
            PrimaryGuardianId = guardianId,
            AccountStatus = status,
            UserType = "HouseholdAccount"
        };
        db.HouseholdAccounts.Add(account);
        await db.SaveChangesAsync();
        return account;
    }

    public static async Task<BillingRecord> AddRecordAsync(
        WellnessCenterContext db, int memberId, decimal amount = 100m, BillingPaymentStatus status = BillingPaymentStatus.Paid,
        string? description = "Gold membership (Monthly)", BillingChargeType type = BillingChargeType.Membership,
        decimal adjusted = 0m, decimal refunded = 0m, int? reservationId = null, int? guestPassId = null,
        int? recordedByStaffId = null, DateTime? timestamp = null, string? failureReason = null)
    {
        var record = new BillingRecord
        {
            MemberId = memberId,
            Amount = amount,
            Currency = "USD",
            Timestamp = timestamp ?? DateTime.UtcNow,
            PaymentToken = status == BillingPaymentStatus.Pending ? "pending" : "ch_seeded0000000001",
            PaymentStatus = status,
            ChargeType = type,
            Description = description,
            AdjustedAmount = adjusted,
            RefundedAmount = refunded,
            ReservationId = reservationId,
            GuestDayPassId = guestPassId,
            RecordedByStaffId = recordedByStaffId,
            FailureReason = failureReason
        };
        db.BillingRecords.Add(record);
        await db.SaveChangesAsync();
        return record;
    }

    public static async Task<BillingSchedule> AddScheduleAsync(
        WellnessCenterContext db, int memberId, int planId, decimal amount = 50m,
        PlanBillingFrequency frequency = PlanBillingFrequency.Monthly, BillingScheduleStatus status = BillingScheduleStatus.Active,
        DateTime? nextBillingDate = null, int failures = 0, string token = "tok_visa_4242_ok")
    {
        var schedule = new BillingSchedule
        {
            MemberId = memberId,
            PlanId = planId,
            Frequency = frequency,
            Amount = amount,
            StartDate = DateTime.Today.AddMonths(-2),
            NextBillingDate = nextBillingDate ?? DateTime.Today.AddDays(-1),
            Status = status,
            ConsecutiveFailures = failures,
            PaymentToken = token,
            CardBrand = "Visa",
            CardLast4 = token.Split('_').ElementAtOrDefault(2) ?? "4242"
        };
        db.BillingSchedules.Add(schedule);
        await db.SaveChangesAsync();
        return schedule;
    }

    public static async Task<BillingAdjustment> AddAdjustmentAsync(
        WellnessCenterContext db, int transactionId, int memberId, AdjustmentType type = AdjustmentType.Refund,
        decimal amount = 10m, AdjustmentStatus status = AdjustmentStatus.Pending, int requestedById = 0,
        DateTime? requestedAt = null, DateTime? decidedAt = null, string reason = "Customer asked")
    {
        var adjustment = new BillingAdjustment
        {
            TransactionId = transactionId,
            MemberId = memberId,
            Type = type,
            Amount = amount,
            Reason = reason,
            Status = status,
            RequestedById = requestedById,
            RequestedByName = "Requester",
            RequestedByRole = "Front Desk Associate",
            RequestedAt = requestedAt ?? DateTime.UtcNow,
            DecidedAt = decidedAt
        };
        db.BillingAdjustments.Add(adjustment);
        await db.SaveChangesAsync();
        return adjustment;
    }

    // A program session in the future with one reservation for the participant.
    public static async Task<(ServiceCatalog Service, ProgramSession Session, Reservation Reservation)> AddReservationAsync(
        WellnessCenterContext db, int participantId, decimal price = 25m, string serviceName = "Yoga",
        ReservationStatus status = ReservationStatus.Confirmed, DateTime? start = null, bool cancelledSession = false)
    {
        var service = new ServiceCatalog
        {
            ServiceName = serviceName,
            Description = "A class",
            Price = price,
            AgeMin = 0,
            AgeMax = 99
        };
        db.ServiceCatalogs.Add(service);
        await db.SaveChangesAsync();

        var startTime = start ?? new DateTime(DateTime.Today.Year, 12, 25, 10, 0, 0).AddYears(1);
        var session = new ProgramSession
        {
            ServiceId = service.ServiceId,
            InstructorId = 1,
            RoomLocation = "Studio A",
            StartTime = startTime,
            EndTime = startTime.AddHours(1),
            MaxCapacity = 20,
            ReservedCount = 1,
            IsCancelled = cancelledSession
        };
        db.ProgramSessions.Add(session);
        await db.SaveChangesAsync();

        var reservation = new Reservation { MemberId = participantId, ProgramSessionId = session.SessionId, Status = status };
        db.Reservations.Add(reservation);
        await db.SaveChangesAsync();
        return (service, session, reservation);
    }

    public static async Task<GuestDayPass> AddGuestPassAsync(
        WellnessCenterContext db, int? memberId, bool waiverSigned = true, DateTime? visitDate = null,
        GuestDayPassStatus passStatus = GuestDayPassStatus.Pending, BillingPaymentStatus payment = BillingPaymentStatus.Pending,
        decimal amount = 15m)
    {
        var n = Next();
        var pass = new GuestDayPass
        {
            GuestName = $"Guest {n}",
            Email = $"guest{n}@billing.test",
            VisitDate = visitDate ?? DateTime.Today.AddDays(3),
            MemberId = memberId,
            WaiverSigned = waiverSigned,
            PassStatus = passStatus,
            PaymentStatus = payment,
            Amount = amount
        };
        db.GuestDayPasses.Add(pass);
        await db.SaveChangesAsync();
        return pass;
    }

    public static CardDetails GoodCard(string number = "4242424242424242", string holder = "Pat Member") =>
        new(number, holder, 12, DateTime.Now.Year + 2, "123");

    // Builds a card number that passes the Luhn check: the prefix, filler zeros up to length - 1 digits, and the check digit.
    public static string LuhnNumber(string prefix, int length = 16)
    {
        var body = prefix.PadRight(length - 1, '0');
        var sum = 0;
        var doubleIt = true;
        for (var i = body.Length - 1; i >= 0; i--)
        {
            var digit = body[i] - '0';
            if (doubleIt)
            {
                digit *= 2;
                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            sum += digit;
            doubleIt = !doubleIt;
        }

        return body + ((10 - sum % 10) % 10);
    }

    // A context on the same database as the sample one, with extra interceptors, to simulate another user changing data mid-save.
    public static WellnessCenterContext ContextWith(WellnessCenterContext sample, params IInterceptor[] interceptors)
    {
        var options = new DbContextOptionsBuilder<WellnessCenterContext>()
            .UseSqlServer(sample.Database.GetConnectionString()!)
            .AddInterceptors(new AuditSaveInterceptor())
            .AddInterceptors(interceptors)
            .Options;
        return new WellnessCenterContext(options);
    }
}

// Runs code just before the n-th save of a context (1-based). Used to change the same row from another context, so the
// save that follows hits a real optimistic-concurrency conflict, or to throw one directly.
internal sealed class BillingSaveHook : SaveChangesInterceptor
{
    public int Calls { get; private set; }

    public Func<int, DbContext, Task>? Before { get; set; }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Calls++;
        if (Before is not null)
        {
            await Before(Calls, eventData.Context!);
        }

        return result;
    }
}

// A scriptable payment gateway that remembers every call it received.
internal sealed class FakeBillingGateway : IPaymentGateway
{
    public TokenizeResult TokenizeResponse { get; set; } = new(true, "tok_visa_4242_ok", "Visa", "4242", null);

    public Func<string, decimal, GatewayResult>? ChargeResponder { get; set; }

    public GatewayResult ChargeResponse { get; set; } = new(true, "ch_fake_reference", null);

    public GatewayResult RefundResponse { get; set; } = new(true, "re_fake_reference", null);

    public Func<Task>? OnCharge { get; set; }

    public Func<Task>? OnRefund { get; set; }

    public List<CardDetails> Tokenized { get; } = new();

    public List<(string Token, decimal Amount, string Currency, string Description)> Charges { get; } = new();

    public List<(string Reference, decimal Amount, string Currency)> Refunds { get; } = new();

    public Task<TokenizeResult> TokenizeAsync(CardDetails card, CancellationToken cancellationToken = default)
    {
        Tokenized.Add(card);
        return Task.FromResult(TokenizeResponse);
    }

    public async Task<GatewayResult> ChargeAsync(string paymentToken, decimal amount, string currency, string description,
        CancellationToken cancellationToken = default)
    {
        Charges.Add((paymentToken, amount, currency, description));
        if (OnCharge is not null)
        {
            await OnCharge();
        }

        return ChargeResponder?.Invoke(paymentToken, amount) ?? ChargeResponse;
    }

    public async Task<GatewayResult> RefundAsync(string chargeReference, decimal amount, string currency,
        CancellationToken cancellationToken = default)
    {
        Refunds.Add((chargeReference, amount, currency));
        if (OnRefund is not null)
        {
            await OnRefund();
        }

        return RefundResponse;
    }
}
