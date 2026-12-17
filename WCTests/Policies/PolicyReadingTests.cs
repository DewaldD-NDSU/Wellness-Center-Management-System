using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Policies;

[TestClass]
public sealed class PolicyReadingTests : DbTestBase
{
    // ---- GetDocumentAsync ----------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetDocument_ReturnsTheDocumentOrNull()
    {
        await using var db = NewContext();
        var doc = await PoliciesTestData.AddDocumentAsync(db);

        var found = await PolicyService.GetDocumentAsync(db, doc.DocumentId);
        var missing = await PolicyService.GetDocumentAsync(db, 999999);

        Assert.AreEqual(doc.DocumentType, found!.DocumentType);
        Assert.IsNull(missing);
    }

    // ---- CanViewAsync --------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(PolicyDocumentStatus.Draft)]
    [DataRow(PolicyDocumentStatus.Active)]
    [DataRow(PolicyDocumentStatus.Superseded)]
    [DataRow(PolicyDocumentStatus.Retired)]
    public async Task CanView_ManagerSeesEveryStatus(PolicyDocumentStatus status)
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db, status: status);

        Assert.IsTrue(await PolicyService.CanViewAsync(db, manager.UserId, doc));
    }

    [TestMethod]
    public async Task CanView_DraftIsHiddenFromMembersAndOtherStaff()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var desk = await PoliciesTestData.AddFrontDeskAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, status: PolicyDocumentStatus.Draft);

        Assert.IsFalse(await PolicyService.CanViewAsync(db, member.UserId, draft));
        Assert.IsFalse(await PolicyService.CanViewAsync(db, desk.UserId, draft));
    }

    [TestMethod]
    public async Task CanView_OtherStaffSeeOnlyDocumentsInEffect()
    {
        await using var db = NewContext();
        var desk = await PoliciesTestData.AddFrontDeskAsync(db);
        var active = await PoliciesTestData.AddDocumentAsync(db, "A Policy");
        var superseded = await PoliciesTestData.AddDocumentAsync(db, "B Policy", status: PolicyDocumentStatus.Superseded);
        var retired = await PoliciesTestData.AddDocumentAsync(db, "C Policy", status: PolicyDocumentStatus.Retired);

        Assert.IsTrue(await PolicyService.CanViewAsync(db, desk.UserId, active));
        Assert.IsFalse(await PolicyService.CanViewAsync(db, desk.UserId, superseded));
        Assert.IsFalse(await PolicyService.CanViewAsync(db, desk.UserId, retired));
    }

    [TestMethod]
    public async Task CanView_MemberSeesActiveDocumentsThatApplyToThem()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var adults = await PoliciesTestData.AddDocumentAsync(db, "Adult Waiver", audience: PolicyAudience.Adults);
        var everyone = await PoliciesTestData.AddDocumentAsync(db, "Conduct", audience: PolicyAudience.Everyone);
        var dependents = await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", audience: PolicyAudience.Dependents);

        Assert.IsTrue(await PolicyService.CanViewAsync(db, member.UserId, adults));
        Assert.IsTrue(await PolicyService.CanViewAsync(db, member.UserId, everyone));
        Assert.IsFalse(await PolicyService.CanViewAsync(db, member.UserId, dependents));
    }

    [TestMethod]
    public async Task CanView_GuardianSeesDependentsDocuments()
    {
        await using var db = NewContext();
        var (guardian, _, _) = await PoliciesTestData.AddFamilyAsync(db);
        var dependents = await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", audience: PolicyAudience.Dependents);

        Assert.IsTrue(await PolicyService.CanViewAsync(db, guardian.UserId, dependents));
    }

    [TestMethod]
    public async Task CanView_OldVersionVisibleOnlyToThoseWhoSignedIt()
    {
        await using var db = NewContext();
        var signer = await PoliciesTestData.AddMemberAsync(db);
        var stranger = await PoliciesTestData.AddMemberAsync(db);
        var old = await PoliciesTestData.AddDocumentAsync(db, version: "1.0", status: PolicyDocumentStatus.Superseded);
        await PoliciesTestData.AddConsentAsync(db, signer.UserId, old);

        Assert.IsTrue(await PolicyService.CanViewAsync(db, signer.UserId, old));
        Assert.IsFalse(await PolicyService.CanViewAsync(db, stranger.UserId, old));
    }

    [TestMethod]
    public async Task CanView_GuardianSeesOldVersionSignedForADependent()
    {
        await using var db = NewContext();
        var (guardian, dependent, _) = await PoliciesTestData.AddFamilyAsync(db);
        var old = await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", status: PolicyDocumentStatus.Retired, audience: PolicyAudience.Dependents);
        await PoliciesTestData.AddConsentAsync(db, dependent.UserId, old, signedById: guardian.UserId);

        Assert.IsTrue(await PolicyService.CanViewAsync(db, guardian.UserId, old));
    }

    [TestMethod]
    public async Task CanView_ActiveDocumentForTheWrongAudienceIsHiddenUnlessSigned()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var dependents = await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", audience: PolicyAudience.Dependents);
        Assert.IsFalse(await PolicyService.CanViewAsync(db, member.UserId, dependents));

        await PoliciesTestData.AddConsentAsync(db, member.UserId, dependents);

        Assert.IsTrue(await PolicyService.CanViewAsync(db, member.UserId, dependents));
    }

    [TestMethod]
    public async Task CanView_UnknownUser_IsDenied()
    {
        await using var db = NewContext();
        var doc = await PoliciesTestData.AddDocumentAsync(db);

        Assert.IsFalse(await PolicyService.CanViewAsync(db, 999999, doc));
    }

    // ---- GetLibraryAsync -----------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetLibrary_StaffSeeEveryDocumentInEffectOrderedByName()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddDocumentAsync(db, "Zebra");
        await PoliciesTestData.AddDocumentAsync(db, "Alpha", audience: PolicyAudience.Dependents);
        await PoliciesTestData.AddDocumentAsync(db, "Beta", status: PolicyDocumentStatus.Draft);
        await PoliciesTestData.AddDocumentAsync(db, "Gamma", status: PolicyDocumentStatus.Retired);

        var library = await PolicyService.GetLibraryAsync(db, 0, isStaff: true);

        CollectionAssert.AreEqual(new[] { "Alpha", "Zebra" }, library.Select(d => d.DocumentType).ToArray());
    }

    [TestMethod]
    public async Task GetLibrary_MemberSeesDocumentsThatApplyToThem()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        await PoliciesTestData.AddDocumentAsync(db, "Adult Waiver", audience: PolicyAudience.Adults);
        await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", audience: PolicyAudience.Dependents);

        var library = await PolicyService.GetLibraryAsync(db, member.UserId, isStaff: false);

        CollectionAssert.AreEqual(new[] { "Adult Waiver" }, library.Select(d => d.DocumentType).ToArray());
    }

    [TestMethod]
    public async Task GetLibrary_GuardianSeesEachDocumentOnceAcrossTheHousehold()
    {
        await using var db = NewContext();
        var (guardian, _, _) = await PoliciesTestData.AddFamilyAsync(db);
        await PoliciesTestData.AddDocumentAsync(db, "Conduct", audience: PolicyAudience.Everyone);
        await PoliciesTestData.AddDocumentAsync(db, "Adult Waiver", audience: PolicyAudience.Adults);
        await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", audience: PolicyAudience.Dependents);

        var library = await PolicyService.GetLibraryAsync(db, guardian.UserId, isStaff: false);

        CollectionAssert.AreEqual(new[] { "Adult Waiver", "Conduct", "Youth Consent" }, library.Select(d => d.DocumentType).ToArray());
    }

    [TestMethod]
    public async Task GetLibrary_NonMemberNonStaff_IsEmpty()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddDocumentAsync(db);

        var library = await PolicyService.GetLibraryAsync(db, 999999, isStaff: false);

        Assert.AreEqual(0, library.Count);
    }

    // ---- GetHistoryAsync -----------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetHistory_UnknownUser_IsEmpty()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await PolicyService.GetHistoryAsync(db, 999999)).Count);
    }

    [TestMethod]
    public async Task GetHistory_ListsTheHouseholdsSignaturesNewestFirstWithNames()
    {
        await using var db = NewContext();
        var (guardian, dependent, _) = await PoliciesTestData.AddFamilyAsync(db, "Gail Guardian", "Dan Dependent");
        var stranger = await PoliciesTestData.AddMemberAsync(db);
        var adult = await PoliciesTestData.AddDocumentAsync(db, "Adult Waiver", audience: PolicyAudience.Adults);
        var youth = await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", audience: PolicyAudience.Dependents);
        await PoliciesTestData.AddConsentAsync(db, guardian.UserId, adult, DateTime.UtcNow.AddDays(-5));
        await PoliciesTestData.AddConsentAsync(db, dependent.UserId, youth, DateTime.UtcNow.AddDays(-1), signedById: guardian.UserId);
        await PoliciesTestData.AddConsentAsync(db, stranger.UserId, adult, DateTime.UtcNow.AddDays(-2));
        await PoliciesTestData.AddBlankConsentAsync(db, guardian.UserId);

        var history = await PolicyService.GetHistoryAsync(db, guardian.UserId);

        Assert.AreEqual(2, history.Count);
        Assert.AreEqual("Youth Consent", history[0].Consent.DocumentType);
        Assert.AreEqual("Dan Dependent", history[0].SubjectName);
        Assert.AreEqual("Gail Guardian", history[0].SignerName);
        Assert.AreEqual(PolicyDocumentStatus.Active, history[0].DocumentStatus);
        Assert.AreEqual(true, history[0].SignatureIntact);
        Assert.AreEqual("Adult Waiver", history[1].Consent.DocumentType);
    }

    [TestMethod]
    public async Task GetHistory_TamperedSignatureIsReportedAsNotIntact()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db);
        var consent = await PoliciesTestData.AddConsentAsync(db, member.UserId, doc);
        consent.DigitalSignatureToken = "esig1-tampered";
        await db.SaveChangesAsync();

        var history = await PolicyService.GetHistoryAsync(db, member.UserId);

        Assert.AreEqual(false, history.Single().SignatureIntact);
    }

    [TestMethod]
    public async Task GetHistory_EditedDocumentBodyBreaksTheSignature()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var doc = await PoliciesTestData.AddDocumentAsync(db);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, doc);
        doc.Body = "A different body that was edited after the signature was given.";
        await db.SaveChangesAsync();

        var history = await PolicyService.GetHistoryAsync(db, member.UserId);

        Assert.AreEqual(false, history.Single().SignatureIntact);
    }

    [TestMethod]
    public async Task GetHistory_SignatureWithoutADocumentOrSigner_HasNoIntegrityVerdict()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        db.PolicyConsents.Add(new PolicyConsent { MemberId = member.UserId, DocumentType = "Terms of Service", Version = "1.0", SignedTimestamp = DateTime.UtcNow });
        var doc = await PoliciesTestData.AddDocumentAsync(db, "Other");
        db.PolicyConsents.Add(new PolicyConsent
        {
            MemberId = member.UserId, DocumentType = "Other", Version = "1.0", SignedTimestamp = DateTime.UtcNow.AddMinutes(-1),
            PolicyDocumentId = doc.DocumentId
        });
        await db.SaveChangesAsync();

        var history = await PolicyService.GetHistoryAsync(db, member.UserId);

        Assert.AreEqual(2, history.Count);
        Assert.IsNull(history[0].SignatureIntact);
        Assert.IsNull(history[0].DocumentStatus);
        Assert.IsNull(history[0].SignerName);
        Assert.IsNull(history[1].SignatureIntact);
        Assert.IsNull(history[1].SignerName);
    }

    // ---- GetDocumentsAsync ---------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetDocuments_OrdersByNameThenNewestAndCountsCurrentSignatures()
    {
        await using var db = NewContext();
        var signed = await PoliciesTestData.AddMemberAsync(db);
        await PoliciesTestData.AddMemberAsync(db);
        await PoliciesTestData.AddMemberAsync(db, status: MemberMembershipStatus.Holding);
        await PoliciesTestData.AddMemberAsync(db, status: MemberMembershipStatus.Inactive);
        var oldWaiver = await PoliciesTestData.AddDocumentAsync(db, "Waiver", "1.0", PolicyDocumentStatus.Superseded, createdAt: DateTime.UtcNow.AddDays(-30));
        var waiver = await PoliciesTestData.AddDocumentAsync(db, "Waiver", "2.0", createdAt: DateTime.UtcNow.AddDays(-1));
        var conduct = await PoliciesTestData.AddDocumentAsync(db, "Conduct", "1.0", PolicyDocumentStatus.Draft);
        await PoliciesTestData.AddConsentAsync(db, signed.UserId, waiver);

        var rows = await PolicyService.GetDocumentsAsync(db);

        CollectionAssert.AreEqual(
            new[] { conduct.DocumentId, waiver.DocumentId, oldWaiver.DocumentId },
            rows.Select(r => r.Document.DocumentId).ToArray());
        var waiverRow = rows.Single(r => r.Document.DocumentId == waiver.DocumentId);
        Assert.AreEqual(3, waiverRow.Applicable);
        Assert.AreEqual(1, waiverRow.Current);
        Assert.AreEqual(0, rows.Single(r => r.Document.DocumentId == oldWaiver.DocumentId).Applicable);
        Assert.AreEqual(0, rows.Single(r => r.Document.DocumentId == conduct.DocumentId).Current);
    }

    [TestMethod]
    public async Task GetDocuments_NoMembers_ReturnsZeroCounts()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddDocumentAsync(db);

        var rows = await PolicyService.GetDocumentsAsync(db);

        Assert.AreEqual(1, rows.Count);
        Assert.AreEqual(0, rows[0].Applicable);
        Assert.AreEqual(0, rows[0].Current);
    }

    // ---- GetConsentLogAsync --------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetConsentLog_ListsSignedConsentsNewestFirst()
    {
        await using var db = NewContext();
        var a = await PoliciesTestData.AddMemberAsync(db, "Anna");
        var b = await PoliciesTestData.AddMemberAsync(db, "Ben");
        var waiver = await PoliciesTestData.AddDocumentAsync(db, "Waiver");
        var conduct = await PoliciesTestData.AddDocumentAsync(db, "Conduct");
        await PoliciesTestData.AddConsentAsync(db, a.UserId, waiver, DateTime.UtcNow.AddDays(-3));
        await PoliciesTestData.AddConsentAsync(db, b.UserId, conduct, DateTime.UtcNow.AddDays(-1));
        await PoliciesTestData.AddBlankConsentAsync(db, a.UserId);

        var log = await PolicyService.GetConsentLogAsync(db);

        Assert.AreEqual(2, log.Count);
        Assert.AreEqual("Ben", log[0].SubjectName);
        Assert.AreEqual("Anna", log[1].SubjectName);
    }

    [TestMethod]
    public async Task GetConsentLog_FiltersByDocumentTypeAndIgnoresBlankFilter()
    {
        await using var db = NewContext();
        var a = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, "Waiver");
        var conduct = await PoliciesTestData.AddDocumentAsync(db, "Conduct");
        await PoliciesTestData.AddConsentAsync(db, a.UserId, waiver);
        await PoliciesTestData.AddConsentAsync(db, a.UserId, conduct);

        Assert.AreEqual(1, (await PolicyService.GetConsentLogAsync(db, "Waiver")).Count);
        Assert.AreEqual(2, (await PolicyService.GetConsentLogAsync(db, "  ")).Count);
        Assert.AreEqual(2, (await PolicyService.GetConsentLogAsync(db, null)).Count);
        Assert.AreEqual(0, (await PolicyService.GetConsentLogAsync(db, "Nothing")).Count);
    }

    [TestMethod]
    public async Task GetConsentLog_TakeLimitsTheRows()
    {
        await using var db = NewContext();
        var a = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, "Waiver");
        for (var i = 0; i < 4; i++)
        {
            await PoliciesTestData.AddConsentAsync(db, a.UserId, waiver, DateTime.UtcNow.AddDays(-i));
        }

        var log = await PolicyService.GetConsentLogAsync(db, take: 2);

        Assert.AreEqual(2, log.Count);
        Assert.IsTrue(log[0].Consent.SignedTimestamp > log[1].Consent.SignedTimestamp);
    }

    [TestMethod]
    public async Task GetConsentLog_UnknownSubject_IsShownAsUnknown()
    {
        await using var db = NewContext();
        db.PolicyConsents.Add(new PolicyConsent { MemberId = 424242, DocumentType = "Legacy", Version = "1.0", SignedTimestamp = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var log = await PolicyService.GetConsentLogAsync(db);

        Assert.AreEqual("Unknown", log.Single().SubjectName);
        Assert.IsNull(log.Single().SignerName);
    }
}
