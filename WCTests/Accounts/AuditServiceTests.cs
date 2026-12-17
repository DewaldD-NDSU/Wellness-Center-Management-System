using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Accounts;

[TestClass]
public sealed class AuditServiceTests : DbTestBase
{
    private async Task<List<AuditLog>> AllRowsAsync()
    {
        await using var db = NewContext();
        return await db.AuditLogs.AsNoTracking().OrderBy(a => a.AuditId).ToListAsync();
    }

    // ---- IsSecret / Trim / ComputeHash ---------------------------------------------------------------------

    [TestMethod]
    [DataRow("Password", true)]
    [DataRow("PasswordHash", true)]
    [DataRow("AccessCardId", true)]
    [DataRow("CardNumber", true)]
    [DataRow("CVV", true)]
    [DataRow("SecurityCode", true)]
    [DataRow("PaymentToken", true)]
    [DataRow("DigitalSignatureToken", true)]
    [DataRow("signature", true)]
    [DataRow("Pin", true)]
    [DataRow("Name", false)]
    [DataRow("Email", false)]
    [DataRow("Amount", false)]
    [DataRow("", false)]
    public void IsSecret_RecognisesSensitivePropertyNamesIgnoringCase(string name, bool expected)
    {
        Assert.AreEqual(expected, AuditService.IsSecret(name));
    }

    [TestMethod]
    public void Trim_NullOrEmpty_IsEmptyText()
    {
        Assert.AreEqual(string.Empty, AuditService.Trim(null, 10));
        Assert.AreEqual(string.Empty, AuditService.Trim(string.Empty, 10));
    }

    [TestMethod]
    public void Trim_TextWithinTheLimit_IsUnchanged()
    {
        Assert.AreEqual("short", AuditService.Trim("short", 10));
        Assert.AreEqual("exactly10!", AuditService.Trim("exactly10!", 10));
    }

    [TestMethod]
    public void Trim_LongText_IsCutToTheLimitEndingWithAnEllipsis()
    {
        var cut = AuditService.Trim(new string('x', 20), 10);

        Assert.AreEqual(10, cut.Length);
        Assert.AreEqual(new string('x', 9) + "…", cut);
        Assert.AreEqual("…", AuditService.Trim("ab", 1));
    }

    [TestMethod]
    public void ComputeHash_IsA64CharacterUppercaseHexValueThatIsStable()
    {
        var row = new AuditLog { Timestamp = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), Action = "A", Summary = "S" };

        var hash = AuditService.ComputeHash(row);

