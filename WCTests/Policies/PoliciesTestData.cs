using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;

namespace WCTests.Policies;

// Builders for the rows the policy, facility and permission tests need. Every builder saves right away and returns the saved entity.
internal static class PoliciesTestData
{
    private static int counter;

    public const string LongBody = "I have read this document and I agree to follow it while I use the Wellness Center.";

    public static int Next() => Interlocked.Increment(ref counter);

    public static async Task<MembershipPlan> AddPlanAsync(WellnessCenterContext db, int tier = 1, string? name = null)
    {
        var plan = new MembershipPlan { PlanName = name ?? $"Plan {Next()}", Price = 40m, BillingFrequency = PlanBillingFrequency.Monthly, TierLevel = tier };
        db.MembershipPlans.Add(plan);
        await db.SaveChangesAsync();
        return plan;
    }

    public static async Task<Member> AddMemberAsync(
        WellnessCenterContext db, string? name = null, MemberMembershipStatus status = MemberMembershipStatus.Active,
        int? householdId = null, int? planId = null, DateTime? dateOfBirth = null)
    {
        var n = Next();
        var member = new Member
        {
            Name = name ?? $"Member {n}",
            Email = $"member{n}@policies.test",
            MembershipStatus = status,
            LinkedHouseholdId = householdId,
            MembershipPlanId = planId,
            DateOfBirth = dateOfBirth ?? new DateTime(1990, 1, 1)
        };
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member;
    }

    public static async Task<Staff> AddStaffAsync(
        WellnessCenterContext db, string role, StaffStatus status = StaffStatus.Active, string? name = null)
    {
        var n = Next();
        var staff = new Staff { Name = name ?? $"Staff {n}", Email = $"staff{n}@policies.test", Role = role, Status = status, UserType = "Staff" };
        db.Staff.Add(staff);
        await db.SaveChangesAsync();
        return staff;
    }

