using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public enum SettingType
    {
        Whole,
        Money,
        Flag
    }

    public sealed record SettingDefinition(
        string Key, string Group, string Label, string Help, SettingType Type, string Default, decimal Min = 0, decimal Max = 0);

    // Every rule an administrator can change without touching the source code. A rule that isn't stored in the database
    // uses the default given here, so a fresh install works before anyone opens the settings page.
    public static class SettingCatalog
    {
        public const string HoldMinDays = "Membership.HoldMinDays";
        public const string HoldMaxDays = "Membership.HoldMaxDays";
        public const string HoldAutoApproveDays = "Membership.HoldAutoApproveDays";
        public const string HoldYearlyLimitDays = "Membership.HoldYearlyLimitDays";
        public const string HoldMinMembershipDays = "Membership.HoldMinMembershipDays";
        public const string ChangeMaxDaysAhead = "Membership.ChangeMaxDaysAhead";

        public const string GuestEnabled = "Guest.Enabled";
        public const string GuestPrice = "Guest.DayPassPrice";
        public const string GuestMaxPerDay = "Guest.MaxPerDay";
        public const string GuestMaxPerEmailPerMonth = "Guest.MaxPerEmailPerMonth";
        public const string GuestMaxAdvanceDays = "Guest.MaxAdvanceDays";
        public const string GuestMinAge = "Guest.MinAge";

        public const string EnforceHours = "Booking.EnforceOperatingHours";
        public const string CheckInLeadMinutes = "Attendance.CheckInLeadMinutes";
        public const string ReminderLeadHours = "Notifications.ReminderLeadHours";
        public const string RenewalNoticeDays = "Notifications.RenewalNoticeDays";
        public const string MaxFailedLogins = "Security.MaxFailedLogins";
        public const string LockoutMinutes = "Security.LockoutMinutes";

        public static readonly IReadOnlyList<SettingDefinition> All = new SettingDefinition[]
        {
            new(HoldMinDays, "Membership holds", "Shortest hold (days)", "A hold request must last at least this long.", SettingType.Whole, "7", 1, 365),
            new(HoldMaxDays, "Membership holds", "Longest hold (days)", "A single hold can't be longer than this.", SettingType.Whole, "90", 1, 365),
            new(HoldAutoApproveDays, "Membership holds", "Auto-approve up to (days)", "Holds this short or shorter are approved without a manager.", SettingType.Whole, "30", 0, 365),
            new(HoldYearlyLimitDays, "Membership holds", "Hold days per year", "Total hold days allowed in a 12-month period.", SettingType.Whole, "90", 1, 365),
            new(HoldMinMembershipDays, "Membership holds", "Minimum membership age (days)", "A member must have been on their contract this long before holding.", SettingType.Whole, "30", 0, 730),
            new(ChangeMaxDaysAhead, "Membership requests", "Furthest start date (days ahead)", "How far in the future a hold, cancellation or plan change may be dated.", SettingType.Whole, "60", 1, 365),

            new(GuestEnabled, "Guest passes", "Guest day passes available", "Turn off to stop new guest registrations.", SettingType.Flag, "true"),
            new(GuestPrice, "Guest passes", "Day pass price ($)", "Charged for each guest day pass.", SettingType.Money, "10.00", 0, 500),
            new(GuestMaxPerDay, "Guest passes", "Guests per day", "Most guest passes issued for one date (the guest limit for the facility).", SettingType.Whole, "50", 1, 1000),
            new(GuestMaxPerEmailPerMonth, "Guest passes", "Visits per guest per month", "Most passes one guest email can hold in a calendar month.", SettingType.Whole, "3", 1, 31),
            new(GuestMaxAdvanceDays, "Guest passes", "Book ahead (days)", "How far ahead a guest pass can be registered.", SettingType.Whole, "30", 0, 365),
            new(GuestMinAge, "Guest passes", "Youngest guest (age)", "Guests younger than this can't get a day pass. Set to 0 for no limit.", SettingType.Whole, "18", 0, 100),

            new(EnforceHours, "Scheduling", "Enforce operating hours", "Appointments and guest visits must fall inside the posted hours and outside closures.", SettingType.Flag, "true"),
            new(CheckInLeadMinutes, "Scheduling", "Check-in opens before a session (minutes)", "Instructors can record attendance this long before a session starts.", SettingType.Whole, "60", 0, 240),

            new(ReminderLeadHours, "Notifications", "Session reminder lead time (hours)", "How long before a session or appointment the reminder is sent.", SettingType.Whole, "24", 1, 168),
            new(RenewalNoticeDays, "Notifications", "Renewal notice (days before)", "How long before a billing date the renewal notice is sent.", SettingType.Whole, "3", 1, 30),

            new(MaxFailedLogins, "Security", "Failed sign-ins before lockout", "After this many wrong passwords in a row, sign-in is paused.", SettingType.Whole, "5", 3, 20),
            new(LockoutMinutes, "Security", "Lockout length (minutes)", "How long sign-in is paused for that email address.", SettingType.Whole, "15", 1, 1440)
        };

        public static SettingDefinition? Find(string key) => All.FirstOrDefault(d => d.Key == key);
    }

    // A point-in-time copy of every rule, so one request never sees half of an update.
    public sealed class RuleSnapshot
    {
        private readonly Dictionary<string, string> values;

        public RuleSnapshot(Dictionary<string, string> stored)
        {
            values = stored;
        }

        public static RuleSnapshot Defaults { get; } = new(new Dictionary<string, string>());

        private string Raw(string key) => values.TryGetValue(key, out var v) ? v : SettingCatalog.Find(key)?.Default ?? "0";

        public string Text(string key) => Raw(key);

        public int Int(string key) =>
            int.TryParse(Raw(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                ? n : int.Parse(SettingCatalog.Find(key)?.Default ?? "0", CultureInfo.InvariantCulture);

        public decimal Decimal(string key) =>
            decimal.TryParse(Raw(key), NumberStyles.Number, CultureInfo.InvariantCulture, out var n)
                ? n : decimal.Parse(SettingCatalog.Find(key)?.Default ?? "0", CultureInfo.InvariantCulture);

        public bool Bool(string key) =>
            bool.TryParse(Raw(key), out var b) ? b : bool.Parse(SettingCatalog.Find(key)?.Default ?? "false");
    }

    // The rules in force right now. Read from anywhere with no database call; reloaded when an administrator saves
    // and on a timer, so a change made on another server instance is picked up too.
    public static class FacilityRules
    {
        private static volatile RuleSnapshot current = RuleSnapshot.Defaults;

        public static RuleSnapshot Current => current;

        public static int Int(string key) => current.Int(key);

        public static decimal Decimal(string key) => current.Decimal(key);

        public static bool Bool(string key) => current.Bool(key);

        public static async Task ReloadAsync(WellnessCenterContext db)
        {
            var stored = await db.FacilitySettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value);
            current = new RuleSnapshot(stored);
        }
    }
}
