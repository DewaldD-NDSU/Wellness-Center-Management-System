using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services.Notifications;

namespace Wellness_Center_Management_System.Services
{
    public enum NotificationOutcome
    {
        Done,
        NotFound,
        NotAllowed,
        Invalid
    }

    public readonly record struct NotificationResult(NotificationOutcome Outcome, string Message);

    // Which outside channels a message should use. Override sends on the channels even if the person opted out (emergencies).
    // RecordSkipped keeps a "skipped" delivery record for channels that were not used, so a broadcast shows who was not reached and why.
    public sealed record Routing(bool Email, bool Sms, bool Push, bool Override = false, bool RecordSkipped = false)
    {
        public static readonly Routing Standard = new(true, true, true);
    }

    public sealed record AnnouncementInput(
        string Title, string Message, AnnouncementAudience Audience,
        bool SendEmail, bool SendSms, bool SendPush, bool ShowBanner, bool IsEmergency, DateTime? ExpiresAtUtc);

    public sealed record AnnouncementRow(Announcement Announcement, int Sent, int Pending, int Failed, int Skipped, int Read);

    public sealed record DeliveryRow(NotificationDelivery Delivery, string Recipient, string Subject, NotificationCategory Category, int? AnnouncementId);

    public readonly record struct DeliveryRunSummary(int Sent, int Retrying, int Failed);

    public static class NotificationService
    {
        public static readonly TimeSpan[] RetryDelays = { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15) };

        private sealed record Contact(int UserId, string? Email, string? Phone);

        // ---- Creating notifications -------------------------------------------------------------------------

