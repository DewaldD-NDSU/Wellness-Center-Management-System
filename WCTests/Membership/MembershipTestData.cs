using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;

namespace WCTests.Membership;

// Builders for the rows the membership and reservation tests need. Every builder saves immediately and returns the saved entity.
internal static class MembershipTestData
{
    private static int counter;

    public static int Next() => Interlocked.Increment(ref counter);

    public static DateTime Today => DateTime.Today;

    // The same shape the services use in their messages ("Jan 5, 2026"), so expectations follow the machine's culture.
    public static string D(DateTime date) => $"{date:MMM d, yyyy}";

    public static string Money(decimal value) => $"{value:C}";

    public static async Task<MembershipPlan> AddPlanAsync(
        WellnessCenterContext db, string name = "Gold", decimal price = 50m,
        PlanBillingFrequency frequency = PlanBillingFrequency.Monthly, int tier = 1, int commitmentMonths = 0, bool active = true)
    {
        var plan = new MembershipPlan
        {
            PlanName = name,
            Price = price,
            BillingFrequency = frequency,
            TierLevel = tier,
            MinimumCommitmentMonths = commitmentMonths,
            ActiveStatus = active
        };
        db.MembershipPlans.Add(plan);
        await db.SaveChangesAsync();
        return plan;
    }

    // By default the contract started six months ago, so holds are open to the member.
    public static async Task<Member> AddMemberAsync(
        WellnessCenterContext db, MembershipPlan? plan = null, MemberMembershipStatus status = MemberMembershipStatus.Active,
        DateTime? contractStart = null, bool noContractStart = false, int? householdId = null, string? name = null,
        DateTime? createdAtUtc = null)
    {
        var n = Next();
        var member = new Member
        {
            Name = name ?? $"Member {n}",
            Email = $"member{n}@membership.test",
            MembershipStatus = status,
            MembershipPlanId = plan?.PlanId,
            ContractStartDate = noContractStart ? null : contractStart ?? Today.AddMonths(-6),
            LinkedHouseholdId = householdId,
            DateOfBirth = new DateTime(1990, 1, 1),
            CreatedAt = createdAtUtc ?? DateTime.UtcNow
        };
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member;
    }

    public static async Task<MembershipRequest> AddRequestAsync(
        WellnessCenterContext db, int memberId, MembershipRequestType type = MembershipRequestType.Hold,
        MembershipRequestStatus status = MembershipRequestStatus.Pending, DateTime? effective = null, DateTime? end = null,
        int? fromPlanId = null, int? toPlanId = null, decimal before = 0m, decimal after = 0m, decimal fee = 0m,
        decimal proration = 0m, DateTime? requestedAt = null, string? resultNote = null)
    {
        var request = new MembershipRequest
        {
            MemberId = memberId,
            Type = type,
            Status = status,
            EffectiveDate = (effective ?? Today).Date,
            EndDate = end?.Date,
            FromPlanId = fromPlanId,
            ToPlanId = toPlanId,
            MonthlyPriceBefore = before,
            MonthlyPriceAfter = after,
            EarlyTerminationFee = fee,
            ProrationCharge = proration,
            RequestedAt = requestedAt ?? DateTime.UtcNow,
            ResultNote = resultNote
        };
        db.MembershipRequests.Add(request);
        await db.SaveChangesAsync();
        return request;
    }

    // A program session (and its service) with the capacity and room the test needs. Defaults to starting tomorrow.
    public static async Task<(ServiceCatalog Service, ProgramSession Session)> AddSessionAsync(
        WellnessCenterContext db, DateTime? start = null, DateTime? end = null, int capacity = 10, int reserved = 0,
        string room = "Studio A", string serviceName = "Yoga", bool cancelled = false)
    {
        var service = new ServiceCatalog
        {
            ServiceName = serviceName,
            Description = "A class",
            Price = 20m,
            AgeMin = 0,
            AgeMax = 99
        };
        db.ServiceCatalogs.Add(service);
        await db.SaveChangesAsync();

        var startTime = start ?? DateTime.Now.AddDays(1);
        var session = new ProgramSession
        {
            ServiceId = service.ServiceId,
            InstructorId = 1,
            RoomLocation = room,
            StartTime = startTime,
            EndTime = end ?? startTime.AddHours(1),
            MaxCapacity = capacity,
            ReservedCount = reserved,
            IsCancelled = cancelled
        };
        db.ProgramSessions.Add(session);
        await db.SaveChangesAsync();
        return (service, session);
    }

    public static async Task<Reservation> AddReservationAsync(
        WellnessCenterContext db, int sessionId, int memberId, ReservationStatus status = ReservationStatus.Confirmed,
        DateTime? reservedAtUtc = null)
    {
        var reservation = new Reservation
        {
            MemberId = memberId,
            ProgramSessionId = sessionId,
            Status = status,
            ReservationDate = reservedAtUtc ?? DateTime.UtcNow
        };
        db.Reservations.Add(reservation);
        await db.SaveChangesAsync();
        return reservation;
    }

