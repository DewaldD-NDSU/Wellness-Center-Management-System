using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using WCTests.Accounts;
using WCTests.Infrastructure;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;

namespace WCTests.Pages;

// The three statically rendered forms: Log in, Sign up and Change password.
[TestClass]
public class AuthPagesTests : PageHarness
{
    private const string Password = "Str0ng!Password1";

    private static readonly Type LoginPage = WebAssembly.GetTypes().First(t => t.Name == "Login");
    private static readonly Type RegisterPage = WebAssembly.GetTypes().First(t => t.Name == "Register");
    private static readonly Type ChangePasswordPage = WebAssembly.GetTypes().First(t => t.Name == "ChangePassword");

    private IRenderedComponent<ContainerFragment> Open(Type page, string? query = null)
    {
        if (query is not null) Ctx.Services.GetService<NavigationManager>()!.NavigateTo("/page" + query);
        return Render(page, new Dictionary<string, object>());
    }

    private static void Fill(IRenderedComponent<ContainerFragment> cut, string id, string value) => cut.Find("#" + id).Change(value);

    private static void Submit(IRenderedComponent<ContainerFragment> cut) => cut.Find("form").Submit();

    private async Task<User> AddUserWithPasswordAsync(string type, string? email = null, bool active = true)
    {
        await using var db = NewContext();
        User user = type switch
        {
            "Staff" => await AccountsTestData.AddStaffAsync(db, RoleCatalog.Manager, active ? StaffStatus.Active : StaffStatus.Inactive, email: email),
            "Household" => await AccountsTestData.AddHouseholdAccountAsync(db, active ? HouseholdAccountStatus.Active : HouseholdAccountStatus.Inactive),
            _ => await AccountsTestData.AddMemberAsync(db, email: email, status: active ? MemberMembershipStatus.Active : MemberMembershipStatus.Inactive)
        };
        await using var write = NewContext();
        var tracked = await write.Users.FirstAsync(u => u.UserId == user.UserId);
        tracked.PasswordHash = AccountsTestData.Hasher.HashPassword(tracked, Password);
        await write.SaveChangesAsync();
        return tracked;
    }

    private string Destination => new Uri(Ctx.Services.GetService<NavigationManager>()!.Uri).PathAndQuery;

    // ---- Log in ----

    [TestMethod]
    public void Login_ShowsTheFormAndASignUpLink()
    {
        var cut = Open(LoginPage);

        Assert.AreEqual(1, cut.FindAll("form").Count);
        Assert.AreEqual("register", cut.Find("a[href^='register']").GetAttribute("href"));
    }

    [TestMethod]
    public void Login_WithoutAnyInput_ShowsValidationMessages()
    {
        var cut = Open(LoginPage);

        Submit(cut);

        Assert.IsTrue(cut.FindAll(".validation-message").Count >= 1);
    }

    [TestMethod]
    public void Login_WithANonEmailAddress_ShowsAValidationMessage()
    {
        var cut = Open(LoginPage);
        Fill(cut, "email", "not-an-email");
        Fill(cut, "password", "x");

        Submit(cut);

        Assert.IsTrue(cut.FindAll(".validation-message").Count >= 1);
    }

    [TestMethod]
    public async Task Login_ForAnUnknownEmail_ShowsTheGenericMessageAndAuditsIt()
    {
        var cut = Open(LoginPage);
        Fill(cut, "email", "nobody@example.com");
        Fill(cut, "password", Password);

        Submit(cut);

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Invalid email or password."));
        await using var db = NewContext();
        var entry = await db.AuditLogs.SingleAsync(a => a.Action == AuditActions.LoginFailed);
        StringAssert.Contains(entry.Details, "No account with this email.");
        Assert.IsFalse(HttpContext.Items.ContainsKey("signed-in"));
    }

    [TestMethod]
    public async Task Login_WithTheWrongPassword_ShowsTheSameMessage()
    {
        var user = await AddUserWithPasswordAsync("Member");
        var cut = Open(LoginPage);
        Fill(cut, "email", user.Email);
        Fill(cut, "password", "Wrong!Password9");

        Submit(cut);

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Invalid email or password."));
        await using var db = NewContext();
        StringAssert.Contains((await db.AuditLogs.SingleAsync(a => a.Action == AuditActions.LoginFailed)).Details, "Wrong password.");
    }

