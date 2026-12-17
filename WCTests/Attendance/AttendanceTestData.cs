using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using Wellness_Center_Management_System.Services.Payments;

namespace WCTests.Attendance;

// Builders for the rows the attendance, check-in, guest pass and reservation tests need. Each one saves and returns the entity.
internal static class AttendanceTestData
{
    public const string InstructorRole = "Fitness Instructor";
    public const string FrontDeskRole = "Front Desk Associate";

    private static int counter;

    public static int Next() => Interlocked.Increment(ref counter);

    public static async Task<Member> AddMemberAsync(
        WellnessCenterContext db, string? name = null, MemberMembershipStatus status = MemberMembershipStatus.Active,
        int? householdId = null, string? email = null, string? phone = null, string? cardId = null, string? fobId = null,
        int? planId = null)
    {
        var n = Next();
        var member = new Member
        {
            Name = name ?? $"Member {n}",
            Email = email ?? $"member{n}@attendance.test",
            Phone = phone,
            AccessCardId = cardId,
            KeyFobId = fobId,
            MembershipStatus = status,
            LinkedHouseholdId = householdId,
            MembershipPlanId = planId,
            DateOfBirth = new DateTime(1990, 1, 1),
            UserType = "Member"
        };
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member;
    }

    public static async Task<MembershipPlan> AddPlanAsync(WellnessCenterContext db, string name = "Gold")
    {
        var plan = new MembershipPlan { PlanName = name, Price = 50m, BillingFrequency = PlanBillingFrequency.Monthly, TierLevel = 1 };
        db.MembershipPlans.Add(plan);
        await db.SaveChangesAsync();
        return plan;
    }

    public static async Task<Staff> AddStaffAsync(
        WellnessCenterContext db, string role, StaffStatus status = StaffStatus.Active, string? name = null,
        string? cardId = null, string? fobId = null)
    {
        var n = Next();
        var staff = new Staff
        {
            Name = name ?? $"Staff {n}",
            Email = $"staff{n}@attendance.test",
            Role = role,
            Status = status,
            AccessCardId = cardId,
            KeyFobId = fobId,
            UserType = "Staff"
        };
        db.Staff.Add(staff);
        await db.SaveChangesAsync();
        return staff;
    }

