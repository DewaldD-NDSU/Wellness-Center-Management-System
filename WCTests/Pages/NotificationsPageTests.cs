using Bunit;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Components.Pages;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Accounts;
using WCTests.Infrastructure;

namespace WCTests.Pages;

[TestClass]
public sealed class NotificationsPageTests : PageTestBase
{
    [TestMethod]
    public async Task Page_ForANewMember_ShowsTheEmptyInboxAndSavesPreferences()
    {
        await using var db = NewContext();
        var member = await AccountsTestData.AddMemberAsync(db);
        SignIn(member);

        var cut = Ctx.Render<Wellness_Center_Management_System.Components.Pages.Notifications>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."));

        StringAssert.Contains(cut.Markup, "have any notifications yet.");
        cut.Find("#prefSms").Change(true);
        cut.Find("button.btn-primary").Click();

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Your notification choices were saved."));
        await using var check = NewContext();
        Assert.IsTrue((await check.NotificationPreferences.SingleAsync(p => p.UserId == member.UserId)).SmsEnabled);
    }
}
