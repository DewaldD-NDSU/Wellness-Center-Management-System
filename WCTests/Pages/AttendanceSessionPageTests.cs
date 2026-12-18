using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using WCTests.Attendance;
using WCTests.Infrastructure;
using AttendanceSessionPage = Wellness_Center_Management_System.Components.Pages.AttendanceSession;

namespace WCTests.Pages;

[TestClass]
public sealed class AttendanceSessionPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<AttendanceSessionPage> Open(User user, int sessionId)
    {
        SignIn(user);
        var cut = Ctx.Render<AttendanceSessionPage>(p => p.Add(x => x.SessionId, sessionId));
        cut.WaitForState(() => !cut.Markup.Contains("Loading roster"), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<AttendanceSessionPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<AttendanceSessionPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void Mark(IRenderedComponent<AttendanceSessionPage> cut, int rowIndex, string status) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("tbody select")[rowIndex].Change(status)).GetAwaiter().GetResult(), Patience);

    private static void Search(IRenderedComponent<AttendanceSessionPage> cut, string term)
    {
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find("input[placeholder='Search by name or email']").Input(term)).GetAwaiter().GetResult(), Patience);
        Press(cut, "Search");
    }

    private async Task<(Staff Instructor, ProgramSession Session, Member Member)> AdultSessionAsync(
        DateTime? start = null, TimeSpan? length = null, string memberName = "Roster Rita")
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db, "Ivy Instructor");
        var service = await AttendanceTestData.AddServiceAsync(db, "Morning Yoga");
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, start, length);
        var member = await AttendanceTestData.AddMemberAsync(db, memberName);
        await AttendanceTestData.AddReservationAsync(db, member.UserId, session.SessionId);
        return (instructor, session, member);
    }

    private async Task WaitForStatusAsync(int sessionId, AttendanceStatus expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        AttendanceStatus? actual = null;
        while (DateTime.UtcNow < deadline)
        {
            actual = (await LogsAsync(sessionId)).SingleOrDefault()?.Status;
            if (actual == expected) return;
            await Task.Delay(100);
        }
        Assert.AreEqual(expected, actual);
    }

    private async Task<List<AttendanceLog>> LogsAsync(int sessionId)
    {
        await using var db = NewContext();
        return await db.AttendanceLogs.AsNoTracking().Where(l => l.SessionId == sessionId).ToListAsync();
    }

    [TestMethod]
    public async Task UnknownSession_SaysItWasNotFound()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);

        var cut = Open(instructor, 987654);

        StringAssert.Contains(cut.Markup, "Session not found");
    }

    [TestMethod]
    public async Task AnotherInstructor_IsDeniedAccess()
    {
        var (_, session, _) = await AdultSessionAsync();
        await using var db = NewContext();
        var other = await AttendanceTestData.AddInstructorAsync(db, "Other Instructor");

        var cut = Open(other, session.SessionId);

        StringAssert.Contains(cut.Markup, "Access denied");
        Assert.AreEqual(0, cut.FindAll("table").Count);
    }

    [TestMethod]
    public async Task Manager_CanOpenAnyonesSession()
    {
        var (_, session, _) = await AdultSessionAsync();
        await using var db = NewContext();
        var manager = await AttendanceTestData.AddManagerAsync(db);

        var cut = Open(manager, session.SessionId);

        StringAssert.Contains(cut.Markup, "Morning Yoga");
        StringAssert.Contains(cut.Markup, "Organizer: Ivy Instructor");
    }

    [TestMethod]
    public async Task AdultSession_ShowsTheRosterAndCounts()
    {
        var (instructor, session, _) = await AdultSessionAsync();

        var cut = Open(instructor, session.SessionId);

        StringAssert.Contains(cut.Markup, "Roster Rita");
        StringAssert.Contains(cut.Markup, "Registered");
        StringAssert.Contains(cut.Markup, "0%");
        StringAssert.Contains(cut.Markup, "Studio A");
        Assert.IsFalse(cut.Markup.Contains("Youth program"));
        Assert.IsFalse(cut.Markup.Contains("Supervision:"));
        Assert.IsFalse(cut.Markup.Contains("Guardian"));
        Assert.AreEqual(1, cut.FindAll("tbody select").Count);
        Assert.AreEqual(1, cut.FindAll("span.badge.bg-success").Count);
    }

    [TestMethod]
    public async Task EmptyRoster_SaysNobodyIsRegistered()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);

        var cut = Open(instructor, session.SessionId);

        StringAssert.Contains(cut.Markup, "Nobody is registered for this session yet.");
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Save attendance"));
    }

    [TestMethod]
    public async Task Save_RecordsTheMarkedStatus_AndUpdatesTheCounts()
    {
        var (instructor, session, member) = await AdultSessionAsync();
        var cut = Open(instructor, session.SessionId);

        Mark(cut, 0, "Present");
        Press(cut, "Save attendance");

        WaitFor(cut, "Attendance saved.");
        StringAssert.Contains(cut.Markup, "alert-success");
        var logs = await LogsAsync(session.SessionId);
        Assert.AreEqual(1, logs.Count);
        Assert.AreEqual(member.UserId, logs[0].ParticipantId);
        Assert.AreEqual(AttendanceStatus.Present, logs[0].Status);
        StringAssert.Contains(cut.Find("div.dashboard-cards").TextContent, "5%");
    }

    [TestMethod]
    public async Task Save_AgainWithAChangedStatus_UpdatesTheSameRecord()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        var cut = Open(instructor, session.SessionId);
        Mark(cut, 0, "Late");
        Press(cut, "Save attendance");
        WaitFor(cut, "Attendance saved.");

        Mark(cut, 0, "Absent");
        Press(cut, "Save attendance");

        await WaitForStatusAsync(session.SessionId, AttendanceStatus.Absent);
        Assert.AreEqual(1, (await LogsAsync(session.SessionId)).Count);
    }

    [TestMethod]
    public async Task Save_WithNoNoShow_Choice_RecordsNoShow()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        var cut = Open(instructor, session.SessionId);
        Mark(cut, 0, "Present");
        Press(cut, "Save attendance");
        WaitFor(cut, "Attendance saved.");

        Mark(cut, 0, "NoShow");
        Press(cut, "Save attendance");

        await WaitForStatusAsync(session.SessionId, AttendanceStatus.NoShow);
    }

    [TestMethod]
    public async Task Save_WithNothingMarked_AsksForAtLeastOneMark()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        var cut = Open(instructor, session.SessionId);

        Press(cut, "Save attendance");

        WaitFor(cut, "Nothing to save yet.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task MarkEveryoneNotYetRecordedAsPresent_FillsBlanksOnly()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        await using (var db = NewContext())
        {
            var second = await AttendanceTestData.AddMemberAsync(db, "Second Sam");
            await AttendanceTestData.AddReservationAsync(db, second.UserId, session.SessionId);
        }

        var cut = Open(instructor, session.SessionId);
        Mark(cut, 0, "Absent");
        Press(cut, "Mark everyone not yet recorded as present");
        Press(cut, "Save attendance");

        WaitFor(cut, "Attendance saved.");
        var logs = await LogsAsync(session.SessionId);
        Assert.AreEqual(2, logs.Count);
        Assert.AreEqual(1, logs.Count(l => l.Status == AttendanceStatus.Absent));
        Assert.AreEqual(1, logs.Count(l => l.Status == AttendanceStatus.Present));
    }

    [TestMethod]
    public async Task Choosing_NotRecorded_ClearsTheMark()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        var cut = Open(instructor, session.SessionId);
        Mark(cut, 0, "Present");
        Mark(cut, 0, "");

        Press(cut, "Save attendance");

        WaitFor(cut, "Nothing to save yet.");
    }

    [TestMethod]
    public async Task SessionNotYetOpen_ExplainsWhenRecordingStarts_AndOffersNoActions()
    {
        var (instructor, session, _) = await AdultSessionAsync(start: DateTime.Now.AddDays(2), length: TimeSpan.FromHours(1));

        var cut = Open(instructor, session.SessionId);

        StringAssert.Contains(cut.Markup, "Attendance opens at");
        Assert.IsTrue(cut.Find("tbody select").HasAttribute("disabled"));
        Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Save attendance"));
        Assert.IsFalse(cut.Markup.Contains("Add an unregistered participant"));
    }

    [TestMethod]
    public async Task SessionLongFinished_SaysTheWindowHasClosed()
    {
        var (instructor, session, _) = await AdultSessionAsync(start: DateTime.Now.AddDays(-20), length: TimeSpan.FromHours(1));

        var cut = Open(instructor, session.SessionId);

        StringAssert.Contains(cut.Markup, "The recording window for this session has closed.");
        Assert.IsTrue(cut.Find("tbody select").HasAttribute("disabled"));
    }

    [TestMethod]
    public async Task Search_WithNoMatches_SaysSo()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        var cut = Open(instructor, session.SessionId);

        Search(cut, "zzzz-nobody");

        WaitFor(cut, "No matching active members found");
    }

    [TestMethod]
    public async Task Search_FindsAWalkIn_WhoCanBeAddedAndSaved_AsUnregistered()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        Member walkIn;
        await using (var db = NewContext())
        {
            walkIn = await AttendanceTestData.AddMemberAsync(db, "Wanda Walkin");
        }

        var cut = Open(instructor, session.SessionId);
        Search(cut, "Wanda");
        WaitFor(cut, "Add to list");
        Press(cut, "Add to list");

        cut.WaitForAssertion(() => Assert.AreEqual(0, cut.FindAll("button").Count(b => b.TextContent.Trim() == "Add to list")), Patience);
        StringAssert.Contains(cut.Markup, "Wanda Walkin");
        StringAssert.Contains(cut.Markup, "Unregistered participants:");
        StringAssert.Contains(cut.Markup, "Unregistered</span>");
        Press(cut, "Save attendance");

        WaitFor(cut, "Attendance saved.");
        Assert.IsTrue((await LogsAsync(session.SessionId)).Any(l => l.ParticipantId == walkIn.UserId && l.Status == AttendanceStatus.Present));
    }

    [TestMethod]
    public async Task Search_PressingEnter_Searches()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddMemberAsync(db, "Enter Ernie");
        }

        var cut = Open(instructor, session.SessionId);
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find("input[placeholder='Search by name or email']").Input("Ernie")).GetAwaiter().GetResult(), Patience);
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find("input[placeholder='Search by name or email']").KeyDown(new KeyboardEventArgs { Key = "Enter" }))
            .GetAwaiter().GetResult(), Patience);

        WaitFor(cut, "Enter Ernie");
    }

    [TestMethod]
    public async Task Search_OtherKeys_DoNotSearch()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        var cut = Open(instructor, session.SessionId);

        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find("input[placeholder='Search by name or email']").KeyDown(new KeyboardEventArgs { Key = "a" }))
            .GetAwaiter().GetResult(), Patience);

        Assert.IsFalse(cut.Markup.Contains("No matching active members"));
    }

    [TestMethod]
    public async Task Save_AfterAWalkInBecameUnavailable_IsRefused()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        Member walkIn;
        await using (var db = NewContext())
        {
            walkIn = await AttendanceTestData.AddMemberAsync(db, "Vanishing Vic");
        }

        var cut = Open(instructor, session.SessionId);
        Search(cut, "Vanishing");
        Press(cut, "Add to list");
        await using (var db = NewContext())
        {
            db.Members.Remove(await db.Members.SingleAsync(m => m.UserId == walkIn.UserId));
            await db.SaveChangesAsync();
        }

        Press(cut, "Save attendance");

        WaitFor(cut, "One of the participants can't be added to this session");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task Save_AfterTheSessionWasRemoved_SaysItCouldNotBeFound()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddMemberAsync(db, "Late Larry");
        }

        var cut = Open(instructor, session.SessionId);
        Search(cut, "Larry");
        Press(cut, "Add to list");
        await using (var db = NewContext())
        {
            db.Reservations.RemoveRange(db.Reservations.Where(r => r.ProgramSessionId == session.SessionId));
            db.ProgramSessions.Remove(await db.ProgramSessions.SingleAsync(s => s.SessionId == session.SessionId));
            await db.SaveChangesAsync();
        }

        Press(cut, "Save attendance");

        WaitFor(cut, "That session could not be found.");
    }

    [TestMethod]
    public async Task Save_AfterTheInstructorWasReplaced_IsNotAllowed()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        var cut = Open(instructor, session.SessionId);
        Mark(cut, 0, "Present");
        await using (var db = NewContext())
        {
            var replacement = await AttendanceTestData.AddInstructorAsync(db, "Replacement");
            var row = await db.ProgramSessions.SingleAsync(s => s.SessionId == session.SessionId);
            row.InstructorId = replacement.UserId;
            await db.SaveChangesAsync();
        }

        Press(cut, "Save attendance");

        WaitFor(cut, "Only the organizer of this session can record its attendance.");
    }

    [TestMethod]
    public async Task Save_AfterTheWindowClosed_IsRefused()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        var cut = Open(instructor, session.SessionId);
        Mark(cut, 0, "Present");
        await using (var db = NewContext())
        {
            var row = await db.ProgramSessions.SingleAsync(s => s.SessionId == session.SessionId);
            row.StartTime = DateTime.Now.AddDays(-30);
            row.EndTime = DateTime.Now.AddDays(-30).AddHours(1);
            await db.SaveChangesAsync();
        }

        Press(cut, "Save attendance");

        WaitFor(cut, "Attendance can't be recorded for this session right now.");
    }

    [TestMethod]
    public async Task RosterEntry_WithoutSignedWaiver_ShowsTheWaiverIssue()
    {
        var (instructor, session, _) = await AdultSessionAsync();
        await using (var db = NewContext())
        {
            await AttendanceTestData.AddRequiredWaiverAsync(db, "Facility Waiver", PolicyAudience.Everyone);
        }

        var cut = Open(instructor, session.SessionId);

        StringAssert.Contains(cut.Markup, "Waiver or consent needed:");
    }

    [TestMethod]
    public async Task YouthSession_ShowsGuardiansAndSupervision_AndNeedsConfirmationToSave()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddStaffAsync(db, "Youth Instructor", name: "Yara Youth");
        var service = await AttendanceTestData.AddServiceAsync(db, "Junior Swim", 6, 12);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        var (guardian, _, child) = await AttendanceTestData.AddFamilyAsync(db, "Gina Guardian", "Kid Kai", guardianPhone: "7015550142");
        await AttendanceTestData.AddReservationAsync(db, child.UserId, session.SessionId);

        var cut = Open(instructor, session.SessionId);

        StringAssert.Contains(cut.Markup, "Youth program");
        StringAssert.Contains(cut.Markup, "Guardian");
        StringAssert.Contains(cut.Markup, "Gina Guardian");
        StringAssert.Contains(cut.Markup, "7015550142");
        StringAssert.Contains(cut.Markup, "Supervision:");
        StringAssert.Contains(cut.Markup, "member is");
        StringAssert.Contains(cut.Markup, "alert-info");
        StringAssert.Contains(cut.Markup, "Find a child who showed up");

        Mark(cut, 0, "Present");
        Press(cut, "Save attendance");
        WaitFor(cut, "Confirm that the required supervision is in place");

        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find("#supervision").Change(true)).GetAwaiter().GetResult(), Patience);
        Press(cut, "Save attendance");
        WaitFor(cut, "Attendance saved.");
        Assert.AreEqual(guardian.UserId > 0, true);
    }

    [TestMethod]
    public async Task YouthSession_WithManyChildren_NeedsMoreThanOneSupervisor()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddStaffAsync(db, "Youth Instructor", name: "Yara Youth");
        var service = await AttendanceTestData.AddServiceAsync(db, "Pool Pups", 6, 12);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, room: "Pool 1", capacity: 20);
        for (var i = 0; i < 9; i++)
        {
            var (_, _, child) = await AttendanceTestData.AddFamilyAsync(db, $"Parent {i}", $"Child {i}");
            await AttendanceTestData.AddReservationAsync(db, child.UserId, session.SessionId);
        }

        var cut = Open(instructor, session.SessionId);

        StringAssert.Contains(cut.Markup, "members are");
        StringAssert.Contains(cut.Markup, "alert-warning");
    }

    [TestMethod]
    public async Task YouthSession_Search_OffersOnlyDependents_AndAddingRecalculatesSupervision()
    {
        await using var db = NewContext();
        var instructor = await AttendanceTestData.AddStaffAsync(db, "Youth Instructor", name: "Yara Youth");
        var service = await AttendanceTestData.AddServiceAsync(db, "Junior Swim", 6, 12);
        var session = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId);
        await AttendanceTestData.AddFamilyAsync(db, "Pat Parent", "Walkin Wendy");
        await AttendanceTestData.AddMemberAsync(db, "Walkin Adult");

        var cut = Open(instructor, session.SessionId);
        Search(cut, "Walkin");
        WaitFor(cut, "Walkin Wendy");
        Assert.IsFalse(cut.Markup.Contains("Walkin Adult"));
        Press(cut, "Add to list");

        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, "With 1 youth on the roster"), Patience);
    }
}
