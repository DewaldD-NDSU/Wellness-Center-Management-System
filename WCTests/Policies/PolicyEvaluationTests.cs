using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Policies;

[TestClass]
public sealed class PolicyEvaluationTests : DbTestBase
{
    // ---- Pure helpers --------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(PolicyAudience.Adults, false, true)]
    [DataRow(PolicyAudience.Adults, true, false)]
    [DataRow(PolicyAudience.Dependents, false, false)]
    [DataRow(PolicyAudience.Dependents, true, true)]
    [DataRow(PolicyAudience.Everyone, false, true)]
    [DataRow(PolicyAudience.Everyone, true, true)]
    public void Applies_MatchesAudienceToDependency(PolicyAudience audience, bool isDependent, bool expected)
    {
        Assert.AreEqual(expected, PolicyService.Applies(audience, isDependent));
    }

    [TestMethod]
    [DataRow(WaiverState.Current, "Signed")]
    [DataRow(WaiverState.Missing, "Not signed")]
    [DataRow(WaiverState.Expired, "Expired")]
    [DataRow(WaiverState.NeedsResigning, "Needs re-signing")]
    public void StateText_NamesEveryState(WaiverState state, string expected)
    {
        Assert.AreEqual(expected, PolicyService.StateText(state));
    }

    [TestMethod]
    [DataRow(PolicyAudience.Adults, "Adult members")]
    [DataRow(PolicyAudience.Dependents, "Dependents (signed by a guardian)")]
    [DataRow(PolicyAudience.Everyone, "Everyone")]
    public void AudienceName_NamesEveryAudience(PolicyAudience audience, string expected)
    {
        Assert.AreEqual(expected, PolicyService.AudienceName(audience));
    }

    [TestMethod]
    [DataRow(PolicyDocumentStatus.Draft, "Draft")]
    [DataRow(PolicyDocumentStatus.Active, "In effect")]
    [DataRow(PolicyDocumentStatus.Superseded, "Replaced")]
    [DataRow(PolicyDocumentStatus.Retired, "Retired")]
    public void StatusName_NamesEveryStatus(PolicyDocumentStatus status, string expected)
    {
        Assert.AreEqual(expected, PolicyService.StatusName(status));
    }

    [TestMethod]
    public void RequirementStatus_BlocksOnlyRequiredDocumentsThatAreNotCurrent()
    {
        var required = new PolicyDocument { RequiredForParticipation = true };
        var optional = new PolicyDocument { RequiredForParticipation = false };

        Assert.IsTrue(new RequirementStatus(required, null, WaiverState.Missing, null).Blocks);
        Assert.IsTrue(new RequirementStatus(required, null, WaiverState.Expired, null).Blocks);
        Assert.IsTrue(new RequirementStatus(required, null, WaiverState.NeedsResigning, null).Blocks);
        Assert.IsFalse(new RequirementStatus(required, null, WaiverState.Current, null).Blocks);
        Assert.IsFalse(new RequirementStatus(optional, null, WaiverState.Missing, null).Blocks);
        Assert.IsTrue(new RequirementStatus(optional, null, WaiverState.Current, null).IsCurrent);
    }

    [TestMethod]
    public void ParticipationCheck_ClearAllowsAndDescribesNothing()
    {
        Assert.IsTrue(ParticipationCheck.Clear.Allowed);
        Assert.AreEqual(0, ParticipationCheck.Clear.Blocking.Count);
        Assert.AreEqual(string.Empty, ParticipationCheck.Clear.Describe());
    }

    [TestMethod]
    public void ParticipationCheck_DescribeListsEachBlockingDocumentWithItsState()
    {
        var waiver = new RequirementStatus(new PolicyDocument { DocumentType = "Facility Waiver" }, null, WaiverState.Missing, null);
        var consent = new RequirementStatus(new PolicyDocument { DocumentType = "Youth Consent" }, null, WaiverState.NeedsResigning, null);

        var check = new ParticipationCheck(false, new[] { waiver, consent });

        Assert.AreEqual("Facility Waiver (not signed), Youth Consent (needs re-signing)", check.Describe());
    }

    [TestMethod]
    public void PolicyResult_SucceededOnlyWhenDone()
    {
        Assert.IsTrue(new PolicyResult(PolicyOutcome.Done, "ok").Succeeded);
        foreach (var outcome in new[] { PolicyOutcome.NotFound, PolicyOutcome.NotAllowed, PolicyOutcome.Invalid, PolicyOutcome.Conflict })
        {
            Assert.IsFalse(new PolicyResult(outcome, "no").Succeeded);
        }
    }

    // ---- CheckParticipationAsync ---------------------------------------------------------------------------

