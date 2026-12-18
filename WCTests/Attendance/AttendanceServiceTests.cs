using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Attendance;

[TestClass]
public sealed class AttendanceServiceTests : DbTestBase
{
    private static readonly DateTime Noon = new(2026, 6, 1, 12, 0, 0);

    private static ProgramSession SessionAt(DateTime start, TimeSpan? length = null, string room = "Studio A") =>
        new() { StartTime = start, EndTime = start + (length ?? TimeSpan.FromHours(1)), RoomLocation = room };

    private async Task<List<AttendanceLog>> LogsAsync(int sessionId)
    {
        await using var db = NewContext();
        return await db.AttendanceLogs.AsNoTracking().Where(l => l.SessionId == sessionId).OrderBy(l => l.LogId).ToListAsync();
    }

    // ---- Static helpers ------------------------------------------------------------------------------------

    [TestMethod]
    public void IsWithinRecordingWindow_StartsAtTheLeadTimeAndEndsAWeekAfterTheSession()
    {
        var session = SessionAt(Noon);
        var lead = AttendanceService.CheckInLeadTime;

        Assert.IsFalse(AttendanceService.IsWithinRecordingWindow(session, Noon - lead - TimeSpan.FromSeconds(1)));
        Assert.IsTrue(AttendanceService.IsWithinRecordingWindow(session, Noon - lead));
        Assert.IsTrue(AttendanceService.IsWithinRecordingWindow(session, Noon.AddMinutes(30)));
        Assert.IsTrue(AttendanceService.IsWithinRecordingWindow(session, session.EndTime + AttendanceService.RecordingGrace));
        Assert.IsFalse(AttendanceService.IsWithinRecordingWindow(session, session.EndTime + AttendanceService.RecordingGrace + TimeSpan.FromSeconds(1)));
    }

    [TestMethod]
    public async Task IsWithinRecordingWindow_UsesTheConfiguredLeadTime()
    {
        await using var db = NewContext();
        await AttendanceTestData.SetRuleAsync(db, SettingCatalog.CheckInLeadMinutes, "10");
        var session = SessionAt(Noon);

        Assert.AreEqual(TimeSpan.FromMinutes(10), AttendanceService.CheckInLeadTime);
        Assert.IsFalse(AttendanceService.IsWithinRecordingWindow(session, Noon.AddMinutes(-11)));
        Assert.IsTrue(AttendanceService.IsWithinRecordingWindow(session, Noon.AddMinutes(-10)));
    }

    [TestMethod]
    [DataRow(99, "Studio A", 0, 10, 1)]
    [DataRow(99, "Studio A", 10, 10, 1)]
    [DataRow(99, "Studio A", 11, 10, 2)]
    [DataRow(99, "Studio A", 25, 10, 3)]
    [DataRow(12, "Studio A", 8, 8, 1)]
    [DataRow(12, "Studio A", 9, 8, 2)]
    [DataRow(13, "Studio A", 9, 10, 1)]
    [DataRow(17, "Gym", 16, 10, 2)]
    [DataRow(17, "Lap POOL", 9, 8, 2)]
    [DataRow(17, "the pool deck", 8, 8, 1)]
    public void GetSupervisionRule_UsesSmallerGroupsForYoungChildrenAndThePool(
        int ageMax, string room, int headcount, int perStaff, int required)
    {
        var rule = AttendanceService.GetSupervisionRule(new ServiceCatalog { AgeMax = ageMax }, SessionAt(Noon, room: room), headcount);

        Assert.AreEqual(perStaff, rule.YouthPerStaff);
        Assert.AreEqual(required, rule.RequiredStaff);
    }

    [TestMethod]
    public void UtilizationMetrics_ComputesRoundedPercentages()
    {
        var metrics = new UtilizationMetrics(Sessions: 2, Capacity: 30, Attended: 10, Recorded: 12);

        Assert.AreEqual(33.3, metrics.UtilizationPercent);
        Assert.AreEqual(83.3, metrics.AttendanceRatePercent);
    }

    [TestMethod]
    public void UtilizationMetrics_AreZeroWhenThereIsNothingToDivideBy()
    {
        var metrics = new UtilizationMetrics(0, 0, 0, 0);

        Assert.AreEqual(0, metrics.UtilizationPercent);
        Assert.AreEqual(0, metrics.AttendanceRatePercent);
    }