    public static Task<Staff> AddManagerAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, RoleCatalog.Manager, name: name);

    public static Task<Staff> AddAdminAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, RoleCatalog.Administrator, name: name);

    public static Task<Staff> AddFrontDeskAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, "Front Desk Associate", name: name);

    public static async Task<HouseholdAccount> AddHouseholdAccountAsync(WellnessCenterContext db, int householdId, int guardianId)
    {
        var n = Next();
        var account = new HouseholdAccount
        {
            Name = $"Household {n}",
            Email = $"household{n}@policies.test",
            HouseholdId = householdId,
            PrimaryGuardianId = guardianId,
            AccountStatus = HouseholdAccountStatus.Active,
            UserType = "HouseholdAccount"
        };
        db.HouseholdAccounts.Add(account);
        await db.SaveChangesAsync();
        return account;
    }

    // A guardian who is the household's primary guardian, with one dependent (a child) linked to the same household.
    public static async Task<(Member Guardian, Member Dependent, Household Household)> AddFamilyAsync(
        WellnessCenterContext db, string? guardianName = null, string? dependentName = null,
        MemberMembershipStatus dependentStatus = MemberMembershipStatus.Active)
    {
        var guardian = await AddMemberAsync(db, guardianName);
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

        var dependent = await AddMemberAsync(db, dependentName, dependentStatus, household.HouseholdId, dateOfBirth: new DateTime(2015, 5, 5));
        household.AddDependent(dependent.UserId);
        await db.SaveChangesAsync();
        return (guardian, dependent, household);
    }

    public static async Task<PolicyDocument> AddDocumentAsync(
        WellnessCenterContext db, string type = "Facility Waiver", string version = "1.0",
        PolicyDocumentStatus status = PolicyDocumentStatus.Active, PolicyKind kind = PolicyKind.Waiver,
        PolicyAudience audience = PolicyAudience.Adults, bool required = true, int? validMonths = null,
        bool requiresReacceptance = true, DateTime? validSignaturesFrom = null, string? body = null,
        DateTime? createdAt = null, int createdById = 1, string? changeSummary = null, string? summary = null)
    {
        var document = new PolicyDocument
        {
            DocumentType = type,
            Version = version,
            Kind = kind,
            Audience = audience,
            Summary = summary,
            Body = body ?? LongBody,
            RequiredForParticipation = required,
            ValidMonths = validMonths,
            RequiresReacceptance = requiresReacceptance,
            ValidSignaturesFrom = validSignaturesFrom,
            ChangeSummary = changeSummary,
            Status = status,
            CreatedAt = createdAt ?? DateTime.UtcNow,
            CreatedById = createdById,
            CreatedByName = "Seed"
        };
        if (status != PolicyDocumentStatus.Draft)
        {
            document.PublishedAt = document.CreatedAt;
        }

        db.PolicyDocuments.Add(document);
        await db.SaveChangesAsync();
        return document;
    }

    // A properly stamped signature (token computed the same way SignAsync does).
    public static async Task<PolicyConsent> AddConsentAsync(
        WellnessCenterContext db, int memberId, PolicyDocument document, DateTime? signedAt = null, int? signedById = null,
        string signatureName = "Pat Member", DateTime? expiresAt = null)
    {
        var when = signedAt ?? DateTime.UtcNow;
        var signer = signedById ?? memberId;
        var consent = new PolicyConsent
        {
            MemberId = memberId,
            DocumentType = document.DocumentType,
            Version = document.Version,
            PolicyDocumentId = document.DocumentId
        };
        consent.RecordSignature(signer, signatureName, PolicyService.ComputeToken(document, memberId, signer, signatureName, when), when, expiresAt);
        db.PolicyConsents.Add(consent);
        await db.SaveChangesAsync();
        return consent;
    }

    // A consent row that was never signed (no timestamp).
    public static async Task<PolicyConsent> AddBlankConsentAsync(WellnessCenterContext db, int memberId, string type = "Facility Waiver")
    {
        var consent = new PolicyConsent { MemberId = memberId, DocumentType = type, Version = "1.0" };
        db.PolicyConsents.Add(consent);
        await db.SaveChangesAsync();
        return consent;
    }

    public static async Task<Amenity> AddAmenityAsync(
        WellnessCenterContext db, string? name = null, bool active = true, bool usesFacilityHours = true, int minAge = 0,
        int minTier = 0, bool requiresActiveMembership = true, bool requiresWaiver = true, bool guestsAllowed = true, int capacity = 10)
    {
        var amenity = new Amenity
        {
            Name = name ?? $"Amenity {Next()}",
            IsActive = active,
            UsesFacilityHours = usesFacilityHours,
            MinAge = minAge,
            MinTier = minTier,
            RequiresActiveMembership = requiresActiveMembership,
            RequiresWaiver = requiresWaiver,
            GuestsAllowed = guestsAllowed,
            Capacity = capacity
        };
        db.Amenities.Add(amenity);
        await db.SaveChangesAsync();
        return amenity;
    }

    public static async Task<OperatingHours> AddHoursAsync(
        WellnessCenterContext db, int? amenityId, DayOfWeek day, int openHour = 9, int closeHour = 17, bool closed = false)
    {
        var hours = new OperatingHours
        {
            AmenityId = amenityId,
            Day = day,
            IsClosed = closed,
            OpensAt = closed ? TimeSpan.Zero : TimeSpan.FromHours(openHour),
            ClosesAt = closed ? TimeSpan.Zero : TimeSpan.FromHours(closeHour)
        };
        db.OperatingHours.Add(hours);
        await db.SaveChangesAsync();
        return hours;
    }

    // Hours for every day of the week.
    public static async Task AddWeekAsync(WellnessCenterContext db, int? amenityId, int openHour = 9, int closeHour = 17)
    {
        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            await AddHoursAsync(db, amenityId, day, openHour, closeHour);
        }
    }

    public static async Task<FacilityClosure> AddClosureAsync(
        WellnessCenterContext db, DateTime date, int? amenityId = null, string reason = "Holiday")
    {
        var closure = new FacilityClosure { Date = date.Date, AmenityId = amenityId, Reason = reason };
        db.FacilityClosures.Add(closure);
        await db.SaveChangesAsync();
        return closure;
    }

    public static async Task<GuestDayPass> AddGuestPassAsync(
        WellnessCenterContext db, DateTime visitDate, string? email = null, GuestDayPassStatus status = GuestDayPassStatus.Pending)
    {
        var n = Next();
        var pass = new GuestDayPass
        {
            GuestName = $"Guest {n}",
            Email = email ?? $"guest{n}@policies.test",
            VisitDate = visitDate,
            PassStatus = status,
            Amount = 10m
        };
        db.GuestDayPasses.Add(pass);
        await db.SaveChangesAsync();
        return pass;
    }

    // Stores rule values straight in the database and reloads the in-memory rules (no admin check, no audit).
    public static async Task SetRulesAsync(WellnessCenterContext db, params (string Key, string Value)[] rules)
    {
        foreach (var (key, value) in rules)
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
        }

        await db.SaveChangesAsync();
        await FacilityRules.ReloadAsync(db);
    }

    public static PolicyInput Input(
        string type = "Code of Conduct", string version = "1.0", int? documentId = null, PolicyKind kind = PolicyKind.Policy,
        PolicyAudience audience = PolicyAudience.Everyone, string? summary = "A summary", string? body = null,
        bool required = false, int? validMonths = null, bool requiresReacceptance = true, string? changeSummary = null) =>
        new(documentId, type, version, kind, audience, summary, body ?? LongBody, required, validMonths, requiresReacceptance, changeSummary);

    // The next given weekday, at least one day from today.
    public static DateTime NextWeekday(DayOfWeek day)
    {
        var date = DateTime.Today.AddDays(1);
        while (date.DayOfWeek != day)
        {
            date = date.AddDays(1);
        }

        return date;
    }
}
