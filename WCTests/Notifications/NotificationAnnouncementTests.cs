using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Billing;
using WCTests.Infrastructure;

namespace WCTests.Notifications;

// Manager announcements and emergency broadcasts: audiences, banners, and the delivery reports.
[TestClass]
public sealed class NotificationAnnouncementTests : DbTestBase
{
    private sealed record Scene(
        Staff Manager, Staff Desk, Staff OnLeave, Member Standalone, Member Inactive, Member Guardian, Member Dependent, HouseholdAccount Household);

    private async Task<Scene> SeedAudienceAsync()
    {
        await using var db = NewContext();
        var manager = await BillingTestData.AddManagerAsync(db, "Mia Manager");
        var desk = await BillingTestData.AddFrontDeskAsync(db, "Dana Desk");
        var onLeave = await BillingTestData.AddStaffAsync(db, "Front Desk Associate", StaffStatus.OnLeave, "Lee Leave");
        var standalone = await NotificationsTestData.AddMemberAsync(db, "Alex Standalone");
        var inactive = await NotificationsTestData.AddMemberAsync(db, "Ivy Inactive", status: MemberMembershipStatus.Inactive);
        var guardian = await NotificationsTestData.AddMemberAsync(db, "Gail Guardian");
        var household = await BillingTestData.AddHouseholdAsync(db, guardian.UserId);
        guardian.LinkedHouseholdId = household.HouseholdId;
        await db.SaveChangesAsync();
        var dependent = await NotificationsTestData.AddMemberAsync(db, "Dev Dependent", householdId: household.HouseholdId);
        var account = await BillingTestData.AddHouseholdAccountAsync(db, household.HouseholdId, guardian.UserId);
        return new Scene(manager, desk, onLeave, standalone, inactive, guardian, dependent, account);
    }

    private static AnnouncementInput Input(
        string title = "Pool closed", string message = "The pool is closed today.", AnnouncementAudience audience = AnnouncementAudience.AllMembers,
        bool email = true, bool sms = false, bool push = true, bool banner = true, bool emergency = false, DateTime? expires = null) =>
        new(title, message, audience, email, sms, push, banner, emergency, expires);

    private async Task<(NotificationResult Result, int? Id)> CreateAsync(int actingUserId, AnnouncementInput input)
    {
        await using var db = NewContext();
        return await NotificationService.CreateAnnouncementAsync(db, actingUserId, input);
    }

    private async Task<List<int>> RecipientIdsAsync(int announcementId)
    {
        await using var db = NewContext();
        return await db.Notifications.AsNoTracking().Where(n => n.AnnouncementId == announcementId).Select(n => n.UserId).OrderBy(i => i).ToListAsync();
    }

