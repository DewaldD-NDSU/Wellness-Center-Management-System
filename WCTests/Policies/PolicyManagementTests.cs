using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Policies;

[TestClass]
public sealed class PolicyManagementTests : DbTestBase
{
    // ---- CanManageAsync ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task CanManage_OnlyManagersAndAdministrators()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var desk = await PoliciesTestData.AddFrontDeskAsync(db);
        var member = await PoliciesTestData.AddMemberAsync(db);

        Assert.IsTrue(await PolicyService.CanManageAsync(db, manager.UserId));
        Assert.IsTrue(await PolicyService.CanManageAsync(db, admin.UserId));
        Assert.IsFalse(await PolicyService.CanManageAsync(db, desk.UserId));
        Assert.IsFalse(await PolicyService.CanManageAsync(db, member.UserId));
    }

    // ---- SaveDraftAsync ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task SaveDraft_NonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var desk = await PoliciesTestData.AddFrontDeskAsync(db);

        var result = await PolicyService.SaveDraftAsync(db, desk.UserId, PoliciesTestData.Input());

        Assert.AreEqual(PolicyOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual(0, await db.PolicyDocuments.CountAsync());
    }

    [TestMethod]
    public async Task SaveDraft_NewDocument_CreatesTrimmedDraftWithCreator()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db, "Mia Manager");
        var input = PoliciesTestData.Input(type: "  Code of Conduct ", version: " 1.0 ", summary: "  ", body: "  " + PoliciesTestData.LongBody + "  ",
            changeSummary: "   ", kind: PolicyKind.Policy, audience: PolicyAudience.Everyone, required: true, validMonths: 24, requiresReacceptance: false);

        var result = await PolicyService.SaveDraftAsync(db, manager.UserId, input);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        Assert.IsNotNull(result.DocumentId);

        await using var check = NewContext();
        var doc = await check.PolicyDocuments.SingleAsync();
        Assert.AreEqual(result.DocumentId, doc.DocumentId);
        Assert.AreEqual("Code of Conduct", doc.DocumentType);
        Assert.AreEqual("1.0", doc.Version);
        Assert.AreEqual(PoliciesTestData.LongBody, doc.Body);
        Assert.IsNull(doc.Summary);
        Assert.IsNull(doc.ChangeSummary);
        Assert.AreEqual(PolicyDocumentStatus.Draft, doc.Status);
        Assert.AreEqual(PolicyKind.Policy, doc.Kind);
        Assert.AreEqual(PolicyAudience.Everyone, doc.Audience);
        Assert.IsTrue(doc.RequiredForParticipation);
        Assert.AreEqual(24, doc.ValidMonths);
        Assert.IsFalse(doc.RequiresReacceptance);
        Assert.AreEqual(manager.UserId, doc.CreatedById);
        Assert.AreEqual("Mia Manager", doc.CreatedByName);
    }

    [TestMethod]
    public async Task SaveDraft_KeepsSummaryAndChangeSummary()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);

        await PolicyService.SaveDraftAsync(db, manager.UserId, PoliciesTestData.Input(summary: " Short ", changeSummary: " What changed "));

        await using var check = NewContext();
        var doc = await check.PolicyDocuments.SingleAsync();
        Assert.AreEqual("Short", doc.Summary);
        Assert.AreEqual("What changed", doc.ChangeSummary);
    }

    [TestMethod]
    public async Task SaveDraft_RecordsTheCreatorsName()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var result = await PolicyService.SaveDraftAsync(db, manager.UserId, PoliciesTestData.Input());
        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);

        await using var check = NewContext();
        Assert.AreEqual(manager.Name, (await check.PolicyDocuments.SingleAsync()).CreatedByName);
    }

    [TestMethod]
    [DataRow("A", "1.0", 20, null, null, null)]
    [DataRow("   ", "1.0", 20, null, null, null)]
    [DataRow("Doc", "", 20, null, null, null)]
    [DataRow("Doc", "   ", 20, null, null, null)]
    [DataRow("Doc", "1.0", 19, null, null, null)]
    [DataRow("Doc", "1.0", 20001, null, null, null)]
    [DataRow("Doc", "1.0", 20, 301, null, null)]
    [DataRow("Doc", "1.0", 20, null, 501, null)]
    [DataRow("Doc", "1.0", 20, null, null, 0)]
    [DataRow("Doc", "1.0", 20, null, null, 121)]
    [DataRow("Doc", "1.0", 20, null, null, -5)]
    public async Task SaveDraft_InvalidInput_IsRejected(string type, string version, int bodyLength, int? summaryLength, int? changeLength, int? validMonths)
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var input = PoliciesTestData.Input(
            type: type, version: version, body: new string('b', bodyLength),
            summary: summaryLength is int s ? new string('s', s) : null,
            changeSummary: changeLength is int c ? new string('c', c) : null,
            validMonths: validMonths);

        var result = await PolicyService.SaveDraftAsync(db, manager.UserId, input);

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome, result.Message);
        Assert.AreEqual(0, await db.PolicyDocuments.CountAsync());
    }

    [TestMethod]
    public async Task SaveDraft_NameVersionAndBodyOverLimits_AreRejected()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);

        var longName = await PolicyService.SaveDraftAsync(db, manager.UserId, PoliciesTestData.Input(type: new string('t', 101)));
        var longVersion = await PolicyService.SaveDraftAsync(db, manager.UserId, PoliciesTestData.Input(version: new string('1', 31)));

        Assert.AreEqual(PolicyOutcome.Invalid, longName.Outcome);
        Assert.AreEqual(PolicyOutcome.Invalid, longVersion.Outcome);
    }

    [TestMethod]
    [DataRow(2, 1, 20, 300, 500, 1)]
    [DataRow(100, 30, 20000, 300, 500, 120)]
    public async Task SaveDraft_BoundaryValues_AreAccepted(int typeLength, int versionLength, int bodyLength, int summaryLength, int changeLength, int months)
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var input = PoliciesTestData.Input(
            type: new string('t', typeLength), version: new string('1', versionLength), body: new string('b', bodyLength),
            summary: new string('s', summaryLength), changeSummary: new string('c', changeLength), validMonths: months);

        var result = await PolicyService.SaveDraftAsync(db, manager.UserId, input);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome, result.Message);
    }

    [TestMethod]
    public async Task SaveDraft_UpdatesAnExistingDraft()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var created = await PolicyService.SaveDraftAsync(db, manager.UserId, PoliciesTestData.Input(version: "1.0"));

        var updated = await PolicyService.SaveDraftAsync(db, manager.UserId,
            PoliciesTestData.Input(documentId: created.DocumentId, version: "1.1", summary: "New summary", required: true));

        Assert.AreEqual(PolicyOutcome.Done, updated.Outcome);
        Assert.AreEqual(created.DocumentId, updated.DocumentId);
        await using var check = NewContext();
        var doc = await check.PolicyDocuments.SingleAsync();
        Assert.AreEqual("1.1", doc.Version);
        Assert.AreEqual("New summary", doc.Summary);
        Assert.IsTrue(doc.RequiredForParticipation);
    }

    [TestMethod]
    public async Task SaveDraft_UnknownDocumentId_IsNotFound()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);

        var result = await PolicyService.SaveDraftAsync(db, manager.UserId, PoliciesTestData.Input(documentId: 999999));

        Assert.AreEqual(PolicyOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    [DataRow(PolicyDocumentStatus.Active)]
    [DataRow(PolicyDocumentStatus.Superseded)]
    [DataRow(PolicyDocumentStatus.Retired)]
    public async Task SaveDraft_PublishedDocumentCannotBeEdited(PolicyDocumentStatus status)
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", status: status);

        var result = await PolicyService.SaveDraftAsync(db, manager.UserId, PoliciesTestData.Input(documentId: doc.DocumentId));

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task SaveDraft_VersionAlreadyUsedByTheDocument_IsAConflict()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.0");

        var result = await PolicyService.SaveDraftAsync(db, manager.UserId, PoliciesTestData.Input(type: "Code of Conduct", version: "1.0"));

        Assert.AreEqual(PolicyOutcome.Conflict, result.Outcome);
        StringAssert.Contains(result.Message, "already has a version 1.0");
    }

    [TestMethod]
    public async Task SaveDraft_SecondDraftForTheSameDocument_IsAConflict()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.1", PolicyDocumentStatus.Draft);

        var result = await PolicyService.SaveDraftAsync(db, manager.UserId, PoliciesTestData.Input(type: "Code of Conduct", version: "1.2"));

        Assert.AreEqual(PolicyOutcome.Conflict, result.Outcome);
        StringAssert.Contains(result.Message, "already has a draft");
    }

    [TestMethod]
    public async Task SaveDraft_SameVersionNumberForADifferentDocument_IsFine()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        await PoliciesTestData.AddDocumentAsync(db, "Other Policy", "1.0");

        var result = await PolicyService.SaveDraftAsync(db, manager.UserId, PoliciesTestData.Input(type: "Code of Conduct", version: "1.0"));

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
    }

    [TestMethod]
    public async Task SaveDraft_NewDraftNextToAnActiveVersion_IsAllowed()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.0");

        var result = await PolicyService.SaveDraftAsync(db, manager.UserId, PoliciesTestData.Input(type: "Code of Conduct", version: "2.0"));

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
    }

    // ---- DeleteDraftAsync ----------------------------------------------------------------------------------

    [TestMethod]
    public async Task DeleteDraft_NonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var desk = await PoliciesTestData.AddFrontDeskAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, status: PolicyDocumentStatus.Draft);

        var result = await PolicyService.DeleteDraftAsync(db, desk.UserId, draft.DocumentId);

        Assert.AreEqual(PolicyOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual(1, await db.PolicyDocuments.CountAsync());
    }

    [TestMethod]
    public async Task DeleteDraft_Unknown_IsNotFound()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);

        var result = await PolicyService.DeleteDraftAsync(db, manager.UserId, 999999);

        Assert.AreEqual(PolicyOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    [DataRow(PolicyDocumentStatus.Active)]
    [DataRow(PolicyDocumentStatus.Superseded)]
    [DataRow(PolicyDocumentStatus.Retired)]
    public async Task DeleteDraft_PublishedVersionsAreKept(PolicyDocumentStatus status)
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db, status: status);

        var result = await PolicyService.DeleteDraftAsync(db, manager.UserId, doc.DocumentId);

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
        Assert.AreEqual(1, await db.PolicyDocuments.CountAsync());
    }

    [TestMethod]
    public async Task DeleteDraft_RemovesTheDraft()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "3.0", PolicyDocumentStatus.Draft);

        var result = await PolicyService.DeleteDraftAsync(db, manager.UserId, draft.DocumentId);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        StringAssert.Contains(result.Message, "Code of Conduct 3.0");
        await using var check = NewContext();
        Assert.AreEqual(0, await check.PolicyDocuments.CountAsync());
    }

    // ---- CreateRevisionAsync / NextVersion -----------------------------------------------------------------

    [TestMethod]
    [DataRow("1.0", "1.1")]
    [DataRow("1.9", "1.10")]
    [DataRow("2.3.7", "2.3.8")]
    [DataRow("2", "2.1")]
    [DataRow("v1.beta", "v1.beta.1")]
    [DataRow("1.x", "1.x.1")]
    [DataRow("", ".1")]
    public void NextVersion_BumpsTheLastNumber(string version, string expected)
    {
        Assert.AreEqual(expected, PolicyService.NextVersion(version));
    }

    [TestMethod]
    public async Task CreateRevision_NonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var desk = await PoliciesTestData.AddFrontDeskAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db);

        var result = await PolicyService.CreateRevisionAsync(db, desk.UserId, doc.DocumentId);

        Assert.AreEqual(PolicyOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    public async Task CreateRevision_UnknownSource_IsNotFound()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);

        var result = await PolicyService.CreateRevisionAsync(db, manager.UserId, 999999);

        Assert.AreEqual(PolicyOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    public async Task CreateRevision_CopiesTheSourceIntoANextVersionDraft()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db, "Mia Manager");
        var source = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.0", kind: PolicyKind.Policy, audience: PolicyAudience.Everyone,
            required: true, validMonths: 12, requiresReacceptance: false, summary: "Sum", body: "The original text of the conduct policy.");

        var result = await PolicyService.CreateRevisionAsync(db, manager.UserId, source.DocumentId);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        await using var check = NewContext();
        var draft = await check.PolicyDocuments.SingleAsync(d => d.DocumentId == result.DocumentId);
        Assert.AreEqual("1.1", draft.Version);
        Assert.AreEqual(PolicyDocumentStatus.Draft, draft.Status);
        Assert.AreEqual("Code of Conduct", draft.DocumentType);
        Assert.AreEqual(PolicyKind.Policy, draft.Kind);
        Assert.AreEqual(PolicyAudience.Everyone, draft.Audience);
        Assert.AreEqual("Sum", draft.Summary);
        Assert.AreEqual("The original text of the conduct policy.", draft.Body);
        Assert.IsTrue(draft.RequiredForParticipation);
        Assert.AreEqual(12, draft.ValidMonths);
        Assert.IsTrue(draft.RequiresReacceptance);
        Assert.AreEqual("Mia Manager", draft.CreatedByName);
    }

    [TestMethod]
    public async Task CreateRevision_SkipsVersionsThatAlreadyExist()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var source = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.0", PolicyDocumentStatus.Superseded);
        await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.1", PolicyDocumentStatus.Superseded);
        await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.2");

        var result = await PolicyService.CreateRevisionAsync(db, manager.UserId, source.DocumentId);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        await using var check = NewContext();
        Assert.AreEqual("1.3", (await check.PolicyDocuments.SingleAsync(d => d.DocumentId == result.DocumentId)).Version);
    }

    [TestMethod]
    public async Task CreateRevision_WhenADraftExists_IsAConflictPointingAtIt()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var source = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.0");
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.1", PolicyDocumentStatus.Draft);

        var result = await PolicyService.CreateRevisionAsync(db, manager.UserId, source.DocumentId);

        Assert.AreEqual(PolicyOutcome.Conflict, result.Outcome);
        Assert.AreEqual(draft.DocumentId, result.DocumentId);
        Assert.AreEqual(2, await db.PolicyDocuments.CountAsync());
    }

    // ---- PublishAsync --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Publish_NonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var desk = await PoliciesTestData.AddFrontDeskAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, status: PolicyDocumentStatus.Draft);

        var result = await PolicyService.PublishAsync(db, desk.UserId, draft.DocumentId, notifyMembers: false);

        Assert.AreEqual(PolicyOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    public async Task Publish_Unknown_IsNotFound()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);

        var result = await PolicyService.PublishAsync(db, manager.UserId, 999999, notifyMembers: false);

        Assert.AreEqual(PolicyOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    [DataRow(PolicyDocumentStatus.Active)]
    [DataRow(PolicyDocumentStatus.Superseded)]
    [DataRow(PolicyDocumentStatus.Retired)]
    public async Task Publish_OnlyDraftsCanBePublished(PolicyDocumentStatus status)
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db, status: status);

        var result = await PolicyService.PublishAsync(db, manager.UserId, doc.DocumentId, notifyMembers: false);

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Only drafts can be published.", result.Message);
    }

    [TestMethod]
    public async Task Publish_DraftWithInvalidContent_IsRejectedAndStaysDraft()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, status: PolicyDocumentStatus.Draft, body: "Too short");

        var result = await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: false);

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
        await using var check = NewContext();
        Assert.AreEqual(PolicyDocumentStatus.Draft, (await check.PolicyDocuments.SingleAsync()).Status);
    }

    [TestMethod]
    public async Task Publish_FirstVersion_GoesIntoEffect()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db, "Mia Manager");
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.0", PolicyDocumentStatus.Draft);
        var before = DateTime.UtcNow;

        var result = await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: false);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        Assert.AreEqual(draft.DocumentId, result.DocumentId);
        Assert.AreEqual("Code of Conduct 1.0 is now in effect.", result.Message);
        await using var check = NewContext();
        var doc = await check.PolicyDocuments.SingleAsync();
        Assert.AreEqual(PolicyDocumentStatus.Active, doc.Status);
        Assert.IsTrue(doc.PublishedAt >= before);
        Assert.AreEqual(manager.UserId, doc.PublishedById);
        Assert.AreEqual("Mia Manager", doc.PublishedByName);
        Assert.IsNotNull(doc.ValidSignaturesFrom);
    }

    [TestMethod]
    public async Task Publish_ReplacesTheActiveVersion()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var old = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.0");
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "2.0", PolicyDocumentStatus.Draft);

        var result = await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: false);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        StringAssert.Contains(result.Message, "and replaces version 1.0");
        await using var check = NewContext();
        var oldRow = await check.PolicyDocuments.SingleAsync(d => d.DocumentId == old.DocumentId);
        Assert.AreEqual(PolicyDocumentStatus.Superseded, oldRow.Status);
        Assert.IsNotNull(oldRow.EndedAt);
        Assert.AreEqual(draft.DocumentId, oldRow.SupersededByDocumentId);
        Assert.AreEqual(PolicyDocumentStatus.Active, (await check.PolicyDocuments.SingleAsync(d => d.DocumentId == draft.DocumentId)).Status);
    }

    [TestMethod]
    public async Task Publish_WithoutReacceptance_KeepsEarlierSignaturesValid()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var validFrom = DateTime.UtcNow.AddDays(-100);
        await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.0", validSignaturesFrom: validFrom);
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.1", PolicyDocumentStatus.Draft, requiresReacceptance: false);

        await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: false);

        await using var check = NewContext();
        var published = await check.PolicyDocuments.SingleAsync(d => d.DocumentId == draft.DocumentId);
        Assert.AreEqual(validFrom, published.ValidSignaturesFrom);
    }

    [TestMethod]
    public async Task Publish_WithReacceptance_StartsFreshSignatures()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var validFrom = DateTime.UtcNow.AddDays(-100);
        await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.0", validSignaturesFrom: validFrom);
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "1.1", PolicyDocumentStatus.Draft, requiresReacceptance: true);

        await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: false);

        await using var check = NewContext();
        var published = await check.PolicyDocuments.SingleAsync(d => d.DocumentId == draft.DocumentId);
        Assert.IsTrue(published.ValidSignaturesFrom > validFrom);
    }

    [TestMethod]
    public async Task Publish_WithoutReacceptanceButNoPreviousVersion_StartsFreshSignatures()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, status: PolicyDocumentStatus.Draft, requiresReacceptance: false);

        await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: false);

        await using var check = NewContext();
        Assert.IsNotNull((await check.PolicyDocuments.SingleAsync()).ValidSignaturesFrom);
    }

    [TestMethod]
    public async Task Publish_NewVersionMakesOldSignaturesNeedResigning()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var member = await PoliciesTestData.AddMemberAsync(db);
        var old = await PoliciesTestData.AddDocumentAsync(db, "Facility Waiver", "1.0");
        await PoliciesTestData.AddConsentAsync(db, member.UserId, old, DateTime.UtcNow.AddDays(-3));
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Facility Waiver", "2.0", PolicyDocumentStatus.Draft);

        await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: false);

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);
        Assert.IsFalse(check.Allowed);
        Assert.AreEqual(WaiverState.NeedsResigning, check.Blocking[0].State);
    }

    [TestMethod]
    public async Task Publish_Notify_AdultsForAdultDocument()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var adult = await PoliciesTestData.AddMemberAsync(db);
        var (guardian, dependent, _) = await PoliciesTestData.AddFamilyAsync(db);
        await PoliciesTestData.AddMemberAsync(db, status: MemberMembershipStatus.Inactive);
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Facility Waiver", "2.0", PolicyDocumentStatus.Draft,
            audience: PolicyAudience.Adults, required: true, changeSummary: "New pool rules");

        var result = await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: true);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        StringAssert.Contains(result.Message, "2 people were notified");
        await using var check = NewContext();
        var recipients = await check.Notifications.Select(n => n.UserId).ToListAsync();
        CollectionAssert.AreEquivalent(new[] { adult.UserId, guardian.UserId }, recipients);
        Assert.IsFalse(recipients.Contains(dependent.UserId));
        var note = await check.Notifications.FirstAsync();
        Assert.AreEqual("New waiver: Facility Waiver", note.Subject);
        Assert.AreEqual($"/policies/{draft.DocumentId}", note.LinkUrl);
        Assert.AreEqual($"policy-{draft.DocumentId}", note.DedupeKey);
        StringAssert.Contains(note.Body, "before you register for classes or book appointments");
        StringAssert.Contains(note.Body, "What changed: New pool rules");
    }

    [TestMethod]
    public async Task Publish_Notify_GuardiansForDependentsDocument()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        await PoliciesTestData.AddMemberAsync(db);
        var (guardian, _, _) = await PoliciesTestData.AddFamilyAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", "2.0", PolicyDocumentStatus.Draft,
            audience: PolicyAudience.Dependents, required: false);

        var result = await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: true);

        StringAssert.Contains(result.Message, "1 people were notified");
        await using var check = NewContext();
        var note = await check.Notifications.SingleAsync();
        Assert.AreEqual(guardian.UserId, note.UserId);
        Assert.IsFalse(note.Body.Contains("before you register"));
        StringAssert.Contains(note.Body, "Please sign it.");
    }

    [TestMethod]
    public async Task Publish_Notify_EveryoneAudienceAndPolicyWording()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var adult = await PoliciesTestData.AddMemberAsync(db);
        var (guardian, _, _) = await PoliciesTestData.AddFamilyAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", "2.0", PolicyDocumentStatus.Draft,
            kind: PolicyKind.Policy, audience: PolicyAudience.Everyone, required: false);

        var result = await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: true);

        StringAssert.Contains(result.Message, "2 people were notified");
        await using var check = NewContext();
        var recipients = await check.Notifications.Select(n => n.UserId).ToListAsync();
        CollectionAssert.AreEquivalent(new[] { adult.UserId, guardian.UserId }, recipients);
        var note = await check.Notifications.FirstAsync();
        Assert.AreEqual("New policy: Code of Conduct", note.Subject);
        StringAssert.Contains(note.Body, "review and acknowledge");
    }

    [TestMethod]
    public async Task Publish_WithoutNotify_SendsNothing()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        await PoliciesTestData.AddMemberAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, status: PolicyDocumentStatus.Draft);

        await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: false);

        await using var check = NewContext();
        Assert.AreEqual(0, await check.Notifications.CountAsync());
    }

    [TestMethod]
    public async Task Publish_NotifyWithNobodyToTell_EndsWithAPeriodOnly()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", "2.0", PolicyDocumentStatus.Draft, audience: PolicyAudience.Dependents);

        var result = await PolicyService.PublishAsync(db, manager.UserId, draft.DocumentId, notifyMembers: true);

        Assert.AreEqual("Youth Consent 2.0 is now in effect.", result.Message);
    }

    // ---- RetireAsync ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Retire_NonManager_IsNotAllowed()
    {
        await using var db = NewContext();
        var desk = await PoliciesTestData.AddFrontDeskAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db);

        var result = await PolicyService.RetireAsync(db, desk.UserId, doc.DocumentId, "No longer needed");

        Assert.AreEqual(PolicyOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("  ab  ")]
    public async Task Retire_ReasonTooShort_IsInvalid(string? reason)
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db);

        var result = await PolicyService.RetireAsync(db, manager.UserId, doc.DocumentId, reason);

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task Retire_Unknown_IsNotFound()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);

        var result = await PolicyService.RetireAsync(db, manager.UserId, 999999, "No longer needed");

        Assert.AreEqual(PolicyOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    [DataRow(PolicyDocumentStatus.Draft)]
    [DataRow(PolicyDocumentStatus.Superseded)]
    [DataRow(PolicyDocumentStatus.Retired)]
    public async Task Retire_OnlyActiveDocumentsCanBeRetired(PolicyDocumentStatus status)
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db, status: status);

        var result = await PolicyService.RetireAsync(db, manager.UserId, doc.DocumentId, "No longer needed");

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    public async Task Retire_ActiveDocument_StopsApplyingButSignaturesRemain()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var member = await PoliciesTestData.AddMemberAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, doc);

        var result = await PolicyService.RetireAsync(db, manager.UserId, doc.DocumentId, "  Replaced by law  ");

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        Assert.AreEqual(doc.DocumentId, result.DocumentId);
        await using var check = NewContext();
        var row = await check.PolicyDocuments.SingleAsync();
        Assert.AreEqual(PolicyDocumentStatus.Retired, row.Status);
        Assert.AreEqual("Replaced by law", row.RetiredReason);
        Assert.IsNotNull(row.EndedAt);
        Assert.AreEqual(1, await check.PolicyConsents.CountAsync());
    }

    [TestMethod]
    public async Task Retire_LongReason_IsCutTo300Characters()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db);

        await PolicyService.RetireAsync(db, manager.UserId, doc.DocumentId, new string('r', 400));

        await using var check = NewContext();
        Assert.AreEqual(300, (await check.PolicyDocuments.SingleAsync()).RetiredReason!.Length);
    }
}
