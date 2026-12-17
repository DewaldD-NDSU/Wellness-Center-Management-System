using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public sealed record HeldCertification(string Name, DateTime? ExpiresOn);

    public sealed record ShiftInput(int? ScheduleId, int StaffId, string Role, string Zone, DateTime Start, DateTime End, string? Notes);

    // Warnings never stop a save; they are shown so the manager can decide.
    public sealed record ShiftResult(bool Success, string Message, IReadOnlyList<string> Warnings);

    public sealed record ShiftRow(
        StaffSchedule Shift, string StaffName, string StaffRole, StaffStatus StaffStatus,
        IReadOnlyList<string> Conflicts, IReadOnlyList<string> Warnings);

    // A problem found by scanning the whole schedule. "Conflict" needs fixing; "Warning" needs a decision.
    public sealed record ScheduleIssue(bool IsConflict, string Message);

    // 8.4: shifts, who is qualified for what, and the checks between them. Static like the other services: every method takes the
    // context and the acting user, and re-checks on the server that the user may schedule staff.
    public static class StaffScheduleService
    {
        public const int MaxShiftHours = 16;
        public const int LongShiftHours = 10;

        private static ShiftResult Fail(string message) => new(false, message, Array.Empty<string>());

        public static async Task<bool> CanManageAsync(WellnessCenterContext db, int userId)
        {
            var role = await db.Staff.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Role).FirstOrDefaultAsync();
            return role is not null && RoleCatalog.Has(role, Permissions.ManageSchedules);
        }

        private static async Task<ShiftResult?> DenyUnlessManagerAsync(WellnessCenterContext db, int userId, string what)
        {
            if (await CanManageAsync(db, userId))
            {
                return null;
            }

            await AuditService.LogAsync(AuditCategory.Security, AuditActions.AccessDenied,
                $"Blocked attempt to {what} (needs permission to manage schedules).", AuditSeverity.Warning, succeeded: false);
            return Fail("You don't have permission to manage staff schedules.");
        }

        // ---- Qualifications ---------------------------------------------------------------------------------

        public static IReadOnlyList<string> SplitRequirements(string? text) =>
            (text ?? string.Empty)
                .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        // What each person holds: their recorded certifications plus the free-text certification on their staff record
        // (which never expires).
        public static async Task<Dictionary<int, List<HeldCertification>>> LoadHeldAsync(
            WellnessCenterContext db, IEnumerable<int> staffIds)
        {
            var ids = staffIds.Distinct().ToList();
            var held = ids.ToDictionary(id => id, _ => new List<HeldCertification>());

            var recorded = await db.StaffCertifications.AsNoTracking().Where(c => ids.Contains(c.StaffId)).ToListAsync();
            foreach (var cert in recorded)
            {
                held[cert.StaffId].Add(new HeldCertification(cert.Name, cert.ExpiresOn));
            }

            var legacy = await db.Staff.AsNoTracking().Where(s => ids.Contains(s.UserId))
                .Select(s => new { s.UserId, s.Certification }).ToListAsync();
            foreach (var row in legacy.Where(l => !string.IsNullOrWhiteSpace(l.Certification)))
            {
                held[row.UserId].Add(new HeldCertification(row.Certification!.Trim(), null));
            }

            return held;
        }

        // The requirements that aren't met on the given day, worded for display ("CPR" or "CPR (expired Mar 3, 2027)").
        public static IReadOnlyList<string> Gaps(IEnumerable<string> required, IEnumerable<HeldCertification> held, DateTime on)
        {
            var heldList = held.ToList();
            var gaps = new List<string>();
            foreach (var need in required)
            {
                var matches = heldList.Where(h => h.Name.Contains(need, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Any(h => h.ExpiresOn is null || h.ExpiresOn.Value.Date >= on.Date))
                {
                    continue;
                }

                gaps.Add(matches.Count > 0 ? $"{need} (expired {matches.Max(m => m.ExpiresOn)!.Value:MMM d, yyyy})" : need);
            }

            return gaps;
        }

        public static async Task<List<string>> GetRequirementsForRoleAsync(WellnessCenterContext db, string role) =>
            await db.RoleRequirements.AsNoTracking().Where(r => r.Role == role).OrderBy(r => r.Certification)
                .Select(r => r.Certification).ToListAsync();

        // ---- Checking a shift -------------------------------------------------------------------------------

        private static string Span(DateTime start, DateTime end) =>
            start.Date == end.Date
                ? $"{start:ddd, MMM d} {start:h:mm tt}–{end:h:mm tt}"
                : $"{start:ddd, MMM d h:mm tt} – {end:ddd, MMM d h:mm tt}";

        private static async Task<(List<string> Errors, List<string> Warnings)> CheckShiftAsync(WellnessCenterContext db, ShiftInput input)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            var role = input.Role?.Trim() ?? string.Empty;
            var zone = input.Zone?.Trim() ?? string.Empty;
            if (role.Length < 2 || role.Length > 50)
            {
                errors.Add("Choose a role of 2–50 characters for the shift.");
            }

            if (zone.Length < 2 || zone.Length > 100)
            {
                errors.Add("Enter a location or zone of 2–100 characters.");
            }

            if (input.Notes?.Trim().Length > 200)
            {
                errors.Add("Notes can be at most 200 characters.");
            }

            if (input.End <= input.Start)
            {
                errors.Add("The shift must end after it starts.");
            }
            else if ((input.End - input.Start).TotalHours > MaxShiftHours)
            {
                errors.Add($"A shift can't be longer than {MaxShiftHours} hours.");
            }
            else if (input.End <= DateTime.Now)
            {
                errors.Add("That shift is already over. Choose a shift that hasn't ended.");
            }

            var staff = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == input.StaffId);
            if (staff is null)
            {
                errors.Add("Choose a staff member.");
                return (errors, warnings);
            }

            if (staff.Status != StaffStatus.Active)
            {
                errors.Add($"{staff.Name} is {(staff.Status == StaffStatus.OnLeave ? "on leave" : "inactive")} and can't be given a shift.");
            }

            if (errors.Count > 0 && input.End <= input.Start)
            {
                return (errors, warnings);
            }

            // Conflicting shifts: any other shift for the same person that overlaps in time.
            var overlapping = await db.StaffSchedules.AsNoTracking()
                .Where(s => s.StaffId == input.StaffId && s.ScheduleId != (input.ScheduleId ?? 0)
                    && s.ShiftStart < input.End && s.ShiftEnd > input.Start)
                .OrderBy(s => s.ShiftStart)
                .ToListAsync();
            foreach (var other in overlapping)
            {
                errors.Add($"{staff.Name} already has a shift that overlaps this one: {other.AssignedRole}, {Span(other.ShiftStart, other.ShiftEnd)}.");
            }

            if (errors.Count > 0)
            {
                return (errors, warnings);
            }

            var required = await GetRequirementsForRoleAsync(db, role);
            if (required.Count > 0)
            {
                var held = await LoadHeldAsync(db, new[] { staff.UserId });
                var gaps = Gaps(required, held[staff.UserId], input.Start);
                if (gaps.Count > 0)
                {
                    warnings.Add($"{staff.Name} doesn't meet the certification requirements for {role}: missing {string.Join(", ", gaps)}.");
                }
            }

            if (!string.Equals(staff.Role, role, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"{staff.Name}'s role is {staff.Role}, not {role}.");
            }

            if ((input.End - input.Start).TotalHours > LongShiftHours)
            {
                warnings.Add($"This is a long shift ({(input.End - input.Start).TotalHours:0.#} hours).");
            }

            if (input.Start.Date == input.End.Date)
            {
                var open = await FacilityService.CheckOpenAsync(db, null, input.Start, input.End);
                if (open.Open && await FacilityService.FindAmenityForRoomAsync(db, input.Zone) is int zoneAmenity)
                {
                    open = await FacilityService.CheckOpenAsync(db, zoneAmenity, input.Start, input.End);
                }

                if (!open.Open)
                {
                    warnings.Add($"The shift is outside opening hours. {open.Reason}");
                }
            }

            return (errors, warnings);
        }

        // Lets the page show warnings and conflicts as the manager fills the form in, before anything is saved.
        public static async Task<ShiftResult> PreviewAsync(WellnessCenterContext db, ShiftInput input)
        {
            var (errors, warnings) = await CheckShiftAsync(db, input);
            return errors.Count > 0 ? new ShiftResult(false, string.Join(" ", errors), warnings) : new ShiftResult(true, "No conflicts.", warnings);
        }

        // ---- Saving -----------------------------------------------------------------------------------------

        public static async Task<ShiftResult> SaveShiftAsync(WellnessCenterContext db, int actingUserId, ShiftInput input)
        {
            var denied = await DenyUnlessManagerAsync(db, actingUserId, input.ScheduleId is null ? "assign a shift" : "change a shift");
            if (denied is not null)
            {
                return denied;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);

            var (errors, warnings) = await CheckShiftAsync(db, input);
            if (errors.Count > 0)
            {
                return new ShiftResult(false, string.Join(" ", errors), warnings);
            }

            var staffName = await db.Staff.AsNoTracking().Where(s => s.UserId == input.StaffId).Select(s => s.Name).FirstAsync();
            StaffSchedule shift;
            string verb;
            if (input.ScheduleId is int id)
            {
                var existing = await db.StaffSchedules.FirstOrDefaultAsync(s => s.ScheduleId == id);
                if (existing is null)
                {
                    return Fail("That shift no longer exists.");
                }

                shift = existing;
                verb = "updated";
            }
            else
            {
                shift = new StaffSchedule();
                db.StaffSchedules.Add(shift);
                verb = "assigned";
            }

            // Moving a shift for the same person goes through the shift's own check that it is the one being changed.
            if (input.ScheduleId is not null && shift.StaffId == input.StaffId)
            {
                shift.UpdateAvailability(input.StaffId, input.Start, input.End, new StaffSchedule.DateRange(shift.ShiftStart, shift.ShiftEnd));
            }

            shift.AssignShift(input.StaffId, input.Start, input.End, input.Role.Trim(), input.Zone.Trim());
            shift.Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();

            await NotificationEvents.QueueStaffNoticeAsync(db, input.StaffId,
                verb == "assigned" ? "New shift assigned" : "Your shift was changed",
                $"{shift.AssignedRole} at {shift.LocationZone}: {Span(shift.ShiftStart, shift.ShiftEnd)}.",
                "/staff-schedule");

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            await AuditService.LogAsync(AuditCategory.Facility, $"Shift{(verb == "assigned" ? "Assigned" : "Updated")}",
                $"Shift {verb} for {staffName}: {shift.AssignedRole}, {Span(shift.ShiftStart, shift.ShiftEnd)}.",
                warnings.Count > 0 ? AuditSeverity.Warning : AuditSeverity.Info, "StaffSchedule", shift.ScheduleId.ToString(),
                warnings.Count > 0 ? string.Join(" ", warnings) : null);

            return new ShiftResult(true, $"Shift {verb} for {staffName}.", warnings);
        }

        public static async Task<ShiftResult> DeleteShiftAsync(WellnessCenterContext db, int actingUserId, int scheduleId)
        {
            var denied = await DenyUnlessManagerAsync(db, actingUserId, "remove a shift");
            if (denied is not null)
            {
                return denied;
            }

            var shift = await db.StaffSchedules.FirstOrDefaultAsync(s => s.ScheduleId == scheduleId);
            if (shift is null)
            {
                return Fail("That shift no longer exists.");
            }

            var staffName = await db.Staff.AsNoTracking().Where(s => s.UserId == shift.StaffId).Select(s => s.Name).FirstOrDefaultAsync() ?? "staff";
            var summary = $"{shift.AssignedRole}, {Span(shift.ShiftStart, shift.ShiftEnd)}";
            db.StaffSchedules.Remove(shift);

            if (shift.ShiftEnd > DateTime.Now)
            {
                await NotificationEvents.QueueStaffNoticeAsync(db, shift.StaffId, "Shift removed", $"Your shift was removed: {summary}.", "/staff-schedule");
            }

            await db.SaveChangesAsync();
            await AuditService.LogAsync(AuditCategory.Facility, "ShiftRemoved", $"Shift removed for {staffName}: {summary}.",
                AuditSeverity.Info, "StaffSchedule", scheduleId.ToString());
            return new ShiftResult(true, $"Shift removed for {staffName}.", Array.Empty<string>());
        }

        // ---- Reading ----------------------------------------------------------------------------------------

        // Shifts that overlap [from, to), each with the conflicts and warnings that apply to it.
        public static async Task<List<ShiftRow>> GetShiftsAsync(WellnessCenterContext db, DateTime from, DateTime to, int? staffId = null)
        {
            var shifts = await db.StaffSchedules.AsNoTracking()
                .Where(s => s.ShiftStart < to && s.ShiftEnd > from && (staffId == null || s.StaffId == staffId))
                .OrderBy(s => s.ShiftStart).ThenBy(s => s.StaffId)
                .ToListAsync();
            if (shifts.Count == 0)
            {
                return new List<ShiftRow>();
            }

            var ids = shifts.Select(s => s.StaffId).Distinct().ToList();
            var people = await db.Staff.AsNoTracking().Where(s => ids.Contains(s.UserId)).ToDictionaryAsync(s => s.UserId);
            var held = await LoadHeldAsync(db, ids);
            var requirements = (await db.RoleRequirements.AsNoTracking().ToListAsync())
                .GroupBy(r => r.Role, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(r => r.Certification).ToList(), StringComparer.OrdinalIgnoreCase);

            // Overlaps are found against every shift of the same people, not just those inside the window.
            var allForPeople = await db.StaffSchedules.AsNoTracking().Where(s => ids.Contains(s.StaffId)).ToListAsync();

            var rows = new List<ShiftRow>();
            foreach (var shift in shifts)
            {
                people.TryGetValue(shift.StaffId, out var person);
                var conflicts = new List<string>();
                var warnings = new List<string>();

                foreach (var other in shift.DetectConflicts(allForPeople))
                {
                    conflicts.Add($"Overlaps another shift: {other.AssignedRole}, {Span(other.ShiftStart, other.ShiftEnd)}.");
                }

                if (person is not null && person.Status != StaffStatus.Active)
                {
                    conflicts.Add($"{person.Name} is {(person.Status == StaffStatus.OnLeave ? "on leave" : "inactive")}.");
                }

                if (requirements.TryGetValue(shift.AssignedRole, out var needs) && person is not null)
                {
                    var gaps = shift.VerifyCertifications(needs, held[person.UserId]);
                    if (gaps.Count > 0)
                    {
                        warnings.Add($"Missing certification: {string.Join(", ", gaps)}.");
                    }
                }

                if (person is not null && !string.Equals(person.Role, shift.AssignedRole, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add($"Staff role is {person.Role}.");
                }

                rows.Add(new ShiftRow(shift, person?.Name ?? "Unknown staff", person?.Role ?? "", person?.Status ?? StaffStatus.Inactive, conflicts, warnings));
            }

            return rows;
        }

        // Every conflict and warning in the window, one line each, for the manager's summary panel.
        public static async Task<List<ScheduleIssue>> ScanAsync(WellnessCenterContext db, DateTime from, DateTime to)
        {
            var issues = new List<ScheduleIssue>();
            var rows = await GetShiftsAsync(db, from, to);

            foreach (var row in rows)
            {
                var label = $"{row.StaffName}, {row.Shift.AssignedRole}, {Span(row.Shift.ShiftStart, row.Shift.ShiftEnd)}";

                // Overlaps are reported once per pair below, so only the other conflicts are listed here.
                foreach (var conflict in row.Conflicts.Where(c => !c.StartsWith("Overlaps", StringComparison.Ordinal)))
                {
                    issues.Add(new ScheduleIssue(true, $"{label}: {conflict}"));
                }

                foreach (var warning in row.Warnings.Where(w => w.StartsWith("Missing", StringComparison.Ordinal)))
                {
                    issues.Add(new ScheduleIssue(false, $"{label}: {warning}"));
                }
            }

            foreach (var group in rows.GroupBy(r => r.Shift.StaffId))
            {
                var ordered = group.OrderBy(r => r.Shift.ShiftStart).ToList();
                for (var i = 0; i < ordered.Count; i++)
                {
                    for (var j = i + 1; j < ordered.Count; j++)
                    {
                        var a = ordered[i].Shift;
                        var b = ordered[j].Shift;
                        if (b.ShiftStart < a.ShiftEnd)
                        {
                            issues.Add(new ScheduleIssue(true,
                                $"{ordered[i].StaffName} is double-booked: {a.AssignedRole}, {Span(a.ShiftStart, a.ShiftEnd)} overlaps {b.AssignedRole}, {Span(b.ShiftStart, b.ShiftEnd)}."));
                        }
                    }
                }
            }

            return issues;
        }

        // ---- Qualifications and requirements ----------------------------------------------------------------

        public static async Task<ShiftResult> AddCertificationAsync(
            WellnessCenterContext db, int actingUserId, int staffId, string name, DateTime? issuedOn, DateTime? expiresOn)
        {
            var denied = await DenyUnlessManagerAsync(db, actingUserId, "record a certification");
            if (denied is not null)
            {
                return denied;
            }

            name = (name ?? string.Empty).Trim();
            if (name.Length < 2 || name.Length > 100)
            {
                return Fail("Enter a certification name of 2–100 characters.");
            }

            if (issuedOn is not null && expiresOn is not null && expiresOn < issuedOn)
            {
                return Fail("A certification can't expire before it was issued.");
            }

            var staffName = await db.Staff.AsNoTracking().Where(s => s.UserId == staffId).Select(s => s.Name).FirstOrDefaultAsync();
            if (staffName is null)
            {
                return Fail("Choose a staff member.");
            }

            var existing = await db.StaffCertifications.FirstOrDefaultAsync(c => c.StaffId == staffId && c.Name == name);
            if (existing is null)
            {
                db.StaffCertifications.Add(new StaffCertification { StaffId = staffId, Name = name, IssuedOn = issuedOn?.Date, ExpiresOn = expiresOn?.Date });
            }
            else
            {
                existing.IssuedOn = issuedOn?.Date;
                existing.ExpiresOn = expiresOn?.Date;
            }

            await db.SaveChangesAsync();
            await AuditService.LogAsync(AuditCategory.Facility, "CertificationRecorded",
                $"{name} recorded for {staffName}{(expiresOn is null ? "" : $", expires {expiresOn:MMM d, yyyy}")}.",
                AuditSeverity.Info, "Staff", staffId.ToString());
            return new ShiftResult(true, $"{name} recorded for {staffName}.", Array.Empty<string>());
        }

        public static async Task<ShiftResult> RemoveCertificationAsync(WellnessCenterContext db, int actingUserId, int certificationId)
        {
            var denied = await DenyUnlessManagerAsync(db, actingUserId, "remove a certification");
            if (denied is not null)
            {
                return denied;
            }

            var cert = await db.StaffCertifications.FirstOrDefaultAsync(c => c.CertificationId == certificationId);
            if (cert is null)
            {
                return Fail("That certification no longer exists.");
            }

            db.StaffCertifications.Remove(cert);
            await db.SaveChangesAsync();
            await AuditService.LogAsync(AuditCategory.Facility, "CertificationRemoved",
                $"{cert.Name} removed from staff #{cert.StaffId}.", AuditSeverity.Info, "Staff", cert.StaffId.ToString());
            return new ShiftResult(true, "Certification removed.", Array.Empty<string>());
        }

        public static async Task<ShiftResult> AddRequirementAsync(WellnessCenterContext db, int actingUserId, string role, string certification)
        {
            var denied = await DenyUnlessManagerAsync(db, actingUserId, "change role requirements");
            if (denied is not null)
            {
                return denied;
            }

            role = (role ?? string.Empty).Trim();
            certification = (certification ?? string.Empty).Trim();
            if (role.Length < 2 || role.Length > 50 || certification.Length < 2 || certification.Length > 100)
            {
                return Fail("Choose a role and enter a certification of 2–100 characters.");
            }

            if (await db.RoleRequirements.AnyAsync(r => r.Role == role && r.Certification == certification))
            {
                return Fail($"{role} already requires {certification}.");
            }

            db.RoleRequirements.Add(new RoleRequirement { Role = role, Certification = certification });
            await db.SaveChangesAsync();
            await AuditService.LogAsync(AuditCategory.Facility, "RoleRequirementAdded", $"{role} now requires {certification}.",
                AuditSeverity.Info, "RoleRequirement", role);
            return new ShiftResult(true, $"{role} now requires {certification}.", Array.Empty<string>());
        }

        public static async Task<ShiftResult> RemoveRequirementAsync(WellnessCenterContext db, int actingUserId, int requirementId)
        {
            var denied = await DenyUnlessManagerAsync(db, actingUserId, "change role requirements");
            if (denied is not null)
            {
                return denied;
            }

            var requirement = await db.RoleRequirements.FirstOrDefaultAsync(r => r.RequirementId == requirementId);
            if (requirement is null)
            {
                return Fail("That requirement no longer exists.");
            }

            db.RoleRequirements.Remove(requirement);
            await db.SaveChangesAsync();
            await AuditService.LogAsync(AuditCategory.Facility, "RoleRequirementRemoved",
                $"{requirement.Role} no longer requires {requirement.Certification}.", AuditSeverity.Info, "RoleRequirement", requirement.Role);
            return new ShiftResult(true, "Requirement removed.", Array.Empty<string>());
        }
    }
}
