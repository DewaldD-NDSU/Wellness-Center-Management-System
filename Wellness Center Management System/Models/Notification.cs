using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Wellness_Center_Management_System.Models
{
    public enum NotificationCategory
    {
        Reservation,
        Appointment,
        Reminder,
        Waitlist,
        Membership,
        Billing,
        Announcement,
        Emergency,
        Maintenance,
        Policy
    }

    // In-app notifications are the notification itself; these are the outside channels it is also sent through.
    public enum DeliveryChannel
    {
        Email,
        Sms,
        Push
    }

    public enum DeliveryStatus
    {
        // Waiting to be sent, or waiting for its next retry after a failed attempt.
        Pending,
        Sent,
        // Every attempt failed; a manager can retry it.
        Failed,
        // Deliberately not sent (the person opted out or has no address on file).
        Skipped
    }

    public enum AnnouncementAudience
    {
        AllMembers,
        ActiveMembers,
        Staff,
        Everyone
    }

    // One message for one person. It always appears in their inbox; Deliveries record the email, SMS and push sends.
    public class Notification
    {
        [Key]
        public int NotificationId { get; set; }

        public int UserId { get; set; }

        public NotificationCategory Category { get; set; }

        [Required]
        [StringLength(150)]
        public string Subject { get; set; } = string.Empty;

        [Required]
        [StringLength(1000)]
        public string Body { get; set; } = string.Empty;

        [StringLength(200)]
        public string? LinkUrl { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? ReadAt { get; set; }

        public bool IsEmergency { get; set; }

        public int? AnnouncementId { get; set; }

        // Stops automatically generated messages (reminders, renewal notices) from being created twice for the same thing.
        [StringLength(100)]
        public string? DedupeKey { get; set; }

        public List<NotificationDelivery> Deliveries { get; set; } = new();
    }

    public class NotificationDelivery
    {
        public const int MaxAttempts = 4;

        [Key]
        public int DeliveryId { get; set; }

        public int NotificationId { get; set; }

        public Notification? Notification { get; set; }

        public DeliveryChannel Channel { get; set; }

        // The email address, phone number or device the message was sent to.
        [StringLength(200)]
        public string? Destination { get; set; }

        public DeliveryStatus Status { get; set; } = DeliveryStatus.Pending;

        public int Attempts { get; set; }

        public DateTime? NextAttemptAt { get; set; }

        public DateTime? LastAttemptAt { get; set; }

        public DateTime? SentAt { get; set; }

        [StringLength(300)]
        public string? LastError { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    // Which outside channels a person wants. No row means the defaults below.
    public class NotificationPreference
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int UserId { get; set; }

        public bool EmailEnabled { get; set; } = true;

        public bool SmsEnabled { get; set; }

        public bool PushEnabled { get; set; } = true;
    }

    public class Announcement
    {
        [Key]
        public int AnnouncementId { get; set; }

        [Required]
        [StringLength(120)]
        public string Title { get; set; } = string.Empty;

        [Required]
        [StringLength(1000)]
        public string Message { get; set; } = string.Empty;

        public AnnouncementAudience Audience { get; set; } = AnnouncementAudience.AllMembers;

        public bool SendEmail { get; set; } = true;

        public bool SendSms { get; set; }

        public bool SendPush { get; set; } = true;

        // Shows the announcement as a banner at the top of every page while it is active.
        public bool ShowBanner { get; set; } = true;

        // Emergency broadcasts ignore people's channel preferences and always show as a banner.
        public bool IsEmergency { get; set; }

        public int CreatedById { get; set; }

        [StringLength(100)]
        public string CreatedByName { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // After this the banner is no longer shown. The messages already sent stay in people's inboxes.
        public DateTime? ExpiresAt { get; set; }

        public DateTime? RetractedAt { get; set; }

        public int RecipientCount { get; set; }

        public bool IsActive(DateTime utcNow) => RetractedAt is null && (ExpiresAt is null || ExpiresAt > utcNow);
    }
}
