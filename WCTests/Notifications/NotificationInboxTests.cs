using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Notifications;

// What a person sees in their inbox, marking messages read, and their channel preferences.
[TestClass]
public sealed class NotificationInboxTests : DbTestBase
{
    private async Task<(int Pat, int Sam)> SeedUsersAsync()
    {
        await using var db = NewContext();
        var pat = await NotificationsTestData.AddMemberAsync(db, "Pat Member");
        var sam = await NotificationsTestData.AddMemberAsync(db, "Sam Member");
        return (pat.UserId, sam.UserId);
    }

    [TestMethod]
    public async Task GetInbox_ReturnsOnlyThePersonsMessagesNewestFirst()
    {
        var (pat, sam) = await SeedUsersAsync();
        int oldest, newest, sameTimeFirst, sameTimeSecond;
        await using (var db = NewContext())
        {
            var now = DateTime.UtcNow;
            oldest = (await NotificationsTestData.AddNotificationAsync(db, pat, "oldest", createdAt: now.AddHours(-3))).NotificationId;
            newest = (await NotificationsTestData.AddNotificationAsync(db, pat, "newest", createdAt: now)).NotificationId;
            sameTimeFirst = (await NotificationsTestData.AddNotificationAsync(db, pat, "tie-a", createdAt: now.AddHours(-1))).NotificationId;
            sameTimeSecond = (await NotificationsTestData.AddNotificationAsync(db, pat, "tie-b", createdAt: now.AddHours(-1))).NotificationId;
            await NotificationsTestData.AddNotificationAsync(db, sam, "someone else");
        }

        await using var context = NewContext();
        var inbox = await NotificationService.GetInboxAsync(context, pat);

        CollectionAssert.AreEqual(new[] { newest, sameTimeSecond, sameTimeFirst, oldest }, inbox.Select(n => n.NotificationId).ToArray());
    }

    [TestMethod]
    public async Task GetInbox_IncludesTheDeliveries()
    {
        var (pat, _) = await SeedUsersAsync();
        await using (var db = NewContext())
        {
            var note = await NotificationsTestData.AddNotificationAsync(db, pat);
            await NotificationsTestData.AddDeliveryAsync(db, note.NotificationId, DeliveryChannel.Email);
            await NotificationsTestData.AddDeliveryAsync(db, note.NotificationId, DeliveryChannel.Push);
        }

        await using var context = NewContext();
        var inbox = await NotificationService.GetInboxAsync(context, pat);

        Assert.AreEqual(2, inbox.Single().Deliveries.Count);
    }

    [TestMethod]
    public async Task GetInbox_UnreadOnly_LeavesOutReadMessages()
    {
        var (pat, _) = await SeedUsersAsync();
        await using (var db = NewContext())
        {
            await NotificationsTestData.AddNotificationAsync(db, pat, "read", readAt: DateTime.UtcNow);
            await NotificationsTestData.AddNotificationAsync(db, pat, "unread");
        }

        await using var context = NewContext();
        var all = await NotificationService.GetInboxAsync(context, pat);
        var unread = await NotificationService.GetInboxAsync(context, pat, unreadOnly: true);

        Assert.AreEqual(2, all.Count);
        Assert.AreEqual("unread", unread.Single().Subject);
    }

    [TestMethod]
    public async Task GetInbox_HonoursTheTakeLimit()
    {
        var (pat, _) = await SeedUsersAsync();
        await using (var db = NewContext())
        {
            for (var i = 0; i < 4; i++)
            {
                await NotificationsTestData.AddNotificationAsync(db, pat, $"n{i}", createdAt: DateTime.UtcNow.AddMinutes(-i));
            }
        }

        await using var context = NewContext();
        var inbox = await NotificationService.GetInboxAsync(context, pat, take: 2);

        Assert.AreEqual(2, inbox.Count);
        Assert.AreEqual("n0", inbox[0].Subject);
    }

    [TestMethod]
    public async Task CountUnread_CountsOnlyThePersonsUnreadMessages()
    {
        var (pat, sam) = await SeedUsersAsync();
        await using (var db = NewContext())
        {
            await NotificationsTestData.AddNotificationAsync(db, pat);
            await NotificationsTestData.AddNotificationAsync(db, pat);
            await NotificationsTestData.AddNotificationAsync(db, pat, readAt: DateTime.UtcNow);
            await NotificationsTestData.AddNotificationAsync(db, sam);
        }

        await using var context = NewContext();

        Assert.AreEqual(2, await NotificationService.CountUnreadAsync(context, pat));
        Assert.AreEqual(0, await NotificationService.CountUnreadAsync(context, 424242));
    }

