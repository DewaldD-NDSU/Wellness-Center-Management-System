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
        public DbSet<Equipment> EquipmentItems { get; set; }
        public DbSet<MaintenanceEvent> MaintenanceEvents { get; set; }
        public DbSet<PolicyConsent> PolicyConsents { get; set; }
        public DbSet<PolicyDocument> PolicyDocuments { get; set; }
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

        public DbSet<Notification> Notifications { get; set; }
        public DbSet<NotificationDelivery> NotificationDeliveries { get; set; }
        public DbSet<NotificationPreference> NotificationPreferences { get; set; }
        public DbSet<Announcement> Announcements { get; set; }

        public DbSet<AuditLog> AuditLogs { get; set; }
        public DbSet<FacilitySetting> FacilitySettings { get; set; }
        public DbSet<OperatingHours> OperatingHours { get; set; }
        public DbSet<FacilityClosure> FacilityClosures { get; set; }
        public DbSet<Amenity> Amenities { get; set; }
        public DbSet<FacilityCheckIn> FacilityCheckIns { get; set; }
        public DbSet<StaffCertification> StaffCertifications { get; set; }
        public DbSet<RoleRequirement> RoleRequirements { get; set; }

        // The audit trail is append-only. Anything that tries to change or remove a row is stopped here, whatever page or service it came from.
        private void GuardAuditTrail()
        {
            if (ChangeTracker.Entries<AuditLog>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            {
                throw new InvalidOperationException("Audit records can't be changed or deleted.");
            }
        }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            GuardAuditTrail();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            GuardAuditTrail();
            return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Enums are stored as text so the audit table reads clearly on its own. The login lockout reads recent rows by action and target.
            modelBuilder.Entity<AuditLog>().Property(a => a.Category).HasConversion<string>().HasMaxLength(30);
            modelBuilder.Entity<AuditLog>().Property(a => a.Severity).HasConversion<string>().HasMaxLength(20);
            modelBuilder.Entity<AuditLog>().HasIndex(a => a.Timestamp);
            modelBuilder.Entity<AuditLog>().HasIndex(a => new { a.Action, a.TargetId, a.Timestamp });
            modelBuilder.Entity<AuditLog>().HasIndex(a => new { a.Category, a.Timestamp });
            modelBuilder.Entity<AuditLog>().HasIndex(a => new { a.ActorId, a.Timestamp });

            // One row of hours per day for the facility or an amenity; one closure per date for the facility or an amenity.
            modelBuilder.Entity<OperatingHours>().HasIndex(h => new { h.AmenityId, h.Day }).IsUnique().HasFilter(null);
            modelBuilder.Entity<FacilityClosure>().HasIndex(c => new { c.Date, c.AmenityId });
            modelBuilder.Entity<Amenity>().HasIndex(a => a.Name).IsUnique();
            modelBuilder.Entity<OperatingHours>()
                .HasOne<Amenity>().WithMany().HasForeignKey(h => h.AmenityId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<FacilityClosure>()
                .HasOne<Amenity>().WithMany().HasForeignKey(c => c.AmenityId).OnDelete(DeleteBehavior.Cascade);

            // A card or fob belongs to one account; a pass code is used once. Entry attempts are read by time, person and pass.
            modelBuilder.Entity<User>().HasIndex(u => u.KeyFobId).IsUnique().HasFilter("[KeyFobId] IS NOT NULL");
            modelBuilder.Entity<GuestDayPass>().HasIndex(g => g.PassCode).IsUnique();
            modelBuilder.Entity<GuestDayPass>().HasIndex(g => new { g.VisitDate, g.PassStatus });
            modelBuilder.Entity<GuestDayPass>().HasIndex(g => g.MemberId);
            modelBuilder.Entity<BillingRecord>().HasIndex(b => b.GuestDayPassId);
            modelBuilder.Entity<FacilityCheckIn>().Property(c => c.Credential).HasConversion<string>().HasMaxLength(20);
            modelBuilder.Entity<FacilityCheckIn>().HasIndex(c => c.Timestamp);
            modelBuilder.Entity<FacilityCheckIn>().HasIndex(c => new { c.UserId, c.Timestamp });
            modelBuilder.Entity<FacilityCheckIn>().HasIndex(c => new { c.GuestDayPassId, c.Timestamp });

            // Cancelled sessions stay in the table for the record, but every query (booking, conflicts, reports) skips them unless it
            // asks otherwise with IgnoreQueryFilters.
            modelBuilder.Entity<ProgramSession>().HasQueryFilter(s => !s.IsCancelled);
            modelBuilder.Entity<ProgramSession>().HasIndex(s => s.StartTime);
            modelBuilder.Entity<ProgramSession>().HasIndex(s => new { s.InstructorId, s.StartTime });

            // Shifts are read by person and time; a certification is listed once per person and a requirement once per role.
            modelBuilder.Entity<StaffSchedule>().HasIndex(s => new { s.StaffId, s.ShiftStart });
            modelBuilder.Entity<StaffSchedule>().HasIndex(s => s.ShiftStart);
            modelBuilder.Entity<StaffCertification>().HasIndex(c => new { c.StaffId, c.Name }).IsUnique();
            modelBuilder.Entity<RoleRequirement>().HasIndex(r => new { r.Role, r.Certification }).IsUnique();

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
            // The inbox reads a person's newest messages; the worker reads deliveries that are due; a dedupe key is used once per person.
            modelBuilder.Entity<Notification>().HasIndex(n => new { n.UserId, n.CreatedAt });
            modelBuilder.Entity<Notification>().HasIndex(n => n.AnnouncementId);
            modelBuilder.Entity<Notification>().HasIndex(n => new { n.UserId, n.DedupeKey })
                .IsUnique().HasFilter("[DedupeKey] IS NOT NULL");
            modelBuilder.Entity<NotificationDelivery>().HasIndex(d => new { d.Status, d.NextAttemptAt });
            modelBuilder.Entity<NotificationDelivery>().HasIndex(d => d.NotificationId);
            modelBuilder.Entity<Announcement>().HasIndex(a => a.CreatedAt);
            modelBuilder.Entity<MembershipRequest>().HasIndex(r => new { r.MemberId, r.Status });
            modelBuilder.Entity<MembershipRequest>().HasIndex(r => new { r.Status, r.EffectiveDate });
            // The queue filters by status; a ticket's history and an equipment item's tickets are read by id.
            modelBuilder.Entity<MaintenanceTicket>().HasIndex(t => t.Status);
            modelBuilder.Entity<MaintenanceTicket>().HasIndex(t => t.EquipmentId);
            modelBuilder.Entity<MaintenanceEvent>().HasIndex(e => new { e.TicketId, e.Timestamp });
            modelBuilder.Entity<MaintenanceEvent>().HasIndex(e => new { e.EquipmentId, e.Timestamp });
            modelBuilder.Entity<Equipment>().HasIndex(e => e.Location);
            // A version number is used once per document; consents are read by person and by document, and every consent points at the version it signed.
            modelBuilder.Entity<PolicyDocument>().HasIndex(d => new { d.DocumentType, d.Version }).IsUnique();
            modelBuilder.Entity<PolicyDocument>().HasIndex(d => new { d.DocumentType, d.Status });
            modelBuilder.Entity<PolicyConsent>().HasIndex(c => new { c.MemberId, c.DocumentType });
            modelBuilder.Entity<PolicyConsent>().HasIndex(c => c.PolicyDocumentId);
            modelBuilder.Entity<PolicyConsent>()
                .HasOne<PolicyDocument>()
                .WithMany()
                .HasForeignKey(c => c.PolicyDocumentId)
                .OnDelete(DeleteBehavior.Restrict);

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
