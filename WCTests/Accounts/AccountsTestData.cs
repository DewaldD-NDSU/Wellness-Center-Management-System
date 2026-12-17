using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;

namespace WCTests.Accounts;

// Builders for the rows the account, audit and report tests need. Every builder saves right away and returns the saved entity.
internal static class AccountsTestData
{
    private static int counter;

    public static readonly PasswordHasher<User> Hasher = new();

    public static int Next() => Interlocked.Increment(ref counter);

    public static async Task<Staff> AddStaffAsync(
        WellnessCenterContext db, string role, StaffStatus status = StaffStatus.Active, string? name = null, string? email = null)
    {
        var n = Next();
        var staff = new Staff
        {
            Name = name ?? $"Staff {n}",
            Email = email ?? $"staff{n}@accounts.test",
            Role = role,
            Status = status,
            UserType = "Staff"
        };
        db.Staff.Add(staff);
        await db.SaveChangesAsync();
        return staff;
    }

    public static Task<Staff> AddAdminAsync(WellnessCenterContext db, StaffStatus status = StaffStatus.Active, string? name = null) =>
        AddStaffAsync(db, RoleCatalog.Administrator, status, name);

    public static Task<Staff> AddManagerAsync(WellnessCenterContext db, string? name = null) =>
        AddStaffAsync(db, RoleCatalog.Manager, name: name);

    public static async Task<Member> AddMemberAsync(
        WellnessCenterContext db, string? name = null, string? email = null, MemberMembershipStatus status = MemberMembershipStatus.Active,
        string? phone = null, string? accessCard = null, int? planId = null, DateTime? contractStart = null)
    {
        var n = Next();
        var member = new Member
        {
            Name = name ?? $"Member {n}",
            Email = email ?? $"member{n}@accounts.test",
            MembershipStatus = status,
            Phone = phone,
            AccessCardId = accessCard,
            MembershipPlanId = planId,
            ContractStartDate = contractStart,
            DateOfBirth = new DateTime(1990, 1, 1)
        };
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member;
    }