    [TestMethod]
    public async Task MarkRead_MarksOnlyTheChosenMessage()
    {
        var (pat, _) = await SeedUsersAsync();
        int first, second;
        await using (var db = NewContext())
        {
            first = (await NotificationsTestData.AddNotificationAsync(db, pat)).NotificationId;
            second = (await NotificationsTestData.AddNotificationAsync(db, pat)).NotificationId;
        }

        await using (var context = NewContext())
        {
            await NotificationService.MarkReadAsync(context, pat, first);
        }

        await using var check = NewContext();
        Assert.IsNotNull((await check.Notifications.FindAsync(first))!.ReadAt);
        Assert.IsNull((await check.Notifications.FindAsync(second))!.ReadAt);
    }

    [TestMethod]
    public async Task MarkRead_ForAnotherPersonsMessage_ChangesNothing()
    {
        var (pat, sam) = await SeedUsersAsync();
        int patsMessage;
        await using (var db = NewContext())
        {
            patsMessage = (await NotificationsTestData.AddNotificationAsync(db, pat)).NotificationId;
        }

        await using (var context = NewContext())
        {
            await NotificationService.MarkReadAsync(context, sam, patsMessage);
        }

        await using var check = NewContext();
        Assert.IsNull((await check.Notifications.FindAsync(patsMessage))!.ReadAt);
    }

    [TestMethod]
    public async Task MarkRead_KeepsTheOriginalTimeWhenAlreadyRead()
    {
        var (pat, _) = await SeedUsersAsync();
        var readAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        int id;
        await using (var db = NewContext())
        {
            id = (await NotificationsTestData.AddNotificationAsync(db, pat, readAt: readAt)).NotificationId;
        }

        await using (var context = NewContext())
        {
            await NotificationService.MarkReadAsync(context, pat, id);
        }

        await using var check = NewContext();
        Assert.AreEqual(readAt, (await check.Notifications.FindAsync(id))!.ReadAt);
    }

    [TestMethod]
    public async Task MarkAllRead_MarksEveryUnreadMessageForThatPersonOnly()
    {
        var (pat, sam) = await SeedUsersAsync();
        var earlier = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        int alreadyRead, samsMessage;
        await using (var db = NewContext())
        {
            await NotificationsTestData.AddNotificationAsync(db, pat);
            await NotificationsTestData.AddNotificationAsync(db, pat);
            alreadyRead = (await NotificationsTestData.AddNotificationAsync(db, pat, readAt: earlier)).NotificationId;
            samsMessage = (await NotificationsTestData.AddNotificationAsync(db, sam)).NotificationId;
        }

        await using (var context = NewContext())
        {
            await NotificationService.MarkAllReadAsync(context, pat);
        }

        await using var check = NewContext();
        Assert.AreEqual(0, await NotificationService.CountUnreadAsync(check, pat));
        Assert.AreEqual(1, await NotificationService.CountUnreadAsync(check, sam));
        Assert.AreEqual(earlier, (await check.Notifications.FindAsync(alreadyRead))!.ReadAt);
        Assert.IsNull((await check.Notifications.FindAsync(samsMessage))!.ReadAt);
    }

    // ---- Preferences --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetPreference_WithoutARow_ReturnsTheDefaults()
    {
        await using var context = NewContext();

        var preference = await NotificationService.GetPreferenceAsync(context, 777);

        Assert.AreEqual(777, preference.UserId);
        Assert.IsTrue(preference.EmailEnabled);
        Assert.IsFalse(preference.SmsEnabled);
        Assert.IsTrue(preference.PushEnabled);
        Assert.AreEqual(0, await context.NotificationPreferences.CountAsync());
    }

    [TestMethod]
    public async Task GetPreference_ReturnsTheSavedChoices()
    {
        var (pat, _) = await SeedUsersAsync();
        await using (var db = NewContext())
        {
            await NotificationsTestData.AddPreferenceAsync(db, pat, email: false, sms: true, push: false);
        }

        await using var context = NewContext();
        var preference = await NotificationService.GetPreferenceAsync(context, pat);

        Assert.IsFalse(preference.EmailEnabled);
        Assert.IsTrue(preference.SmsEnabled);
        Assert.IsFalse(preference.PushEnabled);
    }

    [TestMethod]
    public async Task SavePreference_CreatesARowThenUpdatesIt()
    {
        var (pat, _) = await SeedUsersAsync();

        await using (var context = NewContext())
        {
            await NotificationService.SavePreferenceAsync(context, pat, false, true, false);
        }

        await using (var check = NewContext())
        {
            var created = await check.NotificationPreferences.SingleAsync();
            Assert.AreEqual(pat, created.UserId);
            Assert.IsFalse(created.EmailEnabled);
            Assert.IsTrue(created.SmsEnabled);
            Assert.IsFalse(created.PushEnabled);
        }

        await using (var context = NewContext())
        {
            await NotificationService.SavePreferenceAsync(context, pat, true, false, true);
        }

        await using var final = NewContext();
        var updated = await final.NotificationPreferences.SingleAsync();
        Assert.IsTrue(updated.EmailEnabled);
        Assert.IsFalse(updated.SmsEnabled);
        Assert.IsTrue(updated.PushEnabled);
    }
}
