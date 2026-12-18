using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Attendance;

[TestClass]
public sealed class CheckInServiceTests : DbTestBase
{
    private async Task<List<FacilityCheckIn>> EntriesAsync()
    {
        await using var db = NewContext();
        return await db.FacilityCheckIns.AsNoTracking().OrderBy(c => c.FacilityCheckInId).ToListAsync();
    }

    private async Task<List<AuditLog>> AuditAsync(string action)
    {
        await using var db = NewContext();
        return await db.AuditLogs.AsNoTracking().Where(a => a.Action == action).ToListAsync();
    }

    // ---- Digital ID ----------------------------------------------------------------------------------------

    [TestMethod]
    public void GenerateDigitalId_HasTheDocumentedShape()
    {
        var (code, _) = CheckInService.GenerateDigitalId(42, new DateTime(2026, 1, 1, 12, 0, 30, DateTimeKind.Utc));

        Assert.AreEqual(16, code.Length);
        StringAssert.StartsWith(code, "D000042-");
        StringAssert.Matches(code, new System.Text.RegularExpressions.Regex("^D[0-9]{6}-[0-9A-F]{8}$"));
    }

    [TestMethod]
    public void GenerateDigitalId_IsStableWithinAMinuteAndCountsDownTheSeconds()
    {
        var start = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        var (atStart, leftAtStart) = CheckInService.GenerateDigitalId(7, start);
        var (later, leftLater) = CheckInService.GenerateDigitalId(7, start.AddSeconds(30));
        var (lastSecond, leftLastSecond) = CheckInService.GenerateDigitalId(7, start.AddSeconds(59));

        Assert.AreEqual(atStart, later);
        Assert.AreEqual(atStart, lastSecond);
        Assert.AreEqual(60, leftAtStart);
        Assert.AreEqual(30, leftLater);
        Assert.AreEqual(1, leftLastSecond);
    }

    [TestMethod]
    public void GenerateDigitalId_ChangesWithTheMinuteAndTheUser()
    {
        var start = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        var (mine, _) = CheckInService.GenerateDigitalId(7, start);
        var (nextMinute, _) = CheckInService.GenerateDigitalId(7, start.AddMinutes(1));
        var (someoneElse, _) = CheckInService.GenerateDigitalId(8, start);

        Assert.AreNotEqual(mine[8..], nextMinute[8..]);
        Assert.AreNotEqual(mine[8..], someoneElse[8..]);
    }

    [TestMethod]
    public void GenerateDigitalId_TreatsAnyKindOfTimeAsUtc()
    {
        var utc = new DateTime(2026, 1, 1, 12, 0, 30, DateTimeKind.Utc);
        var local = new DateTime(utc.Ticks, DateTimeKind.Local);

        Assert.AreEqual(CheckInService.GenerateDigitalId(5, utc), CheckInService.GenerateDigitalId(5, local));
    }

    [TestMethod]
    public void GenerateDigitalId_DefaultsToNow()
    {
        var (code, secondsLeft) = CheckInService.GenerateDigitalId(5);

        StringAssert.StartsWith(code, "D000005-");
        Assert.IsTrue(secondsLeft is >= 1 and <= 60);
    }

    // ---- Mask ----------------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow("", "****")]
    [DataRow("abc", "****")]
    [DataRow("abcd", "****")]
    [DataRow("abcde", "****bcde")]
    [DataRow("  1234567  ", "****4567")]
    [DataRow("CARD-0A1B2C3D", "****2C3D")]
    public void Mask_ShowsOnlyTheLastFourCharacters(string credential, string expected) =>
        Assert.AreEqual(expected, CheckInService.Mask(credential));