    // A bare User row: not a member, staff or household login.
    public static async Task<User> AddPlainUserAsync(WellnessCenterContext db, string? name = null)
    {
        var n = Next();
        var user = new User { Name = name ?? $"Plain {n}", Email = $"plain{n}@accounts.test", UserType = "User" };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    public static async Task<HouseholdAccount> AddHouseholdAccountAsync(
        WellnessCenterContext db, HouseholdAccountStatus status = HouseholdAccountStatus.Active, string? name = null)
    {
        var guardian = await AddMemberAsync(db);
        var household = new Household
        {
            PrimaryGuardianId = guardian.UserId,
            Address = "1 Main Street",
            EmergencyContactName = "Contact",
            EmergencyContactPhone = "5555550100"
        };
        db.Households.Add(household);
        await db.SaveChangesAsync();

        var n = Next();
        var account = new HouseholdAccount
        {
            Name = name ?? $"Household {n}",
            Email = $"household{n}@accounts.test",
            HouseholdId = household.HouseholdId,
            PrimaryGuardianId = guardian.UserId,
            AccountStatus = status,
            UserType = "HouseholdAccount"
        };
        db.HouseholdAccounts.Add(account);
        await db.SaveChangesAsync();
        return account;
    }

    public static async Task<MembershipPlan> AddPlanAsync(
        WellnessCenterContext db, string name = "Gold", decimal price = 50m, int tier = 1,
        PlanBillingFrequency frequency = PlanBillingFrequency.Monthly)
    {
        var plan = new MembershipPlan { PlanName = name, Price = price, BillingFrequency = frequency, TierLevel = tier };
        db.MembershipPlans.Add(plan);
        await db.SaveChangesAsync();
        return plan;
    }

    // Adds one audit row that continues the hash chain. The time is stored without a Kind so the hash computed here is the same
    // one a later read from the database computes.
    public static async Task<AuditLog> AddAuditAsync(
        WellnessCenterContext db, string action = "TestAction", AuditCategory category = AuditCategory.Security,
        AuditSeverity severity = AuditSeverity.Info, bool succeeded = true, DateTime? timestamp = null, string actorName = "System",
        string summary = "A test event", string? targetType = null, string? targetId = null, string? details = null,
        string? actorRole = null, string? ip = null, int? actorId = null)
    {
        var previous = await db.AuditLogs.AsNoTracking().OrderByDescending(a => a.AuditId).Select(a => a.Hash).FirstOrDefaultAsync();
        var row = new AuditLog
        {
            Timestamp = DateTime.SpecifyKind(timestamp ?? DateTime.UtcNow, DateTimeKind.Unspecified),
            Category = category,
            Severity = severity,
            Action = action,
            Succeeded = succeeded,
            ActorId = actorId,
            ActorName = actorName,
            ActorRole = actorRole,
            TargetType = targetType,
            TargetId = targetId,
            Summary = summary,
            Details = details,
            IpAddress = ip,
            PreviousHash = previous
        };
        row.Hash = AuditService.ComputeHash(row);
        db.AuditLogs.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    // Noon on a local calendar day, as the UTC value stored in the database.
    public static DateTime LocalNoonUtc(DateTime localDay) =>
        DateTime.SpecifyKind(localDay.Date.AddHours(12), DateTimeKind.Local).ToUniversalTime();

    public static string Money(decimal value) => value.ToString("C", CultureInfo.CurrentCulture);

    public static string Percent(decimal part, decimal whole) =>
        whole <= 0 ? "n/a" : (part / whole).ToString("P0", CultureInfo.CurrentCulture);

    public static string Stamp(DateTime utc) =>
        BillingService.ToLocal(utc).ToString("yyyy-MM-dd h:mm tt", CultureInfo.InvariantCulture);

    public static string SummaryValue(ReportData data, string label) =>
        data.Summary.Single(s => s.Label == label).Value;

    public static ReportTable Table(ReportData data, string title) =>
        data.Tables.Single(t => t.Title == title);

    public static string[] Row(ReportTable table, int index) => table.Rows[index].ToArray();
}

// A factory whose every context request fails, to prove the audit writer swallows storage problems.
internal sealed class AccountsThrowingFactory : IDbContextFactory<WellnessCenterContext>
{
    public int Requests { get; private set; }

    public WellnessCenterContext CreateDbContext()
    {
        Requests++;
        throw new InvalidOperationException("The database is unavailable.");
    }
}

// Signs a request in from the X-Test-User header: a number is the user id, "none" is a signed-in user without an id claim.
internal sealed class AccountsTestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Header = "X-Test-User";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(Header, out var value))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim> { new(ClaimTypes.Name, "Test user") };
        if (value.ToString() != "none")
        {
            claims.Add(new Claim(ClaimTypes.NameIdentifier, value.ToString()));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "Test")));
    }
}

// A real Kestrel server on a free local port with the endpoints under test mapped, plus a client pointed at it.
internal sealed class AccountsEndpointHost : IAsyncDisposable
{
    private readonly WebApplication app;

    private AccountsEndpointHost(WebApplication app, HttpClient client)
    {
        this.app = app;
        Client = client;
    }

    public HttpClient Client { get; }

    public static async Task<AccountsEndpointHost> StartAsync(
        IDbContextFactory<WellnessCenterContext> factory, Action<WebApplication> mapEndpoints)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(factory);
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, AccountsTestAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        mapEndpoints(app);
        await app.StartAsync();

        var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        return new AccountsEndpointHost(app, client);
    }

    public Task<HttpResponseMessage> GetAsync(string url, string? asUser = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (asUser is not null)
        {
            request.Headers.Add(AccountsTestAuthHandler.Header, asUser);
        }

        return Client.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
    }
}