    public static Task<Staff> AddInstructorAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, InstructorRole, name: name);

    public static Task<Staff> AddFrontDeskAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, FrontDeskRole, name: name);

    public static Task<Staff> AddManagerAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, RoleCatalog.Manager, name: name);

    public static Task<Staff> AddAdministratorAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, RoleCatalog.Administrator, name: name);

    // A guardian, their household and one dependent who is linked to the same household.
    public static async Task<(Member Guardian, Household Household, Member Dependent)> AddFamilyAsync(
        WellnessCenterContext db, string? guardianName = null, string? dependentName = null,
        MemberMembershipStatus dependentStatus = MemberMembershipStatus.Active, string? guardianPhone = "5555550123")
    {
        var guardian = await AddMemberAsync(db, guardianName, phone: guardianPhone);
        var household = new Household
        {
            PrimaryGuardianId = guardian.UserId,
            Address = "1 Main Street",
            EmergencyContactName = "Contact",
            EmergencyContactPhone = "5555550100"
        };
        db.Households.Add(household);
        await db.SaveChangesAsync();

        guardian.LinkedHouseholdId = household.HouseholdId;
        await db.SaveChangesAsync();

        var dependent = await AddMemberAsync(db, dependentName, dependentStatus, household.HouseholdId);
        return (guardian, household, dependent);
    }

    public static async Task<HouseholdAccount> AddHouseholdAccountAsync(WellnessCenterContext db, string cardId)
    {
        var (guardian, household, _) = await AddFamilyAsync(db);
        var n = Next();
        var account = new HouseholdAccount
        {
            Name = $"Household {n}",
            Email = $"household{n}@attendance.test",
            HouseholdId = household.HouseholdId,
            PrimaryGuardianId = guardian.UserId,
            AccountStatus = HouseholdAccountStatus.Active,
            AccessCardId = cardId,
            UserType = "HouseholdAccount"
        };
        db.HouseholdAccounts.Add(account);
        await db.SaveChangesAsync();
        return account;
    }

    public static async Task<ServiceCatalog> AddServiceAsync(
        WellnessCenterContext db, string name = "Yoga", int ageMin = 18, int ageMax = 99, decimal price = 0m)
    {
        var service = new ServiceCatalog { ServiceName = name, Description = "A class", Price = price, AgeMin = ageMin, AgeMax = ageMax };
        db.ServiceCatalogs.Add(service);
        await db.SaveChangesAsync();
        return service;
    }

    public static Task<ServiceCatalog> AddYouthServiceAsync(WellnessCenterContext db, string name = "Kids Swim", int ageMax = 12) =>
        AddServiceAsync(db, name, 5, ageMax);

    // By default the session is running right now, so attendance can be recorded for it.
    public static async Task<ProgramSession> AddSessionAsync(
        WellnessCenterContext db, int serviceId, int instructorId, DateTime? start = null, TimeSpan? length = null,
        string room = "Studio A", int capacity = 20, int reserved = 0, bool cancelled = false)
    {
        var startTime = start ?? DateTime.Now.AddMinutes(-30);
        var session = new ProgramSession
        {
            ServiceId = serviceId,
            InstructorId = instructorId,
            RoomLocation = room,
            StartTime = startTime,
            EndTime = startTime + (length ?? TimeSpan.FromHours(1)),
            MaxCapacity = capacity,
            ReservedCount = reserved,
            IsCancelled = cancelled
        };
        db.ProgramSessions.Add(session);
        await db.SaveChangesAsync();
        return session;
    }

    public static async Task<Reservation> AddReservationAsync(
        WellnessCenterContext db, int memberId, int sessionId, ReservationStatus status = ReservationStatus.Confirmed, DateTime? date = null)
    {
        var reservation = new Reservation
        {
            MemberId = memberId,
            ProgramSessionId = sessionId,
            Status = status,
            ReservationDate = date ?? DateTime.UtcNow
        };
        db.Reservations.Add(reservation);
        await db.SaveChangesAsync();
        return reservation;
    }

    public static async Task<AttendanceLog> AddLogAsync(
        WellnessCenterContext db, int participantId, int sessionId, AttendanceStatus status = AttendanceStatus.Present,
        bool unregistered = false, DateTime? timestamp = null, string method = "Instructor Roster")
    {
        var log = new AttendanceLog { IsUnregistered = unregistered };
        log.RecordAttendance(participantId, sessionId, timestamp ?? DateTime.UtcNow, method, status);
        db.AttendanceLogs.Add(log);
        await db.SaveChangesAsync();
        return log;
    }

    public static async Task<GuestDayPass> AddPassAsync(
        WellnessCenterContext db, string? name = null, string? email = null, DateTime? visitDate = null,
        GuestDayPassStatus status = GuestDayPassStatus.Active, bool waiverSigned = true, int? memberId = null,
        BillingPaymentStatus payment = BillingPaymentStatus.Paid, decimal amount = 10m, string? code = null)
    {
        var n = Next();
        var pass = new GuestDayPass
        {
            GuestName = name ?? $"Guest {n}",
            Email = email ?? $"guest{n}@attendance.test",
            VisitDate = (visitDate ?? DateTime.Today).Date,
            DateOfBirth = new DateTime(1990, 1, 1),
            MemberId = memberId,
            WaiverSigned = waiverSigned,
            PassStatus = status,
            PaymentStatus = payment,
            Amount = amount
        };
        if (code is not null)
        {
            pass.PassCode = code;
        }

        db.GuestDayPasses.Add(pass);
        await db.SaveChangesAsync();
        return pass;
    }

    public static async Task<FacilityCheckIn> AddCheckInAsync(
        WellnessCenterContext db, bool granted = true, int? userId = null, int? passId = null, DateTime? timestamp = null,
        string station = "Main entrance", CredentialType type = CredentialType.Card)
    {
        var entry = new FacilityCheckIn
        {
            Timestamp = timestamp ?? DateTime.UtcNow,
            Credential = type,
            Granted = granted,
            UserId = userId,
            GuestDayPassId = passId,
            Station = station
        };
        db.FacilityCheckIns.Add(entry);
        await db.SaveChangesAsync();
        return entry;
    }

    // Stores a facility rule and reloads the in-memory snapshot the services read.
    public static async Task SetRuleAsync(WellnessCenterContext db, string key, string value)
    {
        var existing = await db.FacilitySettings.FindAsync(key);
        if (existing is null)
        {
            db.FacilitySettings.Add(new FacilitySetting { Key = key, Value = value });
        }
        else
        {
            existing.Value = value;
        }

        await db.SaveChangesAsync();
        await FacilityRules.ReloadAsync(db);
    }

    public static async Task<FacilityClosure> AddClosureAsync(WellnessCenterContext db, DateTime date, string reason = "Holiday")
    {
        var closure = new FacilityClosure { Date = date.Date, Reason = reason };
        db.FacilityClosures.Add(closure);
        await db.SaveChangesAsync();
        return closure;
    }

    public static async Task<OperatingHours> AddHoursAsync(
        WellnessCenterContext db, DayOfWeek day, TimeSpan opens, TimeSpan closes, bool closed = false)
    {
        var hours = new OperatingHours { AmenityId = null, Day = day, OpensAt = opens, ClosesAt = closes, IsClosed = closed };
        db.OperatingHours.Add(hours);
        await db.SaveChangesAsync();
        return hours;
    }

    // A required waiver in effect for everyone; nobody has signed it yet, so it blocks participation until they do.
    public static async Task<PolicyDocument> AddRequiredWaiverAsync(
        WellnessCenterContext db, string type = PolicyService.FacilityWaiver, PolicyAudience audience = PolicyAudience.Everyone)
    {
        var document = new PolicyDocument
        {
            DocumentType = type,
            Version = "1.0",
            Kind = PolicyKind.Waiver,
            Audience = audience,
            Body = "Waiver text",
            RequiredForParticipation = true,
            Status = PolicyDocumentStatus.Active,
            CreatedByName = "Admin"
        };
        db.PolicyDocuments.Add(document);
        await db.SaveChangesAsync();
        return document;
    }

    public static async Task SignAsync(WellnessCenterContext db, int memberId, PolicyDocument document)
    {
        var consent = new PolicyConsent { MemberId = memberId, DocumentType = document.DocumentType, Version = document.Version, PolicyDocumentId = document.DocumentId };
        consent.RecordSignature(memberId, "Signer Name", "token", DateTime.UtcNow, null);
        db.PolicyConsents.Add(consent);
        await db.SaveChangesAsync();
    }

    // Equipment that closes its room while it is out of order.
    public static async Task<Equipment> AddClosingEquipmentAsync(WellnessCenterContext db, string location)
    {
        var equipment = new Equipment
        {
            Name = "Pump",
            Location = location,
            Category = "Fixture",
            Status = EquipmentStatus.OutOfOrder,
            ClosesLocationWhenUnavailable = true
        };
        db.EquipmentItems.Add(equipment);
        await db.SaveChangesAsync();
        return equipment;
    }

    public static GuestPassRequest Request(
        string name = "Sam Guest", string email = "sam.guest@attendance.test", string? phone = null, DateTime? dateOfBirth = null,
        DateTime? visitDate = null, bool waiver = true, string? signature = null, bool defaultDob = true) =>
        new(name, email, phone, dateOfBirth ?? (defaultDob ? new DateTime(1990, 5, 5) : null), visitDate ?? DateTime.Today, waiver, signature ?? name);

    public static CardDetails GoodCard() => new("4242424242424242", "Pat Member", 12, DateTime.Now.Year + 2, "123");
}

// A scriptable payment gateway that remembers the calls it received.
internal sealed class AttendanceFakeGateway : IPaymentGateway
{
    public TokenizeResult TokenizeResponse { get; set; } = new(true, "tok_visa_4242_ok", "Visa", "4242", null);

    public GatewayResult ChargeResponse { get; set; } = new(true, "ch_fake_reference", null);

    public List<CardDetails> Tokenized { get; } = new();

    public List<(string Token, decimal Amount, string Currency, string Description)> Charges { get; } = new();

    public Task<TokenizeResult> TokenizeAsync(CardDetails card, CancellationToken cancellationToken = default)
    {
        Tokenized.Add(card);
        return Task.FromResult(TokenizeResponse);
    }

    public Task<GatewayResult> ChargeAsync(string paymentToken, decimal amount, string currency, string description,
        CancellationToken cancellationToken = default)
    {
        Charges.Add((paymentToken, amount, currency, description));
        return Task.FromResult(ChargeResponse);
    }

    public Task<GatewayResult> RefundAsync(string chargeReference, decimal amount, string currency,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new GatewayResult(true, "re_fake_reference", null));
}