    public static async Task<Equipment> AddEquipmentAsync(
        WellnessCenterContext db, string location, EquipmentStatus status = EquipmentStatus.OutOfOrder, bool closesLocation = true)
    {
        var equipment = new Equipment
        {
            Name = $"Equipment {Next()}",
            Location = location,
            Category = "Cardio",
            Status = status,
            ClosesLocationWhenUnavailable = closesLocation
        };
        db.EquipmentItems.Add(equipment);
        await db.SaveChangesAsync();
        return equipment;
    }

    // A waiver every adult must have signed before taking part.
    public static async Task<PolicyDocument> AddRequiredWaiverAsync(
        WellnessCenterContext db, string type = "Facility Waiver", bool required = true)
    {
        var document = new PolicyDocument
        {
            DocumentType = type,
            Version = "1",
            Kind = PolicyKind.Waiver,
            Audience = PolicyAudience.Everyone,
            Body = "Terms",
            RequiredForParticipation = required,
            Status = PolicyDocumentStatus.Active,
            CreatedByName = "Admin"
        };
        db.PolicyDocuments.Add(document);
        await db.SaveChangesAsync();
        return document;
    }

    public static async Task SignAsync(WellnessCenterContext db, int memberId, string type = "Facility Waiver")
    {
        var consent = new PolicyConsent { MemberId = memberId, DocumentType = type, Version = "1" };
        consent.RecordSignature(memberId, "Signed Name", "token", DateTime.UtcNow.AddMinutes(-5), null);
        db.PolicyConsents.Add(consent);
        await db.SaveChangesAsync();
    }

    public static async Task SetSettingAsync(WellnessCenterContext db, string key, int value)
    {
        db.FacilitySettings.Add(new FacilitySetting { Key = key, Value = value.ToString() });
        await db.SaveChangesAsync();
        await FacilityRules.ReloadAsync(db);
    }

    // Calls a private static service method (the per-request apply step) that the public API only reaches through races.
    public static Task<bool> InvokeApplyAsync(WellnessCenterContext db, int requestId, bool endHoldNow)
    {
        var method = typeof(MembershipChangeService).GetMethod("ApplyAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (Task<bool>)method.Invoke(null, new object[] { db, requestId, endHoldNow })!;
    }

    // Edits the request rows from another context just before the first save, so that save hits a real concurrency conflict.
    public static BillingSaveHook EditRequestsBeforeFirstSave(Func<WellnessCenterContext> newContext) => new()
    {
        Before = async (call, _) =>
        {
            if (call == 1)
            {
                await using var other = newContext();
                await other.MembershipRequests.ExecuteUpdateAsync(s => s.SetProperty(r => r.ResultNote, "edited elsewhere"));
            }
        }
    };

    // Throws a concurrency error on the first save, for saves that only add rows and can't conflict for real.
    public static BillingSaveHook ConflictOnFirstSave() => new()
    {
        Before = (call, _) => call == 1 ? throw new DbUpdateConcurrencyException("simulated conflict") : Task.CompletedTask
    };

    public static async Task<List<Notification>> NotificationsAsync(WellnessCenterContext db, int userId) =>
        await db.Notifications.AsNoTracking().Where(n => n.UserId == userId).OrderBy(n => n.NotificationId).ToListAsync();
}

// Collects what a hosted service logs, so the tests can assert on it.
internal sealed class ListLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
{
    private readonly object gate = new();
    private readonly List<(Microsoft.Extensions.Logging.LogLevel Level, string Message, Exception? Error)> entries = new();

    public List<(Microsoft.Extensions.Logging.LogLevel Level, string Message, Exception? Error)> Entries
    {
        get
        {
            lock (gate)
            {
                return entries.ToList();
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

    public void Log<TState>(
        Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
        Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (gate)
        {
            entries.Add((logLevel, formatter(state, exception), exception));
        }
    }
}

// A context factory that counts how often it is asked and can fail or block on demand.
internal sealed class ScriptedFactory(IDbContextFactory<WellnessCenterContext> inner) : IDbContextFactory<WellnessCenterContext>
{
    private int calls;

    public int Calls => Volatile.Read(ref calls);

    public Func<CancellationToken, Task>? Before { get; set; }

    public WellnessCenterContext CreateDbContext()
    {
        Interlocked.Increment(ref calls);
        return inner.CreateDbContext();
    }

    public async Task<WellnessCenterContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref calls);
        if (Before is not null)
        {
            await Before(cancellationToken);
        }

        return inner.CreateDbContext();
    }
}

internal static class Wait
{
    // Polls until the condition holds, failing the test if it doesn't within the timeout.
    public static async Task UntilAsync(Func<Task<bool>> condition, string what, int timeoutSeconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"Timed out waiting for: {what}");
            }

            await Task.Delay(20);
        }
    }
}
