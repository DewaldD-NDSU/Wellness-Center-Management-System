using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public sealed record FacilityResult(bool Success, string Message);

    public sealed record HoursInput(DayOfWeek Day, bool IsClosed, TimeSpan OpensAt, TimeSpan ClosesAt);

    public sealed record OpenCheck(bool Open, string? Reason)
    {
        public static readonly OpenCheck Yes = new(true, null);
    }

    public sealed record AccessCheck(bool Allowed, IReadOnlyList<string> Reasons);

    public sealed record GuestLimitCheck(bool Allowed, string? Reason);

    // Operating hours, closures, amenities and the settings page's saves. Static like the other services: every method takes the
    // context and the acting user, and re-checks on the server that the user is an administrator.
    public static class FacilityService
    {
        // Used when a day has no saved hours yet (settings page, new amenities) and by the seed data for weekdays.
        public static readonly TimeSpan DefaultOpens = TimeSpan.FromHours(6);
        public static readonly TimeSpan DefaultCloses = TimeSpan.FromHours(22);

        public static Task<bool> CanConfigureAsync(WellnessCenterContext db, int userId) =>
            TrainerBookingService.IsAdminAsync(db, userId);

        private static FacilityResult Fail(string message) => new(false, message);

        private static async Task<FacilityResult?> DenyUnlessAdminAsync(WellnessCenterContext db, int userId, string what)
        {
            if (await CanConfigureAsync(db, userId))
            {
                return null;
            }

            await AuditService.LogAsync(AuditCategory.Security, AuditActions.AccessDenied,
                $"Blocked attempt to {what} (administrator only).", AuditSeverity.Warning, succeeded: false);
            return Fail("Only an administrator can change facility settings.");
        }

        public static string FormatTime(TimeSpan time) => DateTime.Today.Add(time).ToString("h:mm tt", CultureInfo.CurrentCulture);

        // ---- Rules -------------------------------------------------------------------------------------------

        public static async Task<FacilityResult> SaveRulesAsync(WellnessCenterContext db, int userId, IReadOnlyDictionary<string, string> submitted)
        {
            if (await DenyUnlessAdminAsync(db, userId, "change facility rules") is { } denied)
            {
                return denied;
            }

            var clean = new Dictionary<string, string>();
            foreach (var (key, raw) in submitted)
            {
                var definition = SettingCatalog.Find(key);
                if (definition is null)
                {
                    return Fail($"\"{key}\" isn't a setting.");
                }

                var text = (raw ?? string.Empty).Trim();
                switch (definition.Type)
                {
                    case SettingType.Whole:
                        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)
                            || whole < definition.Min || whole > definition.Max)
                        {
                            return Fail($"{definition.Label} must be a whole number from {definition.Min:0} to {definition.Max:0}.");
                        }

                        clean[key] = whole.ToString(CultureInfo.InvariantCulture);
                        break;
                    case SettingType.Money:
                        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var money)
                            || money < definition.Min || money > definition.Max || decimal.Round(money, 2) != money)
                        {
                            return Fail($"{definition.Label} must be an amount from {definition.Min:0.00} to {definition.Max:0.00}.");
                        }

                        clean[key] = money.ToString("0.00", CultureInfo.InvariantCulture);
                        break;
                    default:
                        if (!bool.TryParse(text, out var flag))
                        {
                            return Fail($"{definition.Label} must be on or off.");
                        }

                        clean[key] = flag ? "true" : "false";
                        break;
                }
            }

            var stored = await db.FacilitySettings.ToDictionaryAsync(s => s.Key);
            string Merged(string key) => clean.TryGetValue(key, out var v) ? v : stored.TryGetValue(key, out var s) ? s.Value : SettingCatalog.Find(key)!.Default;
            int MergedInt(string key) => int.Parse(Merged(key), CultureInfo.InvariantCulture);

            if (MergedInt(SettingCatalog.HoldMinDays) > MergedInt(SettingCatalog.HoldMaxDays))
            {
                return Fail("The shortest hold can't be longer than the longest hold.");
            }

            if (MergedInt(SettingCatalog.HoldAutoApproveDays) > MergedInt(SettingCatalog.HoldMaxDays))
            {
                return Fail("Auto-approval can't go past the longest hold.");
            }

            var actor = await db.Staff.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Name).FirstOrDefaultAsync();
            var changes = new List<(SettingDefinition Definition, string Old, string New)>();
            foreach (var (key, value) in clean)
            {
                var definition = SettingCatalog.Find(key)!;
                var old = stored.TryGetValue(key, out var existing) ? existing.Value : definition.Default;
                if (old == value)
                {
                    continue;
                }

                changes.Add((definition, old, value));
                if (existing is null)
                {
                    db.FacilitySettings.Add(new FacilitySetting { Key = key, Value = value, UpdatedById = userId, UpdatedByName = actor });
                }
                else
                {
                    existing.Value = value;
                    existing.UpdatedAt = DateTime.UtcNow;
                    existing.UpdatedById = userId;
                    existing.UpdatedByName = actor;
                }
            }

            if (changes.Count == 0)
            {
                return new FacilityResult(true, "Nothing changed.");
            }

            await db.SaveChangesAsync();
            await FacilityRules.ReloadAsync(db);

            foreach (var (definition, old, value) in changes)
            {
                await AuditService.LogAsync(AuditCategory.Settings, AuditActions.SettingChanged,
                    $"{definition.Label}: {old} → {value}", AuditSeverity.Warning,
                    "FacilitySetting", definition.Key, $"{definition.Group} / {definition.Key}: {old} → {value}");
            }

            return new FacilityResult(true, changes.Count == 1 ? "1 setting saved." : $"{changes.Count} settings saved.");
        }

        // ---- Hours and closures ------------------------------------------------------------------------------

        public static async Task<List<OperatingHours>> GetWeekAsync(WellnessCenterContext db, int? amenityId)
        {
            var rows = await db.OperatingHours.AsNoTracking().Where(h => h.AmenityId == amenityId).ToListAsync();
            return Enumerable.Range(0, 7)
                .Select(i => (DayOfWeek)((i + 1) % 7))
                .Select(d => rows.FirstOrDefault(r => r.Day == d)
                    ?? new OperatingHours { AmenityId = amenityId, Day = d, OpensAt = DefaultOpens, ClosesAt = DefaultCloses })
                .ToList();
        }

        // Which hours apply: an amenity with its own schedule uses it, everything else follows the facility.
        private static async Task<int?> HoursOwnerAsync(WellnessCenterContext db, int? amenityId)
        {
            if (amenityId is null)
            {
                return null;
            }

            var uses = await db.Amenities.AsNoTracking().Where(a => a.AmenityId == amenityId).Select(a => (bool?)a.UsesFacilityHours).FirstOrDefaultAsync();
            return uses == false ? amenityId : null;
        }

        // Is the facility (or amenity) open for the whole of [start, end]? Times are local, like appointments and sessions.
        public static async Task<OpenCheck> CheckOpenAsync(WellnessCenterContext db, int? amenityId, DateTime start, DateTime end)
        {
            if (amenityId is not null)
            {
                var amenity = await db.Amenities.AsNoTracking().FirstOrDefaultAsync(a => a.AmenityId == amenityId);
                if (amenity is null || !amenity.IsActive)
                {
                    return new OpenCheck(false, $"{amenity?.Name ?? "This area"} is not in service.");
                }
            }

            var date = start.Date;
            var closure = await db.FacilityClosures.AsNoTracking()
                .Where(c => c.Date == date && (c.AmenityId == null || c.AmenityId == amenityId))
                .FirstOrDefaultAsync();
            if (closure is not null)
            {
                return new OpenCheck(false, $"Closed on {date:MMM d}: {closure.Reason}.");
            }

            var owner = await HoursOwnerAsync(db, amenityId);
            var week = await db.OperatingHours.AsNoTracking().Where(h => h.AmenityId == owner).ToListAsync();
            if (week.Count == 0)
            {
                return OpenCheck.Yes;
            }

            var day = week.FirstOrDefault(h => h.Day == start.DayOfWeek);
            if (day is null || day.IsClosed)
            {
                return new OpenCheck(false, $"Closed on {start.DayOfWeek}s.");
            }

            if (start.TimeOfDay < day.OpensAt || end.Date != start.Date || end.TimeOfDay > day.ClosesAt)
            {
                return new OpenCheck(false, $"Open {FormatTime(day.OpensAt)} – {FormatTime(day.ClosesAt)} on {start.DayOfWeek}s.");
            }

            return OpenCheck.Yes;
        }

        // Applies the "enforce operating hours" rule, so callers don't each have to read the setting.
        public static async Task<OpenCheck> CheckFacilityOpenForBookingAsync(WellnessCenterContext db, DateTime start, DateTime end) =>
            FacilityRules.Bool(SettingCatalog.EnforceHours) ? await CheckOpenAsync(db, null, start, end) : OpenCheck.Yes;

        // Sessions and shifts name a room ("Pool") while amenities have fuller names ("Swimming Pool"). A room belongs to the amenity
        // whose name is the same as, or contains, the room name, so that amenity's hours, closures and in-service status apply there.
        public static async Task<int?> FindAmenityForRoomAsync(WellnessCenterContext db, string? room)
        {
            var name = room?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length < 3)
            {
                return null;
            }

            var amenities = await db.Amenities.AsNoTracking().Select(a => new { a.AmenityId, a.Name }).ToListAsync();
            var exact = amenities.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var partial = exact ?? amenities.FirstOrDefault(a => a.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            return partial?.AmenityId;
        }

        // Like CheckFacilityOpenForBookingAsync, but a room that is an amenity (the pool, say) follows that amenity's own schedule.
        public static async Task<OpenCheck> CheckRoomOpenForBookingAsync(WellnessCenterContext db, string? room, DateTime start, DateTime end)
        {
            if (!FacilityRules.Bool(SettingCatalog.EnforceHours))
            {
                return OpenCheck.Yes;
            }

            var open = await CheckOpenAsync(db, null, start, end);
            if (!open.Open)
            {
                return open;
            }

            return await FindAmenityForRoomAsync(db, room) is int amenityId
                ? await CheckOpenAsync(db, amenityId, start, end)
                : open;
        }

        public static async Task<FacilityResult> SaveHoursAsync(
            WellnessCenterContext db, int userId, int? amenityId, IReadOnlyList<HoursInput> week)
        {
            if (await DenyUnlessAdminAsync(db, userId, "change operating hours") is { } denied)
            {
                return denied;
            }

            foreach (var day in week)
            {
                if (!day.IsClosed && day.ClosesAt <= day.OpensAt)
                {
                    return Fail($"{day.Day}: closing time must be after opening time.");
                }
            }

            var existing = await db.OperatingHours.Where(h => h.AmenityId == amenityId).ToListAsync();
            var changed = new List<string>();
            foreach (var input in week)
            {
                var row = existing.FirstOrDefault(h => h.Day == input.Day);
                var opens = input.IsClosed ? TimeSpan.Zero : input.OpensAt;
                var closes = input.IsClosed ? TimeSpan.Zero : input.ClosesAt;
                if (row is null)
                {
                    db.OperatingHours.Add(new OperatingHours { AmenityId = amenityId, Day = input.Day, IsClosed = input.IsClosed, OpensAt = opens, ClosesAt = closes });
                    changed.Add(input.Day.ToString());
                }
                else if (row.IsClosed != input.IsClosed || row.OpensAt != opens || row.ClosesAt != closes)
                {
                    row.IsClosed = input.IsClosed;
                    row.OpensAt = opens;
                    row.ClosesAt = closes;
                    changed.Add(input.Day.ToString());
                }
            }

            if (changed.Count == 0)
            {
                return new FacilityResult(true, "Nothing changed.");
            }

            await db.SaveChangesAsync();
            await AuditService.LogAsync(AuditCategory.Settings, AuditActions.SettingChanged,
                $"Operating hours changed ({string.Join(", ", changed)}).", AuditSeverity.Warning,
                "OperatingHours", amenityId?.ToString() ?? "facility");
            return new FacilityResult(true, "Hours saved.");
        }

        public static async Task<FacilityResult> AddClosureAsync(
            WellnessCenterContext db, int userId, DateTime date, string reason, int? amenityId)
        {
            if (await DenyUnlessAdminAsync(db, userId, "add a closure") is { } denied)
            {
                return denied;
            }

            reason = reason.Trim();
            if (reason.Length < 3)
            {
                return Fail("Give a reason for the closure.");
            }

            if (date.Date < DateTime.Today)
            {
                return Fail("A closure can't be in the past.");
            }

            if (await db.FacilityClosures.AnyAsync(c => c.Date == date.Date && c.AmenityId == amenityId))
            {
                return Fail("That date is already closed.");
            }

            var actor = await db.Staff.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Name).FirstOrDefaultAsync();
            db.FacilityClosures.Add(new FacilityClosure
            {
                Date = date.Date,
                Reason = AuditService.Trim(reason, 200),
                AmenityId = amenityId,
                CreatedByName = actor
            });
            await db.SaveChangesAsync();
            await AuditService.LogAsync(AuditCategory.Settings, AuditActions.SettingChanged,
                $"Closure added for {date:MMM d, yyyy}: {reason}", AuditSeverity.Warning, "FacilityClosure", date.ToString("yyyy-MM-dd"));
            return new FacilityResult(true, "Closure added.");
        }

        public static async Task<FacilityResult> RemoveClosureAsync(WellnessCenterContext db, int userId, int closureId)
        {
            if (await DenyUnlessAdminAsync(db, userId, "remove a closure") is { } denied)
            {
                return denied;
            }

            var closure = await db.FacilityClosures.FirstOrDefaultAsync(c => c.ClosureId == closureId);
            if (closure is null)
            {
                return Fail("That closure no longer exists.");
            }

            db.FacilityClosures.Remove(closure);
            await db.SaveChangesAsync();
            await AuditService.LogAsync(AuditCategory.Settings, AuditActions.SettingChanged,
                $"Closure removed for {closure.Date:MMM d, yyyy}: {closure.Reason}", AuditSeverity.Warning, "FacilityClosure", closureId.ToString());
            return new FacilityResult(true, "Closure removed.");
        }

        // ---- Amenities ---------------------------------------------------------------------------------------

        public static async Task<FacilityResult> SaveAmenityAsync(WellnessCenterContext db, int userId, Amenity input)
        {
            if (await DenyUnlessAdminAsync(db, userId, "change an amenity") is { } denied)
            {
                return denied;
            }

            var name = input.Name.Trim();
            if (name.Length < 2 || name.Length > 100)
            {
                return Fail("Name must be 2 to 100 characters.");
            }

            if (input.MinAge is < 0 or > 120 || input.MinTier is < 0 or > 100 || input.Capacity is < 0 or > 100000)
            {
                return Fail("Check the age, plan level and capacity limits.");
            }

            if (await db.Amenities.AnyAsync(a => a.Name == name && a.AmenityId != input.AmenityId))
            {
                return Fail("Another amenity already has that name.");
            }

            Amenity target;
            if (input.AmenityId == 0)
            {
                target = new Amenity();
                db.Amenities.Add(target);
            }
            else
            {
                var found = await db.Amenities.FirstOrDefaultAsync(a => a.AmenityId == input.AmenityId);
                if (found is null)
                {
                    return Fail("That amenity no longer exists.");
                }

                target = found;
            }

            target.Name = name;
            target.Description = string.IsNullOrWhiteSpace(input.Description) ? null : AuditService.Trim(input.Description.Trim(), 500);
            target.IsActive = input.IsActive;
            target.UsesFacilityHours = input.UsesFacilityHours;
            target.MinAge = input.MinAge;
            target.MinTier = input.MinTier;
            target.RequiresActiveMembership = input.RequiresActiveMembership;
            target.GuestsAllowed = input.GuestsAllowed;
            target.RequiresWaiver = input.RequiresWaiver;
            target.Capacity = input.Capacity;
            await db.SaveChangesAsync();
            return new FacilityResult(true, $"{name} saved.");
        }

        public static async Task<FacilityResult> DeleteAmenityAsync(WellnessCenterContext db, int userId, int amenityId)
        {
            if (await DenyUnlessAdminAsync(db, userId, "delete an amenity") is { } denied)
            {
                return denied;
            }

            var amenity = await db.Amenities.FirstOrDefaultAsync(a => a.AmenityId == amenityId);
            if (amenity is null)
            {
                return Fail("That amenity no longer exists.");
            }

            db.Amenities.Remove(amenity);
            await db.SaveChangesAsync();
            return new FacilityResult(true, $"{amenity.Name} deleted.");
        }

        // The door reader: can this member go into this amenity right now? Every reason it can't is returned, not just the first.
        public static async Task<AccessCheck> CheckAccessAsync(WellnessCenterContext db, int memberId, int amenityId, DateTime localNow)
        {
            var amenity = await db.Amenities.AsNoTracking().FirstOrDefaultAsync(a => a.AmenityId == amenityId);
            if (amenity is null)
            {
                return new AccessCheck(false, new[] { "Unknown area." });
            }

            var member = await db.Members.AsNoTracking().Include(m => m.MembershipPlan).FirstOrDefaultAsync(m => m.UserId == memberId);
            if (member is null)
            {
                return new AccessCheck(false, new[] { "Not a member." });
            }

            var reasons = new List<string>();
            var open = await CheckOpenAsync(db, amenityId, localNow, localNow);
            if (!open.Open)
            {
                reasons.Add(open.Reason!);
            }

            if (amenity.RequiresActiveMembership && member.MembershipStatus != MemberMembershipStatus.Active)
            {
                reasons.Add(member.MembershipStatus == MemberMembershipStatus.Holding ? "Membership is on hold." : "Membership is not active.");
            }

            if (amenity.MinAge > 0)
            {
                if (!AgeHelper.HasDateOfBirth(member.DateOfBirth))
                {
                    reasons.Add("Date of birth is missing, so age can't be checked.");
                }
                else if (AgeHelper.CalculateAge(member.DateOfBirth) < amenity.MinAge)
                {
                    reasons.Add($"Must be {amenity.MinAge} or older.");
                }
            }

            if (amenity.MinTier > 0)
            {
                var plan = member.MembershipPlan;
                if (plan is null && member.LinkedHouseholdId is not null)
                {
                    var guardianId = await db.Households.AsNoTracking()
                        .Where(h => h.HouseholdId == member.LinkedHouseholdId).Select(h => (int?)h.PrimaryGuardianId).FirstOrDefaultAsync();
                    if (guardianId is not null)
                    {
                        plan = await db.Members.AsNoTracking().Where(m => m.UserId == guardianId).Select(m => m.MembershipPlan).FirstOrDefaultAsync();
                    }
                }

                if ((plan?.TierLevel ?? 0) < amenity.MinTier)
                {
                    reasons.Add($"Needs a membership at level {amenity.MinTier} or higher.");
                }
            }

            if (amenity.RequiresWaiver)
            {
                var participation = await PolicyService.CheckParticipationAsync(db, memberId);
                if (!participation.Allowed)
                {
                    reasons.Add("Waiver needed: " + participation.Describe());
                }
            }

            return new AccessCheck(reasons.Count == 0, reasons);
        }

        // ---- Guest passes ------------------------------------------------------------------------------------

        // The configurable guest limits and the open-day rule, checked before a pass is issued.
        public static async Task<GuestLimitCheck> CheckGuestVisitAsync(WellnessCenterContext db, string email, DateTime visitDate)
        {
            if (!FacilityRules.Bool(SettingCatalog.GuestEnabled))
            {
                return new GuestLimitCheck(false, "Guest day passes are not being issued right now.");
            }

            var date = visitDate.Date;
            if (date > DateTime.Today.AddDays(FacilityRules.Int(SettingCatalog.GuestMaxAdvanceDays)))
            {
                return new GuestLimitCheck(false, $"Passes can be booked up to {FacilityRules.Int(SettingCatalog.GuestMaxAdvanceDays)} days ahead.");
            }

            if (FacilityRules.Bool(SettingCatalog.EnforceHours))
            {
                var open = await CheckOpenAsync(db, null, date.AddHours(12), date.AddHours(12));
                if (!open.Open)
                {
                    return new GuestLimitCheck(false, open.Reason);
                }
            }

            var tomorrow = date.AddDays(1);
            var today = await db.GuestDayPasses.CountAsync(p => p.VisitDate >= date && p.VisitDate < tomorrow && p.PassStatus != GuestDayPassStatus.Cancelled);
            if (today >= FacilityRules.Int(SettingCatalog.GuestMaxPerDay))
            {
                return new GuestLimitCheck(false, "No more guest passes are available for that date.");
            }

            var monthStart = new DateTime(date.Year, date.Month, 1);
            var normalized = email.Trim().ToLower();
            var thisMonth = await db.GuestDayPasses.CountAsync(p =>
                p.Email.ToLower() == normalized && p.VisitDate >= monthStart && p.VisitDate < monthStart.AddMonths(1)
                && p.PassStatus != GuestDayPassStatus.Cancelled);
            if (thisMonth >= FacilityRules.Int(SettingCatalog.GuestMaxPerEmailPerMonth))
            {
                return new GuestLimitCheck(false, $"This email has reached the limit of {FacilityRules.Int(SettingCatalog.GuestMaxPerEmailPerMonth)} guest visits for the month.");
            }

            return new GuestLimitCheck(true, null);
        }
    }
}
