using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;
using static WCTests.Accounts.AccountsTestData;
using UserAdminPage = Wellness_Center_Management_System.Components.Pages.UserAdmin;

namespace WCTests.Pages;

[TestClass]
public sealed class UserAdminPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<UserAdminPage> Open()
    {
        var cut = Ctx.Render<UserAdminPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private async Task<Staff> SignInAdminAsync()
    {
        await using var db = NewContext();
        var admin = await AddAdminAsync(db, name: "Ada Admin");
        SignIn(admin);
        return admin;
    }

    private static void Press(IRenderedComponent<UserAdminPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void PressInRow(IRenderedComponent<UserAdminPage> cut, string rowText, string text) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("tbody tr").First(r => r.TextContent.Contains(rowText))
            .QuerySelectorAll("button").First(b => b.TextContent.Trim() == text).Click()).GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<UserAdminPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void WaitForGone(IRenderedComponent<UserAdminPage> cut, string text) =>
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains(text), $"'{text}' should be gone"), Patience);

    private static void Choose(IRenderedComponent<UserAdminPage> cut, string selector, string value) =>
        cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult();

    // Search and reason bind on oninput; the create form binds on onchange.
    private static void Type(IRenderedComponent<UserAdminPage> cut, string selector, string value) =>
        cut.InvokeAsync(() =>
        {
            var element = cut.Find(selector);
            if (selector.StartsWith("input[placeholder='Full name']") || selector.StartsWith("input[placeholder='Email']"))
            {
                element.Change(value);
            }
            else
            {
                element.Input(value);
            }
        }).GetAwaiter().GetResult();

    private static void Manage(IRenderedComponent<UserAdminPage> cut, string name) => PressInRow(cut, name, "Manage");

    private static void GiveReason(IRenderedComponent<UserAdminPage> cut, string reason = "Approved by the board") =>
        Type(cut, "#reason", reason);

    private static IReadOnlyList<string> RowTexts(IRenderedComponent<UserAdminPage> cut) =>
        cut.FindAll("tbody tr").Select(r => r.QuerySelectorAll("td")[0].TextContent.Trim()).ToList();

    [TestMethod]
    public void AnonymousVisitor_IsToldOnlyAnAdministratorCanManageAccounts()
    {
        SignOut();

        var cut = Open();

        StringAssert.Contains(cut.Markup, "Only an administrator can manage accounts.");
        Assert.AreEqual(0, cut.FindAll("table").Count);
    }

    [TestMethod]
    public async Task Manager_IsNotAnAdministrator()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));

        var cut = Open();

        StringAssert.Contains(cut.Markup, "Only an administrator can manage accounts.");
    }

    [TestMethod]
    public async Task Administrator_SeesEveryKindOfAccount_WithPhoneAndCardMasked()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddMemberAsync(db, "Mia Member", status: MemberMembershipStatus.Active, phone: "7015550123", accessCard: "CARD123456");
            await AddStaffAsync(db, "Front Desk Associate", StaffStatus.OnLeave, "Fred Front");
            await AddHouseholdAccountAsync(db, HouseholdAccountStatus.Suspended, "Hal Household");
            await AddPlainUserAsync(db, "Pat Plain");
            await AddMemberAsync(db, "Dee Dependent", AccountEmail.ForDependent("Dee Dependent", 1), MemberMembershipStatus.Inactive);
        }

        var cut = Open();

        var mia = cut.FindAll("tbody tr").First(r => r.TextContent.Contains("Mia Member")).TextContent;
        StringAssert.Contains(mia, "••••••0123");
        StringAssert.Contains(mia, "••••••3456");
        Assert.IsFalse(mia.Contains("7015550123"));
        StringAssert.Contains(mia, "—", "a member has no staff role");
        StringAssert.Contains(cut.FindAll("tbody tr").First(r => r.TextContent.Contains("Fred Front")).TextContent, "Front Desk Associate");
        StringAssert.Contains(cut.Markup, "No email (dependent)");
        StringAssert.Contains(cut.Markup, "text-bg-success");
        StringAssert.Contains(cut.Markup, "text-bg-danger");
        StringAssert.Contains(cut.Markup, "text-bg-warning");
        Assert.AreEqual(7, cut.FindAll("tbody tr").Count, "admin, member, staff, household login and its guardian, plain user, dependent");
        Assert.IsFalse(cut.Markup.Contains("No accounts match."));
    }

    [TestMethod]
    public async Task Search_ByNameOrEmail_FiltersTheTable_AndEnterRunsIt()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddMemberAsync(db, "Alice Anders", "alice@find.test");
            await AddMemberAsync(db, "Bob Brown", "bob@other.test");
        }

        var cut = Open();
        Type(cut, "input[placeholder^='Search']", "alice");
        Assert.AreEqual(3, cut.FindAll("tbody tr").Count, "typing alone does not search");

        cut.InvokeAsync(() => cut.Find("input[placeholder^='Search']").KeyDown(new KeyboardEventArgs { Key = "a" })).GetAwaiter().GetResult();
        Assert.AreEqual(3, cut.FindAll("tbody tr").Count, "other keys do not search");

        cut.InvokeAsync(() => cut.Find("input[placeholder^='Search']").KeyDown(new KeyboardEventArgs { Key = "Enter" })).GetAwaiter().GetResult();
        cut.WaitForAssertion(() => CollectionAssert.AreEqual(new[] { "Alice Anders" }, RowTexts(cut).ToArray()), Patience);

        Type(cut, "input[placeholder^='Search']", "other.test");
        Press(cut, "Search");
        cut.WaitForAssertion(() => CollectionAssert.AreEqual(new[] { "Bob Brown" }, RowTexts(cut).ToArray()), Patience);

        Type(cut, "input[placeholder^='Search']", "nobody-matches");
        Press(cut, "Search");
        WaitFor(cut, "No accounts match.");
    }

    [TestMethod]
    public async Task TypeFilter_ShowsOnlyThatKindOfAccount()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddMemberAsync(db, "Mia Member");
            await AddHouseholdAccountAsync(db, name: "Hal Household");
        }

        var cut = Open();
        cut.InvokeAsync(() => cut.FindAll("select")[0].Change("HouseholdAccount")).GetAwaiter().GetResult();
        Press(cut, "Search");

        cut.WaitForAssertion(() => CollectionAssert.AreEqual(new[] { "Hal Household" }, RowTexts(cut).ToArray()), Patience);
    }

    [TestMethod]
    public async Task RolesTab_ShowsThePermissionMatrixWithStaffCounts()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddManagerAsync(db);
            await AddManagerAsync(db);
        }

        var cut = Open();
        Press(cut, "Roles and permissions");

        WaitFor(cut, "Permissions are granted by role.");
        foreach (var role in RoleCatalog.All)
        {
            StringAssert.Contains(cut.Markup, role.Name);
            StringAssert.Contains(cut.Markup, role.Description);
        }

        StringAssert.Contains(cut.Markup, "2 staff");
        StringAssert.Contains(cut.Markup, "✓");
        Assert.IsFalse(cut.Markup.Contains("not in the list"));
    }

    [TestMethod]
    public async Task RolesTab_WarnsAboutStaffWithAnUnlistedRole()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddStaffAsync(db, "Janitor Supreme", name: "Larry Legacy");
        }

        var cut = Open();
        Press(cut, "Roles and permissions");

        WaitFor(cut, "These staff have a role that is not in the list");
        StringAssert.Contains(cut.Markup, "Larry Legacy (Janitor Supreme)");
    }

    [TestMethod]
    public async Task AccountsTab_CanBeReturnedTo()
    {
        await SignInAdminAsync();
        var cut = Open();
        Press(cut, "Roles and permissions");
        WaitFor(cut, "Permissions are granted by role.");

        Press(cut, "Accounts");

        WaitForGone(cut, "Permissions are granted by role.");
        Assert.AreEqual(1, cut.FindAll("tbody tr").Count);
    }

    [TestMethod]
    public async Task NewStaffAccount_FormOpensAndCancels()
    {
        await SignInAdminAsync();
        var cut = Open();

        Press(cut, "New staff account");
        Assert.AreEqual(1, cut.FindAll("input[placeholder='Full name']").Count);

        Press(cut, "Cancel");
        Assert.AreEqual(0, cut.FindAll("input[placeholder='Full name']").Count);
    }

    [TestMethod]
    public async Task CreateStaff_ShowsTheTemporaryPasswordOnce_AndTheLoginWorks()
    {
        await SignInAdminAsync();
        var cut = Open();
        Press(cut, "New staff account");

        Type(cut, "input[placeholder='Full name']", "  New Hire  ");
        Type(cut, "input[placeholder='Email']", "newhire@work.test");
        Choose(cut, ".card select", "Personal Trainer");
        Press(cut, "Create");

        WaitFor(cut, "Account created for New Hire.");
        StringAssert.Contains(cut.Markup, "Temporary password for New Hire:");
        var password = cut.Find("code").TextContent;
        Assert.AreEqual(12, password.Length);
        Assert.AreEqual(0, cut.FindAll("input[placeholder='Full name']").Count, "the form closes");
        Assert.IsTrue(cut.Find(".alert-success").TextContent.Contains("Account created"));
        await using var db = NewContext();
        var hired = await db.Staff.AsNoTracking().SingleAsync(s => s.Email == "newhire@work.test");
        Assert.AreEqual("Personal Trainer", hired.Role);
        Assert.AreEqual(PasswordVerificationResult.Success, Hasher.VerifyHashedPassword(hired, hired.PasswordHash!, password));
        Assert.IsTrue(RowTexts(cut).Contains("New Hire"));

        Press(cut, "New staff account");
        Assert.AreEqual("", cut.Find("input[placeholder='Full name']").GetAttribute("value") ?? "", "the form starts blank again");
    }

    [TestMethod]
    [DataRow("A", "ok@work.test", "Enter the person's name.")]
    [DataRow("New Hire", "not-an-email", "Enter a valid email address.")]
    public async Task CreateStaff_WithBadInput_ShowsTheProblem_AndKeepsTheForm(string name, string email, string expected)
    {
        await SignInAdminAsync();
        var cut = Open();
        Press(cut, "New staff account");

        Type(cut, "input[placeholder='Full name']", name);
        Type(cut, "input[placeholder='Email']", email);
        Press(cut, "Create");

        WaitFor(cut, expected);
        Assert.IsTrue(cut.Find(".alert-danger").TextContent.Contains(expected));
        Assert.AreEqual(1, cut.FindAll("input[placeholder='Full name']").Count);
        Assert.AreEqual(0, cut.FindAll("code").Count);
    }

    [TestMethod]
    public async Task CreateStaff_WithAnExistingEmail_IsRefused()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddMemberAsync(db, "Taken", "taken@work.test");
        }

        var cut = Open();
        Press(cut, "New staff account");
        Type(cut, "input[placeholder='Full name']", "New Hire");
        Type(cut, "input[placeholder='Email']", "taken@work.test");
        Press(cut, "Create");

        WaitFor(cut, "An account with that email already exists.");
    }

    [TestMethod]
    public async Task Manage_OpensTheDetailCard_ForStaff_WithRoleAndStatusChoices()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddStaffAsync(db, "Fitness Instructor", name: "Ivy Instructor");
        }

        var cut = Open();
        Manage(cut, "Ivy Instructor");

        Assert.AreEqual("Fitness Instructor", cut.Find("#role").GetAttribute("value"));
        CollectionAssert.AreEqual(new[] { "Active", "OnLeave", "Inactive" },
            cut.Find("#status").QuerySelectorAll("option").Select(o => o.TextContent.Trim()).ToArray());
        Assert.AreEqual("Active", cut.Find("#status").GetAttribute("value"));
        Assert.IsTrue(cut.FindAll("tbody tr").Any(r => r.ClassList.Contains("table-active") && r.TextContent.Contains("Ivy Instructor")));
    }

    [TestMethod]
    public async Task Manage_ForAMember_OffersNoRoleAndOnlyActiveOrInactive()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddMemberAsync(db, "Mia Member");
        }

        var cut = Open();
        Manage(cut, "Mia Member");

        Assert.AreEqual(0, cut.FindAll("#role").Count);
        CollectionAssert.AreEqual(new[] { "Active", "Inactive" },
            cut.Find("#status").QuerySelectorAll("option").Select(o => o.TextContent.Trim()).ToArray());
    }

    [TestMethod]
    public async Task Manage_ForAHouseholdAccount_OffersSuspended()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddHouseholdAccountAsync(db, name: "Hal Household");
        }

        var cut = Open();
        Manage(cut, "Hal Household");

        CollectionAssert.AreEqual(new[] { "Active", "Suspended", "Inactive" },
            cut.Find("#status").QuerySelectorAll("option").Select(o => o.TextContent.Trim()).ToArray());
    }

    [TestMethod]
    public async Task Manage_ForStaffWithAnUnlistedRole_PreselectsTheDefaultRole()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddStaffAsync(db, "Janitor Supreme", name: "Larry Legacy");
        }

        var cut = Open();
        Manage(cut, "Larry Legacy");

        Assert.AreEqual("Manager", cut.Find("#role").GetAttribute("value"));
    }

    [TestMethod]
    public async Task Manage_AnotherRow_SwitchesTheCard_AndClearsTheReasonAndMessage()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddStaffAsync(db, "Fitness Instructor", name: "Ivy Instructor");
            await AddStaffAsync(db, "Personal Trainer", name: "Tom Trainer");
        }

        var cut = Open();
        Manage(cut, "Ivy Instructor");
        Press(cut, "Change role");
        WaitFor(cut, "Give a reason for the change");

        Manage(cut, "Tom Trainer");

        WaitForGone(cut, "Give a reason for the change");
        Assert.AreEqual("Personal Trainer", cut.Find("#role").GetAttribute("value"));
        Assert.AreEqual("", cut.Find("#reason").GetAttribute("value") ?? "");
        StringAssert.Contains(cut.Find("h2.h5").TextContent, "Tom Trainer");
    }

    [TestMethod]
    public async Task ChangeRole_WithoutAReason_AsksForOne()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddStaffAsync(db, "Fitness Instructor", name: "Ivy Instructor");
        }

        var cut = Open();
        Manage(cut, "Ivy Instructor");
        Choose(cut, "#role", "Manager");
        Press(cut, "Change role");

        WaitFor(cut, "Give a reason for the change (at least 5 characters).");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
    }

    [TestMethod]
    public async Task ChangeRole_WithAReason_UpdatesTheRoleAndTheTable()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddStaffAsync(db, "Fitness Instructor", name: "Ivy Instructor");
        }

        var cut = Open();
        Manage(cut, "Ivy Instructor");
        Choose(cut, "#role", "Manager");
        GiveReason(cut, "Promoted to lead");
        Press(cut, "Change role");

        WaitFor(cut, "Ivy Instructor is now Manager.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-success"));
        await using var db2 = NewContext();
        Assert.AreEqual("Manager", (await db2.Staff.AsNoTracking().SingleAsync(s => s.Name == "Ivy Instructor")).Role);
        StringAssert.Contains(cut.FindAll("tbody tr").First(r => r.TextContent.Contains("Ivy Instructor")).TextContent, "Manager");
    }

    [TestMethod]
    public async Task ChangeRole_ToTheRoleTheyAlreadyHave_IsRefused()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddStaffAsync(db, "Fitness Instructor", name: "Ivy Instructor");
        }

        var cut = Open();
        Manage(cut, "Ivy Instructor");
        GiveReason(cut);
        Press(cut, "Change role");

        WaitFor(cut, "They already have that role.");
    }

    [TestMethod]
    public async Task ChangeRole_OfYourOwnAdministratorRole_IsRefused()
    {
        await SignInAdminAsync();
        var cut = Open();
        Manage(cut, "Ada Admin");
        Choose(cut, "#role", "Manager");
        GiveReason(cut);

        Press(cut, "Change role");

        WaitFor(cut, "You can't remove your own administrator role.");
    }

    [TestMethod]
    public async Task ChangeRole_WhenTheTargetWasDeletedMeanwhile_SaysOnlyStaffHaveRoles()
    {
        await SignInAdminAsync();
        await using var db = NewContext();
        var target = await AddStaffAsync(db, "Fitness Instructor", name: "Ivy Instructor");
        var cut = Open();
        Manage(cut, "Ivy Instructor");
        Choose(cut, "#role", "Manager");
        GiveReason(cut);
        await db.Staff.Where(s => s.UserId == target.UserId).ExecuteDeleteAsync();

        Press(cut, "Change role");

        WaitFor(cut, "Only staff accounts have roles.");
    }

    [TestMethod]
    public async Task SetStatus_OfStaff_ToOnLeave_UpdatesTheBadge_AndKeepsTheCardOpen()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddStaffAsync(db, "Fitness Instructor", name: "Ivy Instructor");
        }

        var cut = Open();
        Manage(cut, "Ivy Instructor");
        Choose(cut, "#status", "OnLeave");
        GiveReason(cut, "Parental leave");
        Press(cut, "Apply");

        WaitFor(cut, "Ivy Instructor is now OnLeave.");
        StringAssert.Contains(cut.FindAll("tbody tr").First(r => r.TextContent.Contains("Ivy Instructor")).InnerHtml, "text-bg-warning");
        Assert.AreEqual(1, cut.FindAll("#status").Count, "the card stays open on the same account");
    }

    [TestMethod]
    public async Task SetStatus_OfAMember_ToInactive_ThenBackToActive()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddMemberAsync(db, "Mia Member");
        }

        var cut = Open();
        Manage(cut, "Mia Member");
        Choose(cut, "#status", "Inactive");
        GiveReason(cut);
        Press(cut, "Apply");
        WaitFor(cut, "Mia Member is now Inactive.");

        Choose(cut, "#status", "Active");
        Press(cut, "Apply");

        WaitFor(cut, "Mia Member is now Active.");
    }

    [TestMethod]
    public async Task SetStatus_OfAHouseholdAccount_ToSuspended()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddHouseholdAccountAsync(db, name: "Hal Household");
        }

        var cut = Open();
        Manage(cut, "Hal Household");
        Choose(cut, "#status", "Suspended");
        GiveReason(cut);
        Press(cut, "Apply");

        WaitFor(cut, "Hal Household is now Suspended.");
    }

    [TestMethod]
    public async Task SetStatus_ToTheSameStatus_IsRefused()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddMemberAsync(db, "Mia Member");
        }

        var cut = Open();
        Manage(cut, "Mia Member");
        GiveReason(cut);
        Press(cut, "Apply");

        WaitFor(cut, "The account is already Active.");
    }

    [TestMethod]
    public async Task SetStatus_ToInactive_OnYourOwnAccount_IsRefused()
    {
        await SignInAdminAsync();
        var cut = Open();
        Manage(cut, "Ada Admin");
        Choose(cut, "#status", "Inactive");
        GiveReason(cut);

        Press(cut, "Apply");

        WaitFor(cut, "You can't deactivate your own account.");
    }

    [TestMethod]
    public async Task SetStatus_WithoutAReason_AsksForOne()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddMemberAsync(db, "Mia Member");
        }

        var cut = Open();
        Manage(cut, "Mia Member");
        Choose(cut, "#status", "Inactive");
        Press(cut, "Apply");

        WaitFor(cut, "Give a reason for the change (at least 5 characters).");
    }

    [TestMethod]
    public async Task SetStatus_OfAPlainUser_ExplainsItHasNoStatus()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddPlainUserAsync(db, "Pat Plain");
        }

        var cut = Open();
        Manage(cut, "Pat Plain");
        Choose(cut, "#status", "Inactive");
        GiveReason(cut);
        Press(cut, "Apply");

        WaitFor(cut, "That kind of account has no status.");
    }

    [TestMethod]
    public async Task SetStatus_WhenTheAccountWasDeletedMeanwhile_SaysSo()
    {
        await SignInAdminAsync();
        await using var db = NewContext();
        var member = await AddMemberAsync(db, "Mia Member");
        var cut = Open();
        Manage(cut, "Mia Member");
        Choose(cut, "#status", "Inactive");
        GiveReason(cut);
        await db.Users.Where(u => u.UserId == member.UserId).ExecuteDeleteAsync();

        Press(cut, "Apply");

        WaitFor(cut, "That account no longer exists.");
    }

    [TestMethod]
    public async Task ResetPassword_ShowsATemporaryPasswordForThatPerson()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddMemberAsync(db, "Mia Member");
        }

        var cut = Open();
        Manage(cut, "Mia Member");
        GiveReason(cut, "Forgot it at the desk");
        Press(cut, "Reset password");

        WaitFor(cut, "Password reset for Mia Member.");
        StringAssert.Contains(cut.Markup, "Temporary password for Mia Member:");
        var password = cut.Find("code").TextContent;
        await using var check = NewContext();
        var member = await check.Members.AsNoTracking().SingleAsync();
        Assert.AreEqual(PasswordVerificationResult.Success, Hasher.VerifyHashedPassword(member, member.PasswordHash!, password));
    }

    [TestMethod]
    public async Task ResetPassword_WithoutAReason_ShowsNoPassword()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddMemberAsync(db, "Mia Member");
        }

        var cut = Open();
        Manage(cut, "Mia Member");
        Press(cut, "Reset password");

        WaitFor(cut, "Give a reason for the reset (at least 5 characters).");
        Assert.AreEqual(0, cut.FindAll("code").Count);
    }

    [TestMethod]
    public async Task ResetPassword_OnYourOwnAccount_IsRefused()
    {
        await SignInAdminAsync();
        var cut = Open();
        Manage(cut, "Ada Admin");
        GiveReason(cut);

        Press(cut, "Reset password");

        WaitFor(cut, "Use Change Password to change your own password.");
    }

    [TestMethod]
    public async Task ResetPassword_WhenTheAccountWasDeletedMeanwhile_SaysSo()
    {
        await SignInAdminAsync();
        await using var db = NewContext();
        var member = await AddMemberAsync(db, "Mia Member");
        var cut = Open();
        Manage(cut, "Mia Member");
        GiveReason(cut);
        await db.Users.Where(u => u.UserId == member.UserId).ExecuteDeleteAsync();

        Press(cut, "Reset password");

        WaitFor(cut, "That account no longer exists.");
    }

    [TestMethod]
    public async Task TheTemporaryPassword_IsClearedByTheNextAction()
    {
        await SignInAdminAsync();
        await using (var db = NewContext())
        {
            await AddMemberAsync(db, "Mia Member");
        }

        var cut = Open();
        Manage(cut, "Mia Member");
        GiveReason(cut);
        Press(cut, "Reset password");
        WaitFor(cut, "Temporary password for");

        Press(cut, "Apply");

        WaitForGone(cut, "Temporary password for");
    }

    [TestMethod]
    public async Task Actions_AfterTheAdministratorLostAccess_AreRefused()
    {
        var admin = await SignInAdminAsync();
        await using var db = NewContext();
        await AddStaffAsync(db, "Fitness Instructor", name: "Ivy Instructor");
        var cut = Open();
        Manage(cut, "Ivy Instructor");
        Choose(cut, "#role", "Manager");
        GiveReason(cut);
        await db.Staff.Where(s => s.UserId == admin.UserId).ExecuteUpdateAsync(u => u.SetProperty(s => s.Role, "Front Desk Associate"));

        Press(cut, "Change role");
        WaitFor(cut, "Only an administrator can do that.");

        Press(cut, "Apply");
        WaitFor(cut, "Only an administrator can do that.");
        Press(cut, "Reset password");
        WaitFor(cut, "Only an administrator can do that.");
    }
}