    // ---- CanOrganize ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task CanOrganize_AllowsTheSessionInstructorAndManagersAndAdministrators()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var other = await AttendanceTestData.AddInstructorAsync(db);
        var manager = await AttendanceTestData.AddManagerAsync(db);
        var admin = await AttendanceTestData.AddAdministratorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);

        Assert.IsTrue(await AttendanceService.CanOrganizeAsync(db, instructor.UserId, session.SessionId));
        Assert.IsTrue(await AttendanceService.CanOrganizeAsync(db, manager.UserId, session.SessionId));
        Assert.IsTrue(await AttendanceService.CanOrganizeAsync(db, admin.UserId, session.SessionId));
        Assert.IsFalse(await AttendanceService.CanOrganizeAsync(db, other.UserId, session.SessionId));
    }

    [TestMethod]
    public async Task CanOrganize_RefusesMembersAndUnknownUsers()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);

        Assert.IsFalse(await AttendanceService.CanOrganizeAsync(db, member.UserId, session.SessionId));
        Assert.IsFalse(await AttendanceService.CanOrganizeAsync(db, 424242, session.SessionId));
    }

    // ---- GetOrganizerSessions ------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetOrganizerSessions_ShowsAnInstructorOnlyTheirOwnSessionsWithCounts()
    {
        await using var db = NewContext();
        var me = await AttendanceTestData.AddInstructorAsync(db, "Ivy Instructor");
        var other = await AttendanceTestData.AddInstructorAsync(db);
        var adult = await AttendanceTestData.AddServiceAsync(db, "Yoga");
        var youth = await AttendanceTestData.AddYouthServiceAsync(db, "Kids Swim");
        var start = DateTime.Now.AddMinutes(-20);
        var mine = await AttendanceTestData.AddSessionAsync(db, adult.ServiceId, me.UserId, start, room: "Studio B");
        await AttendanceTestData.AddSessionAsync(db, adult.ServiceId, other.UserId, start);
        var mineYouth = await AttendanceTestData.AddSessionAsync(db, youth.ServiceId, me.UserId, start.AddDays(2));
        var m1 = await AttendanceTestData.AddMemberAsync(db);
        var m2 = await AttendanceTestData.AddMemberAsync(db);
        var m3 = await AttendanceTestData.AddMemberAsync(db);
        var m4 = await AttendanceTestData.AddMemberAsync(db);
        var walkIn = await AttendanceTestData.AddMemberAsync(db);
        await AttendanceTestData.AddReservationAsync(db, m1.UserId, mine.SessionId);
        await AttendanceTestData.AddReservationAsync(db, m2.UserId, mine.SessionId);
        await AttendanceTestData.AddReservationAsync(db, m3.UserId, mine.SessionId, ReservationStatus.Waitlisted);
        await AttendanceTestData.AddReservationAsync(db, m4.UserId, mine.SessionId, ReservationStatus.Cancelled);
        await AttendanceTestData.AddLogAsync(db, m1.UserId, mine.SessionId, AttendanceStatus.Present);
        await AttendanceTestData.AddLogAsync(db, m2.UserId, mine.SessionId, AttendanceStatus.Late);
        await AttendanceTestData.AddLogAsync(db, m3.UserId, mine.SessionId, AttendanceStatus.Absent);
        await AttendanceTestData.AddLogAsync(db, m4.UserId, mine.SessionId, AttendanceStatus.NoShow);
        await AttendanceTestData.AddLogAsync(db, walkIn.UserId, mine.SessionId, AttendanceStatus.Present, unregistered: true);

        var rows = await AttendanceService.GetOrganizerSessionsAsync(db, me.UserId, false, DateTime.Now.AddDays(-1), DateTime.Now.AddDays(5));

        Assert.AreEqual(2, rows.Count);
        var first = rows[0];
        Assert.AreEqual(mine.SessionId, first.SessionId);
        Assert.AreEqual("Yoga", first.ServiceName);
        Assert.IsFalse(first.IsYouth);
        Assert.AreEqual("Studio B", first.Room);
        Assert.AreEqual("Ivy Instructor", first.InstructorName);
        Assert.AreEqual(2, first.Registered);
        Assert.AreEqual(2, first.Present);
        Assert.AreEqual(1, first.Late);
        Assert.AreEqual(1, first.Absent);
        Assert.AreEqual(1, first.NoShow);
        Assert.AreEqual(1, first.Unregistered);
        Assert.IsTrue(first.CanRecord);
        Assert.AreEqual(mineYouth.SessionId, rows[1].SessionId);
        Assert.IsTrue(rows[1].IsYouth);
        Assert.IsFalse(rows[1].CanRecord);
        Assert.AreEqual(0, rows[1].Registered);
    }

    [TestMethod]
    public async Task GetOrganizerSessions_AdministratorsSeeEverySession()
    {
        await using var db = NewContext();
        var a = await AttendanceTestData.AddInstructorAsync(db);
        var b = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        await AttendanceTestData.AddSessionAsync(db, service.ServiceId, a.UserId);
        await AttendanceTestData.AddSessionAsync(db, service.ServiceId, b.UserId);

        var asAdmin = await AttendanceService.GetOrganizerSessionsAsync(db, a.UserId, true, DateTime.Now.AddDays(-1), DateTime.Now.AddDays(1));
        var asInstructor = await AttendanceService.GetOrganizerSessionsAsync(db, a.UserId, false, DateTime.Now.AddDays(-1), DateTime.Now.AddDays(1));

        Assert.AreEqual(2, asAdmin.Count);
        Assert.AreEqual(1, asInstructor.Count);
    }

    [TestMethod]
    public async Task GetOrganizerSessions_FiltersByTheStartRangeInclusively()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var day = new DateTime(2026, 3, 10, 9, 0, 0);
        await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, day.AddMinutes(-1));
        var atStart = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, day);
        var atEnd = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, day.AddHours(5));
        await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, day.AddHours(5).AddMinutes(1));

        var rows = await AttendanceService.GetOrganizerSessionsAsync(db, instructor.UserId, false, day, day.AddHours(5));

        CollectionAssert.AreEqual(new[] { atStart.SessionId, atEnd.SessionId }, rows.Select(r => r.SessionId).ToArray());
    }

    [TestMethod]
    public async Task GetOrganizerSessions_IsEmptyWhenNothingMatches()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);

        var rows = await AttendanceService.GetOrganizerSessionsAsync(db, instructor.UserId, true, DateTime.Now.AddDays(-1), DateTime.Now.AddDays(1));

        Assert.AreEqual(0, rows.Count);
    }

    [TestMethod]
    public async Task GetOrganizerSessions_FallsBackWhenTheInstructorOrProgramIsGone()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE ProgramSessions NOCHECK CONSTRAINT ALL");
        await db.Database.ExecuteSqlRawAsync("UPDATE ProgramSessions SET InstructorId = 987654, ServiceId = 987654 WHERE SessionId = {0}", session.SessionId);

        var rows = await AttendanceService.GetOrganizerSessionsAsync(db, 0, true, DateTime.Now.AddDays(-1), DateTime.Now.AddDays(1));

        Assert.AreEqual("Unassigned", rows.Single().InstructorName);
        Assert.AreEqual("Unknown program", rows.Single().ServiceName);
        Assert.IsFalse(rows.Single().IsYouth);
    }

    // ---- GetRoster -----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetRoster_UnknownSessionIsEmpty()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await AttendanceService.GetRosterAsync(db, 424242)).Count);
    }

    [TestMethod]
    public async Task GetRoster_ListsConfirmedWaitlistedWithLogsAndWalkInsByName()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        var confirmed = await AttendanceTestData.AddMemberAsync(db, "Charlie Confirmed");
        var waitlistedWithLog = await AttendanceTestData.AddMemberAsync(db, "Wendy Waitlisted");
        var waitlistedNoLog = await AttendanceTestData.AddMemberAsync(db, "Will Waiting");
        var cancelled = await AttendanceTestData.AddMemberAsync(db, "Cara Cancelled");
        var walkIn = await AttendanceTestData.AddMemberAsync(db, "Aaron Walkin");
        await AttendanceTestData.AddReservationAsync(db, confirmed.UserId, session.SessionId);
        await AttendanceTestData.AddReservationAsync(db, waitlistedWithLog.UserId, session.SessionId, ReservationStatus.Waitlisted);
        await AttendanceTestData.AddReservationAsync(db, waitlistedNoLog.UserId, session.SessionId, ReservationStatus.Waitlisted);
        await AttendanceTestData.AddReservationAsync(db, cancelled.UserId, session.SessionId, ReservationStatus.Cancelled);
        var logTime = DateTime.UtcNow.AddMinutes(-3);
        await AttendanceTestData.AddLogAsync(db, confirmed.UserId, session.SessionId, AttendanceStatus.Late, timestamp: logTime);
        await AttendanceTestData.AddLogAsync(db, waitlistedWithLog.UserId, session.SessionId, AttendanceStatus.Present);
        await AttendanceTestData.AddLogAsync(db, walkIn.UserId, session.SessionId, AttendanceStatus.Present, unregistered: true);

        var roster = await AttendanceService.GetRosterAsync(db, session.SessionId);

        CollectionAssert.AreEqual(
            new[] { "Aaron Walkin", "Charlie Confirmed", "Wendy Waitlisted" },
            roster.Select(r => r.Name).ToArray());
        Assert.IsTrue(roster[0].IsUnregistered);
        Assert.AreEqual(AttendanceStatus.Present, roster[0].Status);
        Assert.IsFalse(roster[1].IsUnregistered);
        Assert.AreEqual(AttendanceStatus.Late, roster[1].Status);
        Assert.AreEqual(logTime, roster[1].CheckInUtc);
        Assert.IsFalse(roster[1].IsDependent);
        Assert.IsNull(roster[1].GuardianName);
        Assert.IsNull(roster[1].WaiverIssue);
        Assert.IsNull(roster[1].GuardianPhone);
    }

    [TestMethod]
    public async Task GetRoster_ReservedPeopleWithoutALogHaveNoStatusAndAreRegistered()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        var member = await AttendanceTestData.AddMemberAsync(db);
        await AttendanceTestData.AddReservationAsync(db, member.UserId, session.SessionId);

        var entry = (await AttendanceService.GetRosterAsync(db, session.SessionId)).Single();

        Assert.IsNull(entry.Status);
        Assert.IsNull(entry.CheckInUtc);
        Assert.IsFalse(entry.IsUnregistered);
    }

    [TestMethod]
    public async Task GetRoster_UsesTheLatestLogWhenAPersonHasSeveral()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        var member = await AttendanceTestData.AddMemberAsync(db);
        await AttendanceTestData.AddLogAsync(db, member.UserId, session.SessionId, AttendanceStatus.Absent);
        await AttendanceTestData.AddLogAsync(db, member.UserId, session.SessionId, AttendanceStatus.Present, unregistered: true);

        var entry = (await AttendanceService.GetRosterAsync(db, session.SessionId)).Single();

        Assert.AreEqual(AttendanceStatus.Present, entry.Status);
        Assert.IsTrue(entry.IsUnregistered);
    }

    [TestMethod]
    public async Task GetRoster_DependentsCarryTheirGuardianDetails()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddYouthServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        var (guardian, _, child) = await AttendanceTestData.AddFamilyAsync(db, "Gail Guardian", "Kid Dependent", guardianPhone: "5551112222");
        await AttendanceTestData.AddReservationAsync(db, child.UserId, session.SessionId);

        var entry = (await AttendanceService.GetRosterAsync(db, session.SessionId)).Single();

        Assert.IsTrue(entry.IsDependent);
        Assert.AreEqual(guardian.Name, entry.GuardianName);
        Assert.AreEqual("5551112222", entry.GuardianPhone);
    }

    [TestMethod]
    public async Task GetRoster_FlagsAMissingRequiredWaiver()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        var signed = await AttendanceTestData.AddMemberAsync(db, "Sam Signed");
        var unsigned = await AttendanceTestData.AddMemberAsync(db, "Una Unsigned");
        var waiver = await AttendanceTestData.AddRequiredWaiverAsync(db);
        await AttendanceTestData.SignAsync(db, signed.UserId, waiver);
        await AttendanceTestData.AddReservationAsync(db, signed.UserId, session.SessionId);
        await AttendanceTestData.AddReservationAsync(db, unsigned.UserId, session.SessionId);

        var roster = await AttendanceService.GetRosterAsync(db, session.SessionId);

        Assert.IsNull(roster.Single(r => r.Name == "Sam Signed").WaiverIssue);
        Assert.AreEqual("Facility Waiver (not signed)", roster.Single(r => r.Name == "Una Unsigned").WaiverIssue);
    }

    // ---- SearchUnregistered --------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" a ")]
    public async Task SearchUnregistered_NeedsAtLeastTwoCharacters(string? term)
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        await AttendanceTestData.AddMemberAsync(db, "Aaron Alpha");

        Assert.AreEqual(0, (await AttendanceService.SearchUnregisteredAsync(db, session.SessionId, term ?? "")).Count);
    }

    [TestMethod]
    public async Task SearchUnregistered_AdultSessionOffersActiveNonHouseholdMembersAndGuardians()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        var solo = await AttendanceTestData.AddMemberAsync(db, "Zed Solo");
        var (guardian, _, child) = await AttendanceTestData.AddFamilyAsync(db, "Zoe Guardian", "Zack Child");
        await AttendanceTestData.AddMemberAsync(db, "Zia Holding", MemberMembershipStatus.Holding);
        var booked = await AttendanceTestData.AddMemberAsync(db, "Zan Booked");
        var logged = await AttendanceTestData.AddMemberAsync(db, "Zip Logged");
        await AttendanceTestData.AddReservationAsync(db, booked.UserId, session.SessionId);
        await AttendanceTestData.AddLogAsync(db, logged.UserId, session.SessionId);

        var found = await AttendanceService.SearchUnregisteredAsync(db, session.SessionId, "Zo");
        CollectionAssert.AreEqual(new[] { guardian.UserId }, found.Select(f => f.ParticipantId).ToArray());

        found = await AttendanceService.SearchUnregisteredAsync(db, session.SessionId, "Zed");
        Assert.AreEqual(solo.UserId, found.Single().ParticipantId);
        Assert.IsTrue(found.Single().IsUnregistered);
        Assert.IsNull(found.Single().Status);

        Assert.AreEqual(0, (await AttendanceService.SearchUnregisteredAsync(db, session.SessionId, "Zack")).Count);
        Assert.AreEqual(0, (await AttendanceService.SearchUnregisteredAsync(db, session.SessionId, "Zia")).Count);
        Assert.AreEqual(0, (await AttendanceService.SearchUnregisteredAsync(db, session.SessionId, "Zan")).Count);
        Assert.AreEqual(0, (await AttendanceService.SearchUnregisteredAsync(db, session.SessionId, "Zip")).Count);
        Assert.AreNotEqual(child.UserId, guardian.UserId);
    }

    [TestMethod]
    public async Task SearchUnregistered_YouthSessionOffersOnlyDependents()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddYouthServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        await AttendanceTestData.AddMemberAsync(db, "Kim Solo");
        var (guardian, _, child) = await AttendanceTestData.AddFamilyAsync(db, "Kim Guardian", "Kim Child", guardianPhone: "5553334444");

        var found = await AttendanceService.SearchUnregisteredAsync(db, session.SessionId, "Kim");

        var entry = found.Single();
        Assert.AreEqual(child.UserId, entry.ParticipantId);
        Assert.IsTrue(entry.IsDependent);
        Assert.AreEqual(guardian.Name, entry.GuardianName);
        Assert.AreEqual("5553334444", entry.GuardianPhone);
    }

    [TestMethod]
    public async Task SearchUnregistered_MatchesEmailsAndReturnsAtMostEightByName()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        for (var i = 0; i < 10; i++)
        {
            await AttendanceTestData.AddMemberAsync(db, $"Crowd {9 - i}", email: $"crowd{i}@findme.test");
        }

        var found = await AttendanceService.SearchUnregisteredAsync(db, session.SessionId, "findme");

        Assert.AreEqual(8, found.Count);
        Assert.AreEqual("Crowd 0", found[0].Name);
        Assert.AreEqual("Crowd 7", found[7].Name);
    }

    [TestMethod]
    public async Task SearchUnregistered_UnknownSessionIsTreatedAsAnAdultSession()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db, "Nina Nobody");

        var found = await AttendanceService.SearchUnregisteredAsync(db, 424242, "Nina");

        Assert.AreEqual(member.UserId, found.Single().ParticipantId);
    }

    // ---- RecordAsync ---------------------------------------------------------------------------------------

    private sealed record Scene(Staff Instructor, ServiceCatalog Service, ProgramSession Session);

    private async Task<Scene> AdultSceneAsync(DateTime? start = null)
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, start);
        return new Scene(instructor, service, session);
    }

    private async Task<Scene> YouthSceneAsync()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddYouthServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        return new Scene(instructor, service, session);
    }

    private static AttendanceMark Mark(Member member, AttendanceStatus status = AttendanceStatus.Present) => new(member.UserId, status);

    [TestMethod]
    public async Task Record_UnknownSessionIsNotFound()
    {
        await using var db = NewContext();

        var outcome = await AttendanceService.RecordAsync(db, 1, 424242, new[] { new AttendanceMark(1, AttendanceStatus.Present) }, true);

        Assert.AreEqual(AttendanceOutcome.NotFound, outcome);
    }

    [TestMethod]
    public async Task Record_ACancelledSessionIsNotFound()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, cancelled: true);
        var member = await AttendanceTestData.AddMemberAsync(db);

        var outcome = await AttendanceService.RecordAsync(db, instructor.UserId, session.SessionId, new[] { Mark(member) }, true);

        Assert.AreEqual(AttendanceOutcome.NotFound, outcome);
    }

    [TestMethod]
    public async Task Record_SomeoneWhoDoesNotOrganizeTheSessionIsNotAllowed()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();
        var other = await AttendanceTestData.AddInstructorAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db);

        var outcome = await AttendanceService.RecordAsync(db, other.UserId, scene.Session.SessionId, new[] { Mark(member) }, true);

        Assert.AreEqual(AttendanceOutcome.NotAllowed, outcome);
        Assert.AreEqual(0, (await LogsAsync(scene.Session.SessionId)).Count);
    }

    [TestMethod]
    public async Task Record_ManagersMayRecordForAnyInstructor()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();
        var manager = await AttendanceTestData.AddManagerAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db);

        var outcome = await AttendanceService.RecordAsync(db, manager.UserId, scene.Session.SessionId, new[] { Mark(member) }, false);

        Assert.AreEqual(AttendanceOutcome.Saved, outcome);
        Assert.AreEqual(manager.UserId, (await LogsAsync(scene.Session.SessionId)).Single().RecordedByStaffId);
    }

    [TestMethod]
    public async Task Record_BeforeTheWindowOpensIsOutsideTheWindow()
    {
        var scene = await AdultSceneAsync(DateTime.Now.AddDays(1));
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);

        var outcome = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(member) }, true);

        Assert.AreEqual(AttendanceOutcome.OutsideWindow, outcome);
    }

    [TestMethod]
    public async Task Record_MoreThanAWeekAfterTheSessionIsOutsideTheWindow()
    {
        var scene = await AdultSceneAsync(DateTime.Now.AddDays(-9));
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);

        var outcome = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(member) }, true);

        Assert.AreEqual(AttendanceOutcome.OutsideWindow, outcome);
    }

    [TestMethod]
    public async Task Record_NoMarksMeansNothingToSave()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();

        var outcome = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, Array.Empty<AttendanceMark>(), true);

        Assert.AreEqual(AttendanceOutcome.NothingToSave, outcome);
    }

    [TestMethod]
    public async Task Record_AnUndefinedStatusIsInvalid()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);

        var outcome = await AttendanceService.RecordAsync(
            db, scene.Instructor.UserId, scene.Session.SessionId, new[] { new AttendanceMark(member.UserId, (AttendanceStatus)99) }, true);

        Assert.AreEqual(AttendanceOutcome.InvalidParticipant, outcome);
    }

    [TestMethod]
    public async Task Record_YouthSessionsNeedSupervisionConfirmedWhenAnyoneIsPresentOrLate()
    {
        var scene = await YouthSceneAsync();
        await using var db = NewContext();
        var (_, _, child) = await AttendanceTestData.AddFamilyAsync(db);

        var present = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(child) }, false);
        var late = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(child, AttendanceStatus.Late) }, false);

        Assert.AreEqual(AttendanceOutcome.SupervisionNotConfirmed, present);
        Assert.AreEqual(AttendanceOutcome.SupervisionNotConfirmed, late);
        Assert.AreEqual(0, (await LogsAsync(scene.Session.SessionId)).Count);
    }

    [TestMethod]
    public async Task Record_YouthSessionsMayRecordAbsencesWithoutSupervisionConfirmation()
    {
        var scene = await YouthSceneAsync();
        await using var db = NewContext();
        var (_, _, child) = await AttendanceTestData.AddFamilyAsync(db);
        await AttendanceTestData.AddReservationAsync(db, child.UserId, scene.Session.SessionId);

        var outcome = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(child, AttendanceStatus.Absent) }, false);

        Assert.AreEqual(AttendanceOutcome.Saved, outcome);
    }

    [TestMethod]
    public async Task Record_YouthSessionsSaveOnceSupervisionIsConfirmed()
    {
        var scene = await YouthSceneAsync();
        await using var db = NewContext();
        var (_, _, child) = await AttendanceTestData.AddFamilyAsync(db);
        await AttendanceTestData.AddReservationAsync(db, child.UserId, scene.Session.SessionId);

        var outcome = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(child) }, true);

        Assert.AreEqual(AttendanceOutcome.Saved, outcome);
        var log = (await LogsAsync(scene.Session.SessionId)).Single();
        Assert.AreEqual(child.UserId, log.ParticipantId);
        Assert.IsFalse(log.IsUnregistered);
        Assert.AreEqual("Instructor Roster", log.EntryMethod);
        Assert.AreEqual(AttendanceStatus.Present, log.Status);
        Assert.AreEqual(scene.Instructor.UserId, log.RecordedByStaffId);
    }

    [TestMethod]
    public async Task Record_AnUnknownParticipantIsInvalid()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();

        var outcome = await AttendanceService.RecordAsync(
            db, scene.Instructor.UserId, scene.Session.SessionId, new[] { new AttendanceMark(424242, AttendanceStatus.Present) }, true);

        Assert.AreEqual(AttendanceOutcome.InvalidParticipant, outcome);
    }

    [TestMethod]
    public async Task Record_ADependentCannotBeMarkedInAnAdultSession()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();
        var (_, _, child) = await AttendanceTestData.AddFamilyAsync(db);

        var outcome = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(child) }, true);

        Assert.AreEqual(AttendanceOutcome.InvalidParticipant, outcome);
    }

    [TestMethod]
    public async Task Record_AnAdultCannotBeMarkedInAYouthSession()
    {
        var scene = await YouthSceneAsync();
        await using var db = NewContext();
        var adult = await AttendanceTestData.AddMemberAsync(db);

        var outcome = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(adult) }, true);

        Assert.AreEqual(AttendanceOutcome.InvalidParticipant, outcome);
    }

    [TestMethod]
    public async Task Record_RegisteredMembersAreSavedAsRosterEntriesEvenOnHold()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();
        var active = await AttendanceTestData.AddMemberAsync(db);
        var holding = await AttendanceTestData.AddMemberAsync(db, status: MemberMembershipStatus.Holding);
        await AttendanceTestData.AddReservationAsync(db, active.UserId, scene.Session.SessionId);
        await AttendanceTestData.AddReservationAsync(db, holding.UserId, scene.Session.SessionId);

        var outcome = await AttendanceService.RecordAsync(
            db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(active), Mark(holding, AttendanceStatus.Late) }, false);

        Assert.AreEqual(AttendanceOutcome.Saved, outcome);
        var logs = await LogsAsync(scene.Session.SessionId);
        Assert.AreEqual(2, logs.Count);
        Assert.IsTrue(logs.All(l => !l.IsUnregistered && l.EntryMethod == "Instructor Roster"));
        Assert.AreEqual(AttendanceStatus.Late, logs.Single(l => l.ParticipantId == holding.UserId).Status);
    }

    [TestMethod]
    public async Task Record_AnActiveWalkInIsSavedAsUnregistered()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();
        var walkIn = await AttendanceTestData.AddMemberAsync(db);

        var outcome = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(walkIn) }, false);

        Assert.AreEqual(AttendanceOutcome.Saved, outcome);
        var log = (await LogsAsync(scene.Session.SessionId)).Single();
        Assert.IsTrue(log.IsUnregistered);
        Assert.AreEqual("Walk-in", log.EntryMethod);
    }

    [TestMethod]
    public async Task Record_AWalkInWithoutAnActiveMembershipIsInvalid()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();
        var holding = await AttendanceTestData.AddMemberAsync(db, status: MemberMembershipStatus.Holding);

        var outcome = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(holding) }, false);

        Assert.AreEqual(AttendanceOutcome.InvalidParticipant, outcome);
        Assert.AreEqual(0, (await LogsAsync(scene.Session.SessionId)).Count);
    }

    [TestMethod]
    public async Task Record_TheLastMarkForAPersonWins()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        await AttendanceTestData.AddReservationAsync(db, member.UserId, scene.Session.SessionId);

        await AttendanceService.RecordAsync(
            db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(member, AttendanceStatus.Absent), Mark(member, AttendanceStatus.Late) }, false);

        var log = (await LogsAsync(scene.Session.SessionId)).Single();
        Assert.AreEqual(AttendanceStatus.Late, log.Status);
    }

    [TestMethod]
    public async Task Record_SavingAgainUpdatesTheExistingEntryInsteadOfDuplicatingIt()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        await AttendanceTestData.AddReservationAsync(db, member.UserId, scene.Session.SessionId);
        var original = await AttendanceTestData.AddLogAsync(db, member.UserId, scene.Session.SessionId, AttendanceStatus.Present, timestamp: DateTime.UtcNow.AddHours(-2));
        var originalTimestamp = original.CheckInTimestamp;

        var outcome = await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(member, AttendanceStatus.Late) }, false);

        Assert.AreEqual(AttendanceOutcome.Saved, outcome);
        var log = (await LogsAsync(scene.Session.SessionId)).Single();
        Assert.AreEqual(original.LogId, log.LogId);
        Assert.AreEqual(AttendanceStatus.Late, log.Status);
        Assert.IsGreaterThan(originalTimestamp.AddHours(1), log.CheckInTimestamp);
        Assert.AreEqual(scene.Instructor.UserId, log.RecordedByStaffId);
    }

    [TestMethod]
    public async Task Record_ChangingAnEntryToNoShowMarksItNoShow()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        await AttendanceTestData.AddReservationAsync(db, member.UserId, scene.Session.SessionId);
        await AttendanceTestData.AddLogAsync(db, member.UserId, scene.Session.SessionId, AttendanceStatus.Present);

        await AttendanceService.RecordAsync(db, scene.Instructor.UserId, scene.Session.SessionId, new[] { Mark(member, AttendanceStatus.NoShow) }, false);

        Assert.AreEqual(AttendanceStatus.NoShow, (await LogsAsync(scene.Session.SessionId)).Single().Status);
    }

    [TestMethod]
    public async Task Record_ResavingTheSameStatusKeepsTheTimestampButUpdatesWhoRecordedIt()
    {
        var scene = await AdultSceneAsync();
        await using var db = NewContext();
        var manager = await AttendanceTestData.AddManagerAsync(db);
        var member = await AttendanceTestData.AddMemberAsync(db);
        await AttendanceTestData.AddReservationAsync(db, member.UserId, scene.Session.SessionId);
        var original = await AttendanceTestData.AddLogAsync(db, member.UserId, scene.Session.SessionId, AttendanceStatus.Present, timestamp: DateTime.UtcNow.AddHours(-2));

        await AttendanceService.RecordAsync(db, manager.UserId, scene.Session.SessionId, new[] { Mark(member) }, false);

        var log = (await LogsAsync(scene.Session.SessionId)).Single();
        Assert.AreEqual(original.CheckInTimestamp, log.CheckInTimestamp);
        Assert.AreEqual(manager.UserId, log.RecordedByStaffId);
    }

    // ---- GetHistory ----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetHistory_ReturnsTheRequestedPeopleNewestFirst()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db, "Spin");
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, room: "Cycle Room");
        var me = await AttendanceTestData.AddMemberAsync(db);
        var other = await AttendanceTestData.AddMemberAsync(db);
        var now = DateTime.UtcNow;
        var older = await AttendanceTestData.AddLogAsync(db, me.UserId, session.SessionId, AttendanceStatus.Late, timestamp: now.AddDays(-2), method: "Walk-in");
        var newer = await AttendanceTestData.AddLogAsync(db, me.UserId, session.SessionId, AttendanceStatus.Present, timestamp: now);
        await AttendanceTestData.AddLogAsync(db, other.UserId, session.SessionId);

        var history = await AttendanceService.GetHistoryAsync(db, new[] { me.UserId });

        Assert.AreEqual(2, history.Count);
        Assert.AreEqual(newer.LogId, history[0].LogId);
        Assert.AreEqual(older.LogId, history[1].LogId);
        Assert.AreEqual("Spin", history[0].ActivityName);
        Assert.AreEqual("Cycle Room", history[0].Room);
        Assert.AreEqual(AttendanceStatus.Late, history[1].Status);
        Assert.AreEqual("Walk-in", history[1].EntryMethod);
        Assert.AreEqual(session.StartTime, history[0].SessionStart);
        Assert.AreEqual(me.UserId, history[0].ParticipantId);
    }

    [TestMethod]
    public async Task GetHistory_IsEmptyWithNoParticipants()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await AttendanceService.GetHistoryAsync(db, Array.Empty<int>())).Count);
    }

    // ---- GetUtilization ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetUtilization_CountsCapacityOncePerSessionAndAttendanceFromTheLogs()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var day = new DateTime(2026, 4, 1, 9, 0, 0);
        var one = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, day, capacity: 10);
        var two = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, day.AddHours(2), capacity: 20);
        await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, day.AddHours(4), capacity: 99);
        await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, day.AddDays(10), capacity: 50);
        var members = new List<Member>();
        for (var i = 0; i < 4; i++)
        {
            members.Add(await AttendanceTestData.AddMemberAsync(db));
        }

        await AttendanceTestData.AddLogAsync(db, members[0].UserId, one.SessionId, AttendanceStatus.Present);
        await AttendanceTestData.AddLogAsync(db, members[1].UserId, one.SessionId, AttendanceStatus.Late);
        await AttendanceTestData.AddLogAsync(db, members[2].UserId, one.SessionId, AttendanceStatus.Absent);
        await AttendanceTestData.AddLogAsync(db, members[3].UserId, two.SessionId, AttendanceStatus.NoShow);

        var metrics = await AttendanceService.GetUtilizationAsync(db, day, day.AddDays(1));

        Assert.AreEqual(2, metrics.Sessions);
        Assert.AreEqual(30, metrics.Capacity);
        Assert.AreEqual(2, metrics.Attended);
        Assert.AreEqual(4, metrics.Recorded);
        Assert.AreEqual(6.7, metrics.UtilizationPercent);
        Assert.AreEqual(50, metrics.AttendanceRatePercent);
    }

    [TestMethod]
    public async Task GetUtilization_IsEmptyWhenNothingWasRecorded()
    {
        await using var db = NewContext();

        var metrics = await AttendanceService.GetUtilizationAsync(db, DateTime.Today.AddDays(-30), DateTime.Today.AddDays(30));

        Assert.AreEqual(new UtilizationMetrics(0, 0, 0, 0), metrics);
        Assert.AreEqual(0, metrics.UtilizationPercent);
    }

    // ---- GetDependentIds -----------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetDependentIds_OnlyHouseholdMembersWhoAreNotThePrimaryGuardianCount()
    {
        await using var db = NewContext();
        var solo = await AttendanceTestData.AddMemberAsync(db);
        var (guardian, _, child) = await AttendanceTestData.AddFamilyAsync(db);

        var ids = await AttendanceService.GetDependentIdsAsync(db, new[] { solo, guardian, child });

        CollectionAssert.AreEquivalent(new[] { child.UserId }, ids.ToArray());
    }

    [TestMethod]
    public async Task GetDependentIds_IsEmptyForNoMembers()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await AttendanceService.GetDependentIdsAsync(db, Array.Empty<Member>())).Count);
    }
}
