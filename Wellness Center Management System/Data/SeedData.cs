using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;

namespace Wellness_Center_Management_System.Data
{
    public class SeedData
    {
        public static void Initialize(IServiceProvider serviceProvider)
        {
            using var context = new WellnessCenterContext(
                serviceProvider.GetRequiredService<DbContextOptions<WellnessCenterContext>>());

            if (context.Users == null)
            {
                throw new NullReferenceException("Null User Dbset");
            }

            // Seed only an empty database, so restarting the app never duplicates data.
            // Databases seeded before youth programs existed are brought up to date instead.
            if (context.Users.Any())
            {
                EnsureReferenceData(context);
                return;
            }

            using var transaction = context.Database.BeginTransaction();
            var now = DateTime.UtcNow;

            context.Members.AddRange(
                new Member
                {
                    Name = "Avery Johnson",
                    Email = "avery.johnson@example.com",
                    Phone = "701-555-0101",
                    AccessCardId = "SEED-MEMBER-001",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Active,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Blake Smith",
                    Email = "blake.smith@example.com",
                    Phone = "701-555-0102",
                    AccessCardId = "SEED-MEMBER-002",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Active,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Cameron Lee",
                    Email = "cameron.lee@example.com",
                    Phone = "701-555-0103",
                    AccessCardId = "SEED-MEMBER-003",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Active,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Dakota Miller",
                    Email = "dakota.miller@example.com",
                    Phone = "701-555-0104",
                    AccessCardId = "SEED-MEMBER-004",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Holding,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Emerson Davis",
                    Email = "emerson.davis@example.com",
                    Phone = "701-555-0105",
                    AccessCardId = "SEED-MEMBER-005",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Active,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Finley Wilson",
                    Email = "finley.wilson@example.com",
                    Phone = "701-555-0106",
                    AccessCardId = "SEED-MEMBER-006",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Active,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Gray Thompson",
                    Email = "gray.thompson@example.com",
                    Phone = "701-555-0107",
                    AccessCardId = "SEED-MEMBER-007",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Inactive,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Harper Moore",
                    Email = "harper.moore@example.com",
                    Phone = "701-555-0108",
                    AccessCardId = "SEED-MEMBER-008",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Active,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Indigo Martin",
                    Email = "indigo.martin@example.com",
                    Phone = "701-555-0109",
                    AccessCardId = "SEED-MEMBER-009",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Active,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Jules Anderson",
                    Email = "jules.anderson@example.com",
                    Phone = "701-555-0110",
                    AccessCardId = "SEED-MEMBER-010",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Active,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Kai Thomas",
                    Email = "kai.thomas@example.com",
                    Phone = "701-555-0111",
                    AccessCardId = "SEED-MEMBER-011",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Holding,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Logan Jackson",
                    Email = "logan.jackson@example.com",
                    Phone = "701-555-0112",
                    AccessCardId = "SEED-MEMBER-012",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Active,
                    LinkedHouseholdId = null
                },
                new Member
                {
                    Name = "Morgan White",
                    Email = "morgan.white@example.com",
                    Phone = "701-555-0113",
                    AccessCardId = "SEED-MEMBER-013",
                    CreatedAt = now,
                    UserType = "Member",
                    MembershipStatus = MemberMembershipStatus.Active,
                    LinkedHouseholdId = null
                });

            context.Staff.AddRange(
                new Staff
                {
                    Name = "Jamie Rivera",
                    Email = "jamie.rivera@example.com",
                    Phone = "701-555-0201",
                    AccessCardId = "SEED-STAFF-001",
                    CreatedAt = now,
                    UserType = "Staff",
                    Certification = "Certified Personal Trainer",
                    Role = "Personal Trainer",
                    Status = StaffStatus.Active
                },
                new Staff
                {
                    Name = "Noah Patel",
                    Email = "noah.patel@example.com",
                    Phone = "701-555-0202",
                    AccessCardId = "SEED-STAFF-002",
                    CreatedAt = now,
                    UserType = "Staff",
                    Certification = "Group Fitness Certification",
                    Role = "Fitness Instructor",
                    Status = StaffStatus.Active
                },
                new Staff
                {
                    Name = "Parker Nguyen",
                    Email = "parker.nguyen@example.com",
                    Phone = "701-555-0203",
                    AccessCardId = "SEED-STAFF-003",
                    CreatedAt = now,
                    UserType = "Staff",
                    Certification = "Facility Maintenance Certification",
                    Role = "Maintenance Technician",
                    Status = StaffStatus.Active
                },
                new Staff
                {
                    Name = "Quinn Brooks",
                    Email = "quinn.brooks@example.com",
                    Phone = "701-555-0204",
                    AccessCardId = "SEED-STAFF-004",
                    CreatedAt = now,
                    UserType = "Staff",
                    Certification = "First Aid and CPR",
                    Role = "Front Desk Associate",
                    Status = StaffStatus.OnLeave
                },
                new Staff
                {
                    Name = "Casey Admin",
                    Email = "admin@example.com",
                    Phone = "701-555-0205",
                    AccessCardId = "SEED-ADMIN-001",
                    CreatedAt = now,
                    UserType = "Staff",
                    Certification = "Facility Administration",
                    Role = "Administrator",
                    Status = StaffStatus.Active
                });

            context.MembershipPlans.AddRange(
                new MembershipPlan
                {
                    PlanName = "Basic",
                    Description = "Access to standard wellness center facilities.",
                    TierLevel = 1,
                    Price = 25m,
                    BillingFrequency = PlanBillingFrequency.Monthly,
                    MinimumCommitmentMonths = 0,
                    IncludedBenefits = new List<string> { "Facility access" },
                    ActiveStatus = true
                },
                new MembershipPlan
                {
                    PlanName = "Standard",
                    Description = "Facility access and group fitness classes.",
                    TierLevel = 2,
                    Price = 40m,
                    BillingFrequency = PlanBillingFrequency.Monthly,
                    MinimumCommitmentMonths = 3,
                    IncludedBenefits = new List<string> { "Facility access", "Group fitness classes" },
                    ActiveStatus = true
                },
                new MembershipPlan
                {
                    PlanName = "Premium",
                    Description = "Full access to facilities and premium services.",
                    TierLevel = 3,
                    Price = 60m,
                    BillingFrequency = PlanBillingFrequency.Monthly,
                    MinimumCommitmentMonths = 6,
                    IncludedBenefits = new List<string> { "Facility access", "Group fitness classes", "Personal training discounts" },
                    ActiveStatus = true
                });

            context.ServiceCatalogs.AddRange(
                new ServiceCatalog { ServiceName = "Yoga", Description = "Flexibility and mindfulness class.", Price = 0m, AgeMin = 18, AgeMax = 99, PrerequisiteTier = 1 },
                new ServiceCatalog { ServiceName = "Spin Class", Description = "High-energy indoor cycling.", Price = 0m, AgeMin = 18, AgeMax = 99, PrerequisiteTier = 2 },
                new ServiceCatalog { ServiceName = "Strength Training", Description = "Guided weight training session.", Price = 0m, AgeMin = 18, AgeMax = 99, PrerequisiteTier = 2 },
                new ServiceCatalog { ServiceName = "Pilates", Description = "Core strength and posture class.", Price = 0m, AgeMin = 18, AgeMax = 99, PrerequisiteTier = 1 },
                new ServiceCatalog { ServiceName = "Water Aerobics", Description = "Low-impact pool workout.", Price = 0m, AgeMin = 18, AgeMax = 99, PrerequisiteTier = 1 },
                new ServiceCatalog { ServiceName = "Personal Training", Description = "One-on-one training session.", Price = 45m, AgeMin = 18, AgeMax = 99, PrerequisiteTier = 3 });

            context.Users.AddRange(
                new User
                {
                    Name = "Riley Morgan",
                    Email = "riley.morgan@example.com",
                    Phone = "701-555-0301",
                    AccessCardId = "SEED-USER-001",
                    CreatedAt = now,
                    UserType = "User"
                });

            SetSeedPasswords(context);
            context.SaveChanges();

            var membersByEmail = context.Members.ToDictionary(member => member.Email);
            var staffByEmail = context.Staff.ToDictionary(staff => staff.Email);

            // Spread the seeded members across the plans so every tier has someone on it.
            var plans = context.MembershipPlans.OrderBy(plan => plan.TierLevel).ToList();
            var memberIndex = 0;
            foreach (var seededMember in membersByEmail.Values.OrderBy(m => m.UserId))
            {
                seededMember.MembershipPlanId = plans[memberIndex % plans.Count].PlanId;
                memberIndex++;
            }

            var services = context.ServiceCatalogs.OrderBy(service => service.ServiceId).ToList();
            context.Households.AddRange(
                new Household
                {
                    PrimaryGuardianId = membersByEmail["avery.johnson@example.com"].UserId,
                    Address = "1450 Prairie Rose Drive, Fargo, ND 58102",
                    EmergencyContactName = "Sam Johnson",
                    EmergencyContactPhone = "701-555-0401",
                    DependentMemberIds = new List<int>
                    {
                        membersByEmail["blake.smith@example.com"].UserId,
                        membersByEmail["cameron.lee@example.com"].UserId
                    }
                },
                new Household
                {
                    PrimaryGuardianId = membersByEmail["emerson.davis@example.com"].UserId,
                    Address = "820 Oak Street, West Fargo, ND 58078",
                    EmergencyContactName = "Robin Davis",
                    EmergencyContactPhone = "701-555-0402",
                    DependentMemberIds = new List<int>
                    {
                        membersByEmail["finley.wilson@example.com"].UserId,
                        membersByEmail["gray.thompson@example.com"].UserId
                    }
                });
            context.SaveChanges();

            var households = context.Households.OrderBy(household => household.HouseholdId).ToList();
            foreach (var member in new[]
            {
                membersByEmail["avery.johnson@example.com"],
                membersByEmail["blake.smith@example.com"],
                membersByEmail["cameron.lee@example.com"]
            })
            {
                member.LinkedHouseholdId = households[0].HouseholdId;
            }
            foreach (var member in new[]
            {
                membersByEmail["emerson.davis@example.com"],
                membersByEmail["finley.wilson@example.com"],
                membersByEmail["gray.thompson@example.com"]
            })
            {
                member.LinkedHouseholdId = households[1].HouseholdId;
            }

            context.Users.AddRange(
                new HouseholdAccount
                {
                    Name = "Johnson Household Account",
                    Email = "johnson.household@example.com",
                    Phone = "701-555-0411",
                    AccessCardId = "SEED-HOUSEHOLD-001",
                    CreatedAt = now,
                    UserType = "HouseholdAccount",
                    HouseholdId = households[0].HouseholdId,
                    PrimaryGuardianId = membersByEmail["avery.johnson@example.com"].UserId,
                    AccountStatus = HouseholdAccountStatus.Active
                },
                new HouseholdAccount
                {
                    Name = "Davis Household Account",
                    Email = "davis.household@example.com",
                    Phone = "701-555-0412",
                    AccessCardId = "SEED-HOUSEHOLD-002",
                    CreatedAt = now,
                    UserType = "HouseholdAccount",
                    HouseholdId = households[1].HouseholdId,
                    PrimaryGuardianId = membersByEmail["emerson.davis@example.com"].UserId,
                    AccountStatus = HouseholdAccountStatus.Active
                });

            context.StaffSchedules.AddRange(
                new StaffSchedule
                {
                    StaffId = staffByEmail["jamie.rivera@example.com"].UserId,
                    AssignedRole = "Personal Trainer",
                    LocationZone = "Training Floor"
                },
                new StaffSchedule
                {
                    StaffId = staffByEmail["noah.patel@example.com"].UserId,
                    AssignedRole = "Fitness Instructor",
                    LocationZone = "Studio A"
                },
                new StaffSchedule
                {
                    StaffId = staffByEmail["parker.nguyen@example.com"].UserId,
                    AssignedRole = "Maintenance Technician",
                    LocationZone = "Facility Operations"
                },
                new StaffSchedule
                {
                    StaffId = staffByEmail["quinn.brooks@example.com"].UserId,
                    AssignedRole = "Front Desk Associate",
                    LocationZone = "Reception"
                });

            // Sessions start relative to now so the dashboard and classes pages always have upcoming sessions.
            // Session IDs 1-6 line up with the ProgramSessionId/SessionId values used below.
            var sessionStart = DateTime.Now.AddHours(1);
            sessionStart = new DateTime(sessionStart.Year, sessionStart.Month, sessionStart.Day, sessionStart.Hour, 0, 0);
            var jamieId = staffByEmail["jamie.rivera@example.com"].UserId;
            var noahId = staffByEmail["noah.patel@example.com"].UserId;

            context.ProgramSessions.AddRange(
                new ProgramSession { ServiceId = services[0].ServiceId, InstructorId = noahId, RoomLocation = "Studio A", StartTime = sessionStart, EndTime = sessionStart.AddHours(1), MaxCapacity = 2, ReservedCount = 1 },
                new ProgramSession { ServiceId = services[1].ServiceId, InstructorId = noahId, RoomLocation = "Studio B", StartTime = sessionStart.AddHours(2), EndTime = sessionStart.AddHours(3), MaxCapacity = 15, ReservedCount = 0 },
                new ProgramSession { ServiceId = services[2].ServiceId, InstructorId = jamieId, RoomLocation = "Training Floor", StartTime = sessionStart.AddHours(4), EndTime = sessionStart.AddHours(5), MaxCapacity = 20, ReservedCount = 1 },
                new ProgramSession { ServiceId = services[3].ServiceId, InstructorId = noahId, RoomLocation = "Studio A", StartTime = sessionStart.AddDays(1), EndTime = sessionStart.AddDays(1).AddHours(1), MaxCapacity = 12, ReservedCount = 1 },
                new ProgramSession { ServiceId = services[4].ServiceId, InstructorId = noahId, RoomLocation = "Pool", StartTime = sessionStart.AddDays(1).AddHours(2), EndTime = sessionStart.AddDays(1).AddHours(3), MaxCapacity = 10, ReservedCount = 1 },
                new ProgramSession { ServiceId = services[5].ServiceId, InstructorId = jamieId, RoomLocation = "Training Floor", StartTime = sessionStart.AddDays(2), EndTime = sessionStart.AddDays(2).AddHours(1), MaxCapacity = 15, ReservedCount = 2 });

            context.Reservations.AddRange(
                new Reservation
                {
                    MemberId = membersByEmail["avery.johnson@example.com"].UserId,
                    ProgramSessionId = 1,
                    ReservationDate = now.AddDays(-7),
                    Status = ReservationStatus.Confirmed
                },
                new Reservation
                {
                    MemberId = membersByEmail["dakota.miller@example.com"].UserId,
                    ProgramSessionId = 2,
                    ReservationDate = now.AddDays(-6),
                    Status = ReservationStatus.Cancelled
                },
                new Reservation
                {
                    MemberId = membersByEmail["emerson.davis@example.com"].UserId,
                    ProgramSessionId = 3,
                    ReservationDate = now.AddDays(-5),
                    Status = ReservationStatus.Confirmed
                },
                new Reservation
                {
                    MemberId = membersByEmail["harper.moore@example.com"].UserId,
                    ProgramSessionId = 4,
                    ReservationDate = now.AddDays(-4),
                    Status = ReservationStatus.Waitlisted
                },
                new Reservation
                {
                    MemberId = membersByEmail["indigo.martin@example.com"].UserId,
                    ProgramSessionId = 4,
                    ReservationDate = now.AddDays(-4),
                    Status = ReservationStatus.Confirmed
                },
                new Reservation
                {
                    MemberId = membersByEmail["jules.anderson@example.com"].UserId,
                    ProgramSessionId = 5,
                    ReservationDate = now.AddDays(-3),
                    Status = ReservationStatus.Confirmed
                },
                new Reservation
                {
                    MemberId = membersByEmail["kai.thomas@example.com"].UserId,
                    ProgramSessionId = 5,
                    ReservationDate = now.AddDays(-3),
                    Status = ReservationStatus.Cancelled
                },
                new Reservation
                {
                    MemberId = membersByEmail["logan.jackson@example.com"].UserId,
                    ProgramSessionId = 6,
                    ReservationDate = now.AddDays(-2),
                    Status = ReservationStatus.Confirmed
                },
                new Reservation
                {
                    MemberId = membersByEmail["morgan.white@example.com"].UserId,
                    ProgramSessionId = 6,
                    ReservationDate = now.AddDays(-2),
                    Status = ReservationStatus.Confirmed
                });

            context.BillingRecords.AddRange(
                new BillingRecord
                {
                    MemberId = membersByEmail["avery.johnson@example.com"].UserId,
                    Amount = 49.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-30),
                    PaymentToken = "seed-payment-token-001",
                    PaymentStatus = BillingPaymentStatus.Paid,
                    ReceiptUrl = "https://example.com/receipts/seed-001"
                },
                new BillingRecord
                {
                    MemberId = membersByEmail["blake.smith@example.com"].UserId,
                    Amount = 29.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-29),
                    PaymentToken = "seed-payment-token-002",
                    PaymentStatus = BillingPaymentStatus.Paid,
                    ReceiptUrl = "https://example.com/receipts/seed-002"
                },
                new BillingRecord
                {
                    MemberId = membersByEmail["cameron.lee@example.com"].UserId,
                    Amount = 19.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-28),
                    PaymentToken = "seed-payment-token-003",
                    PaymentStatus = BillingPaymentStatus.Pending,
                    ReceiptUrl = "https://example.com/receipts/seed-003"
                },
                new BillingRecord
                {
                    MemberId = membersByEmail["dakota.miller@example.com"].UserId,
                    Amount = 49.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-27),
                    PaymentToken = "seed-payment-token-004",
                    PaymentStatus = BillingPaymentStatus.Failed,
                    ReceiptUrl = "https://example.com/receipts/seed-004"
                },
                new BillingRecord
                {
                    MemberId = membersByEmail["emerson.davis@example.com"].UserId,
                    Amount = 69.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-26),
                    PaymentToken = "seed-payment-token-005",
                    PaymentStatus = BillingPaymentStatus.Paid,
                    ReceiptUrl = "https://example.com/receipts/seed-005"
                },
                new BillingRecord
                {
                    MemberId = membersByEmail["finley.wilson@example.com"].UserId,
                    Amount = 29.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-25),
                    PaymentToken = "seed-payment-token-006",
                    PaymentStatus = BillingPaymentStatus.Refunded,
                    ReceiptUrl = "https://example.com/receipts/seed-006"
                },
                new BillingRecord
                {
                    MemberId = membersByEmail["gray.thompson@example.com"].UserId,
                    Amount = 19.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-24),
                    PaymentToken = "seed-payment-token-007",
                    PaymentStatus = BillingPaymentStatus.Paid,
                    ReceiptUrl = "https://example.com/receipts/seed-007"
                },
                new BillingRecord
                {
                    MemberId = membersByEmail["harper.moore@example.com"].UserId,
                    Amount = 49.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-23),
                    PaymentToken = "seed-payment-token-008",
                    PaymentStatus = BillingPaymentStatus.Paid,
                    ReceiptUrl = "https://example.com/receipts/seed-008"
                },
                new BillingRecord
                {
                    MemberId = membersByEmail["indigo.martin@example.com"].UserId,
                    Amount = 29.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-22),
                    PaymentToken = "seed-payment-token-009",
                    PaymentStatus = BillingPaymentStatus.Paid,
                    ReceiptUrl = "https://example.com/receipts/seed-009"
                },
                new BillingRecord
                {
                    MemberId = membersByEmail["jules.anderson@example.com"].UserId,
                    Amount = 69.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-21),
                    PaymentToken = "seed-payment-token-010",
                    PaymentStatus = BillingPaymentStatus.Pending,
                    ReceiptUrl = "https://example.com/receipts/seed-010"
                },
                new BillingRecord
                {
                    MemberId = membersByEmail["kai.thomas@example.com"].UserId,
                    Amount = 49.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-20),
                    PaymentToken = "seed-payment-token-011",
                    PaymentStatus = BillingPaymentStatus.Paid,
                    ReceiptUrl = "https://example.com/receipts/seed-011"
                },
                new BillingRecord
                {
                    MemberId = membersByEmail["logan.jackson@example.com"].UserId,
                    Amount = 19.99m,
                    Currency = "USD",
                    Timestamp = now.AddDays(-19),
                    PaymentToken = "seed-payment-token-012",
                    PaymentStatus = BillingPaymentStatus.Paid,
                    ReceiptUrl = "https://example.com/receipts/seed-012"
                });

            context.AttendanceLogs.AddRange(
                new AttendanceLog
                {
                    ParticipantId = membersByEmail["avery.johnson@example.com"].UserId,
                    SessionId = 1,
                    CheckInTimestamp = now.AddDays(-7),
                    EntryMethod = "Access Card",
                    Status = AttendanceStatus.Present
                },
                new AttendanceLog
                {
                    ParticipantId = membersByEmail["dakota.miller@example.com"].UserId,
                    SessionId = 2,
                    CheckInTimestamp = now.AddDays(-6).AddMinutes(10),
                    EntryMethod = "Front Desk",
                    Status = AttendanceStatus.Absent
                },
                new AttendanceLog
                {
                    ParticipantId = membersByEmail["emerson.davis@example.com"].UserId,
                    SessionId = 3,
                    CheckInTimestamp = now.AddDays(-5),
                    EntryMethod = "Access Card",
                    Status = AttendanceStatus.Present
                },
                new AttendanceLog
                {
                    ParticipantId = membersByEmail["harper.moore@example.com"].UserId,
                    SessionId = 4,
                    CheckInTimestamp = now.AddDays(-4),
                    EntryMethod = "Front Desk",
                    Status = AttendanceStatus.Present
                },
                new AttendanceLog
                {
                    ParticipantId = membersByEmail["indigo.martin@example.com"].UserId,
                    SessionId = 4,
                    CheckInTimestamp = now.AddDays(-4).AddMinutes(15),
                    EntryMethod = "Access Card",
                    Status = AttendanceStatus.NoShow
                },
                new AttendanceLog
                {
                    ParticipantId = membersByEmail["jules.anderson@example.com"].UserId,
                    SessionId = 5,
                    CheckInTimestamp = now.AddDays(-3),
                    EntryMethod = "Access Card",
                    Status = AttendanceStatus.Present
                },
                new AttendanceLog
                {
                    ParticipantId = membersByEmail["morgan.white@example.com"].UserId,
                    SessionId = 6,
                    CheckInTimestamp = now.AddDays(-2),
                    EntryMethod = "Front Desk",
                    Status = AttendanceStatus.Present
                });

            context.MaintenanceTickets.AddRange(
                new MaintenanceTicket
                {
                    EquipmentId = 1,
                    ReportedByStaffId = staffByEmail["noah.patel@example.com"].UserId,
                    Location = "Studio A",
                    IssueDescription = "Stationary bike requires routine maintenance.",
                    AssignedTechnicianId = staffByEmail["parker.nguyen@example.com"].UserId,
                    Priority = MaintenancePriority.Normal,
                    Status = MaintenanceTicketStatus.Open,
                    DateReported = now.AddDays(-2)
                },
                new MaintenanceTicket
                {
                    EquipmentId = 2,
                    ReportedByStaffId = staffByEmail["jamie.rivera@example.com"].UserId,
                    Location = "Training Floor",
                    IssueDescription = "Treadmill console display is intermittently unresponsive.",
                    AssignedTechnicianId = staffByEmail["parker.nguyen@example.com"].UserId,
                    Priority = MaintenancePriority.High,
                    Status = MaintenanceTicketStatus.InProgress,
                    DateReported = now.AddDays(-5)
                },
                new MaintenanceTicket
                {
                    EquipmentId = 3,
                    ReportedByStaffId = staffByEmail["quinn.brooks@example.com"].UserId,
                    Location = "Reception",
                    IssueDescription = "Water fountain filter is due for replacement.",
                    AssignedTechnicianId = staffByEmail["parker.nguyen@example.com"].UserId,
                    Priority = MaintenancePriority.Low,
                    Status = MaintenanceTicketStatus.Resolved,
                    DateReported = now.AddDays(-10)
                },
                new MaintenanceTicket
                {
                    EquipmentId = 4,
                    ReportedByStaffId = staffByEmail["noah.patel@example.com"].UserId,
                    Location = "Studio B",
                    IssueDescription = "One wall-mounted speaker is producing distorted audio.",
                    AssignedTechnicianId = staffByEmail["parker.nguyen@example.com"].UserId,
                    Priority = MaintenancePriority.Urgent,
                    Status = MaintenanceTicketStatus.Open,
                    DateReported = now.AddDays(-1)
                });

            context.PolicyConsents.AddRange(
                new PolicyConsent
                {
                    MemberId = membersByEmail["avery.johnson@example.com"].UserId,
                    DocumentType = "Facility Waiver",
                    Version = "1.0",
                    SignedTimestamp = now.AddDays(-30),
                    DigitalSignatureToken = "seed-signature-001"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["blake.smith@example.com"].UserId,
                    DocumentType = "Facility Waiver",
                    Version = "1.0",
                    SignedTimestamp = now.AddDays(-29),
                    DigitalSignatureToken = "seed-signature-002"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["cameron.lee@example.com"].UserId,
                    DocumentType = "Youth Participation Consent",
                    Version = "2.1",
                    SignedTimestamp = now.AddDays(-28),
                    DigitalSignatureToken = "seed-signature-003"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["dakota.miller@example.com"].UserId,
                    DocumentType = "Facility Waiver",
                    Version = "1.0",
                    SignedTimestamp = now.AddDays(-27),
                    DigitalSignatureToken = "seed-signature-004"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["emerson.davis@example.com"].UserId,
                    DocumentType = "Facility Waiver",
                    Version = "1.0",
                    SignedTimestamp = now.AddDays(-26),
                    DigitalSignatureToken = "seed-signature-005"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["finley.wilson@example.com"].UserId,
                    DocumentType = "Youth Participation Consent",
                    Version = "2.1",
                    SignedTimestamp = now.AddDays(-25),
                    DigitalSignatureToken = "seed-signature-006"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["gray.thompson@example.com"].UserId,
                    DocumentType = "Facility Waiver",
                    Version = "1.0",
                    SignedTimestamp = now.AddDays(-24),
                    DigitalSignatureToken = "seed-signature-007"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["harper.moore@example.com"].UserId,
                    DocumentType = "Facility Waiver",
                    Version = "1.0",
                    SignedTimestamp = now.AddDays(-23),
                    DigitalSignatureToken = "seed-signature-008"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["indigo.martin@example.com"].UserId,
                    DocumentType = "Facility Waiver",
                    Version = "1.0",
                    SignedTimestamp = now.AddDays(-22),
                    DigitalSignatureToken = "seed-signature-009"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["jules.anderson@example.com"].UserId,
                    DocumentType = "Personal Training Agreement",
                    Version = "1.2",
                    SignedTimestamp = now.AddDays(-21),
                    DigitalSignatureToken = "seed-signature-010"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["kai.thomas@example.com"].UserId,
                    DocumentType = "Facility Waiver",
                    Version = "1.0",
                    SignedTimestamp = now.AddDays(-20),
                    DigitalSignatureToken = "seed-signature-011"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["logan.jackson@example.com"].UserId,
                    DocumentType = "Facility Waiver",
                    Version = "1.0",
                    SignedTimestamp = now.AddDays(-19),
                    DigitalSignatureToken = "seed-signature-012"
                },
                new PolicyConsent
                {
                    MemberId = membersByEmail["morgan.white@example.com"].UserId,
                    DocumentType = "Facility Waiver",
                    Version = "1.0",
                    SignedTimestamp = now.AddDays(-18),
                    DigitalSignatureToken = "seed-signature-013"
                });

            SetSeedPasswords(context);
            context.SaveChanges();
            transaction.Commit();

            EnsureReferenceData(context);
        }

        // The facility manager runs day-to-day operations without the administrator's account, settings and audit-log access.
        private static void EnsureManager(WellnessCenterContext context)
        {
            if (context.Staff.Any(s => s.Email == "manager@example.com"))
            {
                return;
            }

            var manager = new Staff
            {
                Name = "Morgan Ellis",
                Email = "manager@example.com",
                Phone = "701-555-0207",
                AccessCardId = "SEED-MGR-001",
                CreatedAt = DateTime.UtcNow,
                UserType = "Staff",
                Certification = "Recreation Facility Management",
                Role = RoleCatalog.Manager,
                Status = StaffStatus.Active
            };
            manager.PasswordHash = new PasswordHasher<User>().HashPassword(manager, SeedPassword);
            context.Staff.Add(manager);
            context.SaveChanges();
        }

        // More people in every staff role (at least three of each, including youth instructors, and extra managers), so rosters, shifts,
        // trainer lists and class instructors have more than one person to show. Only people who don't exist yet are added, and only
        // those new people get shifts and classes, so anything changed or removed in the app is left alone.
        private static void EnsureStaffRoster(WellnessCenterContext context)
        {
            var roster = new (string Name, string Email, string Role, string Certification, string Zone, int StartHour)[]
            {
                ("Sam Okafor", "sam.okafor@example.com", "Front Desk Associate", "First Aid and CPR", "Front Desk", 8),
                ("Drew Hartley", "drew.hartley@example.com", "Front Desk Associate", "First Aid Certified", "Front Desk", 12),
                ("Taylor Brandt", "taylor.brandt@example.com", "Personal Trainer", "Certified Personal Trainer", "Training Floor", 8),
                ("Jordan Keller", "jordan.keller@example.com", "Personal Trainer", "Certified Personal Trainer and Nutrition Coach", "Training Floor", 10),
                ("Alex Moreno", "alex.moreno@example.com", "Strength Trainer", "Strength and Conditioning Specialist", "Training Floor", 6),
                ("Sky Lindqvist", "sky.lindqvist@example.com", "Strength Trainer", "Certified Strength Coach", "Training Floor", 9),
                ("Reese Alvarez", "reese.alvarez@example.com", "Fitness Instructor", "Group Fitness Instructor, CPR/AED", "Studio A", 9),
                ("Peyton Gallagher", "peyton.gallagher@example.com", "Fitness Instructor", "Group Fitness Certification, CPR/AED", "Studio B", 16),
                ("Robin Castillo", "robin.castillo@example.com", "Youth Instructor", "Youth Fitness Specialist, CPR/AED", "Studio B", 13),
                ("Sasha Whitman", "sasha.whitman@example.com", "Youth Instructor", "Youth Coaching Certification, CPR/AED", "Gym", 14),
                ("Devon Park", "devon.park@example.com", "Youth Instructor", "Youth Aquatics Instructor, CPR/AED", "Pool", 13),
                ("Marcus Doyle", "marcus.doyle@example.com", "Maintenance Technician", "Facility Maintenance Certification", "Facility Operations", 7),
                ("Ellis Novak", "ellis.novak@example.com", "Maintenance Technician", "Certified Maintenance Technician", "Pool", 12),
                ("Harlow Bennett", "harlow.bennett@example.com", RoleCatalog.Manager, "Recreation Facility Management", "Facility Operations", 8),
                ("Sidney Frost", "sidney.frost@example.com", RoleCatalog.Manager, "Fitness Program Management", "Facility Operations", 12)
            };

            var hasher = new PasswordHasher<User>();
            var created = new List<(Staff Person, string Zone, int StartHour)>();
            for (var i = 0; i < roster.Length; i++)
            {
                var entry = roster[i];
                if (context.Staff.Any(s => s.Email == entry.Email))
                {
                    continue;
                }

                var person = new Staff
                {
                    Name = entry.Name,
                    Email = entry.Email,
                    Phone = $"701-555-{300 + i:D4}",
                    AccessCardId = $"SEED-STAFF-{10 + i:D3}",
                    CreatedAt = DateTime.UtcNow,
                    UserType = "Staff",
                    Certification = entry.Certification,
                    Role = entry.Role,
                    Status = StaffStatus.Active
                };
                person.PasswordHash = hasher.HashPassword(person, SeedPassword);
                context.Staff.Add(person);
                created.Add((person, entry.Zone, entry.StartHour));
            }

            if (created.Count == 0)
            {
                return;
            }

            context.SaveChanges();

            var today = DateTime.Today;
            for (var i = 0; i < created.Count; i++)
            {
                var (person, zone, startHour) = created[i];
                foreach (var day in new[] { 2 + i % 2, 4 + i % 2 })
                {
                    var shiftStart = today.AddDays(day).AddHours(startHour);
                    context.StaffSchedules.Add(new StaffSchedule
                    {
                        StaffId = person.UserId, AssignedRole = person.Role, LocationZone = zone,
                        ShiftStart = shiftStart, ShiftEnd = shiftStart.AddHours(7)
                    });
                }
            }

            // Each new group-fitness and youth instructor leads an upcoming class that matches their qualifications.
            var classes = new (string Email, string Program, string Room, int Day, int Hour, int Capacity)[]
            {
                ("reese.alvarez@example.com", "Yoga", "Studio A", 3, 18, 14),
                ("peyton.gallagher@example.com", "Pilates", "Studio B", 5, 17, 12),
                ("robin.castillo@example.com", "Junior Yoga", "Studio B", 4, 16, 12),
                ("sasha.whitman@example.com", "Teen Fitness Basics", "Training Floor", 5, 16, 10),
                ("devon.park@example.com", "Kids Swim Lessons", "Pool", 6, 16, 8)
            };
            foreach (var lesson in classes)
            {
                var instructor = created.Select(c => c.Person).FirstOrDefault(p => p.Email == lesson.Email);
                var serviceId = context.ServiceCatalogs.Where(s => s.ServiceName == lesson.Program).Select(s => (int?)s.ServiceId).FirstOrDefault();
                if (instructor is null || serviceId is not int service)
                {
                    continue;
                }

                var sessionStart = today.AddDays(lesson.Day).AddHours(lesson.Hour);
                context.ProgramSessions.Add(new ProgramSession
                {
                    ServiceId = service, InstructorId = instructor.UserId, RoomLocation = lesson.Room,
                    StartTime = sessionStart, EndTime = sessionStart.AddHours(1), MaxCapacity = lesson.Capacity, ReservedCount = 0
                });
            }

            context.SaveChanges();
        }

        // Idempotent top-up that runs on every startup, so databases seeded earlier get the newer data too.
        private static void EnsureReferenceData(WellnessCenterContext context)
        {
            EnsureManager(context);
            EnsureDatesOfBirth(context);
            EnsureYouthPrograms(context);
            EnsureYouthConsentsAndRegistrations(context);
            EnsureStaffRoster(context);
            EnsureTrainers(context);
            EnsureAttendanceHistory(context);
            EnsureBilling(context);
            EnsureMembershipLifecycle(context);
            EnsureNotifications(context);
            EnsureMaintenance(context);
            EnsurePolicies(context);
            EnsureFacilitySettings(context);
            EnsureCheckInData(context);
            EnsureScheduling(context);
        }

        // Instructor qualifications for the programs, shift requirements for each role, a few certifications (one expired) and a
        // week of shifts that includes a person on leave and an overlap, so the schedule pages have something to flag.
        // Each part only fills what is missing, so edits made in the app are never overwritten.
        private static void EnsureScheduling(WellnessCenterContext context)
        {
            var qualifications = new Dictionary<string, string>
            {
                ["Yoga"] = "Group Fitness",
                ["Spin Class"] = "Group Fitness",
                ["Strength Training"] = "Personal Trainer",
                ["Pilates"] = "Group Fitness",
                ["Water Aerobics"] = "Group Fitness, CPR",
                ["Personal Training"] = "Personal Trainer",
                ["Kids Swim Lessons"] = "CPR",
                ["Junior Yoga"] = "CPR",
                ["Teen Fitness Basics"] = "CPR",
                ["Youth Basketball Skills"] = "CPR"
            };
            foreach (var program in context.ServiceCatalogs.Where(s => s.ProviderQualifications == null || s.ProviderQualifications == "").ToList())
            {
                if (qualifications.TryGetValue(program.ServiceName, out var required))
                {
                    program.ProviderQualifications = required;
                }
            }

            if (!context.RoleRequirements.Any())
            {
                context.RoleRequirements.AddRange(
                    new RoleRequirement { Role = "Personal Trainer", Certification = "Personal Trainer" },
                    new RoleRequirement { Role = "Strength Trainer", Certification = "Strength" },
                    new RoleRequirement { Role = "Fitness Instructor", Certification = "Group Fitness" },
                    new RoleRequirement { Role = "Fitness Instructor", Certification = "CPR" },
                    new RoleRequirement { Role = "Youth Instructor", Certification = "CPR" },
                    new RoleRequirement { Role = "Front Desk Associate", Certification = "First Aid" },
                    new RoleRequirement { Role = "Maintenance Technician", Certification = "Maintenance" });
            }

            var staff = context.Staff.ToDictionary(s => s.Email);
            var today = DateTime.Today;

            if (!context.StaffCertifications.Any())
            {
                if (staff.TryGetValue("jamie.rivera@example.com", out var jamie))
                {
                    context.StaffCertifications.Add(new StaffCertification { StaffId = jamie.UserId, Name = "CPR/AED", IssuedOn = today.AddMonths(-3), ExpiresOn = today.AddMonths(21) });
                }

                if (staff.TryGetValue("noah.patel@example.com", out var noah))
                {
                    // Lapsed, so Noah's shifts and his Water Aerobics class show a qualification warning.
                    context.StaffCertifications.Add(new StaffCertification { StaffId = noah.UserId, Name = "CPR/AED", IssuedOn = today.AddYears(-2).AddDays(-20), ExpiresOn = today.AddDays(-20) });
                }

                if (staff.TryGetValue("riley.chen@example.com", out var riley))
                {
                    context.StaffCertifications.Add(new StaffCertification { StaffId = riley.UserId, Name = "CPR/AED", IssuedOn = today.AddMonths(-1), ExpiresOn = today.AddMonths(23) });
                }
            }

            context.SaveChanges();

            // Shifts are only added while there are no dated shifts at all, so removing them later sticks.
            var hasDatedShifts = context.StaffSchedules.Any(s => s.ShiftEnd > s.ShiftStart);
            if (hasDatedShifts)
            {
                return;
            }

            foreach (var legacy in context.StaffSchedules.ToList())
            {
                var start = today.AddDays(1).AddHours(legacy.AssignedRole == "Maintenance Technician" ? 7 : 8);
                legacy.ShiftStart = start;
                legacy.ShiftEnd = start.AddHours(8);
            }

            void AddShift(string email, string role, string zone, int day, int startHour, int hours, string? notes = null)
            {
                if (!staff.TryGetValue(email, out var person))
                {
                    return;
                }

                var start = today.AddDays(day).AddHours(startHour);
                context.StaffSchedules.Add(new StaffSchedule
                {
                    StaffId = person.UserId, AssignedRole = role, LocationZone = zone,
                    ShiftStart = start, ShiftEnd = start.AddHours(hours), Notes = notes
                });
            }

            foreach (var day in new[] { 2, 3 })
            {
                AddShift("jamie.rivera@example.com", "Personal Trainer", "Training Floor", day, 9, 8);
                AddShift("noah.patel@example.com", "Fitness Instructor", "Studio A", day, 8, 8);
            }

            AddShift("riley.chen@example.com", "Strength Trainer", "Training Floor", 1, 7, 8);
            AddShift("riley.chen@example.com", "Strength Trainer", "Training Floor", 2, 7, 8);
            AddShift("parker.nguyen@example.com", "Maintenance Technician", "Facility Operations", 2, 9, 4);
            AddShift("parker.nguyen@example.com", "Maintenance Technician", "Pool", 2, 12, 4, "Seeded overlap to show conflict detection.");

            context.SaveChanges();
        }

        // Key fobs for the seeded members, a few guest passes (paid, unpaid after a declined card, expired) and some entry history,
        // so the entrance reader, front desk and guest pass pages have something to show. Each part runs only once.
        private static void EnsureCheckInData(WellnessCenterContext context)
        {
            foreach (var member in context.Members.Where(m => m.AccessCardId != null && m.AccessCardId.StartsWith("SEED-MEMBER-") && m.KeyFobId == null))
            {
                member.KeyFobId = member.AccessCardId!.Replace("SEED-MEMBER-", "SEED-FOB-");
            }

            context.SaveChanges();

            var members = context.Members.AsNoTracking().ToDictionary(m => m.Email, m => m);
            if (!members.ContainsKey("avery.johnson@example.com") || !members.ContainsKey("gray.thompson@example.com") || !members.ContainsKey("logan.jackson@example.com"))
            {
                return;
            }

            if (!context.GuestDayPasses.Any(p => p.MemberId != null))
            {
                const decimal price = 10.00m;
                var today = DateTime.Today;
                var passes = new[]
                {
                    // Paid and ready to use today, registered by an active member.
                    NewSeedPass("Taylor Reed", "taylor.reed@example.com", "GP-TAYL-2345", today, GuestDayPassStatus.Active, BillingPaymentStatus.Paid,
                        members["avery.johnson@example.com"].UserId, price, new DateTime(1992, 4, 12)),
                    // Registered by a member whose own membership is inactive: a pass doesn't need a membership. The card was declined.
                    NewSeedPass("Riley Quinn", "riley.quinn@example.com", "GP-RILY-6789", today, GuestDayPassStatus.Pending, BillingPaymentStatus.Failed,
                        members["gray.thompson@example.com"].UserId, price, new DateTime(1988, 9, 30)),
                    // A visit that already happened.
                    NewSeedPass("Casey Ford", "casey.ford@example.com", "GP-CASY-4567", today.AddDays(-1), GuestDayPassStatus.Expired, BillingPaymentStatus.Paid,
                        members["logan.jackson@example.com"].UserId, price, new DateTime(1995, 1, 21))
                };
                context.GuestDayPasses.AddRange(passes);
                context.SaveChanges();

                foreach (var pass in passes)
                {
                    var paid = pass.PaymentStatus == BillingPaymentStatus.Paid;
                    var record = new BillingRecord
                    {
                        MemberId = pass.MemberId!.Value,
                        Amount = price,
                        Currency = "USD",
                        Timestamp = DateTime.UtcNow.AddHours(paid ? -26 : -2),
                        PaymentToken = paid ? $"seed-guest-{pass.GuestDayPassId}" : "seed-declined",
                        PaymentStatus = pass.PaymentStatus,
                        ChargeType = BillingChargeType.GuestPass,
                        Description = $"Guest day pass for {pass.GuestName} on {pass.VisitDate:MMM d, yyyy}",
                        GuestDayPassId = pass.GuestDayPassId,
                        CardBrand = "Visa",
                        CardLast4 = paid ? "4242" : "0002",
                        FailureReason = paid ? null : "The card was declined."
                    };
                    context.BillingRecords.Add(record);
                    context.SaveChanges();
                    if (paid)
                    {
                        record.ReceiptUrl = $"/receipts/{record.TransactionId}";
                    }
                }

                context.SaveChanges();
            }

            if (!context.FacilityCheckIns.Any())
            {
                var seeded = context.Members.AsNoTracking()
                    .Where(m => m.MembershipStatus == MemberMembershipStatus.Active && m.AccessCardId != null)
                    .OrderBy(m => m.UserId)
                    .ToList();
                var credentials = new[] { CredentialType.Card, CredentialType.KeyFob, CredentialType.DigitalId };
                var entries = new List<FacilityCheckIn>();
                for (var daysAgo = 1; daysAgo <= 7; daysAgo++)
                {
                    for (var i = 0; i < seeded.Count; i++)
                    {
                        if ((i + daysAgo) % 3 == 0)
                        {
                            continue;
                        }

                        var member = seeded[i];
                        var type = credentials[(i + daysAgo) % credentials.Length];
                        entries.Add(new FacilityCheckIn
                        {
                            Timestamp = DateTime.Today.AddDays(-daysAgo).AddHours(6 + (i * 7 + daysAgo * 3) % 14).AddMinutes((i * 13) % 60).ToUniversalTime(),
                            Credential = type,
                            Granted = true,
                            UserId = member.UserId,
                            CredentialHint = type == CredentialType.DigitalId ? "****" : CheckInService.Mask(type == CredentialType.Card ? member.AccessCardId! : member.KeyFobId ?? member.AccessCardId!),
                            Station = CheckInService.MainEntrance
                        });
                    }
                }

                var now = DateTime.UtcNow;
                if (members.TryGetValue("avery.johnson@example.com", out var avery))
                {
                    entries.Add(new FacilityCheckIn { Timestamp = now.AddMinutes(-95), Credential = CredentialType.Card, Granted = true, UserId = avery.UserId, CredentialHint = CheckInService.Mask(avery.AccessCardId!), Station = CheckInService.MainEntrance });
                }

                if (members.TryGetValue("kai.thomas@example.com", out var kai))
                {
                    entries.Add(new FacilityCheckIn { Timestamp = now.AddMinutes(-70), Credential = CredentialType.Card, Granted = false, UserId = kai.UserId, CredentialHint = CheckInService.Mask(kai.AccessCardId!), DenialReason = "Membership is on hold. Waiver needed: Facility Waiver (expired).", Station = CheckInService.MainEntrance });
                }

                if (members.TryGetValue("gray.thompson@example.com", out var gray))
                {
                    entries.Add(new FacilityCheckIn { Timestamp = now.AddMinutes(-45), Credential = CredentialType.KeyFob, Granted = false, UserId = gray.UserId, CredentialHint = CheckInService.Mask(gray.KeyFobId ?? "SEED-FOB-007"), DenialReason = "Membership is not active.", Station = CheckInService.MainEntrance });
                }

                entries.Add(new FacilityCheckIn { Timestamp = now.AddMinutes(-30), Credential = CredentialType.Card, Granted = false, CredentialHint = "****0000", DenialReason = "Credential not recognized.", Station = CheckInService.MainEntrance });

                var casey = context.GuestDayPasses.AsNoTracking().FirstOrDefault(p => p.PassCode == "GP-CASY-4567");
                if (casey is not null)
                {
                    entries.Add(new FacilityCheckIn { Timestamp = DateTime.Today.AddDays(-1).AddHours(10).ToUniversalTime(), Credential = CredentialType.GuestPass, Granted = true, GuestDayPassId = casey.GuestDayPassId, CredentialHint = CheckInService.Mask(casey.PassCode), Station = CheckInService.MainEntrance });
                }

                context.FacilityCheckIns.AddRange(entries);
                context.SaveChanges();
            }
        }

        private static GuestDayPass NewSeedPass(
            string name, string email, string code, DateTime visit, GuestDayPassStatus status, BillingPaymentStatus payment, int sponsorId, decimal price, DateTime dob) =>
            new()
            {
                GuestName = name,
                Email = email,
                PassCode = code,
                VisitDate = visit,
                DateOfBirth = dob,
                MemberId = sponsorId,
                Amount = price,
                PassStatus = status,
                PaymentStatus = payment,
                WaiverSigned = true,
                WaiverDocumentType = GuestPassService.WaiverType,
                WaiverVersion = GuestPassService.WaiverVersion,
                WaiverSignedTimestamp = DateTime.UtcNow.AddHours(-26),
                DigitalSignatureToken = $"Typed-name acknowledgment: {name}",
                CreatedAt = DateTime.UtcNow.AddHours(-26)
            };

        // Opening hours, closures and amenities so the facility-settings pages and the door reader have something to show.
        // Each part is guarded so an administrator's later changes are never overwritten.
        private static void EnsureFacilitySettings(WellnessCenterContext context)
        {
            if (!context.OperatingHours.Any(h => h.AmenityId == null))
            {
                foreach (var day in Enum.GetValues<DayOfWeek>())
                {
                    var weekend = day is DayOfWeek.Saturday or DayOfWeek.Sunday;
                    context.OperatingHours.Add(new OperatingHours
                    {
                        Day = day,
                        OpensAt = weekend ? TimeSpan.FromHours(8) : FacilityService.DefaultOpens,
                        ClosesAt = weekend ? TimeSpan.FromHours(20) : FacilityService.DefaultCloses
                    });
                }
            }

            if (!context.Amenities.Any())
            {
                context.Amenities.AddRange(
                    new Amenity { Name = "Fitness Floor", Description = "Cardio machines, free weights and strength equipment.", MinAge = 14 },
                    new Amenity { Name = "Group Fitness Studio", Description = "Classes and open studio time.", RequiresWaiver = true },
                    new Amenity { Name = "Basketball Court", Description = "Full indoor court.", MinAge = 0 },
                    new Amenity { Name = "Swimming Pool", Description = "Lap lanes and open swim.", UsesFacilityHours = false, GuestsAllowed = true, Capacity = 40 },
                    new Amenity { Name = "Sauna and Steam Room", Description = "Adults on Standard or Premium plans.", MinAge = 18, MinTier = 2, GuestsAllowed = false, Capacity = 12 });
                context.SaveChanges();

                var pool = context.Amenities.First(a => a.Name == "Swimming Pool");
                foreach (var day in Enum.GetValues<DayOfWeek>())
                {
                    var weekend = day is DayOfWeek.Saturday or DayOfWeek.Sunday;
                    context.OperatingHours.Add(new OperatingHours
                    {
                        AmenityId = pool.AmenityId,
                        Day = day,
                        OpensAt = TimeSpan.FromHours(weekend ? 9 : 6),
                        ClosesAt = TimeSpan.FromHours(weekend ? 18 : 20)
                    });
                }
            }

            if (!context.FacilityClosures.Any())
            {
                context.FacilityClosures.AddRange(
                    new FacilityClosure { Date = new DateTime(2026, 12, 25), Reason = "Christmas Day", CreatedByName = "System" },
                    new FacilityClosure { Date = new DateTime(2027, 1, 1), Reason = "New Year's Day", CreatedByName = "System" });
            }

            context.SaveChanges();
        }

        // The waivers and policies in effect, with signatures for the sample accounts so the rest of the app keeps working.
        // Two accounts are left out on purpose so the blocking can be seen: Jules has no facility waiver and Kai's has expired.
        // Guarded so it only ever runs once.
        private static void EnsurePolicies(WellnessCenterContext context)
        {
            if (context.PolicyDocuments.Any())
            {
                return;
            }

            var now = DateTime.UtcNow;
            var admin = context.Staff.Where(s => s.Role == "Administrator").OrderBy(s => s.UserId).FirstOrDefault();
            var publishedAt = now.AddMonths(-14);

            PolicyDocument Make(string type, string version, PolicyKind kind, PolicyAudience audience, string summary, string body, bool required, int? months) => new()
            {
                DocumentType = type,
                Version = version,
                Kind = kind,
                Audience = audience,
                Summary = summary,
                Body = body,
                RequiredForParticipation = required,
                ValidMonths = months,
                ValidSignaturesFrom = publishedAt,
                Status = PolicyDocumentStatus.Active,
                CreatedAt = publishedAt,
                CreatedById = admin?.UserId ?? 0,
                CreatedByName = admin?.Name ?? "System",
                PublishedAt = publishedAt,
                PublishedById = admin?.UserId,
                PublishedByName = admin?.Name ?? "System"
            };

            var documents = new[]
            {
                Make("Terms of Service", "1.0", PolicyKind.Policy, PolicyAudience.Adults, "The terms you agree to when you create an account.", SeedPolicyTexts.TermsOfService, false, null),
                Make("Facility Waiver", "1.0", PolicyKind.Waiver, PolicyAudience.Adults, "Assumption of risk and release for using the Wellness Center.", SeedPolicyTexts.FacilityWaiver, true, 12),
                Make("Youth Participation Consent", "2.1", PolicyKind.Waiver, PolicyAudience.Dependents, "A guardian's consent for a child to take part in youth programs.", SeedPolicyTexts.YouthConsent, true, 12),
                Make("Personal Training Agreement", "1.2", PolicyKind.Waiver, PolicyAudience.Adults, "How personal training sessions, cancellations and advice work.", SeedPolicyTexts.PersonalTrainingAgreement, false, 12),
                Make("Facility Code of Conduct", "1.0", PolicyKind.Policy, PolicyAudience.Everyone, "What we expect from everyone who uses the facility.", SeedPolicyTexts.CodeOfConduct, false, null),
                Make("Cancellation & Refund Policy", "1.0", PolicyKind.Policy, PolicyAudience.Everyone, "Cancelling reservations, appointments and memberships, and how refunds work.", SeedPolicyTexts.CancellationPolicy, false, null)
            };
            context.PolicyDocuments.AddRange(documents);
            context.SaveChanges();

            const string noWaiverEmail = "jules.anderson@example.com";
            const string expiredWaiverEmail = "kai.thomas@example.com";

            var members = context.Members.ToList();
            var memberById = members.ToDictionary(m => m.UserId);
            var dependentIds = AttendanceService.GetDependentIdsAsync(context, members).GetAwaiter().GetResult();
            var guardianByHousehold = context.Households.ToDictionary(h => h.HouseholdId, h => h.PrimaryGuardianId);

            int SignerFor(Member m) =>
                dependentIds.Contains(m.UserId) && m.LinkedHouseholdId is int id && guardianByHousehold.TryGetValue(id, out var guardianId)
                    ? guardianId
                    : m.UserId;

            // Signatures that were seeded before documents were managed now point at the version they signed.
            var kai = members.FirstOrDefault(m => m.Email == expiredWaiverEmail);
            var consents = context.PolicyConsents.ToList();
            foreach (var consent in consents)
            {
                if (kai is not null && consent.MemberId == kai.UserId && consent.DocumentType == PolicyService.FacilityWaiver)
                {
                    consent.SignedTimestamp = now.AddMonths(-13);
                }

                var document = documents.FirstOrDefault(d => d.DocumentType == consent.DocumentType && d.Version == consent.Version);
                if (document is null || consent.PolicyDocumentId is not null)
                {
                    continue;
                }

                consent.PolicyDocumentId = document.DocumentId;
                if (memberById.TryGetValue(consent.MemberId, out var owner))
                {
                    consent.SignedByUserId = SignerFor(owner);
                }

                if (document.ValidMonths is int months && consent.SignedTimestamp is DateTime signed)
                {
                    consent.ExpiresAt = signed.AddMonths(months);
                }
            }

            // Everyone else gets a current signature on each required document that applies to them.
            var required = documents.Where(d => d.RequiredForParticipation).ToList();
            foreach (var member in members.Where(m => m.Email != noWaiverEmail))
            {
                var isDependent = dependentIds.Contains(member.UserId);
                foreach (var document in required.Where(d => PolicyService.Applies(d.Audience, isDependent)))
                {
                    if (consents.Any(c => c.MemberId == member.UserId && c.DocumentType == document.DocumentType && c.SignedTimestamp != null))
                    {
                        continue;
                    }

                    var signerId = SignerFor(member);
                    var signerName = memberById.TryGetValue(signerId, out var signer) ? signer.Name : member.Name;
                    var signedAt = now.AddDays(-(10 + member.UserId % 20));
                    context.PolicyConsents.Add(new PolicyConsent
                    {
                        MemberId = member.UserId,
                        DocumentType = document.DocumentType,
                        Version = document.Version,
                        PolicyDocumentId = document.DocumentId,
                        SignedByUserId = signerId,
                        SignatureName = signerName,
                        SignedTimestamp = signedAt,
                        ExpiresAt = document.ValidMonths is int months ? signedAt.AddMonths(months) : null,
                        DigitalSignatureToken = PolicyService.ComputeToken(document, member.UserId, signerId, signerName, signedAt)
                    });
                }
            }

            context.SaveChanges();
        }

        // Equipment for the maintenance tickets (the seeded tickets already point at ids 1 to 4, so those come first), plus a
        // history for tickets that predate the history log. Guarded so it only ever runs once.
        private static void EnsureMaintenance(WellnessCenterContext context)
        {
            if (!context.EquipmentItems.Any())
            {
                context.EquipmentItems.AddRange(
                    new Equipment { Name = "Stationary bike", Location = "Studio A", Category = "Cardio" },
                    new Equipment { Name = "Treadmill", Location = "Training Floor", Category = "Cardio" },
                    new Equipment { Name = "Water fountain", Location = "Reception", Category = "Facility" },
                    new Equipment { Name = "Wall-mounted speaker", Location = "Studio B", Category = "Audio" },
                    new Equipment { Name = "Pool circulation pump", Location = "Pool", Category = "Pool", ClosesLocationWhenUnavailable = true },
                    new Equipment { Name = "Rowing machine", Location = "Training Floor", Category = "Cardio" },
                    new Equipment { Name = "Basketball hoop", Location = "Gym", Category = "Sports" });
                context.SaveChanges();
            }

            var names = context.Users.AsNoTracking().ToDictionary(u => u.UserId, u => u.Name);
            var logged = context.MaintenanceEvents.Where(e => e.TicketId != null).Select(e => e.TicketId!.Value).Distinct().ToHashSet();
            foreach (var ticket in context.MaintenanceTickets.Where(t => !logged.Contains(t.TicketId)).ToList())
            {
                var reporter = names.GetValueOrDefault(ticket.ReportedByStaffId, "Staff");
                context.MaintenanceEvents.Add(new MaintenanceEvent
                {
                    TicketId = ticket.TicketId,
                    EquipmentId = ticket.EquipmentId,
                    ActorId = ticket.ReportedByStaffId,
                    ActorName = reporter,
                    Type = MaintenanceEventType.Submitted,
                    Summary = $"{reporter} reported: {ticket.IssueDescription}",
                    Timestamp = ticket.DateReported
                });

                if (ticket.AssignedTechnicianId is int technicianId)
                {
                    context.MaintenanceEvents.Add(new MaintenanceEvent
                    {
                        TicketId = ticket.TicketId,
                        EquipmentId = ticket.EquipmentId,
                        ActorName = "System",
                        Type = MaintenanceEventType.Assigned,
                        Summary = $"Assigned to {names.GetValueOrDefault(technicianId, "a technician")}.",
                        Timestamp = ticket.DateReported.AddMinutes(5)
                    });
                }

                if (ticket.Status == MaintenanceTicketStatus.Resolved)
                {
                    ticket.DateResolved ??= ticket.DateReported.AddDays(2);
                    ticket.ResolutionNotes ??= "Filter replaced and the fountain flushed.";
                    context.MaintenanceEvents.Add(new MaintenanceEvent
                    {
                        TicketId = ticket.TicketId,
                        EquipmentId = ticket.EquipmentId,
                        ActorName = "System",
                        Type = MaintenanceEventType.RepairApproved,
                        Summary = "Repair approved and the ticket closed.",
                        Timestamp = ticket.DateResolved.Value
                    });
                }
            }

            context.SaveChanges();
        }

        // One sample facility announcement, sent through the real service so it has delivery records. Reminders and renewal
        // notices for the sample data are created by the notification worker.
        private static void EnsureNotifications(WellnessCenterContext context)
        {
            if (context.Announcements.Any())
            {
                return;
            }

            var admin = context.Staff.Where(s => s.Role == "Administrator").OrderBy(s => s.UserId).FirstOrDefault();
            if (admin is null)
            {
                return;
            }

            Services.NotificationService.CreateAnnouncementAsync(context, admin.UserId, new Services.AnnouncementInput(
                "Welcome to notifications",
                "You'll now get confirmations, reminders and billing updates here, and facility news like this one. You can choose how we reach you on the Notifications page.",
                AnnouncementAudience.AllMembers, true, false, true, true, false, null)).GetAwaiter().GetResult();
        }

        // Development data for holds, cancellations and plan changes: minimum terms on the plans, a contract start date for
        // each member, and sample requests in each state. Guarded by ContractStartDate so it only ever runs once.
        private static void EnsureMembershipLifecycle(WellnessCenterContext context)
        {
            var members = context.Members.Where(m => m.MembershipPlanId != null && m.ContractStartDate == null).ToList();
            if (members.Count == 0)
            {
                return;
            }

            var today = DateTime.Today;
            var now = DateTime.UtcNow;
            var plans = context.MembershipPlans.ToList();
            foreach (var plan in plans)
            {
                plan.MinimumCommitmentMonths = plan.TierLevel switch { 1 => 0, 2 => 3, _ => 6 };
            }

            // Days since each member's current agreement began. The short ones are still inside their minimum term.
            var started = new Dictionary<string, int>
            {
                ["avery.johnson@example.com"] = 200,
                ["blake.smith@example.com"] = 45,
                ["cameron.lee@example.com"] = 40,
                ["dakota.miller@example.com"] = 90,
                ["emerson.davis@example.com"] = 100,
                ["finley.wilson@example.com"] = 300,
                ["gray.thompson@example.com"] = 400,
                ["harper.moore@example.com"] = 60,
                ["indigo.martin@example.com"] = 200,
                ["jules.anderson@example.com"] = 10,
                ["kai.thomas@example.com"] = 120,
                ["logan.jackson@example.com"] = 90,
                ["morgan.white@example.com"] = 50,
                ["asdf@gmail.com"] = 60
            };
            foreach (var member in members)
            {
                member.ContractStartDate = today.AddDays(-started.GetValueOrDefault(member.Email, 120));
            }

            context.SaveChanges();

            if (context.MembershipRequests.Any())
            {
                return;
            }

            var byEmail = context.Members.AsNoTracking().ToDictionary(m => m.Email);
            var byId = plans.ToDictionary(p => p.PlanId);
            var admin = context.Staff.AsNoTracking().FirstOrDefault(s => s.Email == "admin@example.com");

            MembershipRequest Create(string email, MembershipRequestType type, MembershipRequestStatus status, int requestedDaysAgo,
                DateTime effective, string reason)
            {
                var request = new MembershipRequest
                {
                    MemberId = byEmail[email].UserId,
                    Type = type,
                    Status = status,
                    Reason = reason,
                    EffectiveDate = effective,
                    RequestedAt = now.AddDays(-requestedDaysAgo)
                };
                context.MembershipRequests.Add(request);
                return request;
            }

            void Automatic(MembershipRequest request)
            {
                request.DecidedByName = "Automatic (within policy)";
                request.DecidedAt = request.RequestedAt;
            }

            // Kai is already on hold, so give that status a matching request (members can end it from My Membership).
            if (byEmail.ContainsKey("kai.thomas@example.com"))
            {
                var hold = Create("kai.thomas@example.com", MembershipRequestType.Hold, MembershipRequestStatus.InEffect, 12,
                    today.AddDays(-10), "Recovering from an injury.");
                hold.EndDate = today.AddDays(20);
                hold.AppliedAt = now.AddDays(-10);
                hold.ResultNote = "Membership placed on hold.";
                Automatic(hold);
            }

            // A finished hold.
            if (byEmail.ContainsKey("indigo.martin@example.com"))
            {
                var hold = Create("indigo.martin@example.com", MembershipRequestType.Hold, MembershipRequestStatus.Completed, 115,
                    today.AddDays(-100), "Travelling for work.");
                hold.EndDate = today.AddDays(-86);
                hold.AppliedAt = now.AddDays(-100);
                hold.ResultNote = "Hold ended; membership active again.";
                Automatic(hold);
            }

            // Waiting for a manager: a hold longer than 30 days.
            if (byEmail.ContainsKey("finley.wilson@example.com"))
            {
                var hold = Create("finley.wilson@example.com", MembershipRequestType.Hold, MembershipRequestStatus.Pending, 2,
                    today.AddDays(7), "Extended recovery after surgery.");
                hold.EndDate = today.AddDays(67);
                hold.NeededApproval = true;
                hold.ApprovalReasons = "Holds longer than 30 days need a manager's approval.";
            }

            // Waiting for a manager: cancelling inside the minimum term, with an early termination fee.
            if (byEmail.ContainsKey("logan.jackson@example.com") && byId.GetValueOrDefault(byEmail["logan.jackson@example.com"].MembershipPlanId ?? 0) is { } premium)
            {
                var cancel = Create("logan.jackson@example.com", MembershipRequestType.Cancellation, MembershipRequestStatus.Pending, 1,
                    today.AddDays(14), "Moving out of the area.");
                cancel.EarlyTerminationFee = MembershipPolicy.MonthlyEquivalent(premium);
                cancel.NeededApproval = true;
                cancel.ApprovalReasons = $"Cancelling inside the {premium.MinimumCommitmentMonths}-month minimum term; an early termination fee of {cancel.EarlyTerminationFee:C} applies.";
            }

            // A plan change that policy approved and applied on its own.
            if (byEmail.ContainsKey("emerson.davis@example.com"))
            {
                var basic = plans.First(p => p.TierLevel == 1);
                var standard = plans.First(p => p.TierLevel == 2);
                var change = Create("emerson.davis@example.com", MembershipRequestType.PlanChange, MembershipRequestStatus.Completed, 100,
                    today.AddDays(-100), "Want to try the group classes.");
                change.FromPlanId = basic.PlanId;
                change.ToPlanId = standard.PlanId;
                change.MonthlyPriceBefore = MembershipPolicy.MonthlyEquivalent(basic);
                change.MonthlyPriceAfter = MembershipPolicy.MonthlyEquivalent(standard);
                change.AppliedAt = now.AddDays(-100);
                change.ResultNote = "Plan changed.";
                Automatic(change);
            }

            // A request a manager turned down.
            if (byEmail.ContainsKey("harper.moore@example.com"))
            {
                var basic = plans.First(p => p.TierLevel == 1);
                var standard = plans.First(p => p.TierLevel == 2);
                var change = Create("harper.moore@example.com", MembershipRequestType.PlanChange, MembershipRequestStatus.Rejected, 15,
                    today.AddDays(-15), "Trying to save some money.");
                change.FromPlanId = standard.PlanId;
                change.ToPlanId = basic.PlanId;
                change.MonthlyPriceBefore = MembershipPolicy.MonthlyEquivalent(standard);
                change.MonthlyPriceAfter = MembershipPolicy.MonthlyEquivalent(basic);
                change.NeededApproval = true;
                change.ApprovalReasons = $"Moving to a lower plan inside the {standard.MinimumCommitmentMonths}-month minimum term needs a manager's approval.";
                change.DecidedById = admin?.UserId;
                change.DecidedByName = admin?.Name ?? "Manager";
                change.DecidedAt = now.AddDays(-14);
                change.DecisionNote = "Still inside the 3-month term. Please ask again after it ends.";
            }

            context.SaveChanges();
        }

        // Development data for the payment pages: readable descriptions, in-app receipt links and card details on the
        // original sample charges, plus recurring schedules in each state and a few refund/adjustment requests.
        // Each part is guarded so it only ever runs once.
        private static void EnsureBilling(WellnessCenterContext context)
        {
            var now = DateTime.UtcNow;
            var plans = context.MembershipPlans.AsNoTracking().ToDictionary(p => p.PlanId);
            var members = context.Members.AsNoTracking().ToDictionary(m => m.UserId);

            var legacy = context.BillingRecords.Where(b => b.Description == null).ToList();
            foreach (var record in legacy)
            {
                var plan = members.TryGetValue(record.MemberId, out var member) && member.MembershipPlanId is int planId
                    ? plans.GetValueOrDefault(planId)
                    : null;
                record.ChargeType = BillingChargeType.Membership;
                record.Description = plan is null ? "Membership payment" : $"{plan.PlanName} membership ({plan.BillingFrequency})";

                if (record.PaymentStatus is BillingPaymentStatus.Paid or BillingPaymentStatus.Refunded)
                {
                    record.ReceiptUrl = $"/receipts/{record.TransactionId}";
                    record.CardBrand = "Visa";
                    record.CardLast4 = "4242";
                }

                if (record.PaymentStatus == BillingPaymentStatus.Refunded)
                {
                    record.RefundedAmount = record.Amount;
                }

                if (record.PaymentStatus == BillingPaymentStatus.Failed)
                {
                    record.CardBrand = "Visa";
                    record.CardLast4 = "0002";
                    record.FailureReason = "The card was declined by the issuing bank.";
                }
            }

            context.SaveChanges();

            if (!context.BillingSchedules.Any())
            {
                var byEmail = context.Members.AsNoTracking()
                    .Where(m => m.MembershipPlanId != null)
                    .ToDictionary(m => m.Email);
                var today = DateTime.Today;

                void AddSchedule(string email, BillingScheduleStatus status, int dueInDays, string brand, string last4,
                    string outcome, int failures, string? lastResult)
                {
                    if (!byEmail.TryGetValue(email, out var member) || plans.GetValueOrDefault(member.MembershipPlanId!.Value) is not { } plan)
                    {
                        return;
                    }

                    context.BillingSchedules.Add(new BillingSchedule
                    {
                        MemberId = member.UserId,
                        PlanId = plan.PlanId,
                        Frequency = plan.BillingFrequency,
                        Amount = plan.Price,
                        StartDate = today.AddMonths(-3),
                        NextBillingDate = today.AddDays(dueInDays),
                        Status = status,
                        ConsecutiveFailures = failures,
                        LastBilledAt = lastResult is null ? null : now.AddDays(dueInDays - 30),
                        LastResult = lastResult,
                        PaymentToken = $"tok_{brand.ToLowerInvariant()}_{last4}_{outcome}",
                        CardBrand = brand,
                        CardLast4 = last4,
                        CreatedAt = now.AddMonths(-3)
                    });
                }

                AddSchedule("avery.johnson@example.com", BillingScheduleStatus.Active, 12, "Visa", "4242", "ok", 0, "Paid");
                AddSchedule("blake.smith@example.com", BillingScheduleStatus.Active, 0, "Visa", "4242", "ok", 0, "Paid");
                AddSchedule("emerson.davis@example.com", BillingScheduleStatus.Active, -2, "Mastercard", "4444", "ok", 0, "Paid");
                AddSchedule("indigo.martin@example.com", BillingScheduleStatus.Active, 5, "Mastercard", "4444", "ok", 0, "Paid");
                AddSchedule("dakota.miller@example.com", BillingScheduleStatus.PastDue, -3, "Visa", "0002", "declined", 2,
                    "Failed: The card was declined by the issuing bank.");
                AddSchedule("harper.moore@example.com", BillingScheduleStatus.Paused, -10, "Visa", "9995", "funds", 3,
                    "Failed: The card has insufficient funds.");
                context.SaveChanges();
            }

            if (!context.BillingAdjustments.Any())
            {
                var frontDesk = context.Staff.AsNoTracking().FirstOrDefault(s => s.Role.Contains("Front Desk"));
                var admin = context.Staff.AsNoTracking().FirstOrDefault(s => s.Role == "Administrator");
                var paid = context.BillingRecords.AsNoTracking()
                    .Where(b => b.PaymentStatus == BillingPaymentStatus.Paid).OrderBy(b => b.TransactionId).ToList();
                var unpaid = context.BillingRecords.AsNoTracking()
                    .Where(b => b.PaymentStatus == BillingPaymentStatus.Pending).OrderBy(b => b.TransactionId).ToList();
                var refunded = context.BillingRecords.AsNoTracking()
                    .Where(b => b.PaymentStatus == BillingPaymentStatus.Refunded).OrderBy(b => b.TransactionId).ToList();

                if (frontDesk is not null && admin is not null && paid.Count >= 4 && unpaid.Count >= 1 && refunded.Count >= 1)
                {
                    BillingAdjustment Request(BillingRecord charge, AdjustmentType type, decimal amount, string reason,
                        int requesterId, string requesterName, string requesterRole, int hoursAgo) => new()
                    {
                        TransactionId = charge.TransactionId,
                        MemberId = charge.MemberId,
                        Type = type,
                        Amount = amount,
                        Reason = reason,
                        RequestedById = requesterId,
                        RequestedByName = requesterName,
                        RequestedByRole = requesterRole,
                        RequestedAt = now.AddHours(-hoursAgo)
                    };

                    var memberRequester = members.GetValueOrDefault(paid[1].MemberId);

                    var approved = Request(refunded[0], AdjustmentType.Refund, refunded[0].Amount,
                        "Member cancelled within the first week of the billing period.",
                        frontDesk.UserId, frontDesk.Name, frontDesk.Role, 96);
                    approved.Status = AdjustmentStatus.Approved;
                    approved.DecidedById = admin.UserId;
                    approved.DecidedByName = admin.Name;
                    approved.DecidedAt = now.AddHours(-90);
                    approved.DecisionNote = "Approved, within the refund policy.";
                    approved.GatewayReference = "re_seed00000000001";

                    var rejected = Request(paid[2], AdjustmentType.Refund, 15.00m,
                        "Member said they hadn't used the facility this month.",
                        frontDesk.UserId, frontDesk.Name, frontDesk.Role, 72);
                    rejected.Status = AdjustmentStatus.Rejected;
                    rejected.DecidedById = admin.UserId;
                    rejected.DecidedByName = admin.Name;
                    rejected.DecidedAt = now.AddHours(-70);
                    rejected.DecisionNote = "Unused membership time isn't refundable.";

                    context.BillingAdjustments.AddRange(
                        approved,
                        rejected,
                        Request(paid[0], AdjustmentType.Refund, 10.00m, "Charged twice for the same week at the front desk.",
                            frontDesk.UserId, frontDesk.Name, frontDesk.Role, 5),
                        Request(unpaid[0], AdjustmentType.Credit, 5.00m, "Goodwill credit after the pool was closed for repairs.",
                            frontDesk.UserId, frontDesk.Name, frontDesk.Role, 3));

                    if (memberRequester is not null)
                    {
                        context.BillingAdjustments.Add(Request(paid[1], AdjustmentType.Refund, paid[1].Amount,
                            "I was billed after I asked to cancel my membership.",
                            memberRequester.UserId, memberRequester.Name, "Member", 2));
                    }

                    context.SaveChanges();
                }
            }
        }

        // Development data for the attendance pages: recent past sessions (some entries left unrecorded, a few walk-ins)
        // plus sessions running right now, led by Noah Patel and Jamie Rivera, so an instructor can record and edit attendance.
        // Only the seeded accounts and the Blecker household are filled in, and each person/session pair is added at most once.
        private static void EnsureAttendanceHistory(WellnessCenterContext context)
        {
            var now = DateTime.Now;
            var today = DateTime.Today;
            var thisHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);

            var seededEmails = new[]
            {
                "avery.johnson@example.com", "blake.smith@example.com", "cameron.lee@example.com", "dakota.miller@example.com",
                "emerson.davis@example.com", "finley.wilson@example.com", "gray.thompson@example.com", "harper.moore@example.com",
                "indigo.martin@example.com", "jules.anderson@example.com", "kai.thomas@example.com", "logan.jackson@example.com",
                "morgan.white@example.com"
            };

            var participants = context.Members
                .Where(m => m.MembershipStatus == MemberMembershipStatus.Active
                    && (seededEmails.Contains(m.Email) || m.Name.StartsWith("Blecket") || m.Name.Contains("Blecker")))
                .ToList()
                .Where(m => AgeHelper.HasDateOfBirth(m.DateOfBirth))
                .ToList();
            if (participants.Count == 0)
            {
                return;
            }

            // The recorded-by marker is only written by this seeding or by staff recording attendance in the app.
            if (!context.AttendanceLogs.Any(l => l.RecordedByStaffId != null))
            {
                var instructors = context.Staff
                    .Where(s => s.Email == "noah.patel@example.com" || s.Email == "jamie.rivera@example.com")
                    .ToDictionary(s => s.Email, s => s.UserId);
                var serviceIds = context.ServiceCatalogs.ToDictionary(s => s.ServiceName, s => s.ServiceId);

                if (instructors.Count == 2)
                {
                    var noah = instructors["noah.patel@example.com"];
                    var jamie = instructors["jamie.rivera@example.com"];

                    var specs = new (DateTime Start, string Program, int Instructor, string Room, int Capacity)[]
                    {
                        (today.AddDays(-14).AddHours(10), "Yoga", noah, "Studio A", 15),
                        (today.AddDays(-12).AddHours(18), "Spin Class", jamie, "Training Floor", 20),
                        (today.AddDays(-10).AddHours(16), "Teen Fitness Basics", noah, "Training Floor", 10),
                        (today.AddDays(-9).AddHours(9), "Pilates", noah, "Studio B", 12),
                        (today.AddDays(-7).AddHours(17), "Kids Swim Lessons", jamie, "Pool", 8),
                        (today.AddDays(-6).AddHours(18), "Strength Training", jamie, "Training Floor", 20),
                        (today.AddDays(-5).AddHours(16), "Teen Fitness Basics", noah, "Training Floor", 10),
                        (today.AddDays(-4).AddHours(10), "Water Aerobics", noah, "Pool", 10),
                        (today.AddDays(-3).AddHours(17), "Junior Yoga", noah, "Studio B", 12),
                        (today.AddDays(-2).AddHours(18), "Yoga", noah, "Studio A", 15),
                        (today.AddDays(-1).AddHours(16), "Youth Basketball Skills", jamie, "Gym", 16),
                        (today.AddDays(-1).AddHours(19), "Spin Class", jamie, "Training Floor", 20),
                        // Running now, so they can be recorded straight away.
                        (thisHour, "Yoga", noah, "Studio A", 15),
                        (thisHour, "Strength Training", jamie, "Training Floor", 20),
                        (thisHour, "Teen Fitness Basics", noah, "Gym", 10),
                        (thisHour, "Youth Basketball Skills", jamie, "Gym", 16)
                    };

                    foreach (var spec in specs)
                    {
                        if (!serviceIds.TryGetValue(spec.Program, out var serviceId))
                        {
                            continue;
                        }

                        context.ProgramSessions.Add(new ProgramSession
                        {
                            ServiceId = serviceId,
                            InstructorId = spec.Instructor,
                            RoomLocation = spec.Room,
                            StartTime = spec.Start,
                            EndTime = spec.Start.AddHours(1),
                            MaxCapacity = spec.Capacity,
                            ReservedCount = 0
                        });
                    }

                    context.SaveChanges();
                }
            }

            var sessions = context.ProgramSessions
                .Where(s => s.StartTime >= today.AddDays(-21) && s.StartTime <= now)
                .ToList();
            var services = context.ServiceCatalogs.ToDictionary(s => s.ServiceId);
            var participantIds = participants.Select(p => p.UserId).ToList();
            var sessionIds = sessions.Select(s => s.SessionId).ToList();

            var taken = context.Reservations
                .Where(r => participantIds.Contains(r.MemberId) && sessionIds.Contains(r.ProgramSessionId))
                .Select(r => new { r.MemberId, r.ProgramSessionId })
                .AsEnumerable()
                .Select(r => (r.MemberId, r.ProgramSessionId))
                .Concat(context.AttendanceLogs
                    .Where(l => participantIds.Contains(l.ParticipantId) && sessionIds.Contains(l.SessionId))
                    .Select(l => new { l.ParticipantId, l.SessionId })
                    .AsEnumerable()
                    .Select(l => (l.ParticipantId, l.SessionId)))
                .ToHashSet();

            var pattern = new[]
            {
                AttendanceStatus.Present, AttendanceStatus.Present, AttendanceStatus.Late, AttendanceStatus.Present,
                AttendanceStatus.Absent, AttendanceStatus.Present, AttendanceStatus.NoShow, AttendanceStatus.Present
            };

            foreach (var session in sessions)
            {
                if (!services.TryGetValue(session.ServiceId, out var service))
                {
                    continue;
                }

                var ended = session.EndTime <= now;
                var recordableUntil = session.EndTime + AttendanceService.RecordingGrace;

                foreach (var member in participants)
                {
                    var age = AgeHelper.CalculateAge(member.DateOfBirth);
                    if (age < service.AgeMin || age > service.AgeMax || taken.Contains((member.UserId, session.SessionId)))
                    {
                        continue;
                    }

                    var slot = member.UserId + session.SessionId;
                    var status = pattern[(member.UserId * 3 + session.SessionId) % pattern.Length];
                    var checkedIn = session.StartTime.ToUniversalTime().AddMinutes(status == AttendanceStatus.Late ? 12 : -4);

                    // Roughly one in eight people attends without having registered (a walk-in) once a session is over.
                    if (slot % 8 == 0)
                    {
                        if (ended)
                        {
                            context.AttendanceLogs.Add(new AttendanceLog
                            {
                                ParticipantId = member.UserId,
                                SessionId = session.SessionId,
                                CheckInTimestamp = checkedIn,
                                EntryMethod = AttendanceService.WalkInEntryMethod,
                                Status = status is AttendanceStatus.Absent or AttendanceStatus.NoShow ? AttendanceStatus.Present : status,
                                IsUnregistered = true,
                                RecordedByStaffId = session.InstructorId
                            });
                        }

                        continue;
                    }

                    // Sessions running now register everyone eligible, so there is a full roster to work with.
                    if ((ended && slot % 4 == 0) || !session.CheckCapacity())
                    {
                        continue;
                    }

                    context.Reservations.Add(new Reservation
                    {
                        MemberId = member.UserId,
                        ProgramSessionId = session.SessionId,
                        ReservationDate = session.StartTime.ToUniversalTime().AddDays(-3),
                        Status = recordableUntil >= now ? ReservationStatus.Confirmed : ReservationStatus.Expired
                    });
                    session.ReservedCount++;

                    // Sessions still running, and now and then a finished one, are left for the instructor to record.
                    if (!ended || (slot % 7 == 0 && recordableUntil >= now))
                    {
                        continue;
                    }

                    context.AttendanceLogs.Add(new AttendanceLog
                    {
                        ParticipantId = member.UserId,
                        SessionId = session.SessionId,
                        CheckInTimestamp = checkedIn,
                        EntryMethod = AttendanceService.RosterEntryMethod,
                        Status = status,
                        IsUnregistered = false,
                        RecordedByStaffId = session.InstructorId
                    });
                }
            }

            context.SaveChanges();
        }

        // Gives the trainers profile details, a second trainer to choose from, upcoming availability and one sample booking.
        // Each part only fills what is missing, so edits made in the app are never overwritten.
        private static void EnsureTrainers(WellnessCenterContext context)
        {
            if (!context.Staff.Any(s => s.Email == "riley.chen@example.com"))
            {
                var riley = new Staff
                {
                    Name = "Riley Chen",
                    Email = "riley.chen@example.com",
                    Phone = "701-555-0206",
                    AccessCardId = "SEED-STAFF-006",
                    CreatedAt = DateTime.UtcNow,
                    UserType = "Staff",
                    Certification = "Certified Strength and Conditioning Specialist",
                    Role = "Strength Trainer",
                    Status = StaffStatus.Active
                };
                riley.PasswordHash = new PasswordHasher<User>().HashPassword(riley, SeedPassword);
                context.Staff.Add(riley);
                context.SaveChanges();
            }

            var profiles = new Dictionary<string, (string Bio, string Specialties)>
            {
                ["jamie.rivera@example.com"] = (
                    "Jamie helps members build sustainable routines, whether you are new to exercise or getting back into it.",
                    "General fitness, Weight loss, Mobility"),
                ["riley.chen@example.com"] = (
                    "Riley coaches strength and conditioning with a focus on safe technique and steady progress.",
                    "Strength training, Sports conditioning, Fitness assessments"),
                ["taylor.brandt@example.com"] = (
                    "Taylor builds approachable, goal-focused programs for members of every fitness level.",
                    "General fitness, Weight loss, Functional training"),
                ["jordan.keller@example.com"] = (
                    "Jordan pairs training with practical nutrition habits that fit into a busy week.",
                    "Nutrition coaching, Fat loss, Fitness assessments"),
                ["alex.moreno@example.com"] = (
                    "Alex teaches the big lifts with careful coaching on form and progression.",
                    "Powerlifting basics, Muscle building, Sports conditioning"),
                ["sky.lindqvist@example.com"] = (
                    "Sky helps members rebuild strength and mobility after time away or injury.",
                    "Mobility, Recovery, Strength training")
            };

            foreach (var (email, profile) in profiles)
            {
                var trainer = context.Staff.FirstOrDefault(s => s.Email == email);
                if (trainer is null)
                {
                    continue;
                }

                trainer.Bio ??= profile.Bio;
                trainer.Specialties ??= profile.Specialties;
            }

            context.SaveChanges();

            // Windows are only added for a trainer who has never had any, so removing them later sticks.
            var hours = new Dictionary<string, (int Start, int End)[]>
            {
                ["jamie.rivera@example.com"] = new[] { (9, 12), (14, 18) },
                ["riley.chen@example.com"] = new[] { (7, 11), (16, 19) },
                ["taylor.brandt@example.com"] = new[] { (8, 12), (13, 17) },
                ["jordan.keller@example.com"] = new[] { (10, 14), (15, 19) },
                ["alex.moreno@example.com"] = new[] { (6, 10), (17, 20) },
                ["sky.lindqvist@example.com"] = new[] { (9, 13), (14, 16) }
            };

            foreach (var (email, windows) in hours)
            {
                var trainerId = context.Staff.Where(s => s.Email == email).Select(s => (int?)s.UserId).FirstOrDefault();
                if (trainerId is not int id || context.TrainerAvailabilities.Any(a => a.TrainerId == id))
                {
                    continue;
                }

                for (var day = 1; day <= 14; day++)
                {
                    var date = DateTime.Today.AddDays(day);
                    if (date.DayOfWeek is DayOfWeek.Sunday)
                    {
                        continue;
                    }

                    foreach (var (startHour, endHour) in windows)
                    {
                        context.TrainerAvailabilities.Add(new TrainerAvailability
                        {
                            TrainerId = id,
                            StartTime = date.AddHours(startHour),
                            EndTime = date.AddHours(endHour)
                        });
                    }
                }
            }

            context.SaveChanges();

            // One example booking, only on a database that has never had any appointments.
            if (!context.TrainerAppointments.Any())
            {
                var trainerId = context.Staff.Where(s => s.Email == "jamie.rivera@example.com").Select(s => (int?)s.UserId).FirstOrDefault();
                var memberId = context.Members.Where(m => m.Email == "dakota.miller@example.com").Select(m => (int?)m.UserId).FirstOrDefault();
                var start = DateTime.Today.AddDays(1).AddHours(10);
                if (trainerId is int trainer && memberId is int member
                    && context.TrainerAvailabilities.Any(a => a.TrainerId == trainer && a.StartTime <= start && a.EndTime >= start.AddHours(1)))
                {
                    context.TrainerAppointments.Add(new TrainerAppointment
                    {
                        MemberId = member,
                        TrainerId = trainer,
                        DateTime = start,
                        DurationMinutes = 60,
                        SessionType = "Personal Training",
                        Status = TrainerAppointmentStatus.Scheduled
                    });
                    context.SaveChanges();
                }
            }
        }

        // Ages are relative to today so the seeded people keep the same age however long the database lives.
        // Only members with no date of birth are touched, so edits made in the app are never overwritten.
        private static void EnsureDatesOfBirth(WellnessCenterContext context)
        {
            var today = DateTime.Today;
            DateTime Born(int age, int daysIntoYear) => today.AddYears(-age).AddDays(-daysIntoYear);

            var dates = new Dictionary<string, DateTime>
            {
                ["avery.johnson@example.com"] = Born(38, 40),
                ["blake.smith@example.com"] = Born(15, 120),   // dependent (Johnson household)
                ["cameron.lee@example.com"] = Born(10, 200),   // dependent (Johnson household)
                ["dakota.miller@example.com"] = Born(29, 75),
                ["emerson.davis@example.com"] = Born(41, 150),
                ["finley.wilson@example.com"] = Born(12, 90),  // dependent (Davis household)
                ["gray.thompson@example.com"] = Born(7, 300),  // dependent (Davis household)
                ["harper.moore@example.com"] = Born(33, 20),
                ["indigo.martin@example.com"] = Born(26, 250),
                ["jules.anderson@example.com"] = Born(45, 60),
                ["kai.thomas@example.com"] = Born(52, 180),
                ["logan.jackson@example.com"] = Born(31, 330),
                ["morgan.white@example.com"] = Born(24, 110)
            };

            foreach (var member in context.Members.ToList().Where(m => !AgeHelper.HasDateOfBirth(m.DateOfBirth)))
            {
                if (dates.TryGetValue(member.Email, out var dateOfBirth))
                {
                    member.DateOfBirth = dateOfBirth;
                }
            }

            context.SaveChanges();
        }

        // Gives the seeded dependents a youth consent on file and a couple of youth-program registrations.
        private static void EnsureYouthConsentsAndRegistrations(WellnessCenterContext context)
        {
            var dependentEmails = new[]
            {
                "blake.smith@example.com", "cameron.lee@example.com",
                "finley.wilson@example.com", "gray.thompson@example.com"
            };
            var dependents = context.Members.Where(m => dependentEmails.Contains(m.Email)).ToList();
            var now = DateTime.UtcNow;

            foreach (var dependent in dependents)
            {
                if (context.PolicyConsents.Any(c => c.MemberId == dependent.UserId && c.DocumentType == "Youth Participation Consent"))
                {
                    continue;
                }

                context.PolicyConsents.Add(new PolicyConsent
                {
                    MemberId = dependent.UserId,
                    DocumentType = "Youth Participation Consent",
                    Version = "2.1",
                    SignedTimestamp = now.AddDays(-27),
                    DigitalSignatureToken = $"seed-youth-{Guid.NewGuid():N}"
                });
            }

            // Registrations are only added while no dependent holds a youth-program one, so this never piles up on later startups.
            var dependentIds = dependents.Select(d => d.UserId).ToList();
            var youthSessionIds = context.ProgramSessions
                .Where(s => context.ServiceCatalogs.Any(c => c.ServiceId == s.ServiceId && c.AgeMax < ServiceCatalog.AdultAge))
                .Select(s => s.SessionId)
                .ToList();
            if (!context.Reservations.Any(r => dependentIds.Contains(r.MemberId) && youthSessionIds.Contains(r.ProgramSessionId)))
            {
                var sessions = context.ProgramSessions
                    .Where(s => s.StartTime >= DateTime.Now)
                    .Join(context.ServiceCatalogs.Where(s => s.AgeMax < ServiceCatalog.AdultAge),
                        s => s.ServiceId, s => s.ServiceId, (s, service) => new { Session = s, service.ServiceName })
                    .ToList();

                // (dependent email, youth program they attend)
                var plan = new[]
                {
                    (Email: "blake.smith@example.com", Program: "Teen Fitness Basics"),
                    (Email: "cameron.lee@example.com", Program: "Kids Swim Lessons"),
                    (Email: "finley.wilson@example.com", Program: "Junior Yoga")
                };

                foreach (var (email, program) in plan)
                {
                    var dependent = dependents.FirstOrDefault(d => d.Email == email);
                    var match = sessions.FirstOrDefault(s => s.ServiceName == program);
                    if (dependent is null || match is null || !match.Session.CheckCapacity())
                    {
                        continue;
                    }

                    context.Reservations.Add(new Reservation
                    {
                        MemberId = dependent.UserId,
                        ProgramSessionId = match.Session.SessionId,
                        ReservationDate = now.AddDays(-1),
                        Status = ReservationStatus.Confirmed
                    });
                    match.Session.ReservedCount++;
                }
            }

            context.SaveChanges();
        }

        // Idempotent: makes the seeded classes adult-only (18+) and adds youth programs with upcoming sessions if there are none.
        private static void EnsureYouthPrograms(WellnessCenterContext context)
        {
            var adultNames = new[] { "Yoga", "Spin Class", "Strength Training", "Pilates", "Water Aerobics", "Personal Training" };
            foreach (var service in context.ServiceCatalogs.Where(s => adultNames.Contains(s.ServiceName) && s.AgeMin < ServiceCatalog.AdultAge && s.AgeMax >= ServiceCatalog.AdultAge))
            {
                service.AgeMin = ServiceCatalog.AdultAge;
            }

            if (!context.ServiceCatalogs.Any(s => s.AgeMax < ServiceCatalog.AdultAge))
            {
                var youthServices = new[]
                {
                    new ServiceCatalog { ServiceName = "Kids Swim Lessons", Description = "Water safety and beginner swim skills.", Price = 0m, AgeMin = 5, AgeMax = 12, PrerequisiteTier = 1 },
                    new ServiceCatalog { ServiceName = "Junior Yoga", Description = "Fun, gentle yoga for kids.", Price = 0m, AgeMin = 6, AgeMax = 12, PrerequisiteTier = 1 },
                    new ServiceCatalog { ServiceName = "Teen Fitness Basics", Description = "Supervised intro to strength and conditioning.", Price = 0m, AgeMin = 13, AgeMax = 17, PrerequisiteTier = 1 },
                    new ServiceCatalog { ServiceName = "Youth Basketball Skills", Description = "Drills and friendly scrimmages.", Price = 0m, AgeMin = 8, AgeMax = 17, PrerequisiteTier = 1 }
                };
                context.ServiceCatalogs.AddRange(youthServices);
                context.SaveChanges();

                // Sessions need an instructor; skip them if no staff exist yet.
                var instructorId = context.Staff
                    .Where(s => s.Role.Contains("Instructor") || s.Role.Contains("Trainer"))
                    .OrderBy(s => s.UserId)
                    .Select(s => (int?)s.UserId)
                    .FirstOrDefault();
                if (instructorId is int instructor)
                {
                    var start = DateTime.Now.AddHours(1);
                    start = new DateTime(start.Year, start.Month, start.Day, start.Hour, 0, 0);
                    context.ProgramSessions.AddRange(
                        new ProgramSession { ServiceId = youthServices[0].ServiceId, InstructorId = instructor, RoomLocation = "Pool", StartTime = start.AddDays(1).AddHours(4), EndTime = start.AddDays(1).AddHours(5), MaxCapacity = 8, ReservedCount = 0 },
                        new ProgramSession { ServiceId = youthServices[1].ServiceId, InstructorId = instructor, RoomLocation = "Studio B", StartTime = start.AddDays(2).AddHours(3), EndTime = start.AddDays(2).AddHours(4), MaxCapacity = 12, ReservedCount = 0 },
                        new ProgramSession { ServiceId = youthServices[2].ServiceId, InstructorId = instructor, RoomLocation = "Training Floor", StartTime = start.AddDays(3), EndTime = start.AddDays(3).AddHours(1), MaxCapacity = 10, ReservedCount = 0 },
                        new ProgramSession { ServiceId = youthServices[3].ServiceId, InstructorId = instructor, RoomLocation = "Gym", StartTime = start.AddDays(3).AddHours(3), EndTime = start.AddDays(3).AddHours(4), MaxCapacity = 16, ReservedCount = 0 });
                }
            }

            context.SaveChanges();
        }

        // Development-only password shared by every seeded account.
        public const string SeedPassword = "Password123!";

        private static void SetSeedPasswords(WellnessCenterContext context)
        {
            var hasher = new PasswordHasher<User>();
            foreach (var entry in context.ChangeTracker.Entries<User>()
                .Where(e => e.State == EntityState.Added && e.Entity.PasswordHash == null))
            {
                entry.Entity.PasswordHash = hasher.HashPassword(entry.Entity, SeedPassword);
            }
        }
    }
}
