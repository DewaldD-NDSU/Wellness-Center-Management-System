using Bunit;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using WCTests.Infrastructure;
using WCTests.Notifications;
using static WCTests.Scheduling.SchedulingTestData;
using AnnouncementsPage = Wellness_Center_Management_System.Components.Pages.Announcements;

namespace WCTests.Pages;

[TestClass]
public sealed class AnnouncementsPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<AnnouncementsPage> Open(User user)
    {
        SignIn(user);
        var cut = Ctx.Render<AnnouncementsPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private async Task<(IRenderedComponent<AnnouncementsPage> Cut, Staff Manager)> OpenAsManagerAsync()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db, "Mia Manager");
        return (Open(manager), manager);
    }

    private static void Press(IRenderedComponent<AnnouncementsPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<AnnouncementsPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void Type(IRenderedComponent<AnnouncementsPage> cut, string selector, string value) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find(selector).Input(value)).GetAwaiter().GetResult(), Patience);

    private static void Pick(IRenderedComponent<AnnouncementsPage> cut, string selector, object value) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult(), Patience);

    private static void Fill(IRenderedComponent<AnnouncementsPage> cut, string title = "Pool maintenance", string message = "The pool is closed on Friday.")
    {
        Type(cut, "#title", title);
        Type(cut, "#text", message);
    }

    // An announcement with one notification per delivery status, so every badge and counter has something to show.
    private async Task<Announcement> SeedRowAsync(
        string title = "Seeded news", bool banner = true, bool emergency = false, DateTime? expiresAt = null, DateTime? retractedAt = null,
        Action<Announcement>? tweak = null, params DeliveryStatus[] statuses)
    {
        await using var db = NewContext();
        var announcement = await NotificationsTestData.AddAnnouncementAsync(db, title, banner, emergency, expiresAt: expiresAt, retractedAt: retractedAt);
        if (tweak is not null)
        {
            tweak(announcement);
            await db.SaveChangesAsync();
        }

        foreach (var status in statuses)
        {
            var recipient = await NotificationsTestData.AddMemberAsync(db);
            var notification = await NotificationsTestData.AddNotificationAsync(db, recipient.UserId, title, announcementId: announcement.AnnouncementId,
                readAt: status == DeliveryStatus.Sent ? DateTime.UtcNow : null);
            var delivery = await NotificationsTestData.AddDeliveryAsync(db, notification.NotificationId, status: status);
            if (status == DeliveryStatus.Failed)
            {
                delivery.LastAttemptAt = DateTime.UtcNow;
                delivery.LastError = "Mailbox unavailable";
                await db.SaveChangesAsync();
            }
        }

        return announcement;
    }

    [TestMethod]
    public async Task NonManager_IsToldOnlyManagersCanSend()
    {
        await using var db = NewContext();
        var desk = await AddFrontDeskAsync(db);

        var cut = Open(desk);

        StringAssert.Contains(cut.Markup, "Only managers can send announcements.");
        Assert.AreEqual(0, cut.FindAll("#title").Count);
    }

    [TestMethod]
    public async Task Manager_WithNothingSent_SeesTheEmptyState_AndSendIsDisabled()
    {
        var (cut, _) = await OpenAsManagerAsync();

        StringAssert.Contains(cut.Markup, "No announcements have been sent yet.");
        Assert.IsTrue(cut.Find("button.btn-primary").HasAttribute("disabled"));
    }

    [TestMethod]
    public async Task Send_ShowsAConfirmation_ThatCanBeCancelled()
    {
        var (cut, _) = await OpenAsManagerAsync();
        Pick(cut, "#audience", AnnouncementAudience.Staff.ToString());
        Fill(cut);

        Press(cut, "Send announcement");

        StringAssert.Contains(cut.Markup, "This will immediately send the announcement to");
        StringAssert.Contains(cut.Markup, "Staff");
        Press(cut, "Cancel");
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains("This will immediately send")));
    }

    [TestMethod]
    public async Task Send_Confirmed_SendsToMembers_AndListsTheAnnouncement()
    {
        await using (var db = NewContext())
        {
            await NotificationsTestData.AddMemberAsync(db, "Recipient One");
            await NotificationsTestData.AddMemberAsync(db, "Recipient Two");
        }

        var (cut, _) = await OpenAsManagerAsync();
        Fill(cut, "Holiday hours", "We close early on the holiday.");
        Pick(cut, "#chEmail", false);
        Pick(cut, "#chSms", true);
        Pick(cut, "#chPush", false);
        Pick(cut, "#chBanner", false);
        Press(cut, "Send announcement");
        Press(cut, "Yes, send it");

        WaitFor(cut, "Hide records");
        StringAssert.Contains(cut.Markup, "alert-success");
        StringAssert.Contains(cut.Markup, "In-app, Text");
        StringAssert.Contains(cut.Markup, "Not shown");
        Assert.IsTrue(string.IsNullOrEmpty(cut.Find("#title").GetAttribute("value")));
        await using var verify = NewContext();
        var saved = await verify.Announcements.SingleAsync();
        Assert.IsTrue(saved.SendSms);
        Assert.IsFalse(saved.SendEmail);
    }

    [TestMethod]
    public async Task Send_WithAnExpiryInTheFuture_ShowsTheEndTime()
    {
        var (cut, _) = await OpenAsManagerAsync();
        Fill(cut);
        Pick(cut, "#expires", DateTime.Now.AddDays(3).ToString("yyyy-MM-ddTHH:mm:ss"));
        Press(cut, "Send announcement");
        Press(cut, "Yes, send it");

        WaitFor(cut, "Showing until");
        await using var verify = NewContext();
        Assert.IsNotNull((await verify.Announcements.SingleAsync()).ExpiresAt);
    }

    [TestMethod]
    public async Task Send_WithAnExpiryInThePast_IsRefused()
    {
        var (cut, _) = await OpenAsManagerAsync();
        Fill(cut);
        Pick(cut, "#expires", DateTime.Now.AddDays(-1).ToString("yyyy-MM-ddTHH:mm:ss"));
        Press(cut, "Send announcement");
        Press(cut, "Yes, send it");

        WaitFor(cut, "The banner end time must be in the future.");
        StringAssert.Contains(cut.Markup, "alert-danger");
        await using var verify = NewContext();
        Assert.AreEqual(0, await verify.Announcements.CountAsync());
    }

    [TestMethod]
    public async Task Emergency_SwitchesTheFormIntoBroadcastMode()
    {
        var (cut, _) = await OpenAsManagerAsync();
        Fill(cut);
        Press(cut, "Send announcement");

        Pick(cut, "#emergency", true);

        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains("This will immediately send")));
        StringAssert.Contains(cut.Markup, "border-danger");
        Assert.IsTrue(cut.Find("#expires").HasAttribute("disabled"));
        Assert.IsTrue(cut.Find("#chEmail").HasAttribute("disabled"));
        Press(cut, "Send emergency broadcast");
        StringAssert.Contains(cut.Markup, "an emergency broadcast");
        StringAssert.Contains(cut.Markup, "ignoring their notification choices");
    }

    [TestMethod]
    public async Task Emergency_Confirmed_SendsAnEmergencyOnEveryChannel()
    {
        await using (var db = NewContext())
        {
            await NotificationsTestData.AddMemberAsync(db, "Alarmed Member", phone: "7015550101");
        }

        var (cut, _) = await OpenAsManagerAsync();
        Fill(cut, "Evacuate", "Leave the building now.");
        Pick(cut, "#emergency", true);
        Press(cut, "Send emergency broadcast");
        Press(cut, "Yes, send it");

        WaitFor(cut, "Hide records");
        StringAssert.Contains(cut.Markup, "Emergency");
        StringAssert.Contains(cut.Markup, "In-app, Email, Text, Push");
        await using var verify = NewContext();
        var saved = await verify.Announcements.SingleAsync();
        Assert.IsTrue(saved.IsEmergency && saved.SendSms && saved.ShowBanner);
    }

    [TestMethod]
    public async Task Send_ByAManagerWhoLostAccess_ShowsTheRefusal()
    {
        var (cut, manager) = await OpenAsManagerAsync();
        Fill(cut);
        Press(cut, "Send announcement");
        await using (var db = NewContext())
        {
            var row = await db.Staff.SingleAsync(s => s.UserId == manager.UserId);
            row.Role = "Front Desk Associate";
            await db.SaveChangesAsync();
        }

        Press(cut, "Yes, send it");

        WaitFor(cut, "Only a manager can send announcements.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task Table_ShowsEveryDeliveryCounter_AndTheAudienceAndChannels()
    {
        await SeedRowAsync("Mixed delivery", tweak: a => { a.Audience = AnnouncementAudience.ActiveMembers; a.SendEmail = true; a.SendPush = true; },
            statuses: new[] { DeliveryStatus.Sent, DeliveryStatus.Pending, DeliveryStatus.Failed, DeliveryStatus.Skipped });

        var (cut, _) = await OpenAsManagerAsync();

        StringAssert.Contains(cut.Markup, "Mixed delivery");
        StringAssert.Contains(cut.Markup, "1 sent");
        StringAssert.Contains(cut.Markup, "1 waiting");
        StringAssert.Contains(cut.Markup, "1 failed");
        StringAssert.Contains(cut.Markup, "1 not sent");
        StringAssert.Contains(cut.Markup, "1 read in-app");
        StringAssert.Contains(cut.Markup, "Active members");
        StringAssert.Contains(cut.Markup, "In-app, Email, Push");
        StringAssert.Contains(cut.Markup, "Retry failed");
    }

    [TestMethod]
    public async Task Table_NamesEachAudience()
    {
        await SeedRowAsync("To staff", tweak: a => a.Audience = AnnouncementAudience.Staff);
        await SeedRowAsync("To everyone", tweak: a => a.Audience = AnnouncementAudience.Everyone);
        await SeedRowAsync("To all members", tweak: a => a.Audience = AnnouncementAudience.AllMembers);

        var (cut, _) = await OpenAsManagerAsync();

        var text = cut.Markup;
        StringAssert.Contains(text, "Staff<br");
        StringAssert.Contains(text, "Everyone<br");
        StringAssert.Contains(text, "All members<br");
    }

    [TestMethod]
    public async Task Table_ShowsEachBannerStatus()
    {
        await SeedRowAsync("Not a banner", banner: false);
        await SeedRowAsync("Taken down", retractedAt: DateTime.UtcNow.AddHours(-1));
        await SeedRowAsync("Over already", expiresAt: DateTime.UtcNow.AddHours(-2));
        await SeedRowAsync("Ends soon", expiresAt: DateTime.UtcNow.AddDays(1));
        await SeedRowAsync("Open ended");

        var (cut, _) = await OpenAsManagerAsync();

        StringAssert.Contains(cut.Markup, "Not shown");
        StringAssert.Contains(cut.Markup, "Removed");
        StringAssert.Contains(cut.Markup, "Ended");
        StringAssert.Contains(cut.Markup, "Showing until");
        StringAssert.Contains(cut.Markup, ">Showing<");
        Assert.AreEqual(2, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Remove banner"));
    }

    [TestMethod]
    public async Task Records_ToggleShowsEachDeliveryWithItsStatus()
    {
        await SeedRowAsync("Detailed", statuses: new[] { DeliveryStatus.Sent, DeliveryStatus.Failed, DeliveryStatus.Skipped, DeliveryStatus.Pending });
        var (cut, _) = await OpenAsManagerAsync();

        Press(cut, "Records");

        WaitFor(cut, "Mailbox unavailable");
        StringAssert.Contains(cut.Markup, "text-bg-success");
        StringAssert.Contains(cut.Markup, "text-bg-danger");
        StringAssert.Contains(cut.Markup, "text-bg-light border");
        StringAssert.Contains(cut.Markup, "text-bg-secondary");
        StringAssert.Contains(cut.Markup, "—");
        Press(cut, "Hide records");
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains("Mailbox unavailable")));
    }

    [TestMethod]
    public async Task RemoveBanner_RetractsTheAnnouncement()
    {
        var announcement = await SeedRowAsync("Retract me");
        var (cut, _) = await OpenAsManagerAsync();

        Press(cut, "Remove banner");

        WaitFor(cut, "The banner was removed.");
        await using var verify = NewContext();
        Assert.IsNotNull((await verify.Announcements.SingleAsync(a => a.AnnouncementId == announcement.AnnouncementId)).RetractedAt);
        cut.WaitForAssertion(() => Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Remove banner")));
    }

    [TestMethod]
    public async Task RemoveBanner_WhenAlreadyRemovedElsewhere_SaysSo()
    {
        var announcement = await SeedRowAsync("Retracted twice");
        var (cut, _) = await OpenAsManagerAsync();
        await using (var db = NewContext())
        {
            var row = await db.Announcements.SingleAsync(a => a.AnnouncementId == announcement.AnnouncementId);
            row.RetractedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        Press(cut, "Remove banner");

        WaitFor(cut, "That announcement is already removed.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task Retry_RequeuesFailedDeliveries()
    {
        await SeedRowAsync("Retry me", statuses: new[] { DeliveryStatus.Failed });
        var (cut, _) = await OpenAsManagerAsync();

        Press(cut, "Retry failed");

        WaitFor(cut, "queued to be sent again");
        await using var verify = NewContext();
        Assert.AreEqual(0, await verify.NotificationDeliveries.CountAsync(d => d.Status == DeliveryStatus.Failed));
    }

    [TestMethod]
    public async Task Retry_WhenNothingFailsAnymore_SaysThereIsNothingToRetry()
    {
        await SeedRowAsync("Fixed meanwhile", statuses: new[] { DeliveryStatus.Failed });
        var (cut, _) = await OpenAsManagerAsync();
        await using (var db = NewContext())
        {
            await db.NotificationDeliveries.ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DeliveryStatus.Sent));
        }

        Press(cut, "Retry failed");

        WaitFor(cut, "There is nothing to retry.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }
}
