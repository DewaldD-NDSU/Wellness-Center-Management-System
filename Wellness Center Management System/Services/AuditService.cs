using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public sealed record AuditActorInfo(int? Id, string Name, string? Role, string? Ip)
    {
        public static readonly AuditActorInfo System = new(null, "System", null, null);
    }

    // Who is doing the thing being recorded. Blazor events and HTTP requests set it for the duration of the call, so a service that
    // saves a change doesn't have to be told who the user is; anything with no user (background workers) is recorded as "System".
    public static class AuditActor
    {
        private static readonly AsyncLocal<AuditActorInfo?> CurrentActor = new();

        public static AuditActorInfo Current => CurrentActor.Value ?? AuditActorInfo.System;

        public static void Set(AuditActorInfo? actor) => CurrentActor.Value = actor;

        public static AuditActorInfo From(ClaimsPrincipal? user, string? ip = null)
        {
            if (user?.Identity?.IsAuthenticated != true)
            {
                return new AuditActorInfo(null, "Anonymous", null, ip);
            }

            int? id = int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed) ? parsed : null;
            var role = user.IsInRole("Admin") ? RoleCatalog.Administrator : user.FindFirstValue("StaffRole") ?? user.FindFirstValue(ClaimTypes.Role);
            return new AuditActorInfo(id, user.FindFirstValue(ClaimTypes.Name) ?? user.Identity.Name ?? "Unknown", role, ip);
        }

        public static AuditActorInfo From(HttpContext http) =>
            From(http.User, http.Connection.RemoteIpAddress?.ToString());
    }

    public sealed record AuditEntry(
        AuditCategory Category,
        string Action,
        string Summary,
        AuditSeverity Severity = AuditSeverity.Info,
        bool Succeeded = true,
        string? TargetType = null,
        string? TargetId = null,
        string? Details = null,
        AuditActorInfo? Actor = null);

    public sealed record AuditChainResult(bool Intact, long Checked, long? FirstBadId, string Message);

    public static class AuditStore
    {
        // Set once at startup. The audit writer uses its own context so a record is kept even when the action it describes is rolled back.
        public static IDbContextFactory<WellnessCenterContext>? Factory { get; set; }
    }

    public static class AuditService
    {
        private static readonly SemaphoreSlim Gate = new(1, 1);

        // Never written to the log, whatever the page or service passes in.
        private static readonly string[] SecretNames =
        {
            "password", "hash", "token", "accesscard", "cardnumber", "cvv", "securitycode", "signature", "pin"
        };

        public static bool IsSecret(string propertyName) =>
            SecretNames.Any(s => propertyName.Contains(s, StringComparison.OrdinalIgnoreCase));

        public static string Trim(string? text, int max) =>
            string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text[..(max - 1)] + "…";

        // A timestamp read back from the database has no Kind, while the one the writer hashed was UTC, so both are forced to UTC here.
        public static string ComputeHash(AuditLog row) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|',
                row.PreviousHash, DateTime.SpecifyKind(row.Timestamp, DateTimeKind.Utc).ToString("O"), row.Category, row.Severity, row.Action, row.Succeeded,
                row.ActorId, row.ActorName, row.ActorRole, row.TargetType, row.TargetId, row.Summary, row.Details, row.IpAddress))));

        public static async Task WriteAsync(AuditEntry entry)
        {
            var factory = AuditStore.Factory;
            if (factory is null)
            {
                return;
            }

            var actor = entry.Actor ?? AuditActor.Current;
            await Gate.WaitAsync();
            try
            {
                await using var db = await factory.CreateDbContextAsync();
                var previous = await db.AuditLogs.AsNoTracking()
                    .OrderByDescending(a => a.AuditId).Select(a => a.Hash).FirstOrDefaultAsync();

                var row = new AuditLog
                {
                    Timestamp = DateTime.UtcNow,
                    Category = entry.Category,
                    Severity = entry.Severity,
                    Action = Trim(entry.Action, 60),
                    Succeeded = entry.Succeeded,
                    ActorId = actor.Id,
                    ActorName = Trim(actor.Name, 100),
                    ActorRole = actor.Role is null ? null : Trim(actor.Role, 50),
                    TargetType = entry.TargetType is null ? null : Trim(entry.TargetType, 60),
                    TargetId = entry.TargetId is null ? null : Trim(entry.TargetId, 100),
                    Summary = Trim(entry.Summary, 500),
                    Details = entry.Details,
                    IpAddress = actor.Ip is null ? null : Trim(actor.Ip, 45),
                    PreviousHash = previous
                };
                row.Hash = ComputeHash(row);
                db.AuditLogs.Add(row);
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                // A logging problem must not take the action down with it.
                Trace.TraceError("Audit write failed: " + ex);
            }
            finally
            {
                Gate.Release();
            }
        }

        public static Task LogAsync(
            AuditCategory category, string action, string summary, AuditSeverity severity = AuditSeverity.Info,
            string? targetType = null, string? targetId = null, string? details = null, bool succeeded = true) =>
            WriteAsync(new AuditEntry(category, action, summary, severity, succeeded, targetType, targetId, details));

        // Walks the whole trail in order and re-computes each row's hash from the row before it.
        public static async Task<AuditChainResult> VerifyAsync(WellnessCenterContext db)
        {
            string? previous = null;
            long count = 0;
            await foreach (var row in db.AuditLogs.AsNoTracking().OrderBy(a => a.AuditId).AsAsyncEnumerable())
            {
                count++;
                if (previous is not null && row.PreviousHash != previous)
                {
                    return new AuditChainResult(false, count, row.AuditId, $"Record #{row.AuditId} doesn't follow the record before it. A record was removed or changed.");
                }

                if (ComputeHash(row) != row.Hash)
                {
                    return new AuditChainResult(false, count, row.AuditId, $"Record #{row.AuditId} doesn't match its signature. It was edited after it was written.");
                }

                previous = row.Hash;
            }

            return new AuditChainResult(true, count, null, count == 0 ? "The log is empty." : $"All {count:N0} records are intact.");
        }

        // Failed sign-ins for one email since its last successful sign-in, inside the lockout window.
        public static async Task<(int Failures, DateTime? LastFailure)> RecentFailedLoginsAsync(
            WellnessCenterContext db, string email, TimeSpan window)
        {
            var key = Trim(email.Trim().ToLowerInvariant(), 100);
            var since = DateTime.UtcNow - window;
            var lastOk = await db.AuditLogs.AsNoTracking()
                .Where(a => a.Action == AuditActions.LoginSucceeded && a.TargetId == key && a.Timestamp >= since)
                .MaxAsync(a => (DateTime?)a.Timestamp);
            var from = lastOk ?? since;
            var failures = db.AuditLogs.AsNoTracking()
                .Where(a => a.Action == AuditActions.LoginFailed && a.TargetId == key && a.Timestamp > from);
            return (await failures.CountAsync(), await failures.MaxAsync(a => (DateTime?)a.Timestamp));
        }
    }

    public static class AuditActions
    {
        public const string LoginSucceeded = "LoginSucceeded";
        public const string LoginFailed = "LoginFailed";
        public const string LoginLockedOut = "LoginLockedOut";
        public const string LoggedOut = "LoggedOut";
        public const string SessionEnded = "SessionEnded";
        public const string AccessDenied = "AccessDenied";
        public const string PasswordChanged = "PasswordChanged";
        public const string PasswordReset = "PasswordReset";
        public const string RoleChanged = "RoleChanged";
        public const string StatusChanged = "StatusChanged";
        public const string AccountCreated = "AccountCreated";
        public const string ReportExported = "ReportExported";
        public const string SettingChanged = "SettingChanged";
        public const string AuditExported = "AuditExported";
        public const string ChainVerified = "ChainVerified";
    }
}
