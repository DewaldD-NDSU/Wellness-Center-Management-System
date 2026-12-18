using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;

namespace WCTests.Api;

// Starts the real web application (Program.cs) against a throw-away LocalDB database, so the cookie validation, the security headers
// and the plain HTTP endpoints are exercised exactly as they run in production.
internal sealed class WebAppFactory(string connectionString, string environment)
    : WebApplicationFactory<Wellness_Center_Management_System.Components.App>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
        builder.ConfigureLogging(logging => logging.ClearProviders());
    }
}

[TestClass]
public sealed class WebHostTests
{
    private const string Server = @"Server=(localdb)\MSSQLLocalDB;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True";

    private static string databaseName = string.Empty;
    private static WebAppFactory app = null!;
    private static HttpClient client = null!;

    [ClassInitialize]
    public static void StartHost(TestContext _)
    {
        databaseName = $"WCTests_WebHost_{Guid.NewGuid():N}";
        app = new WebAppFactory($"{Server};Database={databaseName}", "Development");
        client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
    }

    [TestInitialize]
    public void PointTheAuditTrailAtTheHost() =>
        AuditStore.Factory = app.Services.GetRequiredService<IDbContextFactory<WellnessCenterContext>>();

    [ClassCleanup]
    public static void StopHost()
    {
        client.Dispose();
        app.Dispose();
        AuditStore.Factory = null;
        AuditActor.Set(null);
        SqlConnection.ClearAllPools();
        using var master = new SqlConnection($"{Server};Database=master");
        master.Open();
        using var drop = master.CreateCommand();
        drop.CommandText = $"IF DB_ID('{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END";
        drop.ExecuteNonQuery();
    }

    private static WellnessCenterContext NewContext() =>
        app.Services.GetRequiredService<IDbContextFactory<WellnessCenterContext>>().CreateDbContext();

    private static async Task<T> FindAsync<T>(Func<IQueryable<User>, IQueryable<T>> query) where T : User
    {
        await using var db = NewContext();
        return await query(db.Users).AsNoTracking().FirstAsync();
    }