        StringAssert.Matches(hash, new Regex("^[0-9A-F]{64}$"));
        Assert.AreEqual(hash, AuditService.ComputeHash(row));
    }

    [TestMethod]
    public void ComputeHash_ChangesWhenAnyHashedFieldChanges()
    {
        AuditLog Make() => new()
        {
            Timestamp = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), Category = AuditCategory.Security, Severity = AuditSeverity.Info,
            Action = "A", Succeeded = true, ActorId = 1, ActorName = "N", ActorRole = "R", TargetType = "T", TargetId = "1", Summary = "S",
            Details = "D", IpAddress = "1.1.1.1", PreviousHash = "P"
        };
        var baseline = AuditService.ComputeHash(Make());

        var changes = new List<Action<AuditLog>>
        {
            r => r.PreviousHash = "Q", r => r.Timestamp = r.Timestamp.AddTicks(1), r => r.Category = AuditCategory.Account,
            r => r.Severity = AuditSeverity.Critical, r => r.Action = "B", r => r.Succeeded = false, r => r.ActorId = 2,
            r => r.ActorName = "M", r => r.ActorRole = null, r => r.TargetType = "U", r => r.TargetId = "2", r => r.Summary = "Z",
            r => r.Details = null, r => r.IpAddress = "2.2.2.2"
        };
        foreach (var change in changes)
        {
            var row = Make();
            change(row);
            Assert.AreNotEqual(baseline, AuditService.ComputeHash(row));
        }
    }

    // ---- WriteAsync / LogAsync -----------------------------------------------------------------------------

    [TestMethod]
    public async Task Write_WithNoStoreConfigured_DoesNothing()
    {
        AuditStore.Factory = null;

        await AuditService.LogAsync(AuditCategory.Security, "Ignored", "Nobody listens");

        AuditStore.Factory = Factory;
        Assert.AreEqual(0, (await AllRowsAsync()).Count);
    }

    [TestMethod]
    public async Task Log_StoresEveryField()
    {
        await AuditService.LogAsync(AuditCategory.Financial, "Refunded", "Refund of $5", AuditSeverity.Warning, "BillingRecord", "17", "Because", succeeded: false);

        var row = (await AllRowsAsync()).Single();
        Assert.AreEqual(AuditCategory.Financial, row.Category);
        Assert.AreEqual("Refunded", row.Action);
        Assert.AreEqual("Refund of $5", row.Summary);
        Assert.AreEqual(AuditSeverity.Warning, row.Severity);
        Assert.AreEqual("BillingRecord", row.TargetType);
        Assert.AreEqual("17", row.TargetId);
        Assert.AreEqual("Because", row.Details);
        Assert.IsFalse(row.Succeeded);
        Assert.IsTrue(DateTime.UtcNow - row.Timestamp < TimeSpan.FromMinutes(1));
        Assert.AreEqual(64, row.Hash.Length);
        Assert.IsNull(row.PreviousHash);
    }

    [TestMethod]
    public async Task Log_Defaults_AreInfoSucceededWithNoTarget()
    {
        await AuditService.LogAsync(AuditCategory.System, "Ping", "Hello");

        var row = (await AllRowsAsync()).Single();
        Assert.AreEqual(AuditSeverity.Info, row.Severity);
        Assert.IsTrue(row.Succeeded);
        Assert.IsNull(row.TargetType);
        Assert.IsNull(row.TargetId);
        Assert.IsNull(row.Details);
    }

    [TestMethod]
    public async Task Write_WithNoActorSet_IsRecordedAsSystem()
    {
        await AuditService.LogAsync(AuditCategory.System, "Ping", "Hello");

        var row = (await AllRowsAsync()).Single();
        Assert.AreEqual("System", row.ActorName);
        Assert.IsNull(row.ActorId);
        Assert.IsNull(row.ActorRole);
        Assert.IsNull(row.IpAddress);
    }

    [TestMethod]
    public async Task Write_UsesTheCurrentActor()
    {
        AuditActor.Set(new AuditActorInfo(7, "Bob Manager", "Manager", "10.1.2.3"));

        await AuditService.LogAsync(AuditCategory.System, "Ping", "Hello");

        var row = (await AllRowsAsync()).Single();
        Assert.AreEqual(7, row.ActorId);
        Assert.AreEqual("Bob Manager", row.ActorName);
        Assert.AreEqual("Manager", row.ActorRole);
        Assert.AreEqual("10.1.2.3", row.IpAddress);
    }

    [TestMethod]
    public async Task Write_AnActorOnTheEntry_WinsOverTheCurrentActor()
    {
        AuditActor.Set(new AuditActorInfo(7, "Current", null, null));

        await AuditService.WriteAsync(new AuditEntry(AuditCategory.System, "Ping", "Hello", Actor: new AuditActorInfo(8, "Explicit", "Administrator", null)));

        var row = (await AllRowsAsync()).Single();
        Assert.AreEqual(8, row.ActorId);
        Assert.AreEqual("Explicit", row.ActorName);
        Assert.AreEqual("Administrator", row.ActorRole);
    }

    [TestMethod]
    public async Task Write_CutsEachFieldToItsColumnLimit()
    {
        var actor = new AuditActorInfo(1, new string('n', 150), new string('r', 80), new string('i', 60));
        await AuditService.WriteAsync(new AuditEntry(
            AuditCategory.System, new string('a', 90), new string('s', 700), TargetType: new string('t', 90), TargetId: new string('d', 150),
            Details: new string('x', 5000), Actor: actor));

        var row = (await AllRowsAsync()).Single();
        Assert.AreEqual(60, row.Action.Length);
        Assert.AreEqual(500, row.Summary.Length);
        Assert.AreEqual(100, row.ActorName.Length);
        Assert.AreEqual(50, row.ActorRole!.Length);
        Assert.AreEqual(60, row.TargetType!.Length);
        Assert.AreEqual(100, row.TargetId!.Length);
        Assert.AreEqual(45, row.IpAddress!.Length);
        Assert.AreEqual(5000, row.Details!.Length);
        Assert.IsTrue(row.Summary.EndsWith('…'));
    }

    [TestMethod]
    public async Task Write_EachRowPointsAtTheHashOfThePreviousOne()
    {
        await AuditService.LogAsync(AuditCategory.System, "One", "1");
        await AuditService.LogAsync(AuditCategory.System, "Two", "2");
        await AuditService.LogAsync(AuditCategory.System, "Three", "3");

        var rows = await AllRowsAsync();
        Assert.IsNull(rows[0].PreviousHash);
        Assert.AreEqual(rows[0].Hash, rows[1].PreviousHash);
        Assert.AreEqual(rows[1].Hash, rows[2].PreviousHash);
        Assert.AreEqual(3, rows.Select(r => r.Hash).Distinct().Count());
    }

    [TestMethod]
    public async Task Write_ManyAtOnce_StillFormAnUnbrokenChain()
    {
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => AuditService.LogAsync(AuditCategory.System, "Parallel", $"Event {i}")));

        var rows = await AllRowsAsync();
        Assert.AreEqual(12, rows.Count);
        for (var i = 1; i < rows.Count; i++)
        {
            Assert.AreEqual(rows[i - 1].Hash, rows[i].PreviousHash);
        }
    }

    [TestMethod]
    public async Task Write_WhenTheStoreFails_TheCallerIsNotBroken()
    {
        var failing = new AccountsThrowingFactory();
        AuditStore.Factory = failing;

        await AuditService.LogAsync(AuditCategory.System, "Lost", "Never stored");

        Assert.AreEqual(1, failing.Requests);
        AuditStore.Factory = Factory;
        await AuditService.LogAsync(AuditCategory.System, "Later", "Works again");
        Assert.AreEqual(1, (await AllRowsAsync()).Count);
    }

    // ---- VerifyAsync ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Verify_EmptyLog_IsIntact()
    {
        await using var db = NewContext();

        var result = await AuditService.VerifyAsync(db);

        Assert.IsTrue(result.Intact);
        Assert.AreEqual(0, result.Checked);
        Assert.IsNull(result.FirstBadId);
        Assert.AreEqual("The log is empty.", result.Message);
    }

    [TestMethod]
    public async Task Verify_UntouchedChain_IsIntact()
    {
        await using var db = NewContext();
        for (var i = 0; i < 3; i++)
        {
            await AccountsTestData.AddAuditAsync(db, summary: $"Event {i}");
        }

        var result = await AuditService.VerifyAsync(db);

        Assert.IsTrue(result.Intact);
        Assert.AreEqual(3, result.Checked);
        Assert.IsNull(result.FirstBadId);
        Assert.AreEqual("All 3 records are intact.", result.Message);
    }

    [TestMethod]
    public async Task Verify_ChainWrittenByTheAuditWriter_IsIntact()
    {
        await AuditService.LogAsync(AuditCategory.Security, AuditActions.LoginSucceeded, "Signed in", targetType: "User", targetId: "a@x.test");
        await AuditService.LogAsync(AuditCategory.Account, AuditActions.StatusChanged, "Changed", AuditSeverity.Warning, "Member", "4", "Reason: x.");
        await AuditService.LogAsync(AuditCategory.Security, AuditActions.LoginFailed, "Bad password", succeeded: false);
        await using var db = NewContext();

        var result = await AuditService.VerifyAsync(db);

        Assert.IsTrue(result.Intact, result.Message);
        Assert.AreEqual(3, result.Checked);
    }

    [TestMethod]
    public async Task Verify_RowEditedAfterItWasWritten_IsReported()
    {
        await using var db = NewContext();
        await AccountsTestData.AddAuditAsync(db, summary: "First");
        var second = await AccountsTestData.AddAuditAsync(db, summary: "Second");
        await AccountsTestData.AddAuditAsync(db, summary: "Third");
        await db.Database.ExecuteSqlRawAsync("UPDATE AuditLogs SET Summary = 'Edited' WHERE AuditId = {0}", second.AuditId);

        var result = await AuditService.VerifyAsync(db);

        Assert.IsFalse(result.Intact);
        Assert.AreEqual(2, result.Checked);
        Assert.AreEqual(second.AuditId, result.FirstBadId);
        StringAssert.Contains(result.Message, "doesn't match its signature");
    }

    [TestMethod]
    public async Task Verify_FirstRowEdited_IsReported()
    {
        await using var db = NewContext();
        var first = await AccountsTestData.AddAuditAsync(db, summary: "First");
        await AccountsTestData.AddAuditAsync(db, summary: "Second");
        await db.Database.ExecuteSqlRawAsync("UPDATE AuditLogs SET ActorName = 'Mallory' WHERE AuditId = {0}", first.AuditId);

        var result = await AuditService.VerifyAsync(db);

        Assert.IsFalse(result.Intact);
        Assert.AreEqual(1, result.Checked);
        Assert.AreEqual(first.AuditId, result.FirstBadId);
    }

    [TestMethod]
    public async Task Verify_RowRemovedFromTheMiddle_IsReported()
    {
        await using var db = NewContext();
        await AccountsTestData.AddAuditAsync(db, summary: "First");
        var second = await AccountsTestData.AddAuditAsync(db, summary: "Second");
        var third = await AccountsTestData.AddAuditAsync(db, summary: "Third");
        await db.Database.ExecuteSqlRawAsync("DELETE FROM AuditLogs WHERE AuditId = {0}", second.AuditId);

        var result = await AuditService.VerifyAsync(db);

        Assert.IsFalse(result.Intact);
        Assert.AreEqual(2, result.Checked);
        Assert.AreEqual(third.AuditId, result.FirstBadId);
        StringAssert.Contains(result.Message, "doesn't follow the record before it");
    }

    // ---- Append-only guard ---------------------------------------------------------------------------------

    [TestMethod]
    public async Task AuditRows_CannotBeChangedThroughTheContext()
    {
        await using var db = NewContext();
        var row = await AccountsTestData.AddAuditAsync(db);

        row.Summary = "Tampered";

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        Assert.ThrowsExactly<InvalidOperationException>(() => { db.SaveChanges(); });
    }

    [TestMethod]
    public async Task AuditRows_CannotBeDeletedThroughTheContext()
    {
        await using var db = NewContext();
        var row = await AccountsTestData.AddAuditAsync(db);

        db.AuditLogs.Remove(row);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        await using var check = NewContext();
        Assert.AreEqual(1, await check.AuditLogs.CountAsync());
    }

    [TestMethod]
    public async Task AuditRows_CanStillBeAdded()
    {
        await using var db = NewContext();

        await AccountsTestData.AddAuditAsync(db);
        await AccountsTestData.AddAuditAsync(db);

        Assert.AreEqual(2, await db.AuditLogs.CountAsync());
    }

    // ---- RecentFailedLoginsAsync ---------------------------------------------------------------------------

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    [TestMethod]
    public async Task RecentFailedLogins_NoHistory_IsZeroWithNoTime()
    {
        await using var db = NewContext();

        var (failures, last) = await AuditService.RecentFailedLoginsAsync(db, "nobody@x.test", Window);

        Assert.AreEqual(0, failures);
        Assert.IsNull(last);
    }

    [TestMethod]
    public async Task RecentFailedLogins_CountsFailuresInsideTheWindowForThatEmailOnly()
    {
        await using var db = NewContext();
        var now = DateTime.UtcNow;
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, targetId: "pat@x.test", timestamp: now.AddMinutes(-10));
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, targetId: "pat@x.test", timestamp: now.AddMinutes(-3));
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, targetId: "pat@x.test", timestamp: now.AddMinutes(-30));
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, targetId: "other@x.test", timestamp: now.AddMinutes(-2));
        await AccountsTestData.AddAuditAsync(db, AuditActions.AccessDenied, targetId: "pat@x.test", timestamp: now.AddMinutes(-2));

        var (failures, last) = await AuditService.RecentFailedLoginsAsync(db, "pat@x.test", Window);

        Assert.AreEqual(2, failures);
        Assert.IsNotNull(last);
        Assert.IsTrue(Math.Abs((last.Value - now.AddMinutes(-3)).TotalSeconds) < 1);
    }

    [TestMethod]
    public async Task RecentFailedLogins_EmailIsTrimmedAndLowercased()
    {
        await using var db = NewContext();
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, targetId: "pat@x.test", timestamp: DateTime.UtcNow.AddMinutes(-1));

        var (failures, _) = await AuditService.RecentFailedLoginsAsync(db, "  PAT@X.Test ", Window);

        Assert.AreEqual(1, failures);
    }

    [TestMethod]
    public async Task RecentFailedLogins_ASuccessfulSignInResetsTheCount()
    {
        await using var db = NewContext();
        var now = DateTime.UtcNow;
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, targetId: "pat@x.test", timestamp: now.AddMinutes(-9));
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, targetId: "pat@x.test", timestamp: now.AddMinutes(-8));
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginSucceeded, targetId: "pat@x.test", timestamp: now.AddMinutes(-6));
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, targetId: "pat@x.test", timestamp: now.AddMinutes(-4));

        var (failures, last) = await AuditService.RecentFailedLoginsAsync(db, "pat@x.test", Window);

        Assert.AreEqual(1, failures);
        Assert.IsNotNull(last);
    }

    [TestMethod]
    public async Task RecentFailedLogins_ASuccessAfterTheLastFailure_LeavesNoFailures()
    {
        await using var db = NewContext();
        var now = DateTime.UtcNow;
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, targetId: "pat@x.test", timestamp: now.AddMinutes(-5));
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginSucceeded, targetId: "pat@x.test", timestamp: now.AddMinutes(-1));

        var (failures, last) = await AuditService.RecentFailedLoginsAsync(db, "pat@x.test", Window);

        Assert.AreEqual(0, failures);
        Assert.IsNull(last);
    }

    [TestMethod]
    public async Task RecentFailedLogins_ASuccessOutsideTheWindow_DoesNotResetTheCount()
    {
        await using var db = NewContext();
        var now = DateTime.UtcNow;
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginSucceeded, targetId: "pat@x.test", timestamp: now.AddMinutes(-40));
        await AccountsTestData.AddAuditAsync(db, AuditActions.LoginFailed, targetId: "pat@x.test", timestamp: now.AddMinutes(-5));

        var (failures, _) = await AuditService.RecentFailedLoginsAsync(db, "pat@x.test", Window);

        Assert.AreEqual(1, failures);
    }

    // ---- AuditActor ----------------------------------------------------------------------------------------

    [TestMethod]
    public void Actor_WithNothingSet_IsTheSystem()
    {
        AuditActor.Set(null);

        Assert.AreSame(AuditActorInfo.System, AuditActor.Current);
        Assert.AreEqual("System", AuditActorInfo.System.Name);
        Assert.IsNull(AuditActorInfo.System.Id);
    }

    [TestMethod]
    public void Actor_Set_ReplacesTheCurrentActor()
    {
        var actor = new AuditActorInfo(3, "Ann", "Manager", null);

        AuditActor.Set(actor);

        Assert.AreSame(actor, AuditActor.Current);
    }

    [TestMethod]
    public void Actor_From_NoUser_IsAnonymousWithTheAddress()
    {
        var actor = AuditActor.From((ClaimsPrincipal?)null, "9.9.9.9");

        Assert.AreEqual(new AuditActorInfo(null, "Anonymous", null, "9.9.9.9"), actor);
    }

    [TestMethod]
    public void Actor_From_UnauthenticatedIdentity_IsAnonymous()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity());

        var actor = AuditActor.From(user);

        Assert.AreEqual("Anonymous", actor.Name);
        Assert.IsNull(actor.Id);
        Assert.IsNull(actor.Ip);
    }

    private static ClaimsPrincipal SignedIn(params Claim[] claims) => new(new ClaimsIdentity(claims, "Test"));

    [TestMethod]
    public void Actor_From_SignedInStaff_UsesTheStaffRoleClaim()
    {
        var user = SignedIn(
            new Claim(ClaimTypes.NameIdentifier, "12"), new Claim(ClaimTypes.Name, "Sam Staff"),
            new Claim(ClaimTypes.Role, "Staff"), new Claim("StaffRole", "Front Desk Associate"));

        var actor = AuditActor.From(user, "1.2.3.4");

        Assert.AreEqual(new AuditActorInfo(12, "Sam Staff", "Front Desk Associate", "1.2.3.4"), actor);
    }

    [TestMethod]
    public void Actor_From_AdminRole_IsRecordedAsAdministrator()
    {
        var user = SignedIn(
            new Claim(ClaimTypes.NameIdentifier, "1"), new Claim(ClaimTypes.Name, "Root"),
            new Claim(ClaimTypes.Role, "Staff"), new Claim(ClaimTypes.Role, "Admin"), new Claim("StaffRole", "Administrator"));

        Assert.AreEqual(RoleCatalog.Administrator, AuditActor.From(user).Role);
    }

    [TestMethod]
    public void Actor_From_WithoutStaffRole_FallsBackToTheRoleClaim()
    {
        var user = SignedIn(new Claim(ClaimTypes.NameIdentifier, "2"), new Claim(ClaimTypes.Name, "Mia"), new Claim(ClaimTypes.Role, "Member"));

        Assert.AreEqual("Member", AuditActor.From(user).Role);
    }

    [TestMethod]
    public void Actor_From_NonNumericIdAndNoName_GetsNullIdAndUnknownName()
    {
        var user = SignedIn(new Claim(ClaimTypes.NameIdentifier, "abc"));

        var actor = AuditActor.From(user);

        Assert.IsNull(actor.Id);
        Assert.AreEqual("Unknown", actor.Name);
        Assert.IsNull(actor.Role);
    }

    [TestMethod]
    public void Actor_From_HttpContext_UsesTheUserAndTheRemoteAddress()
    {
        var http = new DefaultHttpContext
        {
            User = SignedIn(new Claim(ClaimTypes.NameIdentifier, "5"), new Claim(ClaimTypes.Name, "Hal"), new Claim(ClaimTypes.Role, "Member"))
        };
        http.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.5");

        var actor = AuditActor.From(http);

        Assert.AreEqual(new AuditActorInfo(5, "Hal", "Member", "10.0.0.5"), actor);
    }

    [TestMethod]
    public void Actor_From_HttpContextWithoutAnAddress_HasNoIp()
    {
        var actor = AuditActor.From(new DefaultHttpContext());

        Assert.AreEqual("Anonymous", actor.Name);
        Assert.IsNull(actor.Ip);
    }
}