    [TestMethod]
    public async Task Login_ForAnAccountWithoutAPassword_ShowsTheGenericMessage()
    {
        await using var db = NewContext();
        var member = await AccountsTestData.AddMemberAsync(db);
        var cut = Open(LoginPage);
        Fill(cut, "email", member.Email);
        Fill(cut, "password", Password);

        Submit(cut);

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Invalid email or password."));
    }

    [TestMethod]
    public async Task Login_ForADeactivatedAccount_IsRefusedAfterThePasswordIsChecked()
    {
        var user = await AddUserWithPasswordAsync("Member", active: false);
        var cut = Open(LoginPage);
        Fill(cut, "email", user.Email);
        Fill(cut, "password", Password);

        Submit(cut);

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "This account has been deactivated."));
        Assert.IsFalse(HttpContext.Items.ContainsKey("signed-in"));
    }

    [TestMethod]
    public async Task Login_AfterTooManyFailures_LocksTheAddressOut()
    {
        var user = await AddUserWithPasswordAsync("Member");
        var attempts = FacilityRules.Int(SettingCatalog.MaxFailedLogins);
        for (var i = 0; i < attempts; i++)
        {
            var cut = Open(LoginPage);
            Fill(cut, "email", user.Email);
            Fill(cut, "password", "Wrong!Password9");
            Submit(cut);
            cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Invalid email or password."));
            ResetContext(null);
        }

        var locked = Open(LoginPage);
        Fill(locked, "email", user.Email);
        Fill(locked, "password", Password);
        Submit(locked);

        locked.WaitForAssertion(() => StringAssert.Contains(locked.Markup, "Too many failed sign-in attempts. Try again in about"));
        Assert.IsFalse(HttpContext.Items.ContainsKey("signed-in"));
        await using var db = NewContext();
        Assert.AreEqual(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.LoginLockedOut));
    }

    [TestMethod]
    [DataRow("Member", "/customer-portal")]
    [DataRow("Household", "/customer-portal")]
    [DataRow("Staff", "/")]
    public async Task Login_Succeeds_AndSendsEachKindOfAccountToItsHome(string kind, string home)
    {
        var user = await AddUserWithPasswordAsync(kind);
        var cut = Open(LoginPage);
        Fill(cut, "email", user.Email);
        Fill(cut, "password", Password);

        Submit(cut);

        cut.WaitForAssertion(() => Assert.IsTrue(HttpContext.Items.ContainsKey("signed-in")));
        cut.WaitForAssertion(() => Assert.AreEqual(home, Destination));
        var principal = (ClaimsPrincipal)HttpContext.Items["signed-in"]!;
        Assert.AreEqual(user.UserId.ToString(), principal.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        await using var db = NewContext();
        Assert.AreEqual(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.LoginSucceeded));
    }

    [TestMethod]
    public async Task Login_WithALocalReturnUrl_GoesThere()
    {
        var user = await AddUserWithPasswordAsync("Member");
        var cut = Open(LoginPage, "?ReturnUrl=%2Fclasses");
        Fill(cut, "email", user.Email);
        Fill(cut, "password", Password);
        StringAssert.Contains(cut.Find("a[href^='register']").GetAttribute("href")!, "ReturnUrl=%2Fclasses");

        Submit(cut);

        cut.WaitForAssertion(() => Assert.AreEqual("/classes", Destination));
    }

    [TestMethod]
    public async Task Login_WithAnExternalReturnUrl_IgnoresItAndGoesHome()
    {
        var user = await AddUserWithPasswordAsync("Staff");
        var cut = Open(LoginPage, "?ReturnUrl=https%3A%2F%2Fevil.example%2F");
        Fill(cut, "email", user.Email);
        Fill(cut, "password", Password);

        Submit(cut);

        cut.WaitForAssertion(() => Assert.AreEqual("/", Destination));
    }

    // ---- Sign up ----

    private static void FillRegistration(IRenderedComponent<ContainerFragment> cut, string email, string? name = "Riley Newcomer",
        string dob = "1990-05-17", string password = Password, string confirm = Password, string phone = "", bool consent = true)
    {
        Fill(cut, "name", name ?? "");
        Fill(cut, "email", email);
        Fill(cut, "dob", dob);
        Fill(cut, "phone", phone);
        Fill(cut, "password", password);
        Fill(cut, "confirm", confirm);
        cut.Find("#consent").Change(consent);
    }

    [TestMethod]
    public void Register_ShowsTheFormTheTermsAndALoginLink()
    {
        var cut = Open(RegisterPage);

        Assert.AreEqual(1, cut.FindAll("form").Count);
        StringAssert.Contains(cut.Markup, "Terms of Service");
        Assert.AreEqual("login", cut.Find("a[href^='login']").GetAttribute("href"));
    }

    [TestMethod]
    public void Register_WithoutInput_ShowsValidationMessages()
    {
        var cut = Open(RegisterPage);

        Submit(cut);

        Assert.IsTrue(cut.FindAll(".validation-message").Count >= 3);
    }

    [TestMethod]
    public void Register_WithoutConsent_AsksForIt()
    {
        var cut = Open(RegisterPage);
        FillRegistration(cut, "riley@example.com", consent: false);

        Submit(cut);

        StringAssert.Contains(cut.Markup, "You must consent to the Terms of Service to sign up.");
    }

    [TestMethod]
    public void Register_WithAMismatchedPassword_Complains()
    {
        var cut = Open(RegisterPage);
        FillRegistration(cut, "riley@example.com", confirm: "Different!Password2");

        Submit(cut);

        StringAssert.Contains(cut.Markup, "The passwords do not match.");
    }

    [TestMethod]
    public void Register_WithAShortPassword_Complains()
    {
        var cut = Open(RegisterPage);
        FillRegistration(cut, "riley@example.com", password: "short", confirm: "short");

        Submit(cut);

        StringAssert.Contains(cut.Markup, "The password must be at least 8 characters.");
    }

    [TestMethod]
    public void Register_AMinor_IsTurnedAway()
    {
        var cut = Open(RegisterPage);
        FillRegistration(cut, "kid@example.com", dob: DateTime.Today.AddYears(-12).ToString("yyyy-MM-dd"));

        Submit(cut);

        StringAssert.Contains(cut.Markup, "You must be 18 or older to sign up.");
    }

    [TestMethod]
    public void Register_ADateOfBirthInTheFuture_IsTurnedAway()
    {
        var cut = Open(RegisterPage);
        FillRegistration(cut, "future@example.com", dob: DateTime.Today.AddDays(30).ToString("yyyy-MM-dd"));

        Submit(cut);

        StringAssert.Contains(cut.Markup, "The date of birth cannot be in the future.");
    }

    [TestMethod]
    public void Register_AnInvalidPhoneNumber_IsRejected()
    {
        var cut = Open(RegisterPage);
        FillRegistration(cut, "phone@example.com", phone: "abc");

        Submit(cut);

        Assert.IsTrue(cut.FindAll(".validation-message").Count >= 1);
    }

    [TestMethod]
    public async Task Register_AnExistingEmail_IsRefused()
    {
        await using (var db = NewContext()) await AccountsTestData.AddMemberAsync(db, email: "taken@example.com");
        var cut = Open(RegisterPage);
        FillRegistration(cut, "  taken@example.com ");

        Submit(cut);

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "An account with this email already exists."));
        Assert.IsFalse(HttpContext.Items.ContainsKey("signed-in"));
    }

    [TestMethod]
    public async Task Register_CreatesAMemberRecordsConsentSignsInAndGoesHome()
    {
        var cut = Open(RegisterPage);
        FillRegistration(cut, "  riley@example.com ", name: " Riley Newcomer ", phone: " 701-555-0100 ");

        Submit(cut);

        cut.WaitForAssertion(() => Assert.IsTrue(HttpContext.Items.ContainsKey("signed-in")));
        cut.WaitForAssertion(() => Assert.AreEqual("/", Destination));
        await using var db = NewContext();
        var member = await db.Members.SingleAsync(m => m.Email == "riley@example.com");
        Assert.AreEqual("Riley Newcomer", member.Name);
        Assert.AreEqual("701-555-0100", member.Phone);
        Assert.AreEqual("Member", member.UserType);
        Assert.AreEqual(MemberMembershipStatus.Active, member.MembershipStatus);
        Assert.AreEqual(new DateTime(1990, 5, 17), member.DateOfBirth);
        Assert.AreEqual(PasswordVerificationResult.Success, AccountsTestData.Hasher.VerifyHashedPassword(member, member.PasswordHash!, Password));
        Assert.IsTrue(await db.PolicyConsents.AnyAsync(c => c.MemberId == member.UserId));
    }

    [TestMethod]
    public async Task Register_WithoutAPhone_StoresNone()
    {
        var cut = Open(RegisterPage);
        FillRegistration(cut, "nophone@example.com");

        Submit(cut);

        cut.WaitForAssertion(() => Assert.IsTrue(HttpContext.Items.ContainsKey("signed-in")));
        await using var db = NewContext();
        Assert.IsNull((await db.Members.SingleAsync(m => m.Email == "nophone@example.com")).Phone);
    }

    [TestMethod]
    public void Register_WithALocalReturnUrl_GoesThereAndKeepsItOnTheLoginLink()
    {
        var cut = Open(RegisterPage, "?ReturnUrl=%2Fclasses");
        FillRegistration(cut, "back@example.com");

        StringAssert.Contains(cut.Find("a[href^='login']").GetAttribute("href")!, "ReturnUrl=%2Fclasses");
        Submit(cut);

        cut.WaitForAssertion(() => Assert.AreEqual("/classes", Destination));
    }

    // ---- Change password ----

    private async Task<IRenderedComponent<ContainerFragment>> OpenChangePasswordAsync()
    {
        var user = await AddUserWithPasswordAsync("Member");
        SignIn(user);
        return Open(ChangePasswordPage);
    }

    private static void FillPasswords(IRenderedComponent<ContainerFragment> cut, string current, string next, string confirm)
    {
        Fill(cut, "current", current);
        Fill(cut, "new", next);
        Fill(cut, "confirm", confirm);
    }

    [TestMethod]
    public async Task ChangePassword_WithoutInput_ShowsValidationMessages()
    {
        var cut = await OpenChangePasswordAsync();

        Submit(cut);

        Assert.IsTrue(cut.FindAll(".validation-message").Count >= 1);
    }

    [TestMethod]
    public async Task ChangePassword_ATooShortOrMismatchedPassword_IsRejected()
    {
        var cut = await OpenChangePasswordAsync();

        FillPasswords(cut, Password, "short", "short");
        Submit(cut);
        StringAssert.Contains(cut.Markup, "The new password must be at least 8 characters.");

        FillPasswords(cut, Password, "Another!Password3", "Mismatch!Password4");
        Submit(cut);
        StringAssert.Contains(cut.Markup, "The new passwords do not match.");
    }

    [TestMethod]
    public async Task ChangePassword_WithTheWrongCurrentPassword_IsRefusedAndAudited()
    {
        var cut = await OpenChangePasswordAsync();
        FillPasswords(cut, "Wrong!Password9", "Another!Password3", "Another!Password3");

        Submit(cut);

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Your current password is incorrect."));
        await using var db = NewContext();
        var entry = await db.AuditLogs.SingleAsync(a => a.Action == AuditActions.PasswordChanged);
        Assert.IsFalse(entry.Succeeded);
    }

    [TestMethod]
    public async Task ChangePassword_WithTheRightCurrentPassword_StoresTheNewHash()
    {
        var cut = await OpenChangePasswordAsync();
        FillPasswords(cut, Password, "Another!Password3", "Another!Password3");

        Submit(cut);

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Your password has been changed."));
        await using var db = NewContext();
        var user = await db.Members.SingleAsync();
        Assert.AreEqual(PasswordVerificationResult.Success, AccountsTestData.Hasher.VerifyHashedPassword(user, user.PasswordHash!, "Another!Password3"));
        Assert.AreEqual(PasswordVerificationResult.Failed, AccountsTestData.Hasher.VerifyHashedPassword(user, user.PasswordHash!, Password));
        Assert.IsTrue((await db.AuditLogs.SingleAsync(a => a.Action == AuditActions.PasswordChanged)).Succeeded);
    }

    [TestMethod]
    public void ChangePassword_WithoutASignedInUser_CannotLoadTheAccount()
    {
        SignOut();
        var cut = Open(ChangePasswordPage);
        FillPasswords(cut, Password, "Another!Password3", "Another!Password3");

        Submit(cut);

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Your account could not be loaded."));
    }

    [TestMethod]
    public async Task ChangePassword_ForAnAccountThatNoLongerExists_IsRefused()
    {
        var user = await AddUserWithPasswordAsync("Member");
        SignIn(user);
        await using (var db = NewContext())
        {
            await db.Users.Where(u => u.UserId == user.UserId).ExecuteDeleteAsync();
        }
        var cut = Open(ChangePasswordPage);
        FillPasswords(cut, Password, "Another!Password3", "Another!Password3");

        Submit(cut);

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "Your current password is incorrect."));
    }
}