        // Adds a notification (and its outside deliveries) to the context without saving, so a caller can save it
        // together with the change it is about. Returns null when the same dedupe key was already used for this person.
        public static async Task<Notification?> QueueAsync(
            WellnessCenterContext db, int userId, NotificationCategory category, string subject, string body,
            string? link = null, string? dedupeKey = null, Routing? routing = null)
        {
            if (dedupeKey is not null
                && (db.Notifications.Local.Any(n => n.UserId == userId && n.DedupeKey == dedupeKey)
                    || await db.Notifications.AnyAsync(n => n.UserId == userId && n.DedupeKey == dedupeKey)))
            {
                return null;
            }

            var contact = await db.Users.AsNoTracking()
                .Where(u => u.UserId == userId)
                .Select(u => new Contact(u.UserId, u.Email, u.Phone))
                .FirstOrDefaultAsync();
            if (contact is null)
            {
                return null;
            }

            var pref = await db.NotificationPreferences.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == userId);
            return Build(db, contact, pref, category, subject, body, link, dedupeKey, routing ?? Routing.Standard, null);
        }

        // Saves queued notifications without ever letting a notification problem undo or fail the action that caused it.
        public static async Task SaveQuietlyAsync(WellnessCenterContext db)
        {
            try
            {
                await db.SaveChangesAsync();
            }
            catch (Exception)
            {
                foreach (var entry in db.ChangeTracker.Entries()
                    .Where(e => e.State == EntityState.Added && e.Entity is Notification or NotificationDelivery)
                    .ToList())
                {
                    entry.State = EntityState.Detached;
                }
            }
        }

        private static Notification Build(
            WellnessCenterContext db, Contact contact, NotificationPreference? pref, NotificationCategory category,
            string subject, string body, string? link, string? dedupeKey, Routing routing, int? announcementId)
        {
            pref ??= new NotificationPreference { UserId = contact.UserId };

            var notification = new Notification
            {
                UserId = contact.UserId,
                Category = category,
                Subject = BillingService.Truncate(subject, 150),
                Body = BillingService.Truncate(body, 1000),
                LinkUrl = link,
                DedupeKey = dedupeKey,
                AnnouncementId = announcementId,
                IsEmergency = category == NotificationCategory.Emergency,
                CreatedAt = DateTime.UtcNow
            };

            AddDelivery(notification, DeliveryChannel.Email, routing.Email, pref.EmailEnabled, contact.Email, "No email address on file.", routing);
            AddDelivery(notification, DeliveryChannel.Sms, routing.Sms, pref.SmsEnabled, contact.Phone, "No phone number on file.", routing);
            AddDelivery(notification, DeliveryChannel.Push, routing.Push, pref.PushEnabled, $"device-{contact.UserId}", "No device registered.", routing);

            db.Notifications.Add(notification);
            return notification;
        }

        private static void AddDelivery(
            Notification notification, DeliveryChannel channel, bool requested, bool enabled,
            string? destination, string missingReason, Routing routing)
        {
            if (!requested)
            {
                return;
            }

            if (!enabled && !routing.Override)
            {
                if (routing.RecordSkipped)
                {
                    notification.Deliveries.Add(new NotificationDelivery
                    {
                        Channel = channel,
                        Status = DeliveryStatus.Skipped,
                        LastError = "Opted out of this channel."
                    });
                }

                return;
            }

            var hasDestination = !string.IsNullOrWhiteSpace(destination);
            notification.Deliveries.Add(new NotificationDelivery
            {
                Channel = channel,
                Destination = hasDestination ? destination!.Trim() : null,
                Status = hasDestination ? DeliveryStatus.Pending : DeliveryStatus.Skipped,
                LastError = hasDestination ? null : missingReason
            });
        }

        // ---- Sending (run by the worker) --------------------------------------------------------------------

        // Sends everything that is due. A failed attempt is logged and retried after a growing delay;
        // after MaxAttempts it stays Failed until a manager retries it.
        public static async Task<DeliveryRunSummary> DeliverDueAsync(
            WellnessCenterContext db, IEnumerable<INotificationChannel> channels, ILogger? logger = null, int batchSize = 200)
        {
            var providers = channels.ToDictionary(c => c.Channel);
            var now = DateTime.UtcNow;

            var due = await db.NotificationDeliveries
                .Include(d => d.Notification)
                .Where(d => d.Status == DeliveryStatus.Pending && (d.NextAttemptAt == null || d.NextAttemptAt <= now))
                .OrderByDescending(d => d.Notification!.IsEmergency)
                .ThenBy(d => d.CreatedAt)
                .Take(batchSize)
                .ToListAsync();

            int sent = 0, retrying = 0, failed = 0;
            foreach (var delivery in due)
            {
                delivery.Attempts++;
                delivery.LastAttemptAt = now;

                ChannelResult result;
                if (!providers.TryGetValue(delivery.Channel, out var provider))
                {
                    result = new ChannelResult(false, "No provider is configured for this channel.");
                }
                else
                {
                    try
                    {
                        result = await provider.SendAsync(new ChannelMessage(
                            delivery.Destination ?? string.Empty, delivery.Notification!.Subject, delivery.Notification.Body,
                            delivery.Attempts, delivery.Notification.IsEmergency));
                    }
                    catch (Exception ex)
                    {
                        result = new ChannelResult(false, ex.Message);
                    }
                }

                if (result.Success)
                {
                    delivery.Status = DeliveryStatus.Sent;
                    delivery.SentAt = DateTime.UtcNow;
                    delivery.LastError = null;
                    delivery.NextAttemptAt = null;
                    sent++;
                    continue;
                }

                delivery.LastError = BillingService.Truncate(result.Error ?? "Delivery failed.", 300);
                if (delivery.Attempts >= NotificationDelivery.MaxAttempts)
                {
                    delivery.Status = DeliveryStatus.Failed;
                    delivery.NextAttemptAt = null;
                    failed++;
                    logger?.LogWarning("{Channel} delivery {DeliveryId} failed for good after {Attempts} attempts: {Error}",
                        delivery.Channel, delivery.DeliveryId, delivery.Attempts, delivery.LastError);
                }
                else
                {
                    delivery.NextAttemptAt = now + RetryDelays[Math.Min(delivery.Attempts - 1, RetryDelays.Length - 1)];
                    retrying++;
                    logger?.LogWarning("{Channel} delivery {DeliveryId} failed (attempt {Attempts}), retrying at {Next:u}: {Error}",
                        delivery.Channel, delivery.DeliveryId, delivery.Attempts, delivery.NextAttemptAt, delivery.LastError);
                }
            }

            if (due.Count > 0)
            {
                await db.SaveChangesAsync();
            }

            return new DeliveryRunSummary(sent, retrying, failed);
        }

        // A manager puts failed deliveries back in the queue for a fresh set of attempts.
        public static async Task<NotificationResult> RetryFailedAsync(
            WellnessCenterContext db, int actingUserId, int? deliveryId = null, int? announcementId = null)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return new NotificationResult(NotificationOutcome.NotAllowed, "Only a manager can retry deliveries.");
            }

            var query = db.NotificationDeliveries.Where(d => d.Status == DeliveryStatus.Failed);
            if (deliveryId is int id)
            {
                query = query.Where(d => d.DeliveryId == id);
            }

            if (announcementId is int announcement)
            {
                query = query.Where(d => db.Notifications.Any(n => n.NotificationId == d.NotificationId && n.AnnouncementId == announcement));
            }

            var count = await query.ExecuteUpdateAsync(s => s
                .SetProperty(d => d.Status, DeliveryStatus.Pending)
                .SetProperty(d => d.Attempts, 0)
                .SetProperty(d => d.NextAttemptAt, (DateTime?)null));

            return count == 0
                ? new NotificationResult(NotificationOutcome.NotFound, "There is nothing to retry.")
                : new NotificationResult(NotificationOutcome.Done, $"{count} delivery(ies) queued to be sent again.");
        }

        // ---- Inbox ------------------------------------------------------------------------------------------

        public static Task<List<Notification>> GetInboxAsync(WellnessCenterContext db, int userId, bool unreadOnly = false, int take = 100) =>
            db.Notifications.AsNoTracking()
                .Include(n => n.Deliveries)
                .Where(n => n.UserId == userId && (!unreadOnly || n.ReadAt == null))
                .OrderByDescending(n => n.CreatedAt)
                .ThenByDescending(n => n.NotificationId)
                .Take(take)
                .ToListAsync();

        public static Task<int> CountUnreadAsync(WellnessCenterContext db, int userId) =>
            db.Notifications.CountAsync(n => n.UserId == userId && n.ReadAt == null);

        public static async Task MarkReadAsync(WellnessCenterContext db, int userId, int notificationId)
        {
            var now = DateTime.UtcNow;
            await db.Notifications
                .Where(n => n.NotificationId == notificationId && n.UserId == userId && n.ReadAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, (DateTime?)now));
        }

        public static async Task MarkAllReadAsync(WellnessCenterContext db, int userId)
        {
            var now = DateTime.UtcNow;
            await db.Notifications
                .Where(n => n.UserId == userId && n.ReadAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, (DateTime?)now));
        }

        public static async Task<NotificationPreference> GetPreferenceAsync(WellnessCenterContext db, int userId) =>
            await db.NotificationPreferences.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == userId)
            ?? new NotificationPreference { UserId = userId };

        public static async Task SavePreferenceAsync(WellnessCenterContext db, int userId, bool email, bool sms, bool push)
        {
            var pref = await db.NotificationPreferences.FirstOrDefaultAsync(p => p.UserId == userId);
            if (pref is null)
            {
                pref = new NotificationPreference { UserId = userId };
                db.NotificationPreferences.Add(pref);
            }

            pref.EmailEnabled = email;
            pref.SmsEnabled = sms;
            pref.PushEnabled = push;
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException) when (db.Entry(pref).State == EntityState.Added)
            {
                // A double click raced another insert for the same user; update the row that won.
                db.Entry(pref).State = EntityState.Detached;
                var existing = await db.NotificationPreferences.FirstAsync(p => p.UserId == userId);
                existing.EmailEnabled = email;
                existing.SmsEnabled = sms;
                existing.PushEnabled = push;
                await db.SaveChangesAsync();
            }
        }

        // ---- Announcements ----------------------------------------------------------------------------------

        public static async Task<(NotificationResult Result, int? AnnouncementId)> CreateAnnouncementAsync(
            WellnessCenterContext db, int actingUserId, AnnouncementInput input)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return (new NotificationResult(NotificationOutcome.NotAllowed, "Only a manager can send announcements."), null);
            }

            var title = input.Title?.Trim() ?? string.Empty;
            var message = input.Message?.Trim() ?? string.Empty;
            if (title.Length is < 3 or > 120)
            {
                return (new NotificationResult(NotificationOutcome.Invalid, "The title must be 3 to 120 characters."), null);
            }

            if (message.Length is < 5 or > 1000)
            {
                return (new NotificationResult(NotificationOutcome.Invalid, "The message must be 5 to 1000 characters."), null);
            }

            if (input.ExpiresAtUtc is DateTime expires && expires <= DateTime.UtcNow)
            {
                return (new NotificationResult(NotificationOutcome.Invalid, "The banner end time must be in the future."), null);
            }

            // An emergency uses every channel, ignores opt-outs and always shows as a banner.
            var emergency = input.IsEmergency;
            var announcement = new Announcement
            {
                Title = title,
                Message = message,
                Audience = input.Audience,
                SendEmail = emergency || input.SendEmail,
                SendSms = emergency || input.SendSms,
                SendPush = emergency || input.SendPush,
                ShowBanner = emergency || input.ShowBanner,
                IsEmergency = emergency,
                CreatedById = actingUserId,
                CreatedByName = await db.Staff.AsNoTracking().Where(s => s.UserId == actingUserId).Select(s => s.Name).FirstAsync(),
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = input.ExpiresAtUtc
            };

            var recipients = await ResolveAudienceAsync(db, input.Audience);
            var recipientIds = recipients.Select(r => r.UserId).ToList();
            var prefs = await db.NotificationPreferences.AsNoTracking()
                .Where(p => recipientIds.Contains(p.UserId))
                .ToDictionaryAsync(p => p.UserId);

            await using var transaction = await db.Database.BeginTransactionAsync();
            announcement.RecipientCount = recipients.Count;
            db.Announcements.Add(announcement);
            await db.SaveChangesAsync();

            var routing = new Routing(announcement.SendEmail, announcement.SendSms, announcement.SendPush, emergency, true);
            var category = emergency ? NotificationCategory.Emergency : NotificationCategory.Announcement;
            var subject = emergency ? $"EMERGENCY: {title}" : title;
            foreach (var recipient in recipients)
            {
                Build(db, recipient, prefs.GetValueOrDefault(recipient.UserId), category, subject, message,
                    "/notifications", null, routing, announcement.AnnouncementId);
            }

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return (new NotificationResult(NotificationOutcome.Done,
                $"{(emergency ? "Emergency broadcast" : "Announcement")} sent to {recipients.Count} recipient(s). Delivery records are below."),
                announcement.AnnouncementId);
        }

        // People without a login of their own (dependents) are reached through their guardian, so they are left out here.
        private static async Task<List<Contact>> ResolveAudienceAsync(WellnessCenterContext db, AnnouncementAudience audience)
        {
            var contacts = new List<Contact>();

            if (audience != AnnouncementAudience.Staff)
            {
                var guardianIds = await db.Households.AsNoTracking().Select(h => h.PrimaryGuardianId).ToListAsync();
                var members = db.Members.AsNoTracking()
                    .Where(m => m.LinkedHouseholdId == null || guardianIds.Contains(m.UserId));
                if (audience == AnnouncementAudience.ActiveMembers)
                {
                    members = members.Where(m => m.MembershipStatus == MemberMembershipStatus.Active);
                }

                contacts.AddRange(await members.Select(m => new Contact(m.UserId, m.Email, m.Phone)).ToListAsync());

                if (audience != AnnouncementAudience.ActiveMembers)
                {
                    contacts.AddRange(await db.HouseholdAccounts.AsNoTracking()
                        .Select(h => new Contact(h.UserId, h.Email, h.Phone)).ToListAsync());
                }
            }

            if (audience is AnnouncementAudience.Staff or AnnouncementAudience.Everyone)
            {
                contacts.AddRange(await db.Staff.AsNoTracking()
                    .Where(s => s.Status == StaffStatus.Active)
                    .Select(s => new Contact(s.UserId, s.Email, s.Phone)).ToListAsync());
            }

            return contacts.DistinctBy(c => c.UserId).ToList();
        }

        // Banners for every page: emergencies first, then newest.
        public static async Task<List<Announcement>> GetActiveBannersAsync(WellnessCenterContext db)
        {
            var now = DateTime.UtcNow;
            return await db.Announcements.AsNoTracking()
                .Where(a => (a.ShowBanner || a.IsEmergency) && a.RetractedAt == null && (a.ExpiresAt == null || a.ExpiresAt > now))
                .OrderByDescending(a => a.IsEmergency)
                .ThenByDescending(a => a.CreatedAt)
                .Take(5)
                .ToListAsync();
        }

        public static async Task<NotificationResult> RetractAsync(WellnessCenterContext db, int actingUserId, int announcementId)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return new NotificationResult(NotificationOutcome.NotAllowed, "Only a manager can remove an announcement banner.");
            }

            var updated = await db.Announcements
                .Where(a => a.AnnouncementId == announcementId && a.RetractedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.RetractedAt, (DateTime?)DateTime.UtcNow));

            return updated == 0
                ? new NotificationResult(NotificationOutcome.NotFound, "That announcement is already removed.")
                : new NotificationResult(NotificationOutcome.Done, "The banner was removed. Messages already sent stay in inboxes.");
        }

        public static async Task<List<AnnouncementRow>> GetAnnouncementsAsync(WellnessCenterContext db, int take = 30)
        {
            var announcements = await db.Announcements.AsNoTracking()
                .OrderByDescending(a => a.CreatedAt).Take(take).ToListAsync();
            var ids = announcements.Select(a => a.AnnouncementId).ToList();

            var counts = await (
                from d in db.NotificationDeliveries.AsNoTracking()
                join n in db.Notifications.AsNoTracking() on d.NotificationId equals n.NotificationId
                where n.AnnouncementId != null && ids.Contains(n.AnnouncementId.Value)
                group d by new { Id = n.AnnouncementId!.Value, d.Status } into g
                select new { g.Key.Id, g.Key.Status, Count = g.Count() }
            ).ToListAsync();

            var reads = await db.Notifications.AsNoTracking()
                .Where(n => n.AnnouncementId != null && ids.Contains(n.AnnouncementId.Value) && n.ReadAt != null)
                .GroupBy(n => n.AnnouncementId!.Value)
                .Select(g => new { Id = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Id, x => x.Count);

            int Count(int id, DeliveryStatus status) => counts.FirstOrDefault(c => c.Id == id && c.Status == status)?.Count ?? 0;

            return announcements.Select(a => new AnnouncementRow(
                a,
                Count(a.AnnouncementId, DeliveryStatus.Sent),
                Count(a.AnnouncementId, DeliveryStatus.Pending),
                Count(a.AnnouncementId, DeliveryStatus.Failed),
                Count(a.AnnouncementId, DeliveryStatus.Skipped),
                reads.GetValueOrDefault(a.AnnouncementId))).ToList();
        }

        // Delivery records for the manager: everything, one announcement, or just one status.
        public static async Task<List<DeliveryRow>> GetDeliveriesAsync(
            WellnessCenterContext db, int? announcementId = null, DeliveryStatus? status = null, DeliveryChannel? channel = null, int take = 300)
        {
            var query =
                from d in db.NotificationDeliveries.AsNoTracking()
                join n in db.Notifications.AsNoTracking() on d.NotificationId equals n.NotificationId
                join u in db.Users.AsNoTracking() on n.UserId equals u.UserId
                where (announcementId == null || n.AnnouncementId == announcementId)
                    && (status == null || d.Status == status)
                    && (channel == null || d.Channel == channel)
                orderby d.CreatedAt descending, d.DeliveryId descending
                select new DeliveryRow(d, u.Name, n.Subject, n.Category, n.AnnouncementId);

            return await query.Take(take).ToListAsync();
        }

        public static async Task<Dictionary<DeliveryStatus, int>> GetDeliveryTotalsAsync(WellnessCenterContext db) =>
            await db.NotificationDeliveries.AsNoTracking()
                .GroupBy(d => d.Status)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);
    }
}
