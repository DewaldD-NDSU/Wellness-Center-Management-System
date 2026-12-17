using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public sealed record CheckInResult(
        bool Granted, string Headline, string Message, IReadOnlyList<string> Reasons, bool Repeat = false, bool Locked = false);

    public sealed record MemberCompliance(Member Member, string? PlanName, bool Eligible, IReadOnlyList<string> Reasons);

    public sealed record MemberSearchRow(int UserId, string Name, string Email, string? Phone, MemberMembershipStatus Status, string? CardHint, bool HasKeyFob);

    public sealed record CheckInRow(FacilityCheckIn Entry, string? PersonName);

    // The door. A credential is read, the account behind it is found, and the member or guest pass is checked against the
    // membership, waiver and opening-hours rules. Every attempt, granted or denied, is recorded.
    public static class CheckInService
    {
        public const string MainEntrance = "Main entrance";
        public const string FrontDesk = "Front desk";

        // Someone who just got in isn't logged again if the reader is touched twice.
        private static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(2);

        // A reader that keeps seeing unknown credentials pauses for a short time.
        private const int MaxUnknownAttempts = 10;
        private static readonly TimeSpan ThrottleWindow = TimeSpan.FromMinutes(5);

        // ---- Digital ID -------------------------------------------------------------------------------------
        // The phone shows a code that changes every minute. It is signed with a key made when the app starts and never saved,
        // so a screenshot stops working quickly and nothing secret is kept in the source or the database.

        private static readonly byte[] DigitalIdKey = RandomNumberGenerator.GetBytes(32);
        private const int DigitalIdSeconds = 60;

        private static long Step(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds() / DigitalIdSeconds;

        private static string Sign(int userId, long step)
        {
            var mac = HMACSHA256.HashData(DigitalIdKey, Encoding.UTF8.GetBytes($"{userId}:{step}"));
            return Convert.ToHexString(mac, 0, 4);
        }

        public static (string Code, int SecondsLeft) GenerateDigitalId(int userId, DateTime? nowUtc = null)
        {
            var now = nowUtc ?? DateTime.UtcNow;
            var step = Step(now);
            var secondsLeft = (int)(((step + 1) * DigitalIdSeconds) - new DateTimeOffset(DateTime.SpecifyKind(now, DateTimeKind.Utc)).ToUnixTimeSeconds());
            return ($"D{userId:D6}-{Sign(userId, step)}", secondsLeft);
        }

        private static int? ParseDigitalId(string? value)
        {
            var text = (value ?? string.Empty).Trim().ToUpperInvariant();
            if (text.Length != 16 || text[0] != 'D' || text[7] != '-' || !int.TryParse(text.AsSpan(1, 6), out var userId))
            {
                return null;
            }

            var step = Step(DateTime.UtcNow);
            foreach (var candidate in new[] { step, step - 1 })
            {
                if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(userId, candidate)), Encoding.ASCII.GetBytes(text[8..])))
                {
                    return userId;
                }
            }

            return null;
        }

        // ---- Reader -----------------------------------------------------------------------------------------

        // Someone presents a card, key fob, digital ID or guest pass code at a reader.
        public static async Task<CheckInResult> ReadCredentialAsync(
            WellnessCenterContext db, CredentialType type, string? value, string station = MainEntrance)
        {
            var credential = (value ?? string.Empty).Trim();
            if (credential.Length == 0)
            {
                return Deny("Not read", "Nothing was scanned.");
            }

            if (credential.Length > 60)
            {
                credential = credential[..60];
            }

            if (await IsThrottledAsync(db, station))
            {
                return new CheckInResult(false, "Reader paused", "Too many unrecognized attempts. Please see the front desk.",
                    new[] { "Too many unrecognized attempts." }, Locked: true);
            }

            if (type == CredentialType.GuestPass)
            {
                return await ReadGuestPassAsync(db, credential, station);
            }

            User? user = type switch
            {
                CredentialType.Card => await db.Users.FirstOrDefaultAsync(u => u.AccessCardId == credential),
                CredentialType.KeyFob => await db.Users.FirstOrDefaultAsync(u => u.KeyFobId == credential),
                CredentialType.DigitalId => ParseDigitalId(credential) is int id ? await db.Users.FirstOrDefaultAsync(u => u.UserId == id) : null,
                _ => null
            };

            if (user is null)
            {
                await RecordAsync(db, type, false, null, null, Mask(credential), "Credential not recognized.", null, station);
                await AuditService.LogAsync(AuditCategory.Security, "UnknownCredential",
                    $"An unrecognized {Describe(type)} was presented at the {station.ToLowerInvariant()}.",
                    AuditSeverity.Warning, "Credential", Mask(credential), succeeded: false);
                return Deny("Not recognized", type == CredentialType.DigitalId
                    ? "That digital ID is not valid or has expired. Open a fresh one."
                    : "That credential isn't recognized.");
            }

            if (user is Staff staff)
            {
                return await ReadStaffAsync(db, staff, type, Mask(credential), station);
            }

            if (user is not Member member)
            {
                await RecordAsync(db, type, false, user.UserId, null, Mask(credential), "Not a member credential.", null, station);
                return Deny("Not accepted", "That card can't be used at the entrance. Please see the front desk.");
            }

            return await DecideMemberAsync(db, member, type, Mask(credential), null, station);
        }

        private static async Task<CheckInResult> ReadStaffAsync(WellnessCenterContext db, Staff staff, CredentialType type, string hint, string station)
        {
            if (staff.Status == StaffStatus.Inactive)
            {
                await RecordAsync(db, type, false, staff.UserId, null, hint, "Staff account is inactive.", null, station);
                return Deny("Not accepted", "This staff credential is not active.");
            }

            var open = await FacilityService.CheckOpenAsync(db, null, DateTime.Now, DateTime.Now);
            if (await WasJustGrantedAsync(db, staff.UserId, null))
            {
                return new CheckInResult(true, $"Welcome, {FirstName(staff.Name)}", "Staff entry.", Array.Empty<string>(), Repeat: true);
            }

            // Staff open and close the building, so the posted hours don't stop them.
            await RecordGrantedAsync(db, staff, type, hint, open.Open ? null : "Staff entry outside public hours.", null, station);
            return new CheckInResult(true, $"Welcome, {FirstName(staff.Name)}", "Staff entry recorded.", Array.Empty<string>());
        }

        private static async Task<CheckInResult> ReadGuestPassAsync(WellnessCenterContext db, string code, string station)
        {
            await GuestPassService.ExpireStaleAsync(db);
            var pass = await GuestPassService.FindByCodeAsync(db, code);
            if (pass is null)
            {
                await RecordAsync(db, CredentialType.GuestPass, false, null, null, Mask(code), "Pass code not recognized.", null, station);
                await AuditService.LogAsync(AuditCategory.Security, "UnknownCredential",
                    $"An unrecognized guest pass code was entered at the {station.ToLowerInvariant()}.",
                    AuditSeverity.Warning, "Credential", Mask(code), succeeded: false);
                return Deny("Not recognized", "That pass code isn't recognized.");
            }

            return await DecideGuestAsync(db, pass, CredentialType.GuestPass, null, station);
        }

        // ---- Decisions --------------------------------------------------------------------------------------

        // Everything that stops a member from coming in. Empty means they can.
        public static async Task<List<string>> EvaluateMemberAsync(WellnessCenterContext db, Member member, DateTime localNow)
        {
            var reasons = new List<string>();
            if (member.MembershipStatus == MemberMembershipStatus.Holding)
            {
                reasons.Add("Membership is on hold.");
            }
            else if (member.MembershipStatus != MemberMembershipStatus.Active)
            {
                reasons.Add("Membership is not active.");
            }

            var participation = await PolicyService.CheckParticipationAsync(db, member.UserId);
            if (!participation.Allowed)
            {
                reasons.Add("Waiver needed: " + participation.Describe() + ".");
            }

            var open = await FacilityService.CheckOpenAsync(db, null, localNow, localNow);
            if (!open.Open)
            {
                reasons.Add(open.Reason ?? "The facility is closed.");
            }

            return reasons;
        }

        public static async Task<List<string>> EvaluatePassAsync(WellnessCenterContext db, GuestDayPass pass, DateTime localNow)
        {
            var reasons = new List<string>();
            switch (pass.PassStatus)
            {
                case GuestDayPassStatus.Pending:
                    reasons.Add("The pass fee hasn't been paid.");
                    break;
                case GuestDayPassStatus.Expired:
                    reasons.Add("The pass has expired.");
                    break;
                case GuestDayPassStatus.Cancelled:
                    reasons.Add("The pass was cancelled or refunded.");
                    break;
            }

            if (pass.PassStatus == GuestDayPassStatus.Active && pass.VisitDate.Date != localNow.Date)
            {
                reasons.Add($"The pass is only valid on {pass.VisitDate:MMM d, yyyy}.");
            }

            if (!pass.WaiverSigned)
            {
                reasons.Add("The guest waiver hasn't been signed.");
            }

            var open = await FacilityService.CheckOpenAsync(db, null, localNow, localNow);
            if (!open.Open)
            {
                reasons.Add(open.Reason ?? "The facility is closed.");
            }

            return reasons;
        }

        private static async Task<CheckInResult> DecideMemberAsync(
            WellnessCenterContext db, Member member, CredentialType type, string? hint, int? staffId, string station)
        {
            var reasons = await EvaluateMemberAsync(db, member, DateTime.Now);
            var first = FirstName(member.Name);
            if (reasons.Count > 0)
            {
                await RecordAsync(db, type, false, member.UserId, null, hint, string.Join(" ", reasons), staffId, station);
                return new CheckInResult(false, "Access denied", $"{first}, you can't be checked in right now.", reasons);
            }

            if (await WasJustGrantedAsync(db, member.UserId, null))
            {
                return new CheckInResult(true, $"Welcome, {first}", "You're already checked in.", Array.Empty<string>(), Repeat: true);
            }

            await RecordGrantedAsync(db, member, type, hint, null, staffId, station);
            return new CheckInResult(true, $"Welcome, {first}", "Check-in recorded.", Array.Empty<string>());
        }

        private static async Task<CheckInResult> DecideGuestAsync(
            WellnessCenterContext db, GuestDayPass pass, CredentialType type, int? staffId, string station)
        {
            var reasons = await EvaluatePassAsync(db, pass, DateTime.Now);
            var first = FirstName(pass.GuestName);
            if (reasons.Count > 0)
            {
                await RecordAsync(db, type, false, null, pass.GuestDayPassId, Mask(pass.PassCode), string.Join(" ", reasons), staffId, station);
                return new CheckInResult(false, "Access denied", $"{first}, this pass can't be used right now.", reasons);
            }

            if (await WasJustGrantedAsync(db, null, pass.GuestDayPassId))
            {
                return new CheckInResult(true, $"Welcome, {first}", "You're already checked in.", Array.Empty<string>(), Repeat: true);
            }

            await RecordAsync(db, type, true, null, pass.GuestDayPassId, Mask(pass.PassCode), null, staffId, station);
            return new CheckInResult(true, $"Welcome, {first}", $"Day pass accepted for {pass.VisitDate:MMM d}.", Array.Empty<string>());
        }

        // ---- Front desk -------------------------------------------------------------------------------------

        public static async Task<bool> CanStaffCheckInAsync(WellnessCenterContext db, int userId)
        {
            var role = await db.Staff.AsNoTracking()
                .Where(s => s.UserId == userId && s.Status != StaffStatus.Inactive)
                .Select(s => s.Role)
                .FirstOrDefaultAsync();
            return role is not null && RoleCatalog.Has(role, Permissions.ProcessCheckIn);
        }

        public static async Task<List<MemberSearchRow>> SearchMembersAsync(WellnessCenterContext db, int staffId, string? query)
        {
            var text = (query ?? string.Empty).Trim();
            if (text.Length < 2 || !await CanStaffCheckInAsync(db, staffId))
            {
                return new List<MemberSearchRow>();
            }

            var rows = await db.Members.AsNoTracking()
                .Where(m => m.Name.Contains(text) || m.Email.Contains(text) || (m.Phone != null && m.Phone.Contains(text))
                    || m.AccessCardId == text || m.KeyFobId == text)
                .OrderBy(m => m.Name)
                .Take(15)
                .ToListAsync();

            return rows.Select(m => new MemberSearchRow(
                m.UserId, m.Name, m.Email, m.Phone, m.MembershipStatus, m.AccessCardId is null ? null : Mask(m.AccessCardId), m.KeyFobId is not null)).ToList();
        }

        public static async Task<MemberCompliance?> GetComplianceAsync(WellnessCenterContext db, int staffId, int memberId)
        {
            if (!await CanStaffCheckInAsync(db, staffId))
            {
                return null;
            }

            var member = await db.Members.AsNoTracking().Include(m => m.MembershipPlan).FirstOrDefaultAsync(m => m.UserId == memberId);
            if (member is null)
            {
                return null;
            }

            var reasons = await EvaluateMemberAsync(db, member, DateTime.Now);
            return new MemberCompliance(member, member.MembershipPlan?.PlanName, reasons.Count == 0, reasons);
        }

        // The desk lets a member in after seeing their photo ID. The same membership and waiver rules apply as at the reader.
        public static async Task<CheckInResult> StaffCheckInMemberAsync(WellnessCenterContext db, int staffId, int memberId, bool idVerified)
        {
            if (!await CanStaffCheckInAsync(db, staffId))
            {
                await AuditService.LogAsync(AuditCategory.Security, AuditActions.AccessDenied,
                    "Blocked attempt to check someone in at the front desk (front-desk staff only).", AuditSeverity.Warning, succeeded: false);
                return Deny("Not allowed", "Only front-desk staff and managers can check people in.");
            }

            if (!idVerified)
            {
                return Deny("ID needed", "Confirm that you checked the person's photo ID.");
            }

            var member = await db.Members.FirstOrDefaultAsync(m => m.UserId == memberId);
            if (member is null)
            {
                return Deny("Not found", "That member account wasn't found.");
            }

            return await DecideMemberAsync(db, member, CredentialType.StaffAssisted, null, staffId, FrontDesk);
        }

        public static async Task<CheckInResult> StaffCheckInGuestAsync(WellnessCenterContext db, int staffId, string? passCode, bool idVerified)
        {
            if (!await CanStaffCheckInAsync(db, staffId))
            {
                await AuditService.LogAsync(AuditCategory.Security, AuditActions.AccessDenied,
                    "Blocked attempt to check a guest in at the front desk (front-desk staff only).", AuditSeverity.Warning, succeeded: false);
                return Deny("Not allowed", "Only front-desk staff and managers can check people in.");
            }

            if (!idVerified)
            {
                return Deny("ID needed", "Confirm that you checked the guest's photo ID.");
            }

            await GuestPassService.ExpireStaleAsync(db);
            var pass = await GuestPassService.FindByCodeAsync(db, passCode);
            if (pass is null)
            {
                return Deny("Not found", "That pass code wasn't found.");
            }

            return await DecideGuestAsync(db, pass, CredentialType.StaffAssisted, staffId, FrontDesk);
        }

        // Issues a new card or key fob. The old one stops working straight away, so a lost one can be replaced at the desk.
        public static async Task<FacilityResult> IssueCredentialAsync(WellnessCenterContext db, int staffId, int memberId, CredentialType type)
        {
            if (type is not (CredentialType.Card or CredentialType.KeyFob))
            {
                return new FacilityResult(false, "Only cards and key fobs can be issued.");
            }

            if (!await CanStaffCheckInAsync(db, staffId))
            {
                await AuditService.LogAsync(AuditCategory.Security, AuditActions.AccessDenied,
                    "Blocked attempt to issue an access credential (front-desk staff only).", AuditSeverity.Warning, succeeded: false);
                return new FacilityResult(false, "Only front-desk staff and managers can issue cards and key fobs.");
            }

            var member = await db.Members.FirstOrDefaultAsync(m => m.UserId == memberId);
            if (member is null)
            {
                return new FacilityResult(false, "That member account wasn't found.");
            }

            var prefix = type == CredentialType.Card ? "CARD" : "FOB";
            string id;
            do
            {
                id = $"{prefix}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4))}";
            }
            while (await db.Users.AnyAsync(u => u.AccessCardId == id || u.KeyFobId == id));

            if (type == CredentialType.Card)
            {
                member.AccessCardId = id;
            }
            else
            {
                member.KeyFobId = id;
            }

            await db.SaveChangesAsync();
            await AuditService.LogAsync(AuditCategory.Security, "CredentialIssued",
                $"A new {Describe(type)} was issued to {member.Name}.", AuditSeverity.Info, "Member", memberId.ToString(), Mask(id));
            return new FacilityResult(true, $"New {Describe(type)} issued: {id}. Any earlier one no longer works.");
        }

        // ---- History ----------------------------------------------------------------------------------------
        public static async Task<List<CheckInRow>> GetRecentAsync(WellnessCenterContext db, int take = 25, int? userId = null, bool todayOnly = false)
        {
            var query = db.FacilityCheckIns.AsNoTracking().AsQueryable();
            if (userId is int id)
            {
                query = query.Where(c => c.UserId == id);
            }

            if (todayOnly)
            {
                var startUtc = DateTime.Today.ToUniversalTime();
                query = query.Where(c => c.Timestamp >= startUtc);
            }

            var entries = await query.OrderByDescending(c => c.Timestamp).Take(take).ToListAsync();
            var userIds = entries.Where(e => e.UserId != null).Select(e => e.UserId!.Value).Distinct().ToList();
            var passIds = entries.Where(e => e.GuestDayPassId != null).Select(e => e.GuestDayPassId!.Value).Distinct().ToList();
            var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.UserId)).ToDictionaryAsync(u => u.UserId, u => u.Name);
            var guests = await db.GuestDayPasses.AsNoTracking().Where(p => passIds.Contains(p.GuestDayPassId)).ToDictionaryAsync(p => p.GuestDayPassId, p => p.GuestName);

            return entries.Select(e => new CheckInRow(e,
                e.UserId is int u ? users.GetValueOrDefault(u)
                : e.GuestDayPassId is int g ? guests.GetValueOrDefault(g) is string n ? n + " (guest)" : "Guest"
                : null)).ToList();
        }

        public static async Task<int> CountInsideTodayAsync(WellnessCenterContext db)
        {
            var startUtc = DateTime.Today.ToUniversalTime();
            var visitors = await db.FacilityCheckIns.AsNoTracking()
                .Where(c => c.Granted && c.Timestamp >= startUtc)
                .Select(c => new { c.UserId, c.GuestDayPassId })
                .ToListAsync();
            return visitors.Select(v => v.UserId is int u ? $"u{u}" : $"g{v.GuestDayPassId}").Distinct().Count();
        }

        // ---- Helpers ----------------------------------------------------------------------------------------

        private static CheckInResult Deny(string headline, string reason) =>
            new(false, headline, reason, new[] { reason });

        private static string FirstName(string name)
        {
            var trimmed = name.Trim();
            var space = trimmed.IndexOf(' ');
            return space > 0 ? trimmed[..space] : trimmed;
        }

        private static string Describe(CredentialType type) => type switch
        {
            CredentialType.Card => "membership card",
            CredentialType.KeyFob => "key fob",
            CredentialType.DigitalId => "digital ID",
            CredentialType.GuestPass => "guest pass",
            _ => "credential"
        };

        // Only the last four characters of a credential are ever written to the log.
        public static string Mask(string credential)
        {
            var trimmed = credential.Trim();
            return trimmed.Length <= 4 ? "****" : "****" + trimmed[^4..];
        }

        private static async Task<bool> IsThrottledAsync(WellnessCenterContext db, string station)
        {
            var since = DateTime.UtcNow - ThrottleWindow;
            var failures = await db.FacilityCheckIns.AsNoTracking()
                .CountAsync(c => !c.Granted && c.UserId == null && c.GuestDayPassId == null && c.Station == station && c.Timestamp >= since);
            return failures >= MaxUnknownAttempts;
        }

        private static Task<bool> WasJustGrantedAsync(WellnessCenterContext db, int? userId, int? passId)
        {
            var since = DateTime.UtcNow - RepeatWindow;
            return db.FacilityCheckIns.AsNoTracking().AnyAsync(c =>
                c.Granted && c.Timestamp >= since
                && ((userId != null && c.UserId == userId) || (passId != null && c.GuestDayPassId == passId)));
        }

        private static async Task RecordGrantedAsync(
            WellnessCenterContext db, User user, CredentialType type, string? hint, string? note, int? staffId, string station)
        {
            db.FacilityCheckIns.Add(user.CheckIn(type, hint, note, staffId, station));
            await db.SaveChangesAsync();
        }

        private static async Task RecordAsync(
            WellnessCenterContext db, CredentialType type, bool granted, int? userId, int? passId, string? hint, string? reason, int? staffId, string station)
        {
            db.FacilityCheckIns.Add(new FacilityCheckIn
            {
                Timestamp = DateTime.UtcNow,
                Credential = type,
                Granted = granted,
                UserId = userId,
                GuestDayPassId = passId,
                CredentialHint = hint,
                DenialReason = reason is null ? null : reason.Length > 300 ? reason[..300] : reason,
                StaffId = staffId,
                Station = station
            });
            await db.SaveChangesAsync();
        }
    }
}