    // ---- Reader: card, fob and digital ID ------------------------------------------------------------------

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("    ")]
    public async Task Read_NothingScanned_IsDeniedWithoutALogEntry(string? value)
    {
        await using var db = NewContext();

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, value);

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Not read", result.Headline);
        Assert.AreEqual("Nothing was scanned.", result.Message);
        CollectionAssert.AreEqual(new[] { "Nothing was scanned." }, result.Reasons.ToArray());
        Assert.AreEqual(0, (await EntriesAsync()).Count);
    }

    [TestMethod]
    public async Task Read_Card_LetsAnActiveMemberIn()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, name: "Pat Member", cardId: "CARD-12345678");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "  CARD-12345678 ", "Pool door");

        Assert.IsTrue(result.Granted);
        Assert.AreEqual("Welcome, Pat", result.Headline);
        Assert.AreEqual("Check-in recorded.", result.Message);
        Assert.IsFalse(result.Repeat);
        Assert.IsFalse(result.Locked);
        Assert.AreEqual(0, result.Reasons.Count);

        var entry = (await EntriesAsync()).Single();
        Assert.IsTrue(entry.Granted);
        Assert.AreEqual(member.UserId, entry.UserId);
        Assert.AreEqual(CredentialType.Card, entry.Credential);
        Assert.AreEqual("****5678", entry.CredentialHint);
        Assert.AreEqual("Pool door", entry.Station);
        Assert.IsNull(entry.DenialReason);
        Assert.IsNull(entry.StaffId);
    }

    [TestMethod]
    public async Task Read_KeyFob_LetsAnActiveMemberIn()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, name: "Fob Holder", fobId: "FOB-ABCDEF01");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.KeyFob, "FOB-ABCDEF01");

        Assert.IsTrue(result.Granted);
        var entry = (await EntriesAsync()).Single();
        Assert.AreEqual(member.UserId, entry.UserId);
        Assert.AreEqual(CredentialType.KeyFob, entry.Credential);
        Assert.AreEqual("Main entrance", entry.Station);
    }

    [TestMethod]
    public async Task Read_ACardIsNotAcceptedAsAKeyFob()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, cardId: "CARD-12345678");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.KeyFob, "CARD-12345678");

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Not recognized", result.Headline);
    }

    [TestMethod]
    public async Task Read_SingleNameMembersAreGreetedByTheirWholeName()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, name: "Cher", cardId: "CARD-00000001");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-00000001");

        Assert.AreEqual("Welcome, Cher", result.Headline);
    }

    [TestMethod]
    public async Task Read_UnknownCard_IsDeniedLoggedAndAudited()
    {
        await using var db = NewContext();

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-99999999");

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Not recognized", result.Headline);
        Assert.AreEqual("That credential isn't recognized.", result.Message);
        var entry = (await EntriesAsync()).Single();
        Assert.IsFalse(entry.Granted);
        Assert.IsNull(entry.UserId);
        Assert.AreEqual("****9999", entry.CredentialHint);
        Assert.AreEqual("Credential not recognized.", entry.DenialReason);
        var audit = (await AuditAsync("UnknownCredential")).Single();
        Assert.AreEqual(AuditCategory.Security, audit.Category);
        Assert.AreEqual(AuditSeverity.Warning, audit.Severity);
        Assert.IsFalse(audit.Succeeded);
        Assert.IsFalse(audit.Summary.Contains("9999"));
        StringAssert.Contains(audit.Summary, "membership card");
    }

    [TestMethod]
    public async Task Read_AnOverlongCredentialIsCutToSixtyCharactersBeforeItIsUsed()
    {
        await using var db = NewContext();
        var scanned = new string('A', 56) + "1234" + "TAIL";

        await CheckInService.ReadCredentialAsync(db, CredentialType.Card, scanned);

        var entry = (await EntriesAsync()).Single();
        Assert.AreEqual("****1234", entry.CredentialHint);
    }

    [TestMethod]
    public async Task Read_AnUnsupportedCredentialTypeIsNotRecognized()
    {
        await using var db = NewContext();

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.StaffAssisted, "whatever");

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Not recognized", result.Headline);
        StringAssert.Contains((await AuditAsync("UnknownCredential")).Single().Summary, "credential");
    }

    [TestMethod]
    public async Task Read_DigitalId_LetsTheMemberIn()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, name: "Dee Digital");
        var (code, _) = CheckInService.GenerateDigitalId(member.UserId);

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.DigitalId, code);

        Assert.IsTrue(result.Granted);
        Assert.AreEqual("Welcome, Dee", result.Headline);
        Assert.AreEqual(member.UserId, (await EntriesAsync()).Single().UserId);
    }

    [TestMethod]
    public async Task Read_DigitalId_AcceptsLowerCaseAndTheCodeFromTheMinuteBefore()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var (previousMinute, _) = CheckInService.GenerateDigitalId(member.UserId, DateTime.UtcNow.AddSeconds(-60));

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.DigitalId, previousMinute.ToLowerInvariant());

        Assert.IsTrue(result.Granted);
    }

    [TestMethod]
    public async Task Read_DigitalId_RejectsACodeThatHasExpired()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var (stale, _) = CheckInService.GenerateDigitalId(member.UserId, DateTime.UtcNow.AddMinutes(-10));

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.DigitalId, stale);

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("That digital ID is not valid or has expired. Open a fresh one.", result.Message);
        StringAssert.Contains((await AuditAsync("UnknownCredential")).Single().Summary, "digital ID");
    }

    [TestMethod]
    [DataRow("D1")]
    [DataRow("X000001-AAAAAAAA")]
    [DataRow("D0000011AAAAAAAA")]
    [DataRow("D00000A-AAAAAAAA")]
    [DataRow("D000001-AAAAAAAAA")]
    [DataRow("D000001-00000000")]
    public async Task Read_DigitalId_RejectsMalformedOrForgedCodes(string code)
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db);

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.DigitalId, code);

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Not recognized", result.Headline);
    }

    [TestMethod]
    public async Task Read_DigitalId_ForAnAccountThatDoesNotExistIsNotRecognized()
    {
        await using var db = NewContext();
        var (code, _) = CheckInService.GenerateDigitalId(999999);

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.DigitalId, code);

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Not recognized", result.Headline);
    }

    [TestMethod]
    public async Task Read_TouchingTheReaderTwiceDoesNotLogTheMemberTwice()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, name: "Pat Member", cardId: "CARD-12345678");

        await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-12345678");
        var second = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-12345678");

        Assert.IsTrue(second.Granted);
        Assert.IsTrue(second.Repeat);
        Assert.AreEqual("You're already checked in.", second.Message);
        Assert.AreEqual(1, (await EntriesAsync()).Count);
    }

    [TestMethod]
    public async Task Read_ALaterVisitIsLoggedAgainOnceTheRepeatWindowHasPassed()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, cardId: "CARD-12345678");
        await AttendanceTestData.AddCheckInAsync(db, userId: member.UserId, timestamp: DateTime.UtcNow.AddMinutes(-5));

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-12345678");

        Assert.IsFalse(result.Repeat);
        Assert.AreEqual(2, (await EntriesAsync()).Count);
    }

    [TestMethod]
    [DataRow(MemberMembershipStatus.Holding, "Membership is on hold.")]
    [DataRow(MemberMembershipStatus.Inactive, "Membership is not active.")]
    public async Task Read_MemberWhoseMembershipIsNotActive_IsDenied(MemberMembershipStatus status, string reason)
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, name: "Pat Member", status: status, cardId: "CARD-12345678");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-12345678");

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Access denied", result.Headline);
        Assert.AreEqual("Pat, you can't be checked in right now.", result.Message);
        CollectionAssert.AreEqual(new[] { reason }, result.Reasons.ToArray());
        var entry = (await EntriesAsync()).Single();
        Assert.IsFalse(entry.Granted);
        Assert.AreEqual(member.UserId, entry.UserId);
        Assert.AreEqual(reason, entry.DenialReason);
    }

    [TestMethod]
    public async Task Read_MemberWithAMissingRequiredWaiver_IsDenied()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, cardId: "CARD-12345678");
        await AttendanceTestData.AddRequiredWaiverAsync(db);

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-12345678");

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Waiver needed: Facility Waiver (not signed).", result.Reasons.Single());
    }

    [TestMethod]
    public async Task Read_MemberWhoSignedTheWaiverIsLetIn()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, cardId: "CARD-12345678");
        var waiver = await AttendanceTestData.AddRequiredWaiverAsync(db);
        await AttendanceTestData.SignAsync(db, member.UserId, waiver);

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-12345678");

        Assert.IsTrue(result.Granted);
    }

    [TestMethod]
    public async Task Read_OnAClosureDay_EveryReasonIsReportedAndJoined()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, status: MemberMembershipStatus.Holding, cardId: "CARD-12345678");
        await AttendanceTestData.AddClosureAsync(db, DateTime.Today, "Holiday");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-12345678");

        Assert.AreEqual(2, result.Reasons.Count);
        Assert.AreEqual("Membership is on hold.", result.Reasons[0]);
        StringAssert.Contains(result.Reasons[1], "Holiday");
        StringAssert.Contains((await EntriesAsync()).Single().DenialReason, "Membership is on hold. Closed on");
    }

    [TestMethod]
    public async Task Read_ALongDenialReasonIsCutToThreeHundredCharacters()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, cardId: "CARD-12345678");
        await AttendanceTestData.AddClosureAsync(db, DateTime.Today, new string('r', 200));
        await AttendanceTestData.AddRequiredWaiverAsync(db, new string('w', 90));
        await AttendanceTestData.AddRequiredWaiverAsync(db, new string('v', 90));

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-12345678");

        Assert.IsFalse(result.Granted);
        Assert.AreEqual(300, (await EntriesAsync()).Single().DenialReason!.Length);
    }

    // ---- Reader: staff and other accounts ------------------------------------------------------------------

    [TestMethod]
    public async Task Read_ActiveStaffAreLetIn()
    {
        await using var db = NewContext();
        var staff = await AttendanceTestData.AddFrontDeskAsync(db, "Sue Desk");
        staff.AccessCardId = "CARD-STAFF001";
        await db.SaveChangesAsync();

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-STAFF001");

        Assert.IsTrue(result.Granted);
        Assert.AreEqual("Welcome, Sue", result.Headline);
        Assert.AreEqual("Staff entry recorded.", result.Message);
        var entry = (await EntriesAsync()).Single();
        Assert.AreEqual(staff.UserId, entry.UserId);
        Assert.IsNull(entry.DenialReason);
    }

    [TestMethod]
    public async Task Read_StaffArrivingOutsidePublicHoursAreLetInWithANote()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddStaffAsync(db, AttendanceTestData.InstructorRole, cardId: "CARD-STAFF001");
        await AttendanceTestData.AddHoursAsync(db, DateTime.Today.DayOfWeek, TimeSpan.Zero, TimeSpan.Zero, closed: true);

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-STAFF001");

        Assert.IsTrue(result.Granted);
        var entry = (await EntriesAsync()).Single();
        Assert.IsTrue(entry.Granted);
        Assert.AreEqual("Staff entry outside public hours.", entry.DenialReason);
    }

    [TestMethod]
    public async Task Read_StaffTouchingTwiceAreNotLoggedTwice()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddStaffAsync(db, AttendanceTestData.InstructorRole, name: "Sue Desk", cardId: "CARD-STAFF001");

        await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-STAFF001");
        var second = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-STAFF001");

        Assert.IsTrue(second.Repeat);
        Assert.AreEqual("Staff entry.", second.Message);
        Assert.AreEqual(1, (await EntriesAsync()).Count);
    }

    [TestMethod]
    public async Task Read_InactiveStaffAreDenied()
    {
        await using var db = NewContext();
        var staff = await AttendanceTestData.AddStaffAsync(db, AttendanceTestData.InstructorRole, StaffStatus.Inactive, cardId: "CARD-STAFF001");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-STAFF001");

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Not accepted", result.Headline);
        Assert.AreEqual("This staff credential is not active.", result.Message);
        var entry = (await EntriesAsync()).Single();
        Assert.IsFalse(entry.Granted);
        Assert.AreEqual(staff.UserId, entry.UserId);
        Assert.AreEqual("Staff account is inactive.", entry.DenialReason);
    }

    [TestMethod]
    public async Task Read_StaffOnLeaveCanStillEnter()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddStaffAsync(db, AttendanceTestData.InstructorRole, StaffStatus.OnLeave, cardId: "CARD-STAFF001");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-STAFF001");

        Assert.IsTrue(result.Granted);
    }

    [TestMethod]
    public async Task Read_ACredentialBelongingToANonMemberNonStaffAccountIsNotAccepted()
    {
        await using var db = NewContext();
        var account = await AttendanceTestData.AddHouseholdAccountAsync(db, "CARD-HOUSE001");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-HOUSE001");

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Not accepted", result.Headline);
        Assert.AreEqual("That card can't be used at the entrance. Please see the front desk.", result.Message);
        var entry = (await EntriesAsync()).Single();
        Assert.AreEqual(account.UserId, entry.UserId);
        Assert.AreEqual("Not a member credential.", entry.DenialReason);
    }

    // ---- Reader: throttling --------------------------------------------------------------------------------

    private async Task AddUnknownAttemptsAsync(int count, string station = "Main entrance", DateTime? timestamp = null)
    {
        await using var db = NewContext();
        for (var i = 0; i < count; i++)
        {
            db.FacilityCheckIns.Add(new FacilityCheckIn { Granted = false, Station = station, Timestamp = timestamp ?? DateTime.UtcNow.AddMinutes(-1) });
        }

        await db.SaveChangesAsync();
    }

    [TestMethod]
    public async Task Read_AfterTenUnknownAttemptsTheReaderPauses()
    {
        await AddUnknownAttemptsAsync(10);
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, cardId: "CARD-12345678");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-12345678");

        Assert.IsFalse(result.Granted);
        Assert.IsTrue(result.Locked);
        Assert.AreEqual("Reader paused", result.Headline);
        Assert.AreEqual(10, (await EntriesAsync()).Count);
    }

    [TestMethod]
    public async Task Read_NineUnknownAttemptsDoNotPauseTheReader()
    {
        await AddUnknownAttemptsAsync(9);
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, cardId: "CARD-12345678");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-12345678");

        Assert.IsTrue(result.Granted);
        Assert.IsFalse(result.Locked);
    }

    [TestMethod]
    public async Task Read_TheThrottleOnlyAppliesToThatReaderAndRecentAttempts()
    {
        await AddUnknownAttemptsAsync(10, station: "Pool door");
        await AddUnknownAttemptsAsync(10, timestamp: DateTime.UtcNow.AddMinutes(-10));
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, cardId: "CARD-12345678");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-12345678");

        Assert.IsTrue(result.Granted);
    }

    [TestMethod]
    public async Task Read_GuestPassCodesAreBlockedWhileTheReaderIsPaused()
    {
        await AddUnknownAttemptsAsync(10);
        await using var db = NewContext();
        await AttendanceTestData.AddPassAsync(db, code: "GP-ABCD-2345");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.GuestPass, "GP-ABCD-2345");

        Assert.IsTrue(result.Locked);
    }

    // ---- Reader: guest passes ------------------------------------------------------------------------------

    [TestMethod]
    public async Task Read_GuestPass_LetsAGuestInOnTheirDay()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, name: "Gus Guest", code: "GP-ABCD-2345");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.GuestPass, " gp-abcd-2345 ");

        Assert.IsTrue(result.Granted);
        Assert.AreEqual("Welcome, Gus", result.Headline);
        StringAssert.StartsWith(result.Message, "Day pass accepted for ");
        var entry = (await EntriesAsync()).Single();
        Assert.IsTrue(entry.Granted);
        Assert.AreEqual(pass.GuestDayPassId, entry.GuestDayPassId);
        Assert.IsNull(entry.UserId);
        Assert.AreEqual(CredentialType.GuestPass, entry.Credential);
        Assert.AreEqual("****2345", entry.CredentialHint);
    }

    [TestMethod]
    public async Task Read_GuestPass_TouchingTwiceIsARepeat()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddPassAsync(db, code: "GP-ABCD-2345");

        await CheckInService.ReadCredentialAsync(db, CredentialType.GuestPass, "GP-ABCD-2345");
        var second = await CheckInService.ReadCredentialAsync(db, CredentialType.GuestPass, "GP-ABCD-2345");

        Assert.IsTrue(second.Granted);
        Assert.IsTrue(second.Repeat);
        Assert.AreEqual(1, (await EntriesAsync()).Count);
    }

    [TestMethod]
    public async Task Read_GuestPass_UnknownCodeIsLoggedAndAudited()
    {
        await using var db = NewContext();

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.GuestPass, "GP-ZZZZ-9999");

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("That pass code isn't recognized.", result.Message);
        var entry = (await EntriesAsync()).Single();
        Assert.AreEqual("Pass code not recognized.", entry.DenialReason);
        Assert.AreEqual("****9999", entry.CredentialHint);
        StringAssert.Contains((await AuditAsync("UnknownCredential")).Single().Summary, "guest pass code");
    }

    [TestMethod]
    [DataRow(GuestDayPassStatus.Pending, "The pass fee hasn't been paid.")]
    [DataRow(GuestDayPassStatus.Cancelled, "The pass was cancelled or refunded.")]
    [DataRow(GuestDayPassStatus.Expired, "The pass has expired.")]
    public async Task Read_GuestPass_AnUnusablePassIsDenied(GuestDayPassStatus status, string reason)
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, name: "Gus Guest", status: status, code: "GP-ABCD-2345");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.GuestPass, "GP-ABCD-2345");

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Gus, this pass can't be used right now.", result.Message);
        CollectionAssert.Contains(result.Reasons.ToArray(), reason);
        var entry = (await EntriesAsync()).Single();
        Assert.IsFalse(entry.Granted);
        Assert.AreEqual(pass.GuestDayPassId, entry.GuestDayPassId);
    }

    [TestMethod]
    public async Task Read_GuestPass_APassFromYesterdayIsExpiredOnTheSpot()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, visitDate: DateTime.Today.AddDays(-1), code: "GP-ABCD-2345");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.GuestPass, "GP-ABCD-2345");

        Assert.IsFalse(result.Granted);
        CollectionAssert.Contains(result.Reasons.ToArray(), "The pass has expired.");
        await using var check = NewContext();
        Assert.AreEqual(GuestDayPassStatus.Expired, (await check.GuestDayPasses.FirstAsync(p => p.GuestDayPassId == pass.GuestDayPassId)).PassStatus);
    }

    [TestMethod]
    public async Task Read_GuestPass_APassForAnotherDayIsDenied()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddPassAsync(db, visitDate: DateTime.Today.AddDays(2), code: "GP-ABCD-2345");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.GuestPass, "GP-ABCD-2345");

        Assert.IsFalse(result.Granted);
        StringAssert.StartsWith(result.Reasons.Single(), "The pass is only valid on ");
    }

    [TestMethod]
    public async Task Read_GuestPass_AnUnsignedWaiverIsDenied()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddPassAsync(db, waiverSigned: false, code: "GP-ABCD-2345");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.GuestPass, "GP-ABCD-2345");

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("The guest waiver hasn't been signed.", result.Reasons.Single());
    }

    [TestMethod]
    public async Task Read_GuestPass_AClosedFacilityIsDenied()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddPassAsync(db, code: "GP-ABCD-2345");
        await AttendanceTestData.AddClosureAsync(db, DateTime.Today, "Holiday");

        var result = await CheckInService.ReadCredentialAsync(db, CredentialType.GuestPass, "GP-ABCD-2345");

        Assert.IsFalse(result.Granted);
        StringAssert.Contains(result.Reasons.Single(), "Holiday");
    }

    // ---- EvaluateMemberAsync / EvaluatePassAsync -----------------------------------------------------------

    [TestMethod]
    public async Task EvaluateMember_ActiveMemberInOpenHoursHasNoReasons()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);

        Assert.AreEqual(0, (await CheckInService.EvaluateMemberAsync(db, member, DateTime.Now)).Count);
    }

    [TestMethod]
    public async Task EvaluateMember_FollowsTheWeeklyOpeningHours()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var day = new DateTime(2026, 6, 1);
        await AttendanceTestData.AddHoursAsync(db, day.DayOfWeek, TimeSpan.FromHours(9), TimeSpan.FromHours(17));

        var early = await CheckInService.EvaluateMemberAsync(db, member, day.AddHours(7));
        var midday = await CheckInService.EvaluateMemberAsync(db, member, day.AddHours(12));
        var closing = await CheckInService.EvaluateMemberAsync(db, member, day.AddHours(17));
        var late = await CheckInService.EvaluateMemberAsync(db, member, day.AddHours(18));
        var otherDay = await CheckInService.EvaluateMemberAsync(db, member, day.AddDays(1).AddHours(12));

        Assert.AreEqual(1, early.Count);
        StringAssert.StartsWith(early[0], "Open ");
        Assert.AreEqual(0, midday.Count);
        Assert.AreEqual(0, closing.Count);
        Assert.AreEqual(1, late.Count);
        StringAssert.StartsWith(otherDay.Single(), "Closed on ");
    }

    [TestMethod]
    public async Task EvaluateMember_AClosedWeekdayIsReported()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var day = new DateTime(2026, 6, 1);
        await AttendanceTestData.AddHoursAsync(db, day.DayOfWeek, TimeSpan.Zero, TimeSpan.Zero, closed: true);

        var reasons = await CheckInService.EvaluateMemberAsync(db, member, day.AddHours(12));

        Assert.AreEqual($"Closed on {day.DayOfWeek}s.", reasons.Single());
    }

    [TestMethod]
    public async Task EvaluatePass_ActivePassOnItsDayHasNoReasons()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db);

        Assert.AreEqual(0, (await CheckInService.EvaluatePassAsync(db, pass, DateTime.Now)).Count);
    }

    [TestMethod]
    public async Task EvaluatePass_OnlyValidOnTheVisitDate()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, visitDate: DateTime.Today);

        var reasons = await CheckInService.EvaluatePassAsync(db, pass, DateTime.Now.AddDays(1));

        StringAssert.StartsWith(reasons.Single(), "The pass is only valid on ");
    }

    [TestMethod]
    public async Task EvaluatePass_AnUnpaidAndUnsignedPassListsBothProblems()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, status: GuestDayPassStatus.Pending, waiverSigned: false);

        var reasons = await CheckInService.EvaluatePassAsync(db, pass, DateTime.Now);

        CollectionAssert.AreEqual(new[] { "The pass fee hasn't been paid.", "The guest waiver hasn't been signed." }, reasons.ToArray());
    }

    // ---- Front desk ----------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow("Front Desk Associate", StaffStatus.Active, true)]
    [DataRow("Front Desk Associate", StaffStatus.OnLeave, true)]
    [DataRow("Front Desk Associate", StaffStatus.Inactive, false)]
    [DataRow("Manager", StaffStatus.Active, true)]
    [DataRow("Administrator", StaffStatus.Active, true)]
    [DataRow("Personal Trainer", StaffStatus.Active, false)]
    [DataRow("Fitness Instructor", StaffStatus.Active, false)]
    [DataRow("Maintenance Technician", StaffStatus.Active, false)]
    [DataRow("Some Old Hand Typed Role", StaffStatus.Active, false)]
    public async Task CanStaffCheckIn_DependsOnTheRoleAndStatus(string role, StaffStatus status, bool expected)
    {
        await using var db = NewContext();
        var staff = await AttendanceTestData.AddStaffAsync(db, role, status);

        Assert.AreEqual(expected, await CheckInService.CanStaffCheckInAsync(db, staff.UserId));
    }

    [TestMethod]
    public async Task CanStaffCheckIn_MembersAndUnknownIdsCannot()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);

        Assert.IsFalse(await CheckInService.CanStaffCheckInAsync(db, member.UserId));
        Assert.IsFalse(await CheckInService.CanStaffCheckInAsync(db, 424242));
    }

    [TestMethod]
    public async Task SearchMembers_NeedsAtLeastTwoCharactersAndAFrontDeskUser()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var trainer = await AttendanceTestData.AddStaffAsync(db, "Personal Trainer");
        await AttendanceTestData.AddMemberAsync(db, name: "Zelda Alpha");

        Assert.AreEqual(0, (await CheckInService.SearchMembersAsync(db, desk.UserId, null)).Count);
        Assert.AreEqual(0, (await CheckInService.SearchMembersAsync(db, desk.UserId, " z ")).Count);
        Assert.AreEqual(0, (await CheckInService.SearchMembersAsync(db, trainer.UserId, "Zelda")).Count);
        Assert.AreEqual(1, (await CheckInService.SearchMembersAsync(db, desk.UserId, "  Zelda ")).Count);
    }

    [TestMethod]
    public async Task SearchMembers_MatchesNameEmailPhoneCardAndFob()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var byName = await AttendanceTestData.AddMemberAsync(db, name: "Quentin Name");
        var byEmail = await AttendanceTestData.AddMemberAsync(db, name: "Other One", email: "unique.mail@attendance.test");
        var byPhone = await AttendanceTestData.AddMemberAsync(db, name: "Other Two", phone: "5559871234");
        var byCard = await AttendanceTestData.AddMemberAsync(db, name: "Other Three", cardId: "CARD-FINDME01");
        var byFob = await AttendanceTestData.AddMemberAsync(db, name: "Other Four", fobId: "FOB-FINDME02");

        Assert.AreEqual(byName.UserId, (await CheckInService.SearchMembersAsync(db, desk.UserId, "Quentin")).Single().UserId);
        Assert.AreEqual(byEmail.UserId, (await CheckInService.SearchMembersAsync(db, desk.UserId, "unique.mail")).Single().UserId);
        Assert.AreEqual(byPhone.UserId, (await CheckInService.SearchMembersAsync(db, desk.UserId, "98712")).Single().UserId);
        Assert.AreEqual(byCard.UserId, (await CheckInService.SearchMembersAsync(db, desk.UserId, "CARD-FINDME01")).Single().UserId);
        Assert.AreEqual(byFob.UserId, (await CheckInService.SearchMembersAsync(db, desk.UserId, "FOB-FINDME02")).Single().UserId);
    }

    [TestMethod]
    public async Task SearchMembers_ShowsMaskedCardAndFobFlagSortedByNameAndCappedAtFifteen()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        await AttendanceTestData.AddMemberAsync(db, name: "Bulk B", cardId: "CARD-12345678", fobId: "FOB-1", status: MemberMembershipStatus.Holding);
        await AttendanceTestData.AddMemberAsync(db, name: "Bulk A", phone: "5550000001");
        for (var i = 0; i < 16; i++)
        {
            await AttendanceTestData.AddMemberAsync(db, name: $"Bulk C{i:D2}");
        }

        var rows = await CheckInService.SearchMembersAsync(db, desk.UserId, "Bulk");

        Assert.AreEqual(15, rows.Count);
        Assert.AreEqual("Bulk A", rows[0].Name);
        Assert.AreEqual("5550000001", rows[0].Phone);
        Assert.IsNull(rows[0].CardHint);
        Assert.IsFalse(rows[0].HasKeyFob);
        Assert.AreEqual("Bulk B", rows[1].Name);
        Assert.AreEqual("****5678", rows[1].CardHint);
        Assert.IsTrue(rows[1].HasKeyFob);
        Assert.AreEqual(MemberMembershipStatus.Holding, rows[1].Status);
    }

    [TestMethod]
    public async Task GetCompliance_IsNullForUnauthorizedStaffOrUnknownMembers()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var trainer = await AttendanceTestData.AddStaffAsync(db, "Personal Trainer");
        var member = await AttendanceTestData.AddMemberAsync(db);

        Assert.IsNull(await CheckInService.GetComplianceAsync(db, trainer.UserId, member.UserId));
        Assert.IsNull(await CheckInService.GetComplianceAsync(db, desk.UserId, 424242));
    }

    [TestMethod]
    public async Task GetCompliance_ReportsPlanAndEligibility()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var plan = await AttendanceTestData.AddPlanAsync(db, "Platinum");
        var eligible = await AttendanceTestData.AddMemberAsync(db, planId: plan.PlanId);
        var holding = await AttendanceTestData.AddMemberAsync(db, status: MemberMembershipStatus.Holding);

        var good = await CheckInService.GetComplianceAsync(db, desk.UserId, eligible.UserId);
        var blocked = await CheckInService.GetComplianceAsync(db, desk.UserId, holding.UserId);

        Assert.IsNotNull(good);
        Assert.IsTrue(good.Eligible);
        Assert.AreEqual("Platinum", good.PlanName);
        Assert.AreEqual(eligible.UserId, good.Member.UserId);
        Assert.AreEqual(0, good.Reasons.Count);
        Assert.IsNotNull(blocked);
        Assert.IsFalse(blocked.Eligible);
        Assert.IsNull(blocked.PlanName);
        CollectionAssert.AreEqual(new[] { "Membership is on hold." }, blocked.Reasons.ToArray());
    }

    [TestMethod]
    public async Task StaffCheckInMember_ByStaffWhoCannotCheckPeopleIn_IsRefusedAndAudited()
    {
        await using var db = NewContext();
        var trainer = await AttendanceTestData.AddStaffAsync(db, "Personal Trainer");
        var member = await AttendanceTestData.AddMemberAsync(db);

        var result = await CheckInService.StaffCheckInMemberAsync(db, trainer.UserId, member.UserId, true);

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Not allowed", result.Headline);
        Assert.AreEqual(0, (await EntriesAsync()).Count);
        var audit = (await AuditAsync(AuditActions.AccessDenied)).Single();
        Assert.AreEqual(AuditCategory.Security, audit.Category);
        Assert.IsFalse(audit.Succeeded);
    }

    [TestMethod]
    public async Task StaffCheckInMember_NeedsThePhotoIdToBeChecked()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db);

        var result = await CheckInService.StaffCheckInMemberAsync(db, desk.UserId, member.UserId, false);

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("ID needed", result.Headline);
        Assert.AreEqual(0, (await EntriesAsync()).Count);
    }

    [TestMethod]
    public async Task StaffCheckInMember_UnknownMemberIsNotFound()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);

        var result = await CheckInService.StaffCheckInMemberAsync(db, desk.UserId, 424242, true);

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Not found", result.Headline);
    }

    [TestMethod]
    public async Task StaffCheckInMember_LetsAnEligibleMemberInAndRecordsWhoDidIt()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db, name: "Pat Member");

        var result = await CheckInService.StaffCheckInMemberAsync(db, desk.UserId, member.UserId, true);

        Assert.IsTrue(result.Granted);
        Assert.AreEqual("Welcome, Pat", result.Headline);
        var entry = (await EntriesAsync()).Single();
        Assert.AreEqual(CredentialType.StaffAssisted, entry.Credential);
        Assert.AreEqual(desk.UserId, entry.StaffId);
        Assert.AreEqual(member.UserId, entry.UserId);
        Assert.AreEqual("Front desk", entry.Station);
        Assert.IsNull(entry.CredentialHint);
    }

    [TestMethod]
    public async Task StaffCheckInMember_DeniesAMemberWhoOnHoldButStillLogsTheAttempt()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db, status: MemberMembershipStatus.Holding);

        var result = await CheckInService.StaffCheckInMemberAsync(db, desk.UserId, member.UserId, true);

        Assert.IsFalse(result.Granted);
        var entry = (await EntriesAsync()).Single();
        Assert.IsFalse(entry.Granted);
        Assert.AreEqual(desk.UserId, entry.StaffId);
    }

    [TestMethod]
    public async Task StaffCheckInMember_ASecondCheckInRightAfterIsARepeat()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db);

        await CheckInService.StaffCheckInMemberAsync(db, desk.UserId, member.UserId, true);
        var second = await CheckInService.StaffCheckInMemberAsync(db, desk.UserId, member.UserId, true);

        Assert.IsTrue(second.Repeat);
        Assert.AreEqual(1, (await EntriesAsync()).Count);
    }

    [TestMethod]
    public async Task StaffCheckInGuest_ByStaffWhoCannotCheckPeopleIn_IsRefusedAndAudited()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);

        var result = await CheckInService.StaffCheckInGuestAsync(db, instructor.UserId, "GP-ABCD-2345", true);

        Assert.AreEqual("Not allowed", result.Headline);
        Assert.AreEqual(1, (await AuditAsync(AuditActions.AccessDenied)).Count);
    }

    [TestMethod]
    public async Task StaffCheckInGuest_NeedsThePhotoIdToBeChecked()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);

        var result = await CheckInService.StaffCheckInGuestAsync(db, desk.UserId, "GP-ABCD-2345", false);

        Assert.AreEqual("ID needed", result.Headline);
    }

    [TestMethod]
    public async Task StaffCheckInGuest_UnknownCodeIsNotFound()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);

        var result = await CheckInService.StaffCheckInGuestAsync(db, desk.UserId, "GP-ZZZZ-9999", true);

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Not found", result.Headline);
        Assert.AreEqual("That pass code wasn't found.", result.Message);
    }

    [TestMethod]
    public async Task StaffCheckInGuest_LetsAGuestInAndRecordsWhoDidIt()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var pass = await AttendanceTestData.AddPassAsync(db, name: "Gus Guest", code: "GP-ABCD-2345");

        var result = await CheckInService.StaffCheckInGuestAsync(db, desk.UserId, "gp-abcd-2345", true);

        Assert.IsTrue(result.Granted);
        var entry = (await EntriesAsync()).Single();
        Assert.AreEqual(CredentialType.StaffAssisted, entry.Credential);
        Assert.AreEqual(desk.UserId, entry.StaffId);
        Assert.AreEqual(pass.GuestDayPassId, entry.GuestDayPassId);
        Assert.AreEqual("Front desk", entry.Station);
    }

    [TestMethod]
    public async Task StaffCheckInGuest_DeniesAPassThatIsNotPaidFor()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        await AttendanceTestData.AddPassAsync(db, status: GuestDayPassStatus.Pending, code: "GP-ABCD-2345");

        var result = await CheckInService.StaffCheckInGuestAsync(db, desk.UserId, "GP-ABCD-2345", true);

        Assert.IsFalse(result.Granted);
        Assert.AreEqual("Access denied", result.Headline);
        Assert.AreEqual(desk.UserId, (await EntriesAsync()).Single().StaffId);
    }

    // ---- IssueCredentialAsync ------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(CredentialType.GuestPass)]
    [DataRow(CredentialType.DigitalId)]
    [DataRow(CredentialType.StaffAssisted)]
    public async Task Issue_OnlyCardsAndKeyFobsCanBeIssued(CredentialType type)
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db);

        var result = await CheckInService.IssueCredentialAsync(db, desk.UserId, member.UserId, type);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Only cards and key fobs can be issued.", result.Message);
    }

    [TestMethod]
    public async Task Issue_ByStaffWhoCannotCheckPeopleIn_IsRefusedAndAudited()
    {
        await using var db = NewContext();
        var trainer = await AttendanceTestData.AddStaffAsync(db, "Personal Trainer");
        var member = await AttendanceTestData.AddMemberAsync(db);

        var result = await CheckInService.IssueCredentialAsync(db, trainer.UserId, member.UserId, CredentialType.Card);

        Assert.IsFalse(result.Success);
        Assert.IsNull((await db.Members.AsNoTracking().FirstAsync(m => m.UserId == member.UserId)).AccessCardId);
        Assert.AreEqual(1, (await AuditAsync(AuditActions.AccessDenied)).Count);
    }

    [TestMethod]
    public async Task Issue_UnknownMemberIsRefused()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);

        var result = await CheckInService.IssueCredentialAsync(db, desk.UserId, 424242, CredentialType.KeyFob);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("That member account wasn't found.", result.Message);
    }

    [TestMethod]
    public async Task Issue_ACardReplacesTheOldOneAndIsAudited()
    {
        await using var db = NewContext();
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db, name: "Pat Member", cardId: "CARD-OLD00000", fobId: "FOB-KEEP0000");

        var result = await CheckInService.IssueCredentialAsync(db, desk.UserId, member.UserId, CredentialType.Card);

        Assert.IsTrue(result.Success);
        await using var check = NewContext();
        var saved = await check.Members.AsNoTracking().FirstAsync(m => m.UserId == member.UserId);
        StringAssert.Matches(saved.AccessCardId, new System.Text.RegularExpressions.Regex("^CARD-[0-9A-F]{8}$"));
        Assert.AreNotEqual("CARD-OLD00000", saved.AccessCardId);
        Assert.AreEqual("FOB-KEEP0000", saved.KeyFobId);
        StringAssert.Contains(result.Message, saved.AccessCardId);
        StringAssert.Contains(result.Message, "Any earlier one no longer works.");

        var oldCard = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, "CARD-OLD00000");
        var newCard = await CheckInService.ReadCredentialAsync(db, CredentialType.Card, saved.AccessCardId!);
        Assert.IsFalse(oldCard.Granted);
        Assert.IsTrue(newCard.Granted);

        var audit = (await AuditAsync("CredentialIssued")).Single();
        Assert.AreEqual(member.UserId.ToString(), audit.TargetId);
        Assert.AreEqual(AuditSeverity.Info, audit.Severity);
    }

    [TestMethod]
    public async Task Issue_AKeyFobGetsAFobPrefix()
    {
        await using var db = NewContext();
        var manager = await AttendanceTestData.AddManagerAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db);

        var result = await CheckInService.IssueCredentialAsync(db, manager.UserId, member.UserId, CredentialType.KeyFob);

        Assert.IsTrue(result.Success);
        await using var check = NewContext();
        var saved = await check.Members.AsNoTracking().FirstAsync(m => m.UserId == member.UserId);
        StringAssert.Matches(saved.KeyFobId, new System.Text.RegularExpressions.Regex("^FOB-[0-9A-F]{8}$"));
        Assert.IsNull(saved.AccessCardId);
        StringAssert.Contains(result.Message, "key fob");
    }

    // ---- History -------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetRecent_ListsNewestFirstWithNamesAndRespectsTake()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, name: "Pat Member");
        var pass = await AttendanceTestData.AddPassAsync(db, name: "Gus Guest");
        var now = DateTime.UtcNow;
        await AttendanceTestData.AddCheckInAsync(db, userId: member.UserId, timestamp: now.AddMinutes(-30));
        await AttendanceTestData.AddCheckInAsync(db, passId: pass.GuestDayPassId, timestamp: now.AddMinutes(-20));
        await AttendanceTestData.AddCheckInAsync(db, passId: 99999, timestamp: now.AddMinutes(-10));
        await AttendanceTestData.AddCheckInAsync(db, userId: 88888, timestamp: now.AddMinutes(-5));
        await AttendanceTestData.AddCheckInAsync(db, granted: false, timestamp: now.AddMinutes(-1));

        var rows = await CheckInService.GetRecentAsync(db);
        var firstTwo = await CheckInService.GetRecentAsync(db, take: 2);

        Assert.AreEqual(5, rows.Count);
        Assert.IsNull(rows[0].PersonName);
        Assert.IsNull(rows[1].PersonName);
        Assert.AreEqual("Guest", rows[2].PersonName);
        Assert.AreEqual("Gus Guest (guest)", rows[3].PersonName);
        Assert.AreEqual("Pat Member", rows[4].PersonName);
        Assert.AreEqual(2, firstTwo.Count);
        Assert.AreEqual(rows[0].Entry.FacilityCheckInId, firstTwo[0].Entry.FacilityCheckInId);
    }

    [TestMethod]
    public async Task GetRecent_CanFilterByUserAndByToday()
    {
        await using var db = NewContext();
        var a = await AttendanceTestData.AddMemberAsync(db);
        var b = await AttendanceTestData.AddMemberAsync(db);
        await AttendanceTestData.AddCheckInAsync(db, userId: a.UserId, timestamp: DateTime.UtcNow.AddDays(-3));
        await AttendanceTestData.AddCheckInAsync(db, userId: a.UserId);
        await AttendanceTestData.AddCheckInAsync(db, userId: b.UserId);

        var forA = await CheckInService.GetRecentAsync(db, userId: a.UserId);
        var todayOnly = await CheckInService.GetRecentAsync(db, todayOnly: true);
        var todayForA = await CheckInService.GetRecentAsync(db, userId: a.UserId, todayOnly: true);

        Assert.AreEqual(2, forA.Count);
        Assert.AreEqual(2, todayOnly.Count);
        Assert.AreEqual(1, todayForA.Count);
    }

    [TestMethod]
    public async Task CountInsideToday_CountsEachVisitorOnceAndIgnoresDenialsAndOldEntries()
    {
        await using var db = NewContext();
        var a = await AttendanceTestData.AddMemberAsync(db);
        var b = await AttendanceTestData.AddMemberAsync(db);
        var pass = await AttendanceTestData.AddPassAsync(db);
        await AttendanceTestData.AddCheckInAsync(db, userId: a.UserId);
        await AttendanceTestData.AddCheckInAsync(db, userId: a.UserId, timestamp: DateTime.UtcNow.AddSeconds(-30));
        await AttendanceTestData.AddCheckInAsync(db, userId: b.UserId, granted: false);
        await AttendanceTestData.AddCheckInAsync(db, userId: b.UserId, timestamp: DateTime.UtcNow.AddDays(-2));
        await AttendanceTestData.AddCheckInAsync(db, passId: pass.GuestDayPassId);
        await AttendanceTestData.AddCheckInAsync(db, passId: pass.GuestDayPassId);

        Assert.AreEqual(2, await CheckInService.CountInsideTodayAsync(db));
    }

    [TestMethod]
    public async Task CountInsideToday_IsZeroWithNoEntries()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, await CheckInService.CountInsideTodayAsync(db));
    }
}