    // ---- Creating ------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Create_ByANonManager_IsNotAllowed()
    {
        var scene = await SeedAudienceAsync();

        var (result, id) = await CreateAsync(scene.Desk.UserId, Input());

        Assert.AreEqual(NotificationOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only a manager can send announcements.", result.Message);
        Assert.IsNull(id);
    }

    [TestMethod]
    [DataRow("ab", "The message is long enough", "The title must be 3 to 120 characters.")]
    [DataRow("   ", "The message is long enough", "The title must be 3 to 120 characters.")]
    [DataRow(null, "The message is long enough", "The title must be 3 to 120 characters.")]
    [DataRow("Fine title", "four", "The message must be 5 to 1000 characters.")]
    [DataRow("Fine title", null, "The message must be 5 to 1000 characters.")]
    public async Task Create_WithTooShortOrMissingText_IsInvalid(string? title, string? message, string expected)
    {
        var scene = await SeedAudienceAsync();

        var (result, id) = await CreateAsync(scene.Manager.UserId, Input(title!, message!));

        Assert.AreEqual(NotificationOutcome.Invalid, result.Outcome);
        Assert.AreEqual(expected, result.Message);
        Assert.IsNull(id);
    }

    [TestMethod]
    public async Task Create_WithTooLongText_IsInvalid()
    {
        var scene = await SeedAudienceAsync();

        var longTitle = await CreateAsync(scene.Manager.UserId, Input(title: new string('t', 121)));
        var longMessage = await CreateAsync(scene.Manager.UserId, Input(message: new string('m', 1001)));

        Assert.AreEqual(NotificationOutcome.Invalid, longTitle.Result.Outcome);
        Assert.AreEqual("The title must be 3 to 120 characters.", longTitle.Result.Message);
        Assert.AreEqual(NotificationOutcome.Invalid, longMessage.Result.Outcome);
        Assert.AreEqual("The message must be 5 to 1000 characters.", longMessage.Result.Message);
    }

    [TestMethod]
    public async Task Create_AtTheLengthLimits_IsAccepted()
    {
        var scene = await SeedAudienceAsync();

        var shortest = await CreateAsync(scene.Manager.UserId, Input("abc", "12345"));
        var longest = await CreateAsync(scene.Manager.UserId, Input(new string('t', 120), new string('m', 1000)));

        Assert.AreEqual(NotificationOutcome.Done, shortest.Result.Outcome);
        Assert.AreEqual(NotificationOutcome.Done, longest.Result.Outcome);
    }

    [TestMethod]
    public async Task Create_WithABannerEndTimeInThePast_IsInvalid()
    {
        var scene = await SeedAudienceAsync();

        var (result, id) = await CreateAsync(scene.Manager.UserId, Input(expires: DateTime.UtcNow.AddMinutes(-1)));

        Assert.AreEqual(NotificationOutcome.Invalid, result.Outcome);
        Assert.AreEqual("The banner end time must be in the future.", result.Message);
        Assert.IsNull(id);
        await using var db = NewContext();
        Assert.AreEqual(0, await db.Announcements.CountAsync());
    }

    [TestMethod]
    public async Task Create_SavesTheAnnouncementAndSendsItToAllMembersAndHouseholdLogins()
    {
        var scene = await SeedAudienceAsync();
        var expires = DateTime.UtcNow.AddDays(2);

        var (result, id) = await CreateAsync(scene.Manager.UserId, Input("  Pool closed  ", "  The pool is closed today.  ", expires: expires));

        Assert.AreEqual(NotificationOutcome.Done, result.Outcome);
        Assert.AreEqual("Announcement sent to 4 recipient(s). Delivery records are below.", result.Message);
        await using var db = NewContext();
        var announcement = await db.Announcements.SingleAsync();
        Assert.AreEqual(id, announcement.AnnouncementId);
        Assert.AreEqual("Pool closed", announcement.Title);
        Assert.AreEqual("The pool is closed today.", announcement.Message);
        Assert.AreEqual(scene.Manager.UserId, announcement.CreatedById);
        Assert.AreEqual("Mia Manager", announcement.CreatedByName);
        Assert.AreEqual(4, announcement.RecipientCount);
        Assert.IsTrue(announcement.SendEmail);
        Assert.IsFalse(announcement.SendSms);
        Assert.IsTrue(announcement.SendPush);
        Assert.IsTrue(announcement.ShowBanner);
        Assert.IsFalse(announcement.IsEmergency);
        Assert.IsNotNull(announcement.ExpiresAt);

        var recipients = await RecipientIdsAsync(id!.Value);
        var expected = new[] { scene.Standalone.UserId, scene.Inactive.UserId, scene.Guardian.UserId, scene.Household.UserId }.OrderBy(i => i).ToList();
        CollectionAssert.AreEqual(expected, recipients);
        Assert.IsFalse(recipients.Contains(scene.Dependent.UserId));
    }

    [TestMethod]
    public async Task Create_BuildsTheNotificationsWithTheAnnouncementDetails()
    {
        var scene = await SeedAudienceAsync();

        var (_, id) = await CreateAsync(scene.Manager.UserId, Input());

        await using var db = NewContext();
        var note = (await NotificationsTestData.NotificationsForAsync(db, scene.Standalone.UserId)).Single();
        Assert.AreEqual(NotificationCategory.Announcement, note.Category);
        Assert.AreEqual("Pool closed", note.Subject);
        Assert.AreEqual("The pool is closed today.", note.Body);
        Assert.AreEqual("/notifications", note.LinkUrl);
        Assert.AreEqual(id, note.AnnouncementId);
        Assert.IsFalse(note.IsEmergency);
        Assert.AreEqual(2, note.Deliveries.Count);
        Assert.IsTrue(note.Deliveries.All(d => d.Status == DeliveryStatus.Pending));
    }

    [TestMethod]
    public async Task Create_ForActiveMembers_LeavesOutInactiveMembersAndHouseholdLogins()
    {
        var scene = await SeedAudienceAsync();

        var (result, id) = await CreateAsync(scene.Manager.UserId, Input(audience: AnnouncementAudience.ActiveMembers));

        StringAssert.Contains(result.Message, "2 recipient(s)");
        CollectionAssert.AreEquivalent(new[] { scene.Standalone.UserId, scene.Guardian.UserId }, await RecipientIdsAsync(id!.Value));
    }

    [TestMethod]
    public async Task Create_ForStaff_ReachesOnlyActiveStaff()
    {
        var scene = await SeedAudienceAsync();

        var (_, id) = await CreateAsync(scene.Manager.UserId, Input(audience: AnnouncementAudience.Staff));

        CollectionAssert.AreEquivalent(new[] { scene.Manager.UserId, scene.Desk.UserId }, await RecipientIdsAsync(id!.Value));
    }

    [TestMethod]
    public async Task Create_ForEveryone_ReachesMembersHouseholdLoginsAndStaff()
    {
        var scene = await SeedAudienceAsync();

        var (result, id) = await CreateAsync(scene.Manager.UserId, Input(audience: AnnouncementAudience.Everyone));

        StringAssert.Contains(result.Message, "6 recipient(s)");
        var recipients = await RecipientIdsAsync(id!.Value);
        CollectionAssert.DoesNotContain(recipients, scene.OnLeave.UserId);
        CollectionAssert.DoesNotContain(recipients, scene.Dependent.UserId);
        Assert.AreEqual(6, recipients.Count);
    }

    [TestMethod]
    public async Task Create_RespectsEachRecipientsChannelPreferences()
    {
        var scene = await SeedAudienceAsync();
        await using (var db = NewContext())
        {
            await NotificationsTestData.AddPreferenceAsync(db, scene.Standalone.UserId, email: false, sms: false, push: true);
        }

        await CreateAsync(scene.Manager.UserId, Input(email: true, sms: true, push: true));

        await using var check = NewContext();
        var optedOut = (await NotificationsTestData.NotificationsForAsync(check, scene.Standalone.UserId)).Single();
        var email = optedOut.Deliveries.Single(d => d.Channel == DeliveryChannel.Email);
        Assert.AreEqual(DeliveryStatus.Skipped, email.Status);
        Assert.AreEqual("Opted out of this channel.", email.LastError);
        Assert.AreEqual(DeliveryStatus.Skipped, optedOut.Deliveries.Single(d => d.Channel == DeliveryChannel.Sms).Status);
        Assert.AreEqual(DeliveryStatus.Pending, optedOut.Deliveries.Single(d => d.Channel == DeliveryChannel.Push).Status);
    }

    [TestMethod]
    public async Task Create_ForAnEmergency_UsesEveryChannelIgnoresOptOutsAndShowsABanner()
    {
        var scene = await SeedAudienceAsync();
        await using (var db = NewContext())
        {
            await NotificationsTestData.AddPreferenceAsync(db, scene.Standalone.UserId, email: false, sms: false, push: false);
        }

        var (result, id) = await CreateAsync(scene.Manager.UserId, Input(email: false, sms: false, push: false, banner: false, emergency: true));

        Assert.AreEqual(NotificationOutcome.Done, result.Outcome);
        StringAssert.StartsWith(result.Message, "Emergency broadcast sent to 4 recipient(s)");
        await using var check = NewContext();
        var announcement = await check.Announcements.SingleAsync();
        Assert.IsTrue(announcement.IsEmergency);
        Assert.IsTrue(announcement.SendEmail && announcement.SendSms && announcement.SendPush && announcement.ShowBanner);

        var note = (await NotificationsTestData.NotificationsForAsync(check, scene.Standalone.UserId)).Single();
        Assert.AreEqual(NotificationCategory.Emergency, note.Category);
        Assert.IsTrue(note.IsEmergency);
        Assert.AreEqual("EMERGENCY: Pool closed", note.Subject);
        Assert.AreEqual(3, note.Deliveries.Count);
        Assert.AreEqual(DeliveryStatus.Pending, note.Deliveries.Single(d => d.Channel == DeliveryChannel.Email).Status);
        var sms = note.Deliveries.Single(d => d.Channel == DeliveryChannel.Sms);
        Assert.AreEqual(DeliveryStatus.Skipped, sms.Status);
        Assert.AreEqual("No phone number on file.", sms.LastError);
        Assert.AreEqual(id, note.AnnouncementId);
    }

    // ---- Banners -------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetActiveBanners_ShowsOnlyLiveBannersEmergenciesFirstThenNewest()
    {
        var now = DateTime.UtcNow;
        await using (var db = NewContext())
        {
            await NotificationsTestData.AddAnnouncementAsync(db, "older banner", createdAt: now.AddHours(-3));
            await NotificationsTestData.AddAnnouncementAsync(db, "newer banner", createdAt: now.AddHours(-1));
            await NotificationsTestData.AddAnnouncementAsync(db, "old emergency", banner: false, emergency: true, createdAt: now.AddHours(-5));
            await NotificationsTestData.AddAnnouncementAsync(db, "no banner", banner: false);
            await NotificationsTestData.AddAnnouncementAsync(db, "retracted", retractedAt: now);
            await NotificationsTestData.AddAnnouncementAsync(db, "expired", expiresAt: now.AddMinutes(-1));
            await NotificationsTestData.AddAnnouncementAsync(db, "expires later", expiresAt: now.AddDays(1), createdAt: now.AddHours(-2));
        }

        await using var context = NewContext();
        var banners = await NotificationService.GetActiveBannersAsync(context);

        CollectionAssert.AreEqual(
            new[] { "old emergency", "newer banner", "expires later", "older banner" }, banners.Select(b => b.Title).ToArray());
    }

    [TestMethod]
    public async Task GetActiveBanners_ShowsAtMostFive()
    {
        await using (var db = NewContext())
        {
            for (var i = 0; i < 7; i++)
            {
                await NotificationsTestData.AddAnnouncementAsync(db, $"banner {i}", createdAt: DateTime.UtcNow.AddMinutes(-i));
            }
        }

        await using var context = NewContext();

        Assert.AreEqual(5, (await NotificationService.GetActiveBannersAsync(context)).Count);
    }

    [TestMethod]
    public async Task Retract_ByANonManager_IsNotAllowed()
    {
        int deskId, announcementId;
        await using (var db = NewContext())
        {
            deskId = (await BillingTestData.AddFrontDeskAsync(db)).UserId;
            announcementId = (await NotificationsTestData.AddAnnouncementAsync(db)).AnnouncementId;
        }

        await using var context = NewContext();
        var result = await NotificationService.RetractAsync(context, deskId, announcementId);

        Assert.AreEqual(NotificationOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual("Only a manager can remove an announcement banner.", result.Message);
    }

    [TestMethod]
    public async Task Retract_RemovesTheBannerOnceAndKeepsTheMessages()
    {
        int managerId, announcementId, userId;
        await using (var db = NewContext())
        {
            managerId = (await BillingTestData.AddManagerAsync(db)).UserId;
            userId = (await NotificationsTestData.AddMemberAsync(db)).UserId;
            announcementId = (await NotificationsTestData.AddAnnouncementAsync(db)).AnnouncementId;
            await NotificationsTestData.AddNotificationAsync(db, userId, announcementId: announcementId);
        }

        await using (var context = NewContext())
        {
            var first = await NotificationService.RetractAsync(context, managerId, announcementId);
            var second = await NotificationService.RetractAsync(context, managerId, announcementId);
            var missing = await NotificationService.RetractAsync(context, managerId, 424242);

            Assert.AreEqual(NotificationOutcome.Done, first.Outcome);
            StringAssert.Contains(first.Message, "The banner was removed");
            Assert.AreEqual(NotificationOutcome.NotFound, second.Outcome);
            Assert.AreEqual("That announcement is already removed.", second.Message);
            Assert.AreEqual(NotificationOutcome.NotFound, missing.Outcome);
        }

        await using var check = NewContext();
        Assert.IsNotNull((await check.Announcements.SingleAsync()).RetractedAt);
        Assert.AreEqual(0, (await NotificationService.GetActiveBannersAsync(check)).Count);
        Assert.AreEqual(1, await check.Notifications.CountAsync());
    }

    // ---- Reports -------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetAnnouncements_CountsDeliveriesByStatusAndReadMessages()
    {
        int olderId, newerId;
        await using (var db = NewContext())
        {
            var user = await NotificationsTestData.AddMemberAsync(db);
            var older = await NotificationsTestData.AddAnnouncementAsync(db, "older", createdAt: DateTime.UtcNow.AddHours(-2));
            var newer = await NotificationsTestData.AddAnnouncementAsync(db, "newer", createdAt: DateTime.UtcNow);
            olderId = older.AnnouncementId;
            newerId = newer.AnnouncementId;
            var read = await NotificationsTestData.AddNotificationAsync(db, user.UserId, announcementId: olderId, readAt: DateTime.UtcNow);
            var unread = await NotificationsTestData.AddNotificationAsync(db, user.UserId, announcementId: olderId);
            await NotificationsTestData.AddNotificationAsync(db, user.UserId);
            await NotificationsTestData.AddDeliveryAsync(db, read.NotificationId, DeliveryChannel.Email, DeliveryStatus.Sent);
            await NotificationsTestData.AddDeliveryAsync(db, read.NotificationId, DeliveryChannel.Push, DeliveryStatus.Failed);
            await NotificationsTestData.AddDeliveryAsync(db, unread.NotificationId, DeliveryChannel.Email, DeliveryStatus.Pending);
            await NotificationsTestData.AddDeliveryAsync(db, unread.NotificationId, DeliveryChannel.Sms, DeliveryStatus.Skipped);
            await NotificationsTestData.AddDeliveryAsync(db, unread.NotificationId, DeliveryChannel.Push, DeliveryStatus.Sent);
        }

        await using var context = NewContext();
        var rows = await NotificationService.GetAnnouncementsAsync(context);

        Assert.AreEqual(2, rows.Count);
        Assert.AreEqual(newerId, rows[0].Announcement.AnnouncementId);
        Assert.AreEqual(0, rows[0].Sent + rows[0].Pending + rows[0].Failed + rows[0].Skipped + rows[0].Read);
        var row = rows[1];
        Assert.AreEqual(olderId, row.Announcement.AnnouncementId);
        Assert.AreEqual(2, row.Sent);
        Assert.AreEqual(1, row.Pending);
        Assert.AreEqual(1, row.Failed);
        Assert.AreEqual(1, row.Skipped);
        Assert.AreEqual(1, row.Read);
    }

    [TestMethod]
    public async Task GetAnnouncements_HonoursTheTakeLimit()
    {
        await using (var db = NewContext())
        {
            await NotificationsTestData.AddAnnouncementAsync(db, "one", createdAt: DateTime.UtcNow.AddHours(-3));
            await NotificationsTestData.AddAnnouncementAsync(db, "two", createdAt: DateTime.UtcNow.AddHours(-2));
            await NotificationsTestData.AddAnnouncementAsync(db, "three", createdAt: DateTime.UtcNow.AddHours(-1));
        }

        await using var context = NewContext();
        var rows = await NotificationService.GetAnnouncementsAsync(context, take: 2);

        CollectionAssert.AreEqual(new[] { "three", "two" }, rows.Select(r => r.Announcement.Title).ToArray());
    }

    [TestMethod]
    public async Task GetDeliveries_ReturnsRowsNewestFirstAndFiltersThem()
    {
        int announcementId;
        await using (var db = NewContext())
        {
            var pat = await NotificationsTestData.AddMemberAsync(db, "Pat Member");
            var sam = await NotificationsTestData.AddMemberAsync(db, "Sam Member");
            var announcement = await NotificationsTestData.AddAnnouncementAsync(db);
            announcementId = announcement.AnnouncementId;
            var linked = await NotificationsTestData.AddNotificationAsync(db, pat.UserId, "Linked subject", NotificationCategory.Announcement, announcementId: announcementId);
            var plain = await NotificationsTestData.AddNotificationAsync(db, sam.UserId, "Plain subject", NotificationCategory.Billing);
            var now = DateTime.UtcNow;
            await NotificationsTestData.AddDeliveryAsync(db, linked.NotificationId, DeliveryChannel.Email, DeliveryStatus.Sent, createdAt: now.AddMinutes(-3));
            await NotificationsTestData.AddDeliveryAsync(db, linked.NotificationId, DeliveryChannel.Sms, DeliveryStatus.Failed, createdAt: now.AddMinutes(-2));
            await NotificationsTestData.AddDeliveryAsync(db, plain.NotificationId, DeliveryChannel.Email, DeliveryStatus.Failed, createdAt: now.AddMinutes(-1));
        }

        await using var context = NewContext();
        var all = await NotificationService.GetDeliveriesAsync(context);
        var byAnnouncement = await NotificationService.GetDeliveriesAsync(context, announcementId: announcementId);
        var failed = await NotificationService.GetDeliveriesAsync(context, status: DeliveryStatus.Failed);
        var email = await NotificationService.GetDeliveriesAsync(context, channel: DeliveryChannel.Email);
        var failedEmail = await NotificationService.GetDeliveriesAsync(context, status: DeliveryStatus.Failed, channel: DeliveryChannel.Email);
        var limited = await NotificationService.GetDeliveriesAsync(context, take: 1);

        Assert.AreEqual(3, all.Count);
        Assert.AreEqual("Sam Member", all[0].Recipient);
        Assert.AreEqual("Plain subject", all[0].Subject);
        Assert.AreEqual(NotificationCategory.Billing, all[0].Category);
        Assert.IsNull(all[0].AnnouncementId);
        Assert.AreEqual(announcementId, all[2].AnnouncementId);
        Assert.AreEqual("Pat Member", all[2].Recipient);
        Assert.AreEqual(2, byAnnouncement.Count);
        Assert.AreEqual(2, failed.Count);
        Assert.AreEqual(2, email.Count);
        Assert.AreEqual(1, failedEmail.Count);
        Assert.AreEqual("Sam Member", failedEmail[0].Recipient);
        Assert.AreEqual(1, limited.Count);
    }

    [TestMethod]
    public async Task GetDeliveryTotals_CountsDeliveriesByStatus()
    {
        await using (var db = NewContext())
        {
            var user = await NotificationsTestData.AddMemberAsync(db);
            var note = await NotificationsTestData.AddNotificationAsync(db, user.UserId);
            await NotificationsTestData.AddDeliveryAsync(db, note.NotificationId, DeliveryChannel.Email, DeliveryStatus.Sent);
            await NotificationsTestData.AddDeliveryAsync(db, note.NotificationId, DeliveryChannel.Sms, DeliveryStatus.Sent);
            await NotificationsTestData.AddDeliveryAsync(db, note.NotificationId, DeliveryChannel.Push, DeliveryStatus.Failed);
        }

        await using var context = NewContext();
        var totals = await NotificationService.GetDeliveryTotalsAsync(context);

        Assert.AreEqual(2, totals.Count);
        Assert.AreEqual(2, totals[DeliveryStatus.Sent]);
        Assert.AreEqual(1, totals[DeliveryStatus.Failed]);
    }

    [TestMethod]
    public async Task GetDeliveryTotals_WhenThereAreNoDeliveries_IsEmpty()
    {
        await using var context = NewContext();

        Assert.AreEqual(0, (await NotificationService.GetDeliveryTotalsAsync(context)).Count);
    }
}
