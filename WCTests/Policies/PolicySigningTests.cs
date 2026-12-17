using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Policies;

[TestClass]
public sealed class PolicySigningTests : DbTestBase
{
    // ---- SignAsync: input checks ---------------------------------------------------------------------------

    [TestMethod]
    public async Task Sign_NotAgreed_IsInvalid()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, waiver.DocumentId, "Pat Member", agreed: false);

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(0, await db.PolicyConsents.CountAsync());
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("A")]
    [DataRow("  B  ")]
    public async Task Sign_NameTooShort_IsInvalid(string? name)
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, waiver.DocumentId, name, agreed: true);

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Type your full name to sign.", result.Message);
    }

    [TestMethod]
    public async Task Sign_NameOver100Characters_IsInvalid()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, waiver.DocumentId, new string('x', 101), agreed: true);

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(100)]
    public async Task Sign_NameAtTheLimits_IsAccepted(int length)
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, waiver.DocumentId, new string('x', length), agreed: true);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
    }

    [TestMethod]
    public async Task Sign_UnknownDocument_IsNotFound()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, 999999, "Pat Member", agreed: true);

        Assert.AreEqual(PolicyOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    [DataRow(PolicyDocumentStatus.Draft)]
    [DataRow(PolicyDocumentStatus.Superseded)]
    [DataRow(PolicyDocumentStatus.Retired)]
    public async Task Sign_DocumentNotInEffect_IsInvalid(PolicyDocumentStatus status)
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, status: status);

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, waiver.DocumentId, "Pat Member", agreed: true);

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
        Assert.AreEqual(0, await db.PolicyConsents.CountAsync());
    }

    // ---- SignAsync: who may sign ---------------------------------------------------------------------------

    [TestMethod]
    public async Task Sign_ActorIsNotAMember_IsNotAllowed()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var staff = await PoliciesTestData.AddManagerAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);

        var result = await PolicyService.SignAsync(db, staff.UserId, member.UserId, waiver.DocumentId, "Pat Member", agreed: true);

        Assert.AreEqual(PolicyOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    public async Task Sign_SubjectIsNotAMember_IsNotAllowed()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);

        var result = await PolicyService.SignAsync(db, member.UserId, 999999, waiver.DocumentId, "Pat Member", agreed: true);

        Assert.AreEqual(PolicyOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    public async Task Sign_MemberForSomeoneElse_IsNotAllowed()
    {
        await using var db = NewContext();
        var a = await PoliciesTestData.AddMemberAsync(db);
        var b = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);

        var result = await PolicyService.SignAsync(db, a.UserId, b.UserId, waiver.DocumentId, "Pat Member", agreed: true);

        Assert.AreEqual(PolicyOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual(0, await db.PolicyConsents.CountAsync());
    }

    [TestMethod]
    public async Task Sign_DependentForThemselves_IsNotAllowed()
    {
        await using var db = NewContext();
        var (_, dependent, _) = await PoliciesTestData.AddFamilyAsync(db);
        var consent = await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", audience: PolicyAudience.Dependents);

        var result = await PolicyService.SignAsync(db, dependent.UserId, dependent.UserId, consent.DocumentId, "Kid Name", agreed: true);

        Assert.AreEqual(PolicyOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    public async Task Sign_GuardianForDependent_RecordsBothPeople()
    {
        await using var db = NewContext();
        var (guardian, dependent, _) = await PoliciesTestData.AddFamilyAsync(db, dependentName: "Little Sam");
        var consent = await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", audience: PolicyAudience.Dependents);

        var result = await PolicyService.SignAsync(db, guardian.UserId, dependent.UserId, consent.DocumentId, "Guardian Name", agreed: true);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        Assert.AreEqual(consent.DocumentId, result.DocumentId);
        StringAssert.Contains(result.Message, "Little Sam");

        await using var check = NewContext();
        var row = await check.PolicyConsents.SingleAsync();
        Assert.AreEqual(dependent.UserId, row.MemberId);
        Assert.AreEqual(guardian.UserId, row.SignedByUserId);
        Assert.AreEqual("Guardian Name", row.SignatureName);
        Assert.AreEqual(consent.DocumentId, row.PolicyDocumentId);

        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual(guardian.UserId, notification.UserId);
        StringAssert.Contains(notification.Body, "Little Sam");
    }

    [TestMethod]
    public async Task Sign_GuardianForThemselves_ChecksAdultAudience()
    {
        await using var db = NewContext();
        var (guardian, _, _) = await PoliciesTestData.AddFamilyAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, audience: PolicyAudience.Adults);

        var result = await PolicyService.SignAsync(db, guardian.UserId, guardian.UserId, waiver.DocumentId, "Guardian Name", agreed: true);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
    }

    // ---- SignAsync: audience and state ---------------------------------------------------------------------

    [TestMethod]
    public async Task Sign_DependentsDocumentForAnAdult_DoesNotApply()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var consent = await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", audience: PolicyAudience.Dependents);

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, consent.DocumentId, "Pat Member", agreed: true);

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
        StringAssert.Contains(result.Message, "does not apply to you");
    }

    [TestMethod]
    public async Task Sign_AdultsDocumentForADependent_NamesTheDependent()
    {
        await using var db = NewContext();
        var (guardian, dependent, _) = await PoliciesTestData.AddFamilyAsync(db, dependentName: "Little Sam");
        var waiver = await PoliciesTestData.AddDocumentAsync(db, audience: PolicyAudience.Adults);

        var result = await PolicyService.SignAsync(db, guardian.UserId, dependent.UserId, waiver.DocumentId, "Guardian Name", agreed: true);

        Assert.AreEqual(PolicyOutcome.Invalid, result.Outcome);
        StringAssert.Contains(result.Message, "does not apply to Little Sam");
    }

    [TestMethod]
    public async Task Sign_AlreadyCurrentWaiver_IsAConflictWithoutANewRow()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver);

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, waiver.DocumentId, "Pat Member", agreed: true);

        Assert.AreEqual(PolicyOutcome.Conflict, result.Outcome);
        Assert.AreEqual(waiver.DocumentId, result.DocumentId);
        StringAssert.Contains(result.Message, "already signed for you");
        Assert.AreEqual(1, await db.PolicyConsents.CountAsync());
    }

    [TestMethod]
    public async Task Sign_AlreadyAcknowledgedPolicyForDependent_SaysAcknowledged()
    {
        await using var db = NewContext();
        var (guardian, dependent, _) = await PoliciesTestData.AddFamilyAsync(db, dependentName: "Little Sam");
        var policy = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", kind: PolicyKind.Policy, audience: PolicyAudience.Everyone);
        await PoliciesTestData.AddConsentAsync(db, dependent.UserId, policy, signedById: guardian.UserId);

        var result = await PolicyService.SignAsync(db, guardian.UserId, dependent.UserId, policy.DocumentId, "Guardian Name", agreed: true);

        Assert.AreEqual(PolicyOutcome.Conflict, result.Outcome);
        StringAssert.Contains(result.Message, "already acknowledged for Little Sam");
    }

    [TestMethod]
    public async Task Sign_ExpiredSignature_CanBeSignedAgainAndHistoryIsKept()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, validMonths: 12);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver, DateTime.UtcNow.AddMonths(-14));

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, waiver.DocumentId, "Pat Member", agreed: true);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        Assert.AreEqual(2, await db.PolicyConsents.CountAsync());
        Assert.IsTrue((await PolicyService.CheckParticipationAsync(db, member.UserId)).Allowed);
    }

    [TestMethod]
    public async Task Sign_SignatureFromBeforeTheNewVersion_CanBeSignedAgain()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, validSignaturesFrom: DateTime.UtcNow.AddDays(-1));
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver, DateTime.UtcNow.AddDays(-9));

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, waiver.DocumentId, "Pat Member", agreed: true);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
    }

    // ---- SignAsync: what is stored -------------------------------------------------------------------------

    [TestMethod]
    public async Task Sign_Waiver_StoresTrimmedNameTokenAndExpiry()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, validMonths: 6);
        var before = DateTime.UtcNow;

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, waiver.DocumentId, "  Pat Member  ", agreed: true);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        StringAssert.Contains(result.Message, "was signed for you");

        await using var check = NewContext();
        var row = await check.PolicyConsents.SingleAsync();
        Assert.AreEqual("Pat Member", row.SignatureName);
        Assert.AreEqual(waiver.DocumentType, row.DocumentType);
        Assert.AreEqual(waiver.Version, row.Version);
        Assert.IsNotNull(row.SignedTimestamp);
        Assert.IsTrue(row.SignedTimestamp >= before);
        Assert.AreEqual(row.SignedTimestamp!.Value.AddMonths(6), row.ExpiresAt);
        Assert.AreEqual(PolicyService.ComputeToken(waiver, member.UserId, member.UserId, "Pat Member", row.SignedTimestamp.Value), row.DigitalSignatureToken);
    }

    [TestMethod]
    public async Task Sign_DocumentWithoutValidMonths_NeverExpires()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, validMonths: null);

        await PolicyService.SignAsync(db, member.UserId, member.UserId, waiver.DocumentId, "Pat Member", agreed: true);

        await using var check = NewContext();
        Assert.IsNull((await check.PolicyConsents.SingleAsync()).ExpiresAt);
    }

    [TestMethod]
    public async Task Sign_Policy_SaysAcknowledgedAndNotifiesTheSigner()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var policy = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", kind: PolicyKind.Policy, audience: PolicyAudience.Everyone, required: false);

        var result = await PolicyService.SignAsync(db, member.UserId, member.UserId, policy.DocumentId, "Pat Member", agreed: true);

        Assert.AreEqual(PolicyOutcome.Done, result.Outcome);
        StringAssert.Contains(result.Message, "was acknowledged for you");

        await using var check = NewContext();
        var notification = await check.Notifications.SingleAsync();
        Assert.AreEqual(member.UserId, notification.UserId);
        Assert.AreEqual(NotificationCategory.Policy, notification.Category);
        Assert.AreEqual("Code of Conduct acknowledged", notification.Subject);
        Assert.AreEqual("/policies", notification.LinkUrl);
        StringAssert.Contains(notification.Body, "for yourself");
    }

    // ---- RecordConsentAsync --------------------------------------------------------------------------------

    [TestMethod]
    public async Task RecordConsent_ActiveVersion_LinksTheDocumentAndIsNotSavedYet()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, version: "2.0", validMonths: 12);

        var consent = await PolicyService.RecordConsentAsync(db, waiver.DocumentType, "1.0", member.UserId, member.UserId, "Pat Member", useActiveVersion: true);

        Assert.AreEqual(EntityState.Added, db.Entry(consent).State);
        Assert.AreEqual("2.0", consent.Version);
        Assert.AreEqual(waiver.DocumentId, consent.PolicyDocumentId);
        StringAssert.StartsWith(consent.DigitalSignatureToken, "esig1-");
        Assert.AreEqual(consent.SignedTimestamp!.Value.AddMonths(12), consent.ExpiresAt);
        Assert.AreEqual(0, await NewContext().PolicyConsents.CountAsync());

        await db.SaveChangesAsync();
        Assert.AreEqual(1, await NewContext().PolicyConsents.CountAsync());
    }

    [TestMethod]
    public async Task RecordConsent_NoActiveVersion_FallsBackToTheNamedVersion()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var old = await PoliciesTestData.AddDocumentAsync(db, version: "1.0", status: PolicyDocumentStatus.Superseded);

        var consent = await PolicyService.RecordConsentAsync(db, old.DocumentType, "1.0", member.UserId, member.UserId, "Pat Member", useActiveVersion: true);

        Assert.AreEqual(old.DocumentId, consent.PolicyDocumentId);
        Assert.AreEqual("1.0", consent.Version);
        Assert.IsNull(consent.ExpiresAt);
    }

    [TestMethod]
    public async Task RecordConsent_NotUsingActiveVersion_IgnoresTheActiveOne()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var old = await PoliciesTestData.AddDocumentAsync(db, version: "1.0", status: PolicyDocumentStatus.Superseded);
        await PoliciesTestData.AddDocumentAsync(db, version: "2.0");

        var consent = await PolicyService.RecordConsentAsync(db, old.DocumentType, "1.0", member.UserId, member.UserId, "Pat Member", useActiveVersion: false);

        Assert.AreEqual(old.DocumentId, consent.PolicyDocumentId);
        Assert.AreEqual("1.0", consent.Version);
    }

    [TestMethod]
    public async Task RecordConsent_NoMatchingDocument_UsesFallbackVersionAndWebToken()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);

        var consent = await PolicyService.RecordConsentAsync(db, "Unknown Doc", "9.9", member.UserId, member.UserId, "Pat Member", useActiveVersion: true);

        Assert.IsNull(consent.PolicyDocumentId);
        Assert.AreEqual("9.9", consent.Version);
        StringAssert.StartsWith(consent.DigitalSignatureToken, "web-");
        Assert.AreEqual("Unknown Doc", consent.DocumentType);
        Assert.IsTrue(consent.VerifyConsent());
    }

    [TestMethod]
    public async Task RecordConsent_LongSignatureName_IsCutTo100Characters()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);

        var consent = await PolicyService.RecordConsentAsync(db, "Unknown Doc", "1.0", member.UserId, member.UserId, new string('n', 150), useActiveVersion: false);
        await db.SaveChangesAsync();

        Assert.AreEqual(100, consent.SignatureName!.Length);
    }

    [TestMethod]
    public async Task RecordConsent_ByGuardianForDependent_KeepsBothIds()
    {
        await using var db = NewContext();
        var (guardian, dependent, _) = await PoliciesTestData.AddFamilyAsync(db);

        var consent = await PolicyService.RecordConsentAsync(db, PolicyService.YouthConsent, "1.0", dependent.UserId, guardian.UserId, "Guardian Name", useActiveVersion: true);

        Assert.AreEqual(dependent.UserId, consent.MemberId);
        Assert.AreEqual(guardian.UserId, consent.SignedByUserId);
    }

    // ---- ComputeToken --------------------------------------------------------------------------------------

    [TestMethod]
    public void ComputeToken_IsStableAndPrefixed()
    {
        var doc = new PolicyDocument { DocumentId = 3, DocumentType = "Waiver", Version = "1.0", Body = "Body text" };
        var when = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        var token = PolicyService.ComputeToken(doc, 1, 2, "Pat", when);

        Assert.AreEqual(token, PolicyService.ComputeToken(doc, 1, 2, "Pat", when));
        StringAssert.StartsWith(token, "esig1-");
        Assert.AreEqual(6 + 64, token.Length);
    }

    [TestMethod]
    public void ComputeToken_IgnoresCaseAndSurroundingSpacesInTheName()
    {
        var doc = new PolicyDocument { DocumentId = 3, DocumentType = "Waiver", Version = "1.0", Body = "Body text" };
        var when = DateTime.UtcNow;

        Assert.AreEqual(PolicyService.ComputeToken(doc, 1, 2, "Pat Member", when), PolicyService.ComputeToken(doc, 1, 2, "  pat member ", when));
    }

    [TestMethod]
    public void ComputeToken_ChangesWithEveryInput()
    {
        var doc = new PolicyDocument { DocumentId = 3, DocumentType = "Waiver", Version = "1.0", Body = "Body text" };
        var when = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var baseline = PolicyService.ComputeToken(doc, 1, 2, "Pat", when);

        var tokens = new[]
        {
            PolicyService.ComputeToken(new PolicyDocument { DocumentId = 4, DocumentType = "Waiver", Version = "1.0", Body = "Body text" }, 1, 2, "Pat", when),
            PolicyService.ComputeToken(new PolicyDocument { DocumentId = 3, DocumentType = "Other", Version = "1.0", Body = "Body text" }, 1, 2, "Pat", when),
            PolicyService.ComputeToken(new PolicyDocument { DocumentId = 3, DocumentType = "Waiver", Version = "1.1", Body = "Body text" }, 1, 2, "Pat", when),
            PolicyService.ComputeToken(new PolicyDocument { DocumentId = 3, DocumentType = "Waiver", Version = "1.0", Body = "Changed body" }, 1, 2, "Pat", when),
            PolicyService.ComputeToken(doc, 9, 2, "Pat", when),
            PolicyService.ComputeToken(doc, 1, 9, "Pat", when),
            PolicyService.ComputeToken(doc, 1, 2, "Sam", when),
            PolicyService.ComputeToken(doc, 1, 2, "Pat", when.AddTicks(1))
        };

        foreach (var token in tokens)
        {
            Assert.AreNotEqual(baseline, token);
        }
    }
}