    [TestMethod]
    public async Task CheckParticipation_NoDocumentsInEffect_IsClear()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        await PoliciesTestData.AddDocumentAsync(db, status: PolicyDocumentStatus.Draft);

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsTrue(check.Allowed);
        Assert.AreSame(ParticipationCheck.Clear, check);
    }

    [TestMethod]
    public async Task CheckParticipation_UnknownMember_IsClear()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddDocumentAsync(db);

        var check = await PolicyService.CheckParticipationAsync(db, 999999);

        Assert.IsTrue(check.Allowed);
    }

    [TestMethod]
    public async Task CheckParticipation_EmptyList_ReturnsEmptyDictionary()
    {
        await using var db = NewContext();

        var result = await PolicyService.CheckParticipationAsync(db, new List<int>());

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public async Task CheckParticipation_RequiredWaiverUnsigned_Blocks()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsFalse(check.Allowed);
        Assert.AreEqual(1, check.Blocking.Count);
        Assert.AreEqual(waiver.DocumentId, check.Blocking[0].Document.DocumentId);
        Assert.AreEqual(WaiverState.Missing, check.Blocking[0].State);
        Assert.IsNull(check.Blocking[0].Consent);
        Assert.IsNull(check.Blocking[0].ExpiresAtUtc);
    }

    [TestMethod]
    public async Task CheckParticipation_OptionalDocumentUnsigned_DoesNotBlock()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        await PoliciesTestData.AddDocumentAsync(db, required: false);

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsTrue(check.Allowed);
    }

    [TestMethod]
    public async Task CheckParticipation_SignedWaiver_IsCurrent()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver);

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsTrue(check.Allowed);
    }

    [TestMethod]
    public async Task CheckParticipation_BlankConsentWithoutTimestamp_CountsAsMissing()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        await PoliciesTestData.AddDocumentAsync(db);
        await PoliciesTestData.AddBlankConsentAsync(db, member.UserId);

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsFalse(check.Allowed);
        Assert.AreEqual(WaiverState.Missing, check.Blocking[0].State);
    }

    [TestMethod]
    public async Task CheckParticipation_ExpiresAtInThePast_IsExpired()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);
        var expired = DateTime.UtcNow.AddDays(-1);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver, DateTime.UtcNow.AddDays(-30), expiresAt: expired);

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsFalse(check.Allowed);
        Assert.AreEqual(WaiverState.Expired, check.Blocking[0].State);
        Assert.IsNotNull(check.Blocking[0].ExpiresAtUtc);
    }

    [TestMethod]
    public async Task CheckParticipation_ExpiresAtInTheFuture_IsCurrent()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver, DateTime.UtcNow.AddDays(-1), expiresAt: DateTime.UtcNow.AddDays(10));

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsTrue(check.Allowed);
    }

    [TestMethod]
    public async Task CheckParticipation_NoStoredExpiryUsesDocumentValidMonths()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, validMonths: 12);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver, DateTime.UtcNow.AddMonths(-13));

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsFalse(check.Allowed);
        Assert.AreEqual(WaiverState.Expired, check.Blocking[0].State);
    }

    [TestMethod]
    public async Task CheckParticipation_NoStoredExpiryWithinValidMonths_IsCurrent()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, validMonths: 12);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver, DateTime.UtcNow.AddMonths(-6));

        var result = await PolicyService.CheckParticipationAsync(db, new List<int> { member.UserId });

        Assert.IsTrue(result[member.UserId].Allowed);
    }

    [TestMethod]
    public async Task CheckParticipation_SignedBeforeValidSignaturesFrom_NeedsResigning()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, validSignaturesFrom: DateTime.UtcNow.AddDays(-1));
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver, DateTime.UtcNow.AddDays(-5));

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsFalse(check.Allowed);
        Assert.AreEqual(WaiverState.NeedsResigning, check.Blocking[0].State);
    }

    [TestMethod]
    public async Task CheckParticipation_SignedAfterValidSignaturesFrom_IsCurrent()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, validSignaturesFrom: DateTime.UtcNow.AddDays(-10));
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver, DateTime.UtcNow.AddDays(-5));

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsTrue(check.Allowed);
    }

    [TestMethod]
    public async Task CheckParticipation_UsesTheNewestSignatureOfTheDocumentType()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver, DateTime.UtcNow.AddDays(-30), expiresAt: DateTime.UtcNow.AddDays(-20));
        await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver, DateTime.UtcNow.AddDays(-1));

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsTrue(check.Allowed);
    }

    [TestMethod]
    public async Task CheckParticipation_DocumentTypeMatchIsCaseInsensitive()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var waiver = await PoliciesTestData.AddDocumentAsync(db, type: "Facility Waiver");
        var consent = await PoliciesTestData.AddConsentAsync(db, member.UserId, waiver);
        await using (var other = NewContext())
        {
            var stored = await other.PolicyConsents.FindAsync(consent.ConsentId);
            stored!.DocumentType = "FACILITY WAIVER";
            await other.SaveChangesAsync();
        }

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsTrue(check.Allowed);
    }

    [TestMethod]
    public async Task CheckParticipation_AudienceSeparatesAdultsFromDependents()
    {
        await using var db = NewContext();
        var (guardian, dependent, _) = await PoliciesTestData.AddFamilyAsync(db);
        await PoliciesTestData.AddDocumentAsync(db, "Adult Waiver", audience: PolicyAudience.Adults);
        await PoliciesTestData.AddDocumentAsync(db, "Youth Consent", audience: PolicyAudience.Dependents);

        var result = await PolicyService.CheckParticipationAsync(db, new List<int> { guardian.UserId, dependent.UserId });

        Assert.AreEqual("Adult Waiver (not signed)", result[guardian.UserId].Describe());
        Assert.AreEqual("Youth Consent (not signed)", result[dependent.UserId].Describe());
    }

    [TestMethod]
    public async Task CheckParticipation_SupersededAndRetiredDocumentsDoNotApply()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        await PoliciesTestData.AddDocumentAsync(db, version: "1.0", status: PolicyDocumentStatus.Superseded);
        await PoliciesTestData.AddDocumentAsync(db, "Other", status: PolicyDocumentStatus.Retired);

        var check = await PolicyService.CheckParticipationAsync(db, member.UserId);

        Assert.IsTrue(check.Allowed);
    }

    // ---- GetHouseholdStatusAsync ---------------------------------------------------------------------------

    [TestMethod]
    public async Task HouseholdStatus_UnknownUser_IsEmpty()
    {
        await using var db = NewContext();

        var status = await PolicyService.GetHouseholdStatusAsync(db, 999999);

        Assert.AreEqual(0, status.Count);
    }

    [TestMethod]
    public async Task HouseholdStatus_MemberWithoutHousehold_ListsOnlyThemselves()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        await PoliciesTestData.AddDocumentAsync(db);

        var status = await PolicyService.GetHouseholdStatusAsync(db, member.UserId);

        Assert.AreEqual(1, status.Count);
        Assert.IsTrue(status[0].IsSelf);
        Assert.IsFalse(status[0].IsDependent);
        Assert.AreEqual(1, status[0].Requirements.Count);
    }

    [TestMethod]
    public async Task HouseholdStatus_PrimaryGuardian_ListsSelfFirstThenDependents()
    {
        await using var db = NewContext();
        var (guardian, dependent, _) = await PoliciesTestData.AddFamilyAsync(db, guardianName: "Zed Guardian", dependentName: "Amy Child");
        await PoliciesTestData.AddDocumentAsync(db, "Everyone Policy", audience: PolicyAudience.Everyone, required: false);

        var status = await PolicyService.GetHouseholdStatusAsync(db, guardian.UserId);

        Assert.AreEqual(2, status.Count);
        Assert.AreEqual(guardian.UserId, status[0].Subject.UserId);
        Assert.IsTrue(status[0].IsSelf);
        Assert.AreEqual(dependent.UserId, status[1].Subject.UserId);
        Assert.IsFalse(status[1].IsSelf);
        Assert.IsTrue(status[1].IsDependent);
    }

    [TestMethod]
    public async Task HouseholdStatus_Dependent_SeesOnlyThemselves()
    {
        await using var db = NewContext();
        var (_, dependent, _) = await PoliciesTestData.AddFamilyAsync(db);

        var status = await PolicyService.GetHouseholdStatusAsync(db, dependent.UserId);

        Assert.AreEqual(1, status.Count);
        Assert.AreEqual(dependent.UserId, status[0].Subject.UserId);
        Assert.IsTrue(status[0].IsDependent);
    }

    [TestMethod]
    public async Task HouseholdStatus_RequirementsAreOrderedByDocumentType()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        await PoliciesTestData.AddDocumentAsync(db, "Zebra Policy", audience: PolicyAudience.Everyone);
        await PoliciesTestData.AddDocumentAsync(db, "Alpha Policy", audience: PolicyAudience.Everyone);

        var status = await PolicyService.GetHouseholdStatusAsync(db, member.UserId);

        CollectionAssert.AreEqual(
            new[] { "Alpha Policy", "Zebra Policy" },
            status[0].Requirements.Select(r => r.Document.DocumentType).ToArray());
    }
}
