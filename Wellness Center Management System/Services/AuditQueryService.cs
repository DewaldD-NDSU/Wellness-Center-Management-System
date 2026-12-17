using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    // Dates are the viewer's local calendar days, inclusive.
    public sealed record AuditFilter(
        DateTime From, DateTime To, AuditCategory? Category = null, AuditSeverity? Severity = null, string? Text = null, bool FailuresOnly = false);

    public sealed record AuditPage(List<AuditLog> Rows, int Total);

    public sealed record SecuritySummary(int FailedLogins, int Lockouts, int AccessDenied, int CriticalEvents, int RoleChanges);

    // Reading the audit trail. Only administrators can; a refused attempt is itself recorded.
    public static class AuditQueryService
    {
        public static Task<bool> CanViewAsync(WellnessCenterContext db, int userId) =>
            TrainerBookingService.IsAdminAsync(db, userId);

        private static IQueryable<AuditLog> Apply(IQueryable<AuditLog> query, AuditFilter f)
        {
            var from = f.From.Date.ToUniversalTime();
            var to = f.To.Date.AddDays(1).ToUniversalTime();
            query = query.Where(a => a.Timestamp >= from && a.Timestamp < to);
            if (f.Category is { } category)
            {
                query = query.Where(a => a.Category == category);
            }

            if (f.Severity is { } severity)
            {
                query = query.Where(a => a.Severity == severity);
            }

            if (f.FailuresOnly)
            {
                query = query.Where(a => !a.Succeeded);
            }

            if (!string.IsNullOrWhiteSpace(f.Text))
            {
                var text = f.Text.Trim();
                query = query.Where(a => a.Summary.Contains(text) || a.ActorName.Contains(text) || a.Action.Contains(text)
                    || (a.TargetId != null && a.TargetId.Contains(text)) || (a.Details != null && a.Details.Contains(text)));
            }

            return query;
        }

        public static async Task<AuditPage?> GetPageAsync(WellnessCenterContext db, int userId, AuditFilter filter, int page, int pageSize)
        {
            if (!await CanViewAsync(db, userId))
            {
                await AuditService.LogAsync(AuditCategory.Security, AuditActions.AccessDenied,
                    "Blocked attempt to read the audit log (administrator only).", AuditSeverity.Warning, succeeded: false);
                return null;
            }

            var query = Apply(db.AuditLogs.AsNoTracking(), filter);
            var total = await query.CountAsync();
            var rows = await query.OrderByDescending(a => a.AuditId).Skip(page * pageSize).Take(pageSize).ToListAsync();
            return new AuditPage(rows, total);
        }

        public static async Task<SecuritySummary> GetSummaryAsync(WellnessCenterContext db, TimeSpan window)
        {
            var since = DateTime.UtcNow - window;
            var rows = await db.AuditLogs.AsNoTracking().Where(a => a.Timestamp >= since)
                .Select(a => new { a.Action, a.Severity }).ToListAsync();
            return new SecuritySummary(
                rows.Count(r => r.Action == AuditActions.LoginFailed),
                rows.Count(r => r.Action == AuditActions.LoginLockedOut),
                rows.Count(r => r.Action == AuditActions.AccessDenied),
                rows.Count(r => r.Severity == AuditSeverity.Critical),
                rows.Count(r => r.Action == AuditActions.RoleChanged));
        }

        public static async Task<byte[]?> ExportAsync(WellnessCenterContext db, int userId, AuditFilter filter)
        {
            if (!await CanViewAsync(db, userId))
            {
                return null;
            }

            var rows = await Apply(db.AuditLogs.AsNoTracking(), filter).OrderByDescending(a => a.AuditId).Take(20000).ToListAsync();
            var sb = new StringBuilder();
            sb.Append(string.Join(',', new[] { "Id", "Time (UTC)", "Category", "Severity", "Action", "Succeeded", "Actor", "Actor role", "Target", "Summary", "Details", "IP" }
                .Select(ReportCsv.Escape))).Append("\r\n");
            foreach (var r in rows)
            {
                sb.Append(string.Join(',', new[]
                {
                    r.AuditId.ToString(CultureInfo.InvariantCulture), r.Timestamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    r.Category.ToString(), r.Severity.ToString(), r.Action, r.Succeeded ? "yes" : "no", r.ActorName, r.ActorRole ?? string.Empty,
                    $"{r.TargetType} {r.TargetId}".Trim(), r.Summary, r.Details ?? string.Empty, r.IpAddress ?? string.Empty
                }.Select(ReportCsv.Escape))).Append("\r\n");
            }

            return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        }
    }

    public static class AuditEndpoints
    {
        // A plain GET endpoint because a file download has to be an HTTP response.
        public static void MapAuditEndpoints(this WebApplication app)
        {
            app.MapGet("/audit-log/export", async (
                HttpContext http, string? from, string? to, string? category, string? severity, string? text, bool? failures,
                IDbContextFactory<WellnessCenterContext> dbFactory) =>
            {
                if (!int.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                {
                    return Results.Unauthorized();
                }

                if (!DateTime.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fromDate)
                    || !DateTime.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var toDate))
                {
                    return Results.BadRequest("Dates must be written as yyyy-MM-dd.");
                }

                AuditCategory? categoryFilter = Enum.TryParse<AuditCategory>(category, true, out var c) && Enum.IsDefined(c) ? c : null;
                AuditSeverity? severityFilter = Enum.TryParse<AuditSeverity>(severity, true, out var s) && Enum.IsDefined(s) ? s : null;

                await using var db = await dbFactory.CreateDbContextAsync();
                var bytes = await AuditQueryService.ExportAsync(db, userId,
                    new AuditFilter(fromDate, toDate, categoryFilter, severityFilter, text, failures == true));
                if (bytes is null)
                {
                    await AuditService.LogAsync(AuditCategory.Security, AuditActions.AccessDenied,
                        "Blocked attempt to export the audit log (administrator only).", AuditSeverity.Warning, succeeded: false);
                    return Results.Forbid();
                }

                await AuditService.LogAsync(AuditCategory.Security, AuditActions.AuditExported,
                    $"Exported the audit log ({fromDate:yyyy-MM-dd} to {toDate:yyyy-MM-dd}).");
                return Results.File(bytes, "text/csv; charset=utf-8", $"audit-log_{fromDate:yyyy-MM-dd}_to_{toDate:yyyy-MM-dd}.csv");
            }).RequireAuthorization();
        }
    }
}
