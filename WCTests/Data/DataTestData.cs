using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace WCTests.Data;

// Builders for the rows the data-layer tests need. Every builder saves right away and returns the saved entity.
internal static class DataTestData
{
    private static int counter;

    public static int Next() => Interlocked.Increment(ref counter);

    // The provider SeedData.Initialize expects: it only needs the context options, so it points at the same test database.
    public static IServiceProvider SeedProvider(WellnessCenterContext db)
    {
        var options = new DbContextOptionsBuilder<WellnessCenterContext>()
            .UseSqlServer(db.Database.GetConnectionString())
            .Options;
        return new ServiceCollection().AddSingleton(options).BuildServiceProvider();
    }

    public static async Task<Member> AddMemberAsync(
        WellnessCenterContext db, string? email = null, string? keyFobId = null, int? planId = null)
    {
        var n = Next();
        var member = new Member
        {
            Name = $"Member {n}",
            Email = email ?? $"member{n}@data.test",
            KeyFobId = keyFobId,
            MembershipPlanId = planId,
            DateOfBirth = new DateTime(1990, 1, 1),
            UserType = "Member"
        };
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member;
    }

    public static async Task<Staff> AddStaffAsync(WellnessCenterContext db, string role = "Fitness Instructor")
    {
        var n = Next();
        var staff = new Staff { Name = $"Staff {n}", Email = $"staff{n}@data.test", Role = role, UserType = "Staff" };
        db.Staff.Add(staff);
        await db.SaveChangesAsync();
        return staff;
    }

    public static async Task<MembershipPlan> AddPlanAsync(WellnessCenterContext db, decimal price = 25m)
    {
        var plan = new MembershipPlan { PlanName = $"Plan {Next()}", Price = price, TierLevel = 1 };
        db.MembershipPlans.Add(plan);
        await db.SaveChangesAsync();
        return plan;
    }

    public static async Task<ServiceCatalog> AddServiceAsync(WellnessCenterContext db)
    {
        var service = new ServiceCatalog
        {
            ServiceName = $"Service {Next()}",
            Description = "A class.",
            AgeMin = 18,
            AgeMax = 99,
            PrerequisiteTier = 1
        };
        db.ServiceCatalogs.Add(service);
        await db.SaveChangesAsync();
        return service;
    }

    public static async Task<ProgramSession> AddSessionAsync(
        WellnessCenterContext db, int serviceId, int instructorId, bool cancelled = false)
    {
        var start = DateTime.Today.AddDays(2).AddHours(10);
        var session = new ProgramSession
        {
            ServiceId = serviceId,
            InstructorId = instructorId,
            RoomLocation = "Studio A",
            StartTime = start,
            EndTime = start.AddHours(1),
            MaxCapacity = 10,
            IsCancelled = cancelled,
            CancelledAt = cancelled ? DateTime.UtcNow : null,
            CancellationReason = cancelled ? "Instructor unavailable" : null
        };
        db.ProgramSessions.Add(session);
        await db.SaveChangesAsync();
        return session;
    }

    public static async Task<Amenity> AddAmenityAsync(WellnessCenterContext db, string? name = null)
    {
        var amenity = new Amenity { Name = name ?? $"Amenity {Next()}" };
        db.Amenities.Add(amenity);
        await db.SaveChangesAsync();
        return amenity;
    }

    public static async Task<PolicyDocument> AddPolicyDocumentAsync(
        WellnessCenterContext db, string type = "Facility Waiver", string version = "1.0")
    {
        var document = new PolicyDocument { DocumentType = type, Version = version, Body = "Text." };
        db.PolicyDocuments.Add(document);
        await db.SaveChangesAsync();
        return document;
    }
}
