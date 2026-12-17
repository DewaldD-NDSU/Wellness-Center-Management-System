using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Data
{
    public class WellnessCenterContext : DbContext
    {
        public WellnessCenterContext(DbContextOptions<WellnessCenterContext> options) 
            : base(options)
        {
        }

        public DbSet<User> Users { get; set; }
        public DbSet<Member> Members { get; set; }
        public DbSet<Staff> Staff { get; set; }
        public DbSet<HouseholdAccount> HouseholdAccounts { get; set; }

        public DbSet<StaffSchedule> StaffSchedules { get; set; }
        public DbSet<Reservation> Reservations { get; set; }
        public DbSet<BillingRecord> BillingRecords { get; set; }
        public DbSet<AttendanceLog> AttendanceLogs { get; set; }
        public DbSet<MaintenanceTicket> MaintenanceTickets { get; set; }
        public DbSet<PolicyConsent> PolicyConsents { get; set; }
        public DbSet<Household> Households { get; set; }
        public DbSet<MembershipPlan> MembershipPlans { get; set; }
        public DbSet<ServiceCatalog> ServiceCatalogs { get; set; }
        public DbSet<ProgramSession> ProgramSessions { get; set; }
        public DbSet<TrainerAppointment> TrainerAppointments { get; set; }
        public DbSet<TrainerAvailability> TrainerAvailabilities { get; set; }

        public DbSet<GuestDayPass> GuestDayPasses { get; set; }
        public DbSet<BillingSchedule> BillingSchedules { get; set; }
        public DbSet<BillingAdjustment> BillingAdjustments { get; set; }
        public DbSet<MembershipRequest> MembershipRequests { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<MembershipPlan>().Property(p => p.Price).HasPrecision(18, 2);
            modelBuilder.Entity<ServiceCatalog>().Property(s => s.Price).HasPrecision(18, 2);

            // Lookups by trainer and time drive slot generation and conflict checks.
            modelBuilder.Entity<TrainerAppointment>().HasIndex(a => new { a.TrainerId, a.DateTime });
            modelBuilder.Entity<TrainerAppointment>().HasIndex(a => new { a.MemberId, a.DateTime });
            modelBuilder.Entity<TrainerAvailability>().HasIndex(a => new { a.TrainerId, a.StartTime });

            // Rosters read a session's logs; member history reads a participant's logs.
            modelBuilder.Entity<AttendanceLog>().HasIndex(a => new { a.SessionId, a.ParticipantId });
            modelBuilder.Entity<AttendanceLog>().HasIndex(a => new { a.ParticipantId, a.CheckInTimestamp });

            // Billing history reads a member's charges; the manager pages read unpaid charges, schedules and pending requests.
            modelBuilder.Entity<BillingRecord>().HasIndex(b => new { b.MemberId, b.Timestamp });
            modelBuilder.Entity<BillingRecord>().HasIndex(b => b.PaymentStatus);
            modelBuilder.Entity<BillingRecord>().HasIndex(b => b.ReservationId);
            modelBuilder.Entity<BillingSchedule>().HasIndex(s => s.MemberId);
            modelBuilder.Entity<BillingSchedule>().HasIndex(s => new { s.Status, s.NextBillingDate });
            modelBuilder.Entity<BillingAdjustment>().HasIndex(a => a.TransactionId);
            modelBuilder.Entity<BillingAdjustment>().HasIndex(a => a.Status);
            modelBuilder.Entity<MembershipRequest>().HasIndex(r => new { r.MemberId, r.Status });
            modelBuilder.Entity<MembershipRequest>().HasIndex(r => new { r.Status, r.EffectiveDate });

            // Deleting a plan clears it from its members instead of blocking the delete.
            modelBuilder.Entity<Member>()
                .HasOne(m => m.MembershipPlan)
                .WithMany()
                .HasForeignKey(m => m.MembershipPlanId)
                .OnDelete(DeleteBehavior.SetNull);

            // Configure TPH (Table-Per-Hierarchy) inheritance: Member, Staff and HouseholdAccount share the Users table.
            // The discriminator is mapped onto User.UserType, so that column also drives the role claim at login.
            modelBuilder.Entity<User>()
                .HasIndex(u => u.Email)
                .IsUnique();

            modelBuilder.Entity<User>()
                .HasDiscriminator<string>("UserType")
                .HasValue<Member>("Member")
                .HasValue<Staff>("Staff")
                .HasValue<HouseholdAccount>("HouseholdAccount");
        }
    }
}
