using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public enum AttendanceOutcome
    {
        Saved,
        NotFound,
        NotAllowed,
        OutsideWindow,
        InvalidParticipant,
        SupervisionNotConfirmed,
        NothingToSave
    }

    public readonly record struct AttendanceMark(int ParticipantId, AttendanceStatus Status);

    // One person on a session's roster: registered, or unregistered (a walk-in with no confirmed reservation).
    public sealed record RosterEntry(
        int ParticipantId,
        string Name,
        bool IsDependent,
        bool IsUnregistered,
        AttendanceStatus? Status,
        DateTime? CheckInUtc,
        string? GuardianName,
        string? GuardianPhone,
        string? WaiverIssue);

    // Staff-to-youth ratio for a youth session, and how many staff the current headcount needs.
    public readonly record struct SupervisionRule(int YouthPerStaff, int RequiredStaff);

    public sealed record SessionAttendanceSummary(
        int SessionId, string ServiceName, bool IsYouth, DateTime Start, DateTime End, string Room, string InstructorName,
        int Registered, int Present, int Late, int Absent, int NoShow, int Unregistered, bool CanRecord);

    public sealed record AttendanceRecord(
        int LogId, int ParticipantId, string ActivityName, DateTime SessionStart, string Room,
        DateTime CheckInUtc, AttendanceStatus Status, string EntryMethod);

    public readonly record struct UtilizationMetrics(int Sessions, int Capacity, int Attended, int Recorded)
    {
        // Share of the capacity of sessions with recorded attendance that was actually filled by people who showed up.
        public double UtilizationPercent => Capacity == 0 ? 0 : Math.Round(100.0 * Attended / Capacity, 1);

        // Share of recorded participants who showed up (present or late).
        public double AttendanceRatePercent => Recorded == 0 ? 0 : Math.Round(100.0 * Attended / Recorded, 1);
    }

    public static class AttendanceService
    {
        // Attendance can be recorded from the configured lead time before a session starts until a week after it ends.
        public static TimeSpan CheckInLeadTime => TimeSpan.FromMinutes(FacilityRules.Int(SettingCatalog.CheckInLeadMinutes));
        public static readonly TimeSpan RecordingGrace = TimeSpan.FromDays(7);

        public const string YouthConsentDocument = "Youth Participation Consent";
        public const string RosterEntryMethod = "Instructor Roster";
        public const string WalkInEntryMethod = "Walk-in";

        public static bool IsWithinRecordingWindow(ProgramSession session, DateTime now) =>
            now >= session.StartTime - CheckInLeadTime && now <= session.EndTime + RecordingGrace;

        // Only the session's assigned instructor (its organizer) or a manager may record or edit its attendance.
        public static async Task<bool> CanOrganizeAsync(WellnessCenterContext db, int actingUserId, int sessionId)
        {
            if (!await db.Staff.AnyAsync(s => s.UserId == actingUserId))
            {
                return false;
            }

            return await db.ProgramSessions.AnyAsync(s => s.SessionId == sessionId && s.InstructorId == actingUserId)
                || await TrainerBookingService.IsManagerAsync(db, actingUserId);
        }

        // Smaller groups for younger children and for anything in the pool.
        public static SupervisionRule GetSupervisionRule(ServiceCatalog service, ProgramSession session, int headcount)
        {
            var perStaff = service.AgeMax <= 12 || session.RoomLocation.Contains("Pool", StringComparison.OrdinalIgnoreCase) ? 8 : 10;
            return new SupervisionRule(perStaff, Math.Max(1, (int)Math.Ceiling(headcount / (double)perStaff)));
        }

        // The sessions an organizer can record attendance for (administrators see every session), with attendance counts.
        public static async Task<List<SessionAttendanceSummary>> GetOrganizerSessionsAsync(
            WellnessCenterContext db, int staffId, bool isAdmin, DateTime rangeStart, DateTime rangeEnd)
        {
            var sessions = await db.ProgramSessions.AsNoTracking()
                .Where(s => s.StartTime >= rangeStart && s.StartTime <= rangeEnd && (isAdmin || s.InstructorId == staffId))
                .OrderBy(s => s.StartTime)
                .ToListAsync();
            if (sessions.Count == 0)
            {
                return new List<SessionAttendanceSummary>();
            }

            var sessionIds = sessions.Select(s => s.SessionId).ToList();
            var serviceIds = sessions.Select(s => s.ServiceId).Distinct().ToList();
            var instructorIds = sessions.Select(s => s.InstructorId).Distinct().ToList();

            var services = await db.ServiceCatalogs.AsNoTracking()
                .Where(c => serviceIds.Contains(c.ServiceId))
                .ToDictionaryAsync(c => c.ServiceId);
            var instructors = await db.Staff.AsNoTracking()
                .Where(s => instructorIds.Contains(s.UserId))
                .ToDictionaryAsync(s => s.UserId, s => s.Name);

            var registered = await db.Reservations.AsNoTracking()
                .Where(r => sessionIds.Contains(r.ProgramSessionId) && r.Status == ReservationStatus.Confirmed)
                .GroupBy(r => r.ProgramSessionId)
                .Select(g => new { SessionId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.SessionId, g => g.Count);

            var logs = await db.AttendanceLogs.AsNoTracking()
                .Where(l => sessionIds.Contains(l.SessionId))
                .ToListAsync();
            var logsBySession = logs.ToLookup(l => l.SessionId);

            var now = DateTime.Now;
            return sessions.Select(s =>
            {
                var sessionLogs = logsBySession[s.SessionId].ToList();
                services.TryGetValue(s.ServiceId, out var service);
                return new SessionAttendanceSummary(
                    s.SessionId,
                    service?.ServiceName ?? "Unknown program",
                    service?.IsYouthProgram ?? false,
                    s.StartTime, s.EndTime, s.RoomLocation,
                    instructors.GetValueOrDefault(s.InstructorId, "Unassigned"),
                    registered.GetValueOrDefault(s.SessionId),
                    sessionLogs.Count(l => l.Status == AttendanceStatus.Present),
                    sessionLogs.Count(l => l.Status == AttendanceStatus.Late),
                    sessionLogs.Count(l => l.Status == AttendanceStatus.Absent),
                    sessionLogs.Count(l => l.Status == AttendanceStatus.NoShow),
                    sessionLogs.Count(l => l.IsUnregistered),
                    IsWithinRecordingWindow(s, now));
            }).ToList();
        }

        // The roster is everyone with a confirmed reservation plus anyone who already has an attendance entry.
        public static async Task<List<RosterEntry>> GetRosterAsync(WellnessCenterContext db, int sessionId)
        {
            var session = await db.ProgramSessions.AsNoTracking().FirstOrDefaultAsync(s => s.SessionId == sessionId);
            if (session is null)
            {
                return new List<RosterEntry>();
            }

            var logs = await LoadLatestLogsAsync(db, sessionId);

            // Everyone holding a spot or a waitlist place goes on the session's roster; waitlisted people who never
            // came are taken off again, since they were never attending.
            var booked = await (
                from r in db.Reservations.AsNoTracking()
                join m in db.Members.AsNoTracking() on r.MemberId equals m.UserId
                where r.ProgramSessionId == sessionId
                    && (r.Status == ReservationStatus.Confirmed || r.Status == ReservationStatus.Waitlisted)
                select new { r.Status, Member = m }
            ).ToListAsync();

            var confirmedIds = booked.Where(b => b.Status == ReservationStatus.Confirmed).Select(b => b.Member.UserId).ToHashSet();
            foreach (var entry in booked)
            {
                session.AddToRoster(entry.Member);
            }

            foreach (var entry in booked.Where(b => b.Status == ReservationStatus.Waitlisted && !logs.ContainsKey(b.Member.UserId)))
            {
                session.RemoveFromRoster(entry.Member);
            }

            // Walk-ins with an attendance entry but no reservation are not in the roster yet; BuildEntriesAsync loads them by id.
            var ids = session.GetRoster().Keys.Union(logs.Keys).ToList();
            return await BuildEntriesAsync(db, ids, confirmedIds, logs);
        }

        // Active members who could be added to this session's attendance without being registered: dependents for youth
        // programs, everyone else for adult programs. People already on the roster are left out.
        public static async Task<List<RosterEntry>> SearchUnregisteredAsync(WellnessCenterContext db, int sessionId, string term)
        {
            term = term.Trim();
            if (term.Length < 2)
            {
                return new List<RosterEntry>();
            }

            var isYouth = await (
                from s in db.ProgramSessions.AsNoTracking()
                join c in db.ServiceCatalogs.AsNoTracking() on s.ServiceId equals c.ServiceId
                where s.SessionId == sessionId
                select c.AgeMax < ServiceCatalog.AdultAge
            ).FirstOrDefaultAsync();

            var confirmedIds = await db.Reservations.AsNoTracking()
                .Where(r => r.ProgramSessionId == sessionId && r.Status == ReservationStatus.Confirmed)
                .Select(r => r.MemberId)
                .ToListAsync();
            var logs = await LoadLatestLogsAsync(db, sessionId);
            var excluded = confirmedIds.Union(logs.Keys).ToList();

            var query = db.Members.AsNoTracking()
                .Where(m => m.MembershipStatus == MemberMembershipStatus.Active
                    && !excluded.Contains(m.UserId)
                    && (m.Name.Contains(term) || m.Email.Contains(term)));

            query = isYouth
                ? query.Where(m => m.LinkedHouseholdId != null
                    && !db.Households.Any(h => h.HouseholdId == m.LinkedHouseholdId && h.PrimaryGuardianId == m.UserId))
                : query.Where(m => m.LinkedHouseholdId == null
                    || db.Households.Any(h => h.HouseholdId == m.LinkedHouseholdId && h.PrimaryGuardianId == m.UserId));

            var ids = await query.OrderBy(m => m.Name).Take(8).Select(m => m.UserId).ToListAsync();
            return await BuildEntriesAsync(db, ids, new HashSet<int>(), new Dictionary<int, AttendanceLog>());
        }

        // Saves the marks as the session's attendance. Existing entries are updated, so re-saving never duplicates a person.
        public static async Task<AttendanceOutcome> RecordAsync(
            WellnessCenterContext db, int actingUserId, int sessionId,
            IReadOnlyCollection<AttendanceMark> marks, bool supervisionConfirmed)
        {
            var session = await db.ProgramSessions.FirstOrDefaultAsync(s => s.SessionId == sessionId);
            if (session is null)
            {
                return AttendanceOutcome.NotFound;
            }

            // The organizer is decided here from the database, never from what the browser says.
            if (!await CanOrganizeAsync(db, actingUserId, sessionId))
            {
                return AttendanceOutcome.NotAllowed;
            }

            if (!IsWithinRecordingWindow(session, DateTime.Now))
            {
                return AttendanceOutcome.OutsideWindow;
            }

            var latest = marks.GroupBy(m => m.ParticipantId).Select(g => g.Last()).ToList();
            if (latest.Count == 0)
            {
                return AttendanceOutcome.NothingToSave;
            }

            if (latest.Any(m => !Enum.IsDefined(m.Status)))
            {
                return AttendanceOutcome.InvalidParticipant;
            }

            var service = await db.ServiceCatalogs.AsNoTracking().FirstOrDefaultAsync(c => c.ServiceId == session.ServiceId);
            var isYouth = service?.IsYouthProgram ?? false;

            // Youth sessions can't be signed off until the organizer confirms the required supervision is in place.
            if (isYouth && !supervisionConfirmed
                && latest.Any(m => m.Status is AttendanceStatus.Present or AttendanceStatus.Late))
            {
                return AttendanceOutcome.SupervisionNotConfirmed;
            }

            var ids = latest.Select(m => m.ParticipantId).ToList();
            var members = await db.Members.AsNoTracking().Where(m => ids.Contains(m.UserId)).ToDictionaryAsync(m => m.UserId);
            if (members.Count != ids.Count)
            {
                return AttendanceOutcome.InvalidParticipant;
            }

            var dependentIds = await GetDependentIdsAsync(db, members.Values);
            // The same audience rule as registration: dependents only in youth programs, everyone else only in adult ones.
            if (ids.Any(id => dependentIds.Contains(id) != isYouth))
            {
                return AttendanceOutcome.InvalidParticipant;
            }

            var confirmedIds = (await db.Reservations.AsNoTracking()
                .Where(r => r.ProgramSessionId == sessionId && r.Status == ReservationStatus.Confirmed && ids.Contains(r.MemberId))
                .Select(r => r.MemberId)
                .ToListAsync()).ToHashSet();
            var sessionLogs = await db.AttendanceLogs
                .Where(l => l.SessionId == sessionId && ids.Contains(l.ParticipantId))
                .OrderBy(l => l.LogId)
                .ToListAsync();

            var now = DateTime.UtcNow;
            foreach (var mark in latest)
            {
                var log = new AttendanceLog { ParticipantId = mark.ParticipantId }.GetAttendanceHistory(sessionLogs).LastOrDefault();
                if (log is not null)
                {
                    if (log.Status != mark.Status)
                    {
                        if (mark.Status == AttendanceStatus.NoShow)
                        {
                            log.MarkNoShow();
                        }
                        else
                        {
                            log.Status = mark.Status;
                        }

                        log.CheckInTimestamp = now;
                    }

                    log.RecordedByStaffId = actingUserId;
                    continue;
                }

                var unregistered = !confirmedIds.Contains(mark.ParticipantId);
                // Someone who isn't registered must at least hold an active membership to be added.
                if (unregistered && members[mark.ParticipantId].MembershipStatus != MemberMembershipStatus.Active)
                {
                    return AttendanceOutcome.InvalidParticipant;
                }

                var newLog = new AttendanceLog
                {
                    IsUnregistered = unregistered,
                    RecordedByStaffId = actingUserId
                };
                newLog.RecordAttendance(mark.ParticipantId, sessionId, now, unregistered ? WalkInEntryMethod : RosterEntryMethod, mark.Status);
                db.AttendanceLogs.Add(newLog);
            }

            await db.SaveChangesAsync();
            return AttendanceOutcome.Saved;
        }

        // A member's own history (plus their dependents' for a guardian). Read-only: nothing here changes a record.
        public static async Task<List<AttendanceRecord>> GetHistoryAsync(WellnessCenterContext db, IReadOnlyCollection<int> participantIds)
        {
            var rows = await (
                from l in db.AttendanceLogs.AsNoTracking()
                join s in db.ProgramSessions.AsNoTracking() on l.SessionId equals s.SessionId
                join c in db.ServiceCatalogs.AsNoTracking() on s.ServiceId equals c.ServiceId
                where participantIds.Contains(l.ParticipantId)
                select new { l.LogId, l.ParticipantId, c.ServiceName, s.StartTime, s.RoomLocation, l.CheckInTimestamp, l.Status, l.EntryMethod }
            ).ToListAsync();

            return rows
                .OrderByDescending(r => r.CheckInTimestamp)
                .Select(r => new AttendanceRecord(r.LogId, r.ParticipantId, r.ServiceName, r.StartTime, r.RoomLocation,
                    r.CheckInTimestamp, r.Status, r.EntryMethod))
                .ToList();
        }

        // Metrics are worked out from the saved logs each time, so they always reflect the latest recorded attendance.
        public static async Task<UtilizationMetrics> GetUtilizationAsync(WellnessCenterContext db, DateTime rangeStart, DateTime rangeEnd)
        {
            var rows = await (
                from l in db.AttendanceLogs.AsNoTracking()
                join s in db.ProgramSessions.AsNoTracking() on l.SessionId equals s.SessionId
                where s.StartTime >= rangeStart && s.StartTime <= rangeEnd
                select new { s.SessionId, s.MaxCapacity, l.Status }
            ).ToListAsync();

            var capacity = rows.GroupBy(r => r.SessionId).Sum(g => g.First().MaxCapacity);
            var attended = rows.Count(r => r.Status is AttendanceStatus.Present or AttendanceStatus.Late);

            return new UtilizationMetrics(rows.Select(r => r.SessionId).Distinct().Count(), capacity, attended, rows.Count);
        }

        // A person is a dependent when they belong to a household that someone else is the primary guardian of.
        public static async Task<HashSet<int>> GetDependentIdsAsync(WellnessCenterContext db, IEnumerable<Member> members)
        {
            var householdIds = members.Where(m => m.LinkedHouseholdId != null).Select(m => m.LinkedHouseholdId!.Value).Distinct().ToList();
            var guardians = await db.Households.AsNoTracking()
                .Where(h => householdIds.Contains(h.HouseholdId))
                .ToDictionaryAsync(h => h.HouseholdId, h => h.PrimaryGuardianId);

            return members
                .Where(m => m.LinkedHouseholdId is int id && guardians.TryGetValue(id, out var guardianId) && guardianId != m.UserId)
                .Select(m => m.UserId)
                .ToHashSet();
        }

        private static async Task<Dictionary<int, AttendanceLog>> LoadLatestLogsAsync(WellnessCenterContext db, int sessionId) =>
            (await db.AttendanceLogs.AsNoTracking()
                .Where(l => l.SessionId == sessionId)
                .OrderBy(l => l.LogId)
                .ToListAsync())
            .GroupBy(l => l.ParticipantId)
            .ToDictionary(g => g.Key, g => g.Last());

        private static async Task<List<RosterEntry>> BuildEntriesAsync(
            WellnessCenterContext db, List<int> ids, HashSet<int> confirmedIds, Dictionary<int, AttendanceLog> logs)
        {
            if (ids.Count == 0)
            {
                return new List<RosterEntry>();
            }

            var members = await db.Members.AsNoTracking().Where(m => ids.Contains(m.UserId)).ToListAsync();
            var dependentIds = await GetDependentIdsAsync(db, members);

            // Guardian contact details, for youth participants.
            var householdIds = members.Where(m => dependentIds.Contains(m.UserId)).Select(m => m.LinkedHouseholdId!.Value).Distinct().ToList();
            var guardianByHousehold = await (
                from h in db.Households.AsNoTracking()
                join g in db.Members.AsNoTracking() on h.PrimaryGuardianId equals g.UserId
                where householdIds.Contains(h.HouseholdId)
                select new { h.HouseholdId, g.Name, g.Phone }
            ).ToDictionaryAsync(x => x.HouseholdId);

            // Null means every required waiver or consent is current; otherwise it names what is missing or expired.
            var participation = await PolicyService.CheckParticipationAsync(db, ids);

            return members.OrderBy(m => m.Name).Select(m =>
            {
                logs.TryGetValue(m.UserId, out var log);
                var isDependent = dependentIds.Contains(m.UserId);
                var guardian = isDependent && guardianByHousehold.TryGetValue(m.LinkedHouseholdId!.Value, out var g) ? g : null;

                return new RosterEntry(
                    m.UserId, m.Name, isDependent,
                    log?.IsUnregistered ?? !confirmedIds.Contains(m.UserId),
                    log?.Status, log?.CheckInTimestamp,
                    guardian?.Name, guardian?.Phone,
                    participation.TryGetValue(m.UserId, out var check) && !check.Allowed ? check.Describe() : null);
            }).ToList();
        }
    }
}
