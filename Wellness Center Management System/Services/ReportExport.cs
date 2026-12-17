using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public static class ReportCsv
    {
        public static byte[] ToBytes(ReportData report)
        {
            var sb = new StringBuilder();
            Line(sb, report.Title);
            Line(sb, "Date range", report.RangeLabel);
            Line(sb, "Generated", report.GeneratedAt.ToString("yyyy-MM-dd h:mm tt", CultureInfo.InvariantCulture));
            foreach (var filter in report.Filters)
            {
                Line(sb, "Filter", filter);
            }

            sb.Append("\r\n");
            Line(sb, "Summary");
            foreach (var item in report.Summary)
            {
                Line(sb, item.Label, item.Value);
            }

            foreach (var table in report.Tables)
            {
                sb.Append("\r\n");
                Line(sb, table.Title);
                Line(sb, table.Columns.ToArray());
                foreach (var row in table.Rows)
                {
                    Line(sb, row.ToArray());
                }
            }

            // The byte order mark lets Excel read accents and symbols correctly.
            return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        }

        private static void Line(StringBuilder sb, params string[] cells)
        {
            sb.Append(string.Join(',', cells.Select(Escape))).Append("\r\n");
        }

        internal static string Escape(string value)
        {
            // A cell that starts like a formula would run in a spreadsheet, so it is made plain text.
            if (value.Length > 0 && (value[0] is '=' or '+' or '@' or '\t' or '\r'
                || (value[0] == '-' && !decimal.TryParse(value, NumberStyles.Any, CultureInfo.CurrentCulture, out _))))
            {
                value = "'" + value;
            }

            return value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
        }
    }

    public static class ReportEndpoints
    {
        // A plain GET endpoint (not a Blazor page) because a file download has to be an HTTP response.
        public static void MapReportEndpoints(this WebApplication app)
        {
            app.MapGet("/reports/export/{kind}", async (
                HttpContext http, string kind, string? from, string? to, string? status, int? service,
                IDbContextFactory<WellnessCenterContext> dbFactory) =>
            {
                if (!int.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                {
                    return Results.Unauthorized();
                }

                if (!Enum.TryParse<ReportKind>(kind, true, out var reportKind) || !Enum.IsDefined(reportKind))
                {
                    return Results.NotFound();
                }

                if (!DateTime.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fromDate)
                    || !DateTime.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var toDate))
                {
                    return Results.BadRequest("Dates must be written as yyyy-MM-dd.");
                }

                MemberMembershipStatus? memberStatus = null;
                if (!string.IsNullOrEmpty(status))
                {
                    if (!Enum.TryParse<MemberMembershipStatus>(status, true, out var parsed) || !Enum.IsDefined(parsed))
                    {
                        return Results.BadRequest("Unknown membership status.");
                    }

                    memberStatus = parsed;
                }

                await using var db = await dbFactory.CreateDbContextAsync();
                var result = await ReportService.BuildAsync(db, userId, new ReportRequest(reportKind, new ReportRange(fromDate, toDate), memberStatus, service));
                if (result.NotAllowed)
                {
                    return Results.Forbid();
                }

                if (result.Data is null)
                {
                    return Results.BadRequest(result.Error);
                }

                var fileName = $"{reportKind.ToString().ToLowerInvariant()}-report_{fromDate:yyyy-MM-dd}_to_{toDate:yyyy-MM-dd}.csv";
                await AuditService.LogAsync(
                    reportKind.ToString().Contains("Financ", StringComparison.OrdinalIgnoreCase) ? AuditCategory.Financial : AuditCategory.Membership,
                    AuditActions.ReportExported, $"Exported the {reportKind} report ({fromDate:yyyy-MM-dd} to {toDate:yyyy-MM-dd}).",
                    targetType: "Report", targetId: reportKind.ToString());
                return Results.File(ReportCsv.ToBytes(result.Data), "text/csv; charset=utf-8", fileName);
            }).RequireAuthorization();
        }
    }
}