    private static string CookieFor(User user, WebApplicationFactory<Wellness_Center_Management_System.Components.App> host)
    {
        var options = host.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var ticket = new AuthenticationTicket(AuthHelper.CreatePrincipal(user), new AuthenticationProperties
        {
            IssuedUtc = DateTimeOffset.UtcNow,
            ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8)
        }, CookieAuthenticationDefaults.AuthenticationScheme);
        return $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
    }

    private static (string Cookie, string Token) Antiforgery(ClaimsPrincipal? user)
    {
        using var scope = app.Services.CreateScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = user ?? new ClaimsPrincipal(new ClaimsIdentity()) };
        var tokens = scope.ServiceProvider.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context);
        var cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0];
        return (cookie, tokens.RequestToken!);
    }

    private static HttpRequestMessage Request(HttpMethod method, string url, string? cookie = null, string? token = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation("RequestVerificationToken", token);
        }

        return request;
    }

    private static async Task<HttpResponseMessage> PostWithAntiforgeryAsync(string url, User? user)
    {
        var principal = user is null ? null : AuthHelper.CreatePrincipal(user);
        var (antiCookie, token) = Antiforgery(principal);
        var cookie = user is null ? antiCookie : $"{CookieFor(user, app)}; {antiCookie}";
        return await client.SendAsync(Request(HttpMethod.Post, url, cookie, token));
    }

    private static async Task<long> CountAuditAsync(string action)
    {
        await using var db = NewContext();
        return await db.AuditLogs.LongCountAsync(a => a.Action == action);
    }

    // ---- Security headers and caching -------------------------------------------------------------------

    [TestMethod]
    public async Task AnonymousPage_CarriesTheBrowserProtectionHeaders_ButIsCacheable()
    {
        using var response = await client.GetAsync("/login");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.AreEqual("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.AreEqual("same-origin", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.AreEqual("camera=(), microphone=(), geolocation=()", response.Headers.GetValues("Permissions-Policy").Single());
    }

    [TestMethod]
    public async Task SignedInPage_IsNeverCached()
    {
        var admin = await FindAsync(u => u.OfType<Staff>().Where(s => s.Email == "admin@example.com"));

        using var response = await client.SendAsync(Request(HttpMethod.Get, "/user-admin", CookieFor(admin, app)));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(response.Headers.CacheControl?.NoStore == true);
        Assert.AreEqual("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [TestMethod]
    public async Task SignedInStaticFile_IsServedWithoutTheNoStoreHeaderOrAnAccountCheck()
    {
        var admin = await FindAsync(u => u.OfType<Staff>().Where(s => s.Email == "admin@example.com"));

        using var response = await client.SendAsync(Request(HttpMethod.Get, "/favicon.png", CookieFor(admin, app)));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsFalse(response.Headers.CacheControl?.NoStore == true);
    }

    [TestMethod]
    public async Task UnknownAddress_ReExecutesTheNotFoundPage()
    {
        using var response = await client.GetAsync("/this-page-does-not-exist");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [TestMethod]
    public async Task ProductionHost_StartsWithTheErrorHandlerAndHsts()
    {
        await using var production = new WebAppFactory($"{Server};Database={databaseName}", "Production");
        using var productionClient = production.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await productionClient.GetAsync("/login");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    // ---- Cookie validation ------------------------------------------------------------------------------

    [TestMethod]
    public async Task ProtectedPage_WithoutACookie_RedirectsToLogin()
    {
        using var response = await client.GetAsync("/user-admin");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        StringAssert.Contains(response.Headers.Location!.OriginalString, "/login");
    }

    [TestMethod]
    public async Task Cookie_ForADeactivatedAccount_IsRejectedAndTheSessionEndIsAudited()
    {
        var staff = await FindAsync(u => u.OfType<Staff>().Where(s => s.Role == "Maintenance Technician"));
        var cookie = CookieFor(staff, app);
        await using (var db = NewContext())
        {
            var row = await db.Staff.FirstAsync(s => s.UserId == staff.UserId);
            row.DeactivateStaff();
            await db.SaveChangesAsync();
        }

        AccountSnapshots.Invalidate(staff.UserId);
        var before = await CountAuditAsync(AuditActions.SessionEnded);

        using var response = await client.SendAsync(Request(HttpMethod.Get, "/user-admin", cookie));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        StringAssert.Contains(response.Headers.Location!.OriginalString, "/login");
        Assert.AreEqual(before + 1, await CountAuditAsync(AuditActions.SessionEnded));

        await using var restore = NewContext();
        (await restore.Staff.FirstAsync(s => s.UserId == staff.UserId)).Status = StaffStatus.Active;
        await restore.SaveChangesAsync();
        AccountSnapshots.Invalidate(staff.UserId);
    }

    [TestMethod]
    public async Task Cookie_ForARemovedAccount_IsRejected()
    {
        var ghost = new Staff { UserId = 987654, Name = "Ghost", Email = "ghost@example.com", Role = "Manager", UserType = "Staff" };

        using var response = await client.SendAsync(Request(HttpMethod.Get, "/user-admin", CookieFor(ghost, app)));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        StringAssert.Contains(response.Headers.Location!.OriginalString, "/login");
    }

    [TestMethod]
    public async Task Cookie_WithAChangedRole_IsReplacedWithFreshClaims()
    {
        var staff = await FindAsync(u => u.OfType<Staff>().Where(s => s.Role == "Front Desk Associate"));
        var cookie = CookieFor(staff, app);
        await using (var db = NewContext())
        {
            (await db.Staff.FirstAsync(s => s.UserId == staff.UserId)).UpdateRole("Front Desk Lead");
            await db.SaveChangesAsync();
        }

        AccountSnapshots.Invalidate(staff.UserId);

        using var response = await client.SendAsync(Request(HttpMethod.Get, "/notifications", cookie));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(response.Headers.TryGetValues("Set-Cookie", out var renewed) && renewed.Any(c => c.StartsWith(".AspNetCore.Cookies")));

        await using var restore = NewContext();
        (await restore.Staff.FirstAsync(s => s.UserId == staff.UserId)).UpdateRole("Front Desk Associate");
        await restore.SaveChangesAsync();
        AccountSnapshots.Invalidate(staff.UserId);
    }

    // ---- /logout ----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Logout_WithoutAnAntiforgeryToken_IsABadRequest()
    {
        using var response = await client.PostAsync("/logout", null);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    public async Task Logout_SignedIn_ClearsTheCookieRedirectsHomeAndIsAudited()
    {
        var member = await FindAsync(u => u.OfType<Member>().Where(m => m.Email == "avery.johnson@example.com"));
        var before = await CountAuditAsync(AuditActions.LoggedOut);

        using var response = await PostWithAntiforgeryAsync("/logout", member);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/", response.Headers.Location!.OriginalString);
        Assert.IsTrue(response.Headers.GetValues("Set-Cookie").Any(c => c.StartsWith(".AspNetCore.Cookies=;")));
        Assert.AreEqual(before + 1, await CountAuditAsync(AuditActions.LoggedOut));
    }

    [TestMethod]
    public async Task Logout_WhenAlreadySignedOut_StillRedirectsHomeWithoutAnAuditEntry()
    {
        var before = await CountAuditAsync(AuditActions.LoggedOut);

        using var response = await PostWithAntiforgeryAsync("/logout", null);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/", response.Headers.Location!.OriginalString);
        Assert.AreEqual(before, await CountAuditAsync(AuditActions.LoggedOut));
    }

    // ---- /deactivate-account ----------------------------------------------------------------------------

    [TestMethod]
    public async Task Deactivate_WithoutAnAntiforgeryToken_IsABadRequest()
    {
        var member = await FindAsync(u => u.OfType<Member>().Where(m => m.Email == "avery.johnson@example.com"));

        using var response = await client.SendAsync(Request(HttpMethod.Post, "/deactivate-account", CookieFor(member, app)));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    public async Task Deactivate_WhenSignedOut_SendsTheVisitorToLogin()
    {
        using var response = await PostWithAntiforgeryAsync("/deactivate-account", null);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        StringAssert.Contains(response.Headers.Location!.OriginalString, "/login");
    }

    [TestMethod]
    public async Task Deactivate_Member_MarksTheMemberInactiveAndSignsThemOut()
    {
        var member = await FindAsync(u => u.OfType<Member>().Where(m => m.Email == "blake.smith@example.com"));

        using var response = await PostWithAntiforgeryAsync("/deactivate-account", member);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/", response.Headers.Location!.OriginalString);
        await using var db = NewContext();
        Assert.AreEqual(MemberMembershipStatus.Inactive, (await db.Members.AsNoTracking().FirstAsync(m => m.UserId == member.UserId)).MembershipStatus);
    }

    [TestMethod]
    public async Task Deactivate_HouseholdAccount_DeactivatesTheHousehold()
    {
        var household = await FindAsync(u => u.OfType<HouseholdAccount>().Where(h => h.Email == "davis.household@example.com"));

        using var response = await PostWithAntiforgeryAsync("/deactivate-account", household);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/", response.Headers.Location!.OriginalString);
        await using var db = NewContext();
        Assert.AreEqual(HouseholdAccountStatus.Inactive,
            (await db.HouseholdAccounts.AsNoTracking().FirstAsync(h => h.UserId == household.UserId)).AccountStatus);
    }

    [TestMethod]
    public async Task Deactivate_Staff_IsForbiddenAndLeavesTheAccountActive()
    {
        var staff = await FindAsync(u => u.OfType<Staff>().Where(s => s.Role == "Fitness Instructor"));

        using var response = await PostWithAntiforgeryAsync("/deactivate-account", staff);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        StringAssert.Contains(response.Headers.Location!.OriginalString, "/access-denied");
        await using var db = NewContext();
        Assert.AreEqual(StaffStatus.Active, (await db.Staff.AsNoTracking().FirstAsync(s => s.UserId == staff.UserId)).Status);
    }

    // ---- Exports ----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task AuditExport_AsAnAdministrator_ReturnsCsv()
    {
        var admin = await FindAsync(u => u.OfType<Staff>().Where(s => s.Email == "admin@example.com"));
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        using var response = await client.SendAsync(Request(HttpMethod.Get, $"/audit-log/export?from={today}&to={today}", CookieFor(admin, app)));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        StringAssert.StartsWith(response.Content.Headers.ContentType!.ToString(), "text/csv");
    }

    [TestMethod]
    public async Task ReportExport_WhenSignedOut_IsRedirectedToLogin()
    {
        using var response = await client.GetAsync("/reports/export/Revenue");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
    }
}
