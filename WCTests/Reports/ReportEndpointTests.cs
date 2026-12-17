using System.Net;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Accounts;
using WCTests.Infrastructure;

namespace WCTests.Reports;

[TestClass]
public sealed class ReportEndpointTests : DbTestBase
{
    [TestMethod]
    public async Task ExportEndpoint_ValidatesIdentityKindDatesAndStatusBeforeBuildingReports()
    {
        await using var db = NewContext();
        var manager = await AccountsTestData.AddManagerAsync(db);
        var member = await AccountsTestData.AddMemberAsync(db);
        await using var host = await AccountsEndpointHost.StartAsync(Factory, app => app.MapReportEndpoints());
        var from = DateTime.Today.ToString("yyyy-MM-dd");
        var to = DateTime.Today.ToString("yyyy-MM-dd");

        using var anonymous = await host.GetAsync($"/reports/export/financial?from={from}&to={to}");
        using var noId = await host.GetAsync($"/reports/export/financial?from={from}&to={to}", "none");
        using var unknownKind = await host.GetAsync($"/reports/export/unknown?from={from}&to={to}", manager.UserId.ToString());
        using var badDates = await host.GetAsync("/reports/export/financial?from=12-17-2026&to=12-17-2026", manager.UserId.ToString());
        using var badStatus = await host.GetAsync($"/reports/export/membership?from={from}&to={to}&status=invalid", manager.UserId.ToString());
        using var denied = await host.GetAsync($"/reports/export/financial?from={from}&to={to}", member.UserId.ToString());
        using var tooLong = await host.GetAsync(
            $"/reports/export/financial?from={DateTime.Today.AddDays(-(ReportRange.MaxDays + 1)):yyyy-MM-dd}&to={to}", manager.UserId.ToString());

        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, noId.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, unknownKind.StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, badDates.StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, badStatus.StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, tooLong.StatusCode);
        StringAssert.Contains(await badDates.Content.ReadAsStringAsync(), "yyyy-MM-dd");
        StringAssert.Contains(await badStatus.Content.ReadAsStringAsync(), "Unknown membership status");
        StringAssert.Contains(await tooLong.Content.ReadAsStringAsync(), "5 years or less");
    }

    [TestMethod]
    public async Task ExportEndpoint_ReturnsCsvAndAuditsTheSuccessfulExport()
    {
        await using var db = NewContext();
        var manager = await AccountsTestData.AddManagerAsync(db);
        await using var host = await AccountsEndpointHost.StartAsync(Factory, app => app.MapReportEndpoints());
        var day = DateTime.Today.ToString("yyyy-MM-dd");

        using var response = await host.GetAsync($"/reports/export/FINANCIAL?from={day}&to={day}", manager.UserId.ToString());
        using var membershipResponse = await host.GetAsync(
            $"/reports/export/membership?from={day}&to={day}&status=Holding", manager.UserId.ToString());
        var csv = await response.Content.ReadAsByteArrayAsync();
        var contentDisposition = response.Content.Headers.ContentDisposition;

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, membershipResponse.StatusCode);
        Assert.AreEqual("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual(0xEF, csv[0]);
        Assert.AreEqual(0xBB, csv[1]);
        Assert.AreEqual(0xBF, csv[2]);
        Assert.IsNotNull(contentDisposition);
        StringAssert.Contains(contentDisposition.FileName!, $"financial-report_{day}_to_{day}.csv");
        StringAssert.Contains(System.Text.Encoding.UTF8.GetString(csv, 3, csv.Length - 3), "Financial Report");

        await using var verify = NewContext();
        var audits = await verify.AuditLogs.AsNoTracking().Where(a => a.Action == AuditActions.ReportExported).ToListAsync();
        Assert.AreEqual(2, audits.Count);
        var financialAudit = audits.Single(a => a.TargetId == ReportKind.Financial.ToString());
        var membershipAudit = audits.Single(a => a.TargetId == ReportKind.Membership.ToString());
        Assert.AreEqual(AuditCategory.Financial, financialAudit.Category);
        Assert.AreEqual("Report", financialAudit.TargetType);
        StringAssert.Contains(financialAudit.Summary, "Exported the Financial report");
        Assert.AreEqual(AuditCategory.Membership, membershipAudit.Category);
        Assert.AreEqual("Report", membershipAudit.TargetType);
        StringAssert.Contains(membershipAudit.Summary, "Exported the Membership report");
    }
}
