using System.Security.Claims;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    // What a signed-in person is allowed to do. Each permission is a claim on their sign-in and an authorization policy of the same
    // name, so pages protect themselves with [Authorize(Policy = Permissions.X)] and the rule lives in one place.
    public static class Permissions
    {
        public const string ClaimType = "permission";

        public const string ManageUsers = "ManageUsers";
        public const string ManageSettings = "ManageSettings";
        public const string ViewAuditLog = "ViewAuditLog";
        public const string ManageMembers = "ManageMembers";
        public const string ManagePricing = "ManagePricing";
        public const string ManageServices = "ManageServices";
        public const string ViewReports = "ViewReports";
        public const string ManageBilling = "ManageBilling";
        public const string SendAnnouncements = "SendAnnouncements";
        public const string ManagePolicies = "ManagePolicies";
        public const string ManageEquipment = "ManageEquipment";
        public const string ProcessPayments = "ProcessPayments";
        public const string ProcessCheckIn = "ProcessCheckIn";
        public const string ManageSchedules = "ManageSchedules";
        public const string RecordAttendance = "RecordAttendance";
        public const string ManageAvailability = "ManageAvailability";
        public const string HandleMaintenance = "HandleMaintenance";
        public const string ReportMaintenance = "ReportMaintenance";

        public static readonly IReadOnlyList<(string Key, string Label)> All = new[]
        {
            (ManageUsers, "Manage user accounts and roles"),
            (ManageSettings, "Configure facility rules and settings"),
            (ViewAuditLog, "View the audit log and security events"),
            (ManageMembers, "Add, edit and remove member records"),
            (ManagePricing, "Change membership plans and program prices"),
            (ManageServices, "Edit the services and amenities catalog (administrators only)"),
            (ViewReports, "Generate and export reports"),
            (ManageBilling, "Run recurring billing and approve refunds and adjustments"),
            (SendAnnouncements, "Send announcements and emergency broadcasts"),
            (ManagePolicies, "Maintain waivers and policies"),
            (ManageEquipment, "Manage equipment and assign maintenance work"),
            (ProcessPayments, "Take payments and request refunds"),
            (ProcessCheckIn, "Check members and guests in at the front desk"),
            (ManageSchedules, "Schedule classes and programs and assign staff shifts"),
            (RecordAttendance, "Record attendance for sessions they lead"),
            (ManageAvailability, "Manage their own training availability"),
            (HandleMaintenance, "Work on assigned maintenance tickets"),
            (ReportMaintenance, "Submit maintenance reports")
        };
    }

    public sealed record RoleDefinition(string Name, string Description, IReadOnlyList<string> Permissions)
    {
        public bool IsAdministrator => Name == RoleCatalog.Administrator;
        public bool IsManagerLevel => RoleCatalog.IsManagerLevel(Name);
    }

    // The staff roles that can be assigned, in three tiers: staff (front desk, trainers, instructors, maintenance), the Manager who
    // runs day-to-day operations, and the Administrator who also runs the system itself (accounts, settings, audit log).
    // Staff.Role holds one of these names; the rest of the app matches parts of the name
    // ("Trainer", "Instructor", "Front Desk", "Maintenance"), so new staff roles must keep those words.
    public static class RoleCatalog
    {
        public const string Administrator = "Administrator";
        public const string Manager = "Manager";

        private static readonly string[] Everyone = { Permissions.ReportMaintenance };

        // What a manager can do: everything about running the facility, but nothing about accounts, settings or the audit log.
        private static readonly string[] ManagerPermissions =
        {
            Permissions.ManageMembers, Permissions.ManagePricing, Permissions.ViewReports, Permissions.ManageBilling,
            Permissions.SendAnnouncements, Permissions.ManagePolicies, Permissions.ManageEquipment, Permissions.ProcessPayments,
            Permissions.ProcessCheckIn, Permissions.ManageSchedules, Permissions.RecordAttendance, Permissions.HandleMaintenance,
            Permissions.ReportMaintenance
        };

        public static readonly IReadOnlyList<RoleDefinition> All = new[]
        {
            new RoleDefinition(Administrator,
                "Runs the system: user accounts and roles, facility settings and the audit log. Also holds every manager permission.",
                Permissions.All.Select(p => p.Key).ToArray()),
            new RoleDefinition(Manager,
                "Runs day-to-day operations: members, plans and pricing, schedules, billing approvals, reports, announcements, policies and maintenance.",
                ManagerPermissions),
            new RoleDefinition("Front Desk Associate",
                "Works the front desk: checks members and guests in, takes payments and raises refund requests.",
                Everyone.Concat(new[] { Permissions.ProcessPayments, Permissions.ProcessCheckIn }).ToArray()),
            new RoleDefinition("Personal Trainer",
                "Offers one-to-one appointments and leads sessions.",
                Everyone.Concat(new[] { Permissions.RecordAttendance, Permissions.ManageAvailability }).ToArray()),
            new RoleDefinition("Strength Trainer",
                "Offers one-to-one appointments and leads strength sessions.",
                Everyone.Concat(new[] { Permissions.RecordAttendance, Permissions.ManageAvailability }).ToArray()),
            new RoleDefinition("Fitness Instructor",
                "Leads group classes and records their attendance.",
                Everyone.Concat(new[] { Permissions.RecordAttendance }).ToArray()),
            new RoleDefinition("Youth Instructor",
                "Leads youth programs and records their attendance.",
                Everyone.Concat(new[] { Permissions.RecordAttendance }).ToArray()),
            new RoleDefinition("Maintenance Technician",
                "Repairs equipment and resolves maintenance tickets assigned to them.",
                Everyone.Concat(new[] { Permissions.HandleMaintenance }).ToArray())
        };

        public static RoleDefinition? Find(string? name) =>
            All.FirstOrDefault(r => string.Equals(r.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

        public static bool IsKnown(string? name) => Find(name) is not null;

        // Managers and administrators: the people who approve refunds, handle every ticket and manage anyone's schedule.
        public static bool IsManagerLevel(string? role) =>
            string.Equals(role?.Trim(), Administrator, StringComparison.OrdinalIgnoreCase)
            || string.Equals(role?.Trim(), Manager, StringComparison.OrdinalIgnoreCase);

        // A staff member whose stored role isn't in the catalog (typed by hand years ago) can still sign in as plain staff.
        public static IReadOnlyList<string> PermissionsFor(string? role) => Find(role)?.Permissions ?? Everyone;

        public static bool Has(string? role, string permission) => PermissionsFor(role).Contains(permission);

        public static bool Has(ClaimsPrincipal user, string permission) =>
            user.HasClaim(Permissions.ClaimType, permission);
    }
}
