using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using Wellness_Center_Management_System.Services.Payments;

namespace WCTests.Scheduling;

// Builders for the rows the scheduling tests need. Every builder saves immediately and returns the saved entity.
internal static class SchedulingTestData
{
    private static int counter;

    public static int Next() => Interlocked.Increment(ref counter);

    // A local time a number of days from today at the given hour. Facility hours are empty by default, so any hour is open.
    public static DateTime Future(int daysAhead, int hour, int minute = 0) =>
        DateTime.Today.AddDays(daysAhead).AddHours(hour).AddMinutes(minute);

    public static async Task<Staff> AddStaffAsync(
        WellnessCenterContext db, string role, StaffStatus status = StaffStatus.Active, string? name = null, string? certification = null)
    {
        var n = Next();
        var staff = new Staff
        {
            Name = name ?? $"Staff {n}",
            Email = $"staff{n}@scheduling.test",
            Role = role,
            Status = status,
            Certification = certification,
            UserType = "Staff"
        };
        db.Staff.Add(staff);
        await db.SaveChangesAsync();
        return staff;
    }

    public static Task<Staff> AddManagerAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, RoleCatalog.Manager, name: name);

    public static Task<Staff> AddAdminAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, RoleCatalog.Administrator, name: name);

    public static Task<Staff> AddTrainerAsync(WellnessCenterContext db, string? name = null, StaffStatus status = StaffStatus.Active) =>
        AddStaffAsync(db, "Personal Trainer", status, name);

    public static Task<Staff> AddInstructorAsync(WellnessCenterContext db, string? name = null, StaffStatus status = StaffStatus.Active) =>
        AddStaffAsync(db, "Fitness Instructor", status, name);

    public static Task<Staff> AddFrontDeskAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, "Front Desk Associate", name: name);

    public static async Task<Member> AddMemberAsync(
        WellnessCenterContext db, MemberMembershipStatus status = MemberMembershipStatus.Active, string? name = null)
    {
        var n = Next();
        var member = new Member
        {
            Name = name ?? $"Member {n}",
            Email = $"member{n}@scheduling.test",
            MembershipStatus = status,
            DateOfBirth = new DateTime(1990, 1, 1)
        };
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member;
    }

    public static async Task<ServiceCatalog> AddProgramAsync(
        WellnessCenterContext db, string? name = null, bool available = true, string? qualifications = null, decimal price = 25m)
    {
        var n = Next();
        var program = new ServiceCatalog
        {
            ServiceName = name ?? $"Program {n}",
            Description = "A program",
            Price = price,
            AgeMin = 0,
            AgeMax = 99,
            IsAvailable = available,
            ProviderQualifications = qualifications
        };
        db.ServiceCatalogs.Add(program);
        await db.SaveChangesAsync();
        return program;
    }

    public static async Task<ProgramSession> AddSessionAsync(
        WellnessCenterContext db, int serviceId, int instructorId, DateTime start, string room = "Studio A",
        int capacity = 10, int reserved = 0, bool cancelled = false, int hours = 1)
    {
        var session = new ProgramSession
        {
            ServiceId = serviceId,
            InstructorId = instructorId,
            RoomLocation = room,
            StartTime = start,
            EndTime = start.AddHours(hours),
            MaxCapacity = capacity,
            ReservedCount = reserved,
            IsCancelled = cancelled
        };
        db.ProgramSessions.Add(session);
        await db.SaveChangesAsync();
        return session;
    }

    public static async Task<Reservation> AddReservationAsync(
        WellnessCenterContext db, int memberId, int sessionId, ReservationStatus status = ReservationStatus.Confirmed, DateTime? reservedAt = null)
    {
        var reservation = new Reservation
        {
            MemberId = memberId,
            ProgramSessionId = sessionId,
            Status = status,
            ReservationDate = reservedAt ?? DateTime.UtcNow
        };
        db.Reservations.Add(reservation);
        await db.SaveChangesAsync();
        return reservation;
    }

    public static async Task<BillingRecord> AddChargeAsync(
        WellnessCenterContext db, int memberId, int reservationId, BillingPaymentStatus status, decimal amount = 25m)
    {
        var record = new BillingRecord
        {
            MemberId = memberId,
            Amount = amount,
            Currency = "USD",
            Timestamp = DateTime.UtcNow,
            PaymentToken = status == BillingPaymentStatus.Pending ? "pending" : "ch_seeded0000000001",
            PaymentStatus = status,
            ChargeType = BillingChargeType.Program,
            Description = "Class",
            ReservationId = reservationId
        };
        db.BillingRecords.Add(record);
        await db.SaveChangesAsync();
        return record;
    }

    public static async Task<TrainerAvailability> AddAvailabilityAsync(WellnessCenterContext db, int trainerId, DateTime start, DateTime end)
    {
        var window = new TrainerAvailability { TrainerId = trainerId, StartTime = start, EndTime = end };
        db.TrainerAvailabilities.Add(window);
        await db.SaveChangesAsync();
        return window;
    }

    public static async Task<TrainerAppointment> AddAppointmentAsync(
        WellnessCenterContext db, int memberId, int trainerId, DateTime start, int minutes = 60,
        TrainerAppointmentStatus status = TrainerAppointmentStatus.Scheduled, string sessionType = "Personal Training")
    {
        var appointment = new TrainerAppointment();
        appointment.ScheduleAppointment(memberId, trainerId, start, minutes, sessionType);
        appointment.Status = status;
        db.TrainerAppointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment;
    }

    public static async Task<StaffSchedule> AddShiftAsync(
        WellnessCenterContext db, int staffId, DateTime start, DateTime end, string role = "Front Desk Associate", string zone = "Front desk")
    {
        var shift = new StaffSchedule();
        shift.AssignShift(staffId, start, end, role, zone);
        db.StaffSchedules.Add(shift);
        await db.SaveChangesAsync();
        return shift;
    }

    public static async Task<StaffCertification> AddCertificationAsync(
        WellnessCenterContext db, int staffId, string name, DateTime? expiresOn = null, DateTime? issuedOn = null)
    {
        var cert = new StaffCertification { StaffId = staffId, Name = name, ExpiresOn = expiresOn, IssuedOn = issuedOn };
        db.StaffCertifications.Add(cert);
        await db.SaveChangesAsync();
        return cert;
    }

    public static async Task<RoleRequirement> AddRequirementAsync(WellnessCenterContext db, string role, string certification)
    {
        var requirement = new RoleRequirement { Role = role, Certification = certification };
        db.RoleRequirements.Add(requirement);
        await db.SaveChangesAsync();
        return requirement;
    }

    public static async Task<Equipment> AddClosingEquipmentAsync(WellnessCenterContext db, string location)
    {
        var equipment = new Equipment
        {
            Name = $"Equipment {Next()}",
            Location = location,
            Category = "Cardio",
            Status = EquipmentStatus.OutOfOrder,
            ClosesLocationWhenUnavailable = true
        };
        db.EquipmentItems.Add(equipment);
        await db.SaveChangesAsync();
        return equipment;
    }

    // Opens the facility only between the given hours on every day of the week.
    public static async Task SetFacilityHoursAsync(WellnessCenterContext db, int opensHour, int closesHour, int? amenityId = null)
    {
        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            db.OperatingHours.Add(new OperatingHours
            {
                AmenityId = amenityId,
                Day = day,
                IsClosed = false,
                OpensAt = TimeSpan.FromHours(opensHour),
                ClosesAt = TimeSpan.FromHours(closesHour)
            });
        }

        await db.SaveChangesAsync();
    }

    public static async Task<Amenity> AddAmenityAsync(WellnessCenterContext db, string name, bool active = true, bool usesFacilityHours = true)
    {
        var amenity = new Amenity { Name = name, IsActive = active, UsesFacilityHours = usesFacilityHours };
        db.Amenities.Add(amenity);
        await db.SaveChangesAsync();
        return amenity;
    }

    // An active waiver that every member must hold a current signature for before taking part.
    public static async Task AddRequiredWaiverAsync(WellnessCenterContext db)
    {
        db.PolicyDocuments.Add(new PolicyDocument
        {
            DocumentType = "Facility Waiver",
            Version = "1",
            Kind = PolicyKind.Waiver,
            Audience = PolicyAudience.Everyone,
            Body = "Waiver text",
            RequiredForParticipation = true,
            Status = PolicyDocumentStatus.Active
        });
        await db.SaveChangesAsync();
    }

    public static async Task SetEnforceHoursAsync(WellnessCenterContext db, bool enforce)
    {
        db.FacilitySettings.Add(new FacilitySetting { Key = SettingCatalog.EnforceHours, Value = enforce ? "true" : "false" });
        await db.SaveChangesAsync();
        await FacilityRules.ReloadAsync(db);
    }

    public static SessionInput SessionFor(
        ServiceCatalog program, Staff instructor, DateTime start, string room = "Studio A", int capacity = 10, int hours = 1, int? sessionId = null) =>
        new(sessionId, program.ServiceId, instructor.UserId, room, start, start.AddHours(hours), capacity);

    public static ShiftInput ShiftFor(
        Staff staff, DateTime start, int hours = 4, string? role = null, string zone = "Front desk", string? notes = null, int? scheduleId = null) =>
        new(scheduleId, staff.UserId, role ?? staff.Role, zone, start, start.AddHours(hours), notes);

    public static async Task<int> AuditCountAsync(WellnessCenterContext db, string action) =>
        await db.AuditLogs.CountAsync(a => a.Action == action);

    public static async Task<List<Notification>> NotificationsForAsync(WellnessCenterContext db, int userId) =>
        await db.Notifications.AsNoTracking().Where(n => n.UserId == userId).OrderBy(n => n.NotificationId).ToListAsync();
}

// A payment gateway that accepts or rejects refunds and remembers them.
internal sealed class SchedulingGateway : IPaymentGateway
{
    public bool RefundSucceeds { get; set; } = true;

    public List<(string Reference, decimal Amount)> Refunds { get; } = new();

    public Task<TokenizeResult> TokenizeAsync(CardDetails card, CancellationToken cancellationToken = default) =>
        Task.FromResult(new TokenizeResult(true, "tok_visa_4242_ok", "Visa", "4242", null));

    public Task<GatewayResult> ChargeAsync(string paymentToken, decimal amount, string currency, string description,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new GatewayResult(true, "ch_scheduling", null));

    public Task<GatewayResult> RefundAsync(string chargeReference, decimal amount, string currency,
        CancellationToken cancellationToken = default)
    {
        Refunds.Add((chargeReference, amount));
        return Task.FromResult(RefundSucceeds
            ? new GatewayResult(true, "re_scheduling", null)
            : new GatewayResult(false, null, "Card declined"));
    }
}
