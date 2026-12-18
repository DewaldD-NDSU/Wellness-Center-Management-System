using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Accounts;

[TestClass]
public sealed class AuditQueryServiceTests : DbTestBase
{
    private static readonly DateTime Day = DateTime.Today.AddDays(-30);

    private static DateTime LocalToUtc(DateTime local) => DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();

    private async Task<Staff> SeedAdminAsync()
    {
        await using var db = NewContext();
        return await AccountsTestData.AddAdminAsync(db);
    }

    // Four rows on four consecutive local days that differ in category, severity and success.
    private async Task SeedFourDaysAsync()
    {
        await using var db = NewContext();
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, AuditCategory.Security, AuditSeverity.Info, false,
            AccountsTestData.LocalNoonUtc(Day), "Alice", "Bad password for alice", targetId: "alice@x.test");
        await AccountsTestData.AddAuditAsync(db, AuditActions.RoleChanged, AuditCategory.Permissions, AuditSeverity.Critical, true,
            AccountsTestData.LocalNoonUtc(Day.AddDays(1)), "Root", "Role changed", "Staff", "5", "Reason: promotion");
        await AccountsTestData.AddAuditAsync(db, AuditActions.StatusChanged, AuditCategory.Account, AuditSeverity.Warning, true,
            AccountsTestData.LocalNoonUtc(Day.AddDays(2)), "Root", "Status changed");
        await AccountsTestData.AddAuditAsync(db, AuditActions.AccessDenied, AuditCategory.Security, AuditSeverity.Warning, false,
            AccountsTestData.LocalNoonUtc(Day.AddDays(3)), "Bob", "Blocked attempt");
    }

    private static AuditFilter AllFourDays(AuditCategory? category = null, AuditSeverity? severity = null, string? text = null, bool failures = false) =>
        new(Day, Day.AddDays(3), category, severity, text, failures);

    private static string[] Summaries(AuditPage? page) => page!.Rows.Select(r => r.Summary).ToArray();

    // ---- CanViewAsync --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task CanView_OnlyAdministrators()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var manager = await AccountsTestData.AddManagerAsync(db);
        var member = await AccountsTestData.AddMemberAsync(db);

        Assert.IsTrue(await AuditQueryService.CanViewAsync(db, admin.UserId));
        Assert.IsFalse(await AuditQueryService.CanViewAsync(db, manager.UserId));
        Assert.IsFalse(await AuditQueryService.CanViewAsync(db, member.UserId));
        Assert.IsFalse(await AuditQueryService.CanViewAsync(db, 999999));
    }

    // ---- GetPageAsync --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetPage_ByANonAdministrator_IsRefusedAndTheAttemptIsAudited()
    {
        await using var db = NewContext();
        var manager = await AccountsTestData.AddManagerAsync(db);
        await SeedFourDaysAsync();

        var page = await AuditQueryService.GetPageAsync(db, manager.UserId, AllFourDays(), 0, 10);

        Assert.IsNull(page);
        var denied = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.Action == AuditActions.AccessDenied && a.Summary.StartsWith("Blocked attempt to read"));
        Assert.IsFalse(denied.Succeeded);
        Assert.AreEqual(AuditSeverity.Warning, denied.Severity);
    }

    [TestMethod]
    public async Task GetPage_NewestRowsFirstWithTheTotalCount()
    {
        var admin = await SeedAdminAsync();
        await SeedFourDaysAsync();
        await using var db = NewContext();

        var page = await AuditQueryService.GetPageAsync(db, admin.UserId, AllFourDays(), 0, 10);

        Assert.AreEqual(4, page!.Total);
        CollectionAssert.AreEqual(new[] { "Blocked attempt", "Status changed", "Role changed", "Bad password for alice" }, Summaries(page));
    }

    [TestMethod]
    public async Task GetPage_Paging_SlicesTheResultAndKeepsTheTotal()
    {
        var admin = await SeedAdminAsync();
        await SeedFourDaysAsync();
        await using var db = NewContext();

        var first = await AuditQueryService.GetPageAsync(db, admin.UserId, AllFourDays(), 0, 3);
        var second = await AuditQueryService.GetPageAsync(db, admin.UserId, AllFourDays(), 1, 3);
        var beyond = await AuditQueryService.GetPageAsync(db, admin.UserId, AllFourDays(), 5, 3);

        Assert.AreEqual(3, first!.Rows.Count);
        CollectionAssert.AreEqual(new[] { "Bad password for alice" }, Summaries(second));
        Assert.AreEqual(0, beyond!.Rows.Count);
        Assert.AreEqual(4, first.Total);
        Assert.AreEqual(4, second!.Total);
        Assert.AreEqual(4, beyond.Total);
    }

    [TestMethod]
    public async Task GetPage_DateRange_IncludesBothEndDays()
    {
        var admin = await SeedAdminAsync();
        await SeedFourDaysAsync();
        await using var db = NewContext();

        var middle = await AuditQueryService.GetPageAsync(db, admin.UserId, new AuditFilter(Day.AddDays(1), Day.AddDays(2)), 0, 10);
        var single = await AuditQueryService.GetPageAsync(db, admin.UserId, new AuditFilter(Day, Day), 0, 10);
        var elsewhere = await AuditQueryService.GetPageAsync(db, admin.UserId, new AuditFilter(Day.AddDays(10), Day.AddDays(12)), 0, 10);

        CollectionAssert.AreEqual(new[] { "Status changed", "Role changed" }, Summaries(middle));
        CollectionAssert.AreEqual(new[] { "Bad password for alice" }, Summaries(single));
        Assert.AreEqual(0, elsewhere!.Total);
    }

    [TestMethod]
    public async Task GetPage_DayBoundaries_AreLocalMidnightToLocalMidnight()
    {
        var admin = await SeedAdminAsync();
        await using var db = NewContext();
        var target = Day.AddDays(10);
        await AccountsTestData.AddAuditAsync(db, timestamp: LocalToUtc(target.AddSeconds(-1)), summary: "day before, last second");
        await AccountsTestData.AddAuditAsync(db, timestamp: LocalToUtc(target), summary: "first second");
        await AccountsTestData.AddAuditAsync(db, timestamp: LocalToUtc(target.AddDays(1).AddSeconds(-1)), summary: "last second");
        await AccountsTestData.AddAuditAsync(db, timestamp: LocalToUtc(target.AddDays(1)), summary: "next day, first second");

        var page = await AuditQueryService.GetPageAsync(db, admin.UserId, new AuditFilter(target.AddHours(15), target.AddHours(3)), 0, 10);

        CollectionAssert.AreEquivalent(new[] { "first second", "last second" }, Summaries(page));
    }

    [TestMethod]
    public async Task GetPage_CategorySeverityAndFailureFilters()
    {
        var admin = await SeedAdminAsync();
        await SeedFourDaysAsync();
        await using var db = NewContext();

        var security = await AuditQueryService.GetPageAsync(db, admin.UserId, AllFourDays(category: AuditCategory.Security), 0, 10);
        var critical = await AuditQueryService.GetPageAsync(db, admin.UserId, AllFourDays(severity: AuditSeverity.Critical), 0, 10);
        var failures = await AuditQueryService.GetPageAsync(db, admin.UserId, AllFourDays(failures: true), 0, 10);
        var securityWarnings = await AuditQueryService.GetPageAsync(db, admin.UserId, AllFourDays(AuditCategory.Security, AuditSeverity.Warning), 0, 10);

        CollectionAssert.AreEqual(new[] { "Blocked attempt", "Bad password for alice" }, Summaries(security));
        CollectionAssert.AreEqual(new[] { "Role changed" }, Summaries(critical));
        CollectionAssert.AreEqual(new[] { "Blocked attempt", "Bad password for alice" }, Summaries(failures));
        CollectionAssert.AreEqual(new[] { "Blocked attempt" }, Summaries(securityWarnings));
    }

    [TestMethod]
    [DataRow("alice", new[] { "Bad password for alice" })]
    [DataRow("  alice  ", new[] { "Bad password for alice" })]
    [DataRow("promotion", new[] { "Role changed" })]
    [DataRow("Bob", new[] { "Blocked attempt" })]
    [DataRow("AccessDenied", new[] { "Blocked attempt" })]
    [DataRow("alice@x.test", new[] { "Bad password for alice" })]
    [DataRow("Root", new[] { "Status changed", "Role changed" })]
    [DataRow("no such text anywhere", new string[0])]
    public async Task GetPage_TextSearch_MatchesSummaryActorActionTargetAndDetails(string text, string[] expected)
    {
        var admin = await SeedAdminAsync();
        await SeedFourDaysAsync();
        await using var db = NewContext();

        var page = await AuditQueryService.GetPageAsync(db, admin.UserId, AllFourDays(text: text), 0, 10);

        CollectionAssert.AreEqual(expected, Summaries(page));
    }

    [TestMethod]
    public async Task GetPage_TextSearch_MatchesTheTargetId()
    {
        var admin = await SeedAdminAsync();
        await SeedFourDaysAsync();
        await using var db = NewContext();

        var page = await AuditQueryService.GetPageAsync(db, admin.UserId, AllFourDays(text: "5"), 0, 10);

        CollectionAssert.Contains(Summaries(page), "Role changed");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow(null)]
    public async Task GetPage_BlankSearchText_IsIgnored(string? text)
    {
        var admin = await SeedAdminAsync();
        await SeedFourDaysAsync();
        await using var db = NewContext();

        var page = await AuditQueryService.GetPageAsync(db, admin.UserId, AllFourDays(text: text), 0, 10);

        Assert.AreEqual(4, page!.Total);
    }

    // ---- GetSummaryAsync -----------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetSummary_EmptyLog_IsAllZeros()
    {
        await using var db = NewContext();

        var summary = await AuditQueryService.GetSummaryAsync(db, TimeSpan.FromDays(1));

        Assert.AreEqual(new SecuritySummary(0, 0, 0, 0, 0), summary);
    }

    [TestMethod]
    public async Task GetSummary_CountsOnlyRowsInsideTheWindow()
    {
        await using var db = NewContext();
        var recent = DateTime.UtcNow.AddHours(-2);
        var old = DateTime.UtcNow.AddDays(-3);
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, timestamp: recent);
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, timestamp: recent);
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginLockedOut, severity: AuditSeverity.Warning, timestamp: recent);
        for (var i = 0; i < 3; i++)
        {
            await AccountsTestData.AddAuditAsync(db, AuditActions.AccessDenied, severity: AuditSeverity.Warning, timestamp: recent);
        }

        await AccountsTestData.AddAuditAsync(db, AuditActions.RoleChanged, severity: AuditSeverity.Critical, timestamp: recent);
        await AccountsTestData.AddAuditAsync(db, AuditActions.SettingChanged, severity: AuditSeverity.Critical, timestamp: recent);
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, timestamp: old);
        await AccountsTestData.AddAuditAsync(db, AuditActions.RoleChanged, severity: AuditSeverity.Critical, timestamp: old);

        var oneDay = await AuditQueryService.GetSummaryAsync(db, TimeSpan.FromDays(1));
        var fiveDays = await AuditQueryService.GetSummaryAsync(db, TimeSpan.FromDays(5));

        Assert.AreEqual(new SecuritySummary(2, 1, 3, 2, 1), oneDay);
        Assert.AreEqual(new SecuritySummary(3, 1, 3, 3, 2), fiveDays);
    }

    // ---- ExportAsync ---------------------------------------------------------------------------------------

    private static string[] CsvLines(byte[] bytes)
    {
        CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n");
    }

    [TestMethod]
    public async Task Export_ByANonAdministrator_ReturnsNothing()
    {
        await using var db = NewContext();
        var manager = await AccountsTestData.AddManagerAsync(db);
        await SeedFourDaysAsync();

        Assert.IsNull(await AuditQueryService.ExportAsync(db, manager.UserId, AllFourDays()));
    }

    [TestMethod]
    public async Task Export_NoMatchingRows_IsJustTheHeader()
    {
        var admin = await SeedAdminAsync();
        await using var db = NewContext();

        var bytes = await AuditQueryService.ExportAsync(db, admin.UserId, AllFourDays());

        var lines = CsvLines(bytes!);
        Assert.AreEqual("Id,Time (UTC),Category,Severity,Action,Succeeded,Actor,Actor role,Target,Summary,Details,IP", lines[0]);
        Assert.AreEqual(2, lines.Length);
        Assert.AreEqual(string.Empty, lines[1]);
    }

    [TestMethod]
    public async Task Export_WritesOneLinePerRowNewestFirst()
    {
        var admin = await SeedAdminAsync();
        await using var db = NewContext();
        var first = await AccountsTestData.AddAuditAsync(db, AuditActions.RoleChanged, AuditCategory.Permissions, AuditSeverity.Critical, true,
            AccountsTestData.LocalNoonUtc(Day), "Root", "Role changed", "Staff", "5", "Reason: promotion", "Administrator", "10.0.0.1");
        var second = await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, AuditCategory.Security, AuditSeverity.Info, false,
            AccountsTestData.LocalNoonUtc(Day.AddDays(1)), "Alice", "Bad password");

        var bytes = await AuditQueryService.ExportAsync(db, admin.UserId, new AuditFilter(Day, Day.AddDays(1)));

        var lines = CsvLines(bytes!);
        Assert.AreEqual(4, lines.Length);
        var firstTime = first.Timestamp.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        Assert.AreEqual($"{second.AuditId},", lines[1][..($"{second.AuditId},".Length)]);
        StringAssert.Contains(lines[1], "Security,Info,LoginFailed,no,Alice,,,Bad password,,");
        Assert.AreEqual(
            $"{first.AuditId},{firstTime},Permissions,Critical,RoleChanged,yes,Root,Administrator,Staff 5,Role changed,Reason: promotion,10.0.0.1",
            lines[2]);
    }

    [TestMethod]
    public async Task Export_EscapesCommasQuotesAndFormulaStarters()
    {
        var admin = await SeedAdminAsync();
        await using var db = NewContext();
        await AccountsTestData.AddAuditAsync(db, timestamp: AccountsTestData.LocalNoonUtc(Day), actorName: "=HYPERLINK(1)",
            summary: "He said \"hi\", twice", details: "line one\nline two");

        var bytes = await AuditQueryService.ExportAsync(db, admin.UserId, new AuditFilter(Day, Day));

        var text = Encoding.UTF8.GetString(bytes!);
        StringAssert.Contains(text, "'=HYPERLINK(1)");
        StringAssert.Contains(text, "\"He said \"\"hi\"\", twice\"");
        StringAssert.Contains(text, "\"line one\nline two\"");
    }

    [TestMethod]
    public async Task Export_AppliesTheSameFiltersAsThePage()
    {
        var admin = await SeedAdminAsync();
        await SeedFourDaysAsync();
        await using var db = NewContext();

        var bytes = await AuditQueryService.ExportAsync(db, admin.UserId, AllFourDays(category: AuditCategory.Security, failures: true));

        var text = Encoding.UTF8.GetString(bytes!);
        StringAssert.Contains(text, "Bad password for alice");
        StringAssert.Contains(text, "Blocked attempt");
        Assert.IsFalse(text.Contains("Role changed"));
        Assert.IsFalse(text.Contains("Status changed"));
    }

    // ---- /audit-log/export endpoint ------------------------------------------------------------------------

    private async Task<AccountsEndpointHost> StartHostAsync() =>
        await AccountsEndpointHost.StartAsync(Factory, app => app.MapAuditEndpoints());

    private const string Range = "from=2026-01-01&to=2026-01-31";

    [TestMethod]
    public async Task Endpoint_NotSignedIn_IsUnauthorized()
    {
        await using var host = await StartHostAsync();

        using var response = await host.GetAsync($"/audit-log/export?{Range}");

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod]
    public async Task Endpoint_SignedInWithoutAUserId_IsUnauthorized()
    {
        await using var host = await StartHostAsync();

        using var response = await host.GetAsync($"/audit-log/export?{Range}", "none");

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("?from=2026-01-01")]
    [DataRow("?to=2026-01-31")]
    [DataRow("?from=01/01/2026&to=01/31/2026")]
    [DataRow("?from=2026-1-1&to=2026-1-31")]
    public async Task Endpoint_MissingOrBadDates_IsABadRequest(string query)
    {
        var admin = await SeedAdminAsync();
        await using var host = await StartHostAsync();

        using var response = await host.GetAsync("/audit-log/export" + query, admin.UserId.ToString());

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual("\"Dates must be written as yyyy-MM-dd.\"", await response.Content.ReadAsStringAsync());
    }

    [TestMethod]
    public async Task Endpoint_NonAdministrator_IsForbiddenAndTheAttemptIsAudited()
    {
        await using var db = NewContext();
        var manager = await AccountsTestData.AddManagerAsync(db);
        await using var host = await StartHostAsync();

        using var response = await host.GetAsync($"/audit-log/export?{Range}", manager.UserId.ToString());

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        var denied = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.Action == AuditActions.AccessDenied);
        StringAssert.Contains(denied.Summary, "export the audit log");
        Assert.IsFalse(denied.Succeeded);
        Assert.AreEqual(0, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.AuditExported));
    }

    [TestMethod]
    public async Task Endpoint_Administrator_DownloadsTheCsvAndTheExportIsAudited()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        await AccountsTestData.AddAuditAsync(db, AuditActions.RoleChanged, AuditCategory.Permissions, AuditSeverity.Critical, true,
            AccountsTestData.LocalNoonUtc(new DateTime(2026, 1, 15)), "Root", "Role changed in January");
        await using var host = await StartHostAsync();

        using var response = await host.GetAsync($"/audit-log/export?{Range}", admin.UserId.ToString());

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("text/csv; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.AreEqual("audit-log_2026-01-01_to_2026-01-31.csv", response.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var body = await response.Content.ReadAsStringAsync();
        StringAssert.Contains(body, "Role changed in January");

        var exported = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.Action == AuditActions.AuditExported);
        Assert.AreEqual("Exported the audit log (2026-01-01 to 2026-01-31).", exported.Summary);
        Assert.AreEqual(AuditCategory.Security, exported.Category);
    }

    [TestMethod]
    public async Task Endpoint_FilterParameters_NarrowTheExport()
    {
        await using var db = NewContext();
        var admin = await AccountsTestData.AddAdminAsync(db);
        var when = AccountsTestData.LocalNoonUtc(new DateTime(2026, 1, 15));
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, AuditCategory.Security, AuditSeverity.Warning, false, when, "Alice", "Alice failed to sign in");
        await AccountsTestData.AddAuditAsync(db, AuditActions.RoleChanged, AuditCategory.Permissions, AuditSeverity.Critical, true, when, "Root", "Root changed a role");
        await AccountsTestData.AddAuditAsync(db, AuditActions.StatusChanged, AuditCategory.Account, AuditSeverity.Info, true, when, "Root", "Root changed a status");
        await using var host = await StartHostAsync();
        var id = admin.UserId.ToString();

        var byCategory = await (await host.GetAsync($"/audit-log/export?{Range}&category=PERMISSIONS", id)).Content.ReadAsStringAsync();
        var bySeverity = await (await host.GetAsync($"/audit-log/export?{Range}&severity=warning", id)).Content.ReadAsStringAsync();
        var byFailures = await (await host.GetAsync($"/audit-log/export?{Range}&failures=true", id)).Content.ReadAsStringAsync();
        var byText = await (await host.GetAsync($"/audit-log/export?{Range}&text=status", id)).Content.ReadAsStringAsync();
        var ignoredBad = await (await host.GetAsync($"/audit-log/export?{Range}&category=nonsense&severity=99", id)).Content.ReadAsStringAsync();

        StringAssert.Contains(byCategory, "Root changed a role");
        Assert.IsFalse(byCategory.Contains("Alice failed"));
        StringAssert.Contains(bySeverity, "Alice failed");
        Assert.IsFalse(bySeverity.Contains("Root changed"));
        StringAssert.Contains(byFailures, "Alice failed");
        Assert.IsFalse(byFailures.Contains("Root changed"));
        StringAssert.Contains(byText, "Root changed a status");
        Assert.IsFalse(byText.Contains("Root changed a role"));
        StringAssert.Contains(ignoredBad, "Alice failed");
        StringAssert.Contains(ignoredBad, "Root changed a role");
        StringAssert.Contains(ignoredBad, "Root changed a status");
    }
}
