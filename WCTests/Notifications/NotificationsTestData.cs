using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using Wellness_Center_Management_System.Services.Notifications;
using WCTests.Billing;

namespace WCTests.Notifications;

// Builders for the notification and maintenance rows the tests need. Every builder saves immediately and returns the saved entity.
internal static class NotificationsTestData
{
    public const string TechnicianRole = "Maintenance Technician";

    // The same format the service uses for times in its messages.
    public static string When(DateTime local) => local.ToString("ddd, MMM d 'at' h:mm tt");

    public static async Task<Member> AddMemberAsync(
        WellnessCenterContext db, string? name = null, string? phone = null, MemberMembershipStatus status = MemberMembershipStatus.Active,
        int? householdId = null)
    {
        var member = await BillingTestData.AddMemberAsync(db, name, status, null, householdId);
        if (phone is not null)
        {
            member.Phone = phone;
            await db.SaveChangesAsync();
        }

        return member;
    }

    public static async Task<NotificationPreference> AddPreferenceAsync(
        WellnessCenterContext db, int userId, bool email = true, bool sms = false, bool push = true)
    {
        var preference = new NotificationPreference { UserId = userId, EmailEnabled = email, SmsEnabled = sms, PushEnabled = push };
        db.NotificationPreferences.Add(preference);
        await db.SaveChangesAsync();
        return preference;
    }

    public static async Task<Notification> AddNotificationAsync(
        WellnessCenterContext db, int userId, string subject = "Hello", NotificationCategory category = NotificationCategory.Reminder,
        DateTime? createdAt = null, DateTime? readAt = null, string? dedupeKey = null, int? announcementId = null, bool emergency = false)
    {
        var notification = new Notification
        {
            UserId = userId,
            Category = category,
            Subject = subject,
            Body = "Body text",
            CreatedAt = createdAt ?? DateTime.UtcNow,
            ReadAt = readAt,
            DedupeKey = dedupeKey,
            AnnouncementId = announcementId,
            IsEmergency = emergency
        };
        db.Notifications.Add(notification);
        await db.SaveChangesAsync();
        return notification;
    }

    public static async Task<NotificationDelivery> AddDeliveryAsync(
        WellnessCenterContext db, int notificationId, DeliveryChannel channel = DeliveryChannel.Email,
        DeliveryStatus status = DeliveryStatus.Pending, string? destination = "pat@example.test", int attempts = 0,
        DateTime? nextAttemptAt = null, DateTime? createdAt = null)
    {
        var delivery = new NotificationDelivery
        {
            NotificationId = notificationId,
            Channel = channel,
            Status = status,
            Destination = destination,
            Attempts = attempts,
            NextAttemptAt = nextAttemptAt,
            CreatedAt = createdAt ?? DateTime.UtcNow
        };
        db.NotificationDeliveries.Add(delivery);
        await db.SaveChangesAsync();
        return delivery;
    }

    public static async Task<Announcement> AddAnnouncementAsync(
        WellnessCenterContext db, string title = "Pool closed", bool banner = true, bool emergency = false, DateTime? createdAt = null,
        DateTime? expiresAt = null, DateTime? retractedAt = null)
    {
        var announcement = new Announcement
        {
            Title = title,
            Message = "Details of the announcement",
            ShowBanner = banner,
            IsEmergency = emergency,
            CreatedById = 1,
            CreatedByName = "Mia Manager",
            CreatedAt = createdAt ?? DateTime.UtcNow,
            ExpiresAt = expiresAt,
            RetractedAt = retractedAt
        };
        db.Announcements.Add(announcement);
        await db.SaveChangesAsync();
        return announcement;
    }

    public static async Task SetSettingAsync(WellnessCenterContext db, string key, int value)
    {
        db.FacilitySettings.Add(new FacilitySetting { Key = key, Value = value.ToString() });
        await db.SaveChangesAsync();
        await FacilityRules.ReloadAsync(db);
    }

    public static Task<Staff> AddTechnicianAsync(WellnessCenterContext db, string? name = null) =>
        BillingTestData.AddStaffAsync(db, TechnicianRole, name: name);

    public static async Task<Equipment> AddEquipmentAsync(
        WellnessCenterContext db, string name = "Treadmill 1", string location = "Gym", EquipmentStatus status = EquipmentStatus.Available,
        bool closesLocation = false)
    {
        var equipment = new Equipment
        {
            Name = name,
            Location = location,
            Category = "Cardio",
            Status = status,
            ClosesLocationWhenUnavailable = closesLocation
        };
        db.EquipmentItems.Add(equipment);
        await db.SaveChangesAsync();
        return equipment;
    }

    public static async Task<MaintenanceTicket> AddTicketAsync(
        WellnessCenterContext db, int reportedBy, int? equipmentId = null, int? technicianId = null,
        MaintenanceTicketStatus status = MaintenanceTicketStatus.Open, MaintenancePriority priority = MaintenancePriority.Normal,
        string location = "Gym", bool takenOutOfService = false, DateTime? dateReported = null, DateTime? dateResolved = null,
        string? resolutionNotes = null)
    {
        var ticket = new MaintenanceTicket();
        ticket.CreateTicket(equipmentId, reportedBy, location, "The belt is slipping", technicianId, priority, status,
            dateReported ?? DateTime.UtcNow);
        ticket.TakenOutOfService = takenOutOfService;
        ticket.DateResolved = dateResolved;
        ticket.ResolutionNotes = resolutionNotes;
        db.MaintenanceTickets.Add(ticket);
        await db.SaveChangesAsync();
        return ticket;
    }

    public static async Task<List<Notification>> NotificationsForAsync(WellnessCenterContext db, int userId) =>
        await db.Notifications.AsNoTracking().Include(n => n.Deliveries).Where(n => n.UserId == userId).OrderBy(n => n.NotificationId).ToListAsync();
}

// A scriptable outside channel that remembers every message it was asked to send.
internal sealed class NotificationsFakeChannel(DeliveryChannel channel) : INotificationChannel
{
    public DeliveryChannel Channel { get; } = channel;

    public Func<ChannelMessage, ChannelResult> Responder { get; set; } = _ => new ChannelResult(true);

    public Exception? Throws { get; set; }

    public List<ChannelMessage> Messages { get; } = new();

    public Task<ChannelResult> SendAsync(ChannelMessage message)
    {
        Messages.Add(message);
        if (Throws is not null)
        {
            throw Throws;
        }

        return Task.FromResult(Responder(message));
    }
}

// Collects what the code under test logs, so the tests can assert on it.
internal sealed class NotificationsListLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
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
internal sealed class NotificationsScriptedFactory(IDbContextFactory<WellnessCenterContext> inner) : IDbContextFactory<WellnessCenterContext>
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

internal static class NotificationsWait
{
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
