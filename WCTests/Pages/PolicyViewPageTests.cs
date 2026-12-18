using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using WCTests.Infrastructure;
using WCTests.Policies;
using PolicyViewPage = Wellness_Center_Management_System.Components.Pages.PolicyView;

namespace WCTests.Pages;

[TestClass]
public sealed class PolicyViewPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<PolicyViewPage> Open(User user, int documentId, string? query = null)
    {
        SignIn(user);
        if (query is not null)
        {
            Ctx.Services.GetService<NavigationManager>()!.NavigateTo("/policies/" + documentId + query);
        }

        var cut = Ctx.Render<PolicyViewPage>(p => p.Add(x => x.DocumentId, documentId));
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private static void WaitFor(IRenderedComponent<PolicyViewPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void Field(IRenderedComponent<PolicyViewPage> cut, string selector, string value) =>
        cut.InvokeAsync(() => cut.Find(selector).Input(value)).GetAwaiter().GetResult();

    private static void Agree(IRenderedComponent<PolicyViewPage> cut) =>
        cut.InvokeAsync(() => cut.Find("#agree").Change(true)).GetAwaiter().GetResult();

    private static void Sign(IRenderedComponent<PolicyViewPage> cut, string label) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == label).Click())
            .GetAwaiter().GetResult(), Patience);

    [TestMethod]
    public async Task UnknownDocument_SaysItWasNotFound()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);

        var cut = Open(member, 987654);

        StringAssert.Contains(cut.Markup, "Document not found");
    }

    [TestMethod]
    public async Task Draft_IsHiddenFromMembers()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Draft Waiver", status: PolicyDocumentStatus.Draft);

        var cut = Open(member, draft.DocumentId);

        StringAssert.Contains(cut.Markup, "Document not found");
    }

    [TestMethod]
    public async Task Draft_IsShownToManagersWithoutASignatureForm()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var draft = await PoliciesTestData.AddDocumentAsync(db, "Draft Waiver", status: PolicyDocumentStatus.Draft, changeSummary: "Clearer wording");

        var cut = Open(manager, draft.DocumentId);

        StringAssert.Contains(cut.Markup, "This is a draft.");
        StringAssert.Contains(cut.Markup, "What changed:");
        StringAssert.Contains(cut.Markup, "Clearer wording");
        StringAssert.Contains(cut.Markup, "Required to take part");
        Assert.AreEqual(0, cut.FindAll("#typedName").Count);
        Assert.IsFalse(cut.Markup.Contains("In effect from"));
    }

    [TestMethod]
    public async Task ActiveDocument_ForStaff_SaysStaffDoNotSign()
    {
        await using var db = NewContext();
        var desk = await PoliciesTestData.AddFrontDeskAsync(db);
        var document = await PoliciesTestData.AddDocumentAsync(db);

        var cut = Open(desk, document.DocumentId);

        StringAssert.Contains(cut.Markup, "Staff members do not sign member waivers.");
        StringAssert.Contains(cut.Markup, "In effect from");
    }

    [TestMethod]
    public async Task Policy_NotRequiredToParticipate_HasNoRequiredBadgeAndSaysAcknowledge()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var document = await PoliciesTestData.AddDocumentAsync(db, "Code of Conduct", kind: PolicyKind.Policy,
            audience: PolicyAudience.Everyone, required: false);

        var cut = Open(member, document.DocumentId);

        Assert.IsFalse(cut.Markup.Contains("Required to take part"));
        StringAssert.Contains(cut.Markup, "Acknowledge this policy");
        StringAssert.Contains(cut.Markup, "I have read this policy and I agree to it.");
    }

    [TestMethod]
    public async Task Member_CanSignAWaiver_AndSeesItInTheRecord()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db, "Sam Signer");
        var document = await PoliciesTestData.AddDocumentAsync(db, validMonths: 12);
        var cut = Open(member, document.DocumentId);

        StringAssert.Contains(cut.Markup, "Sign this waiver");
        Assert.IsTrue(cut.Find("button.btn-primary").HasAttribute("disabled"));
        Field(cut, "#typedName", "Sam Signer");
        Agree(cut);
        Sign(cut, "Sign");

        WaitFor(cut, "Signed for Sam Signer");
        StringAssert.Contains(cut.Markup, "and valid until");
        StringAssert.Contains(cut.Markup, "Signatures on this version");
        StringAssert.Contains(cut.Markup, "alert-success");
        await using var verify = NewContext();
        Assert.AreEqual(1, await verify.PolicyConsents.CountAsync(c => c.MemberId == member.UserId));
    }

    [TestMethod]
    public async Task Signing_AfterTheVersionWasRetired_RecordsNothingAndHidesTheDocument()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db, "Late Signer");
        var document = await PoliciesTestData.AddDocumentAsync(db);
        var cut = Open(member, document.DocumentId);
        document.Status = PolicyDocumentStatus.Retired;
        await db.SaveChangesAsync();

        Field(cut, "#typedName", "Late Signer");
        Agree(cut);
        Sign(cut, "Sign");

        WaitFor(cut, "Document not found");
        await using var verify = NewContext();
        Assert.AreEqual(0, await verify.PolicyConsents.CountAsync());
    }

    [TestMethod]
    public async Task Signing_WhenAlreadySignedElsewhere_ShowsAFriendlyNotice()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db, "Double Signer");
        var document = await PoliciesTestData.AddDocumentAsync(db);
        var cut = Open(member, document.DocumentId);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, document, signatureName: "Double Signer");

        Field(cut, "#typedName", "Double Signer");
        Agree(cut);
        Sign(cut, "Sign");

        WaitFor(cut, "This is already signed for you.");
        Assert.IsFalse(cut.Markup.Contains("alert-danger"));
    }

    [TestMethod]
    public async Task Member_WhoAlreadySigned_SeesTheirSignatureInsteadOfTheForm()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db, "Done Already");
        var document = await PoliciesTestData.AddDocumentAsync(db, kind: PolicyKind.Policy, audience: PolicyAudience.Everyone);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, document, signatureName: "Done Already");

        var cut = Open(member, document.DocumentId);

        StringAssert.Contains(cut.Markup, "Acknowledged for Done Already");
        StringAssert.Contains(cut.Markup, "Signatures on this version");
        Assert.AreEqual(0, cut.FindAll("#typedName").Count);
    }

    [TestMethod]
    public async Task Member_WithAnExpiredSignature_IsAskedToSignAgain()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db, "Lapsed Signer");
        var document = await PoliciesTestData.AddDocumentAsync(db, validMonths: 6);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, document, DateTime.UtcNow.AddMonths(-12),
            signatureName: "Lapsed Signer", expiresAt: DateTime.UtcNow.AddMonths(-6));

        var cut = Open(member, document.DocumentId);

        StringAssert.Contains(cut.Markup, "alert-warning");
        StringAssert.Contains(cut.Markup, "Please sign it again.");
        Assert.AreEqual(1, cut.FindAll("#typedName").Count);
    }

    [TestMethod]
    public async Task Guardian_SeesWhoTheyAreSigningFor_AndCanSwitchBetweenPeople()
    {
        await using var db = NewContext();
        var (guardian, child, _) = await PoliciesTestData.AddFamilyAsync(db, "Gail Guardian", "Kid Kane");
        var document = await PoliciesTestData.AddDocumentAsync(db, "Family Waiver", audience: PolicyAudience.Everyone);
        var cut = Open(guardian, document.DocumentId);

        StringAssert.Contains(cut.Markup, "Gail Guardian (me)");
        StringAssert.Contains(cut.Markup, "Kid Kane");
        Assert.IsFalse(cut.Markup.Contains("signing as the parent or guardian"));
        Agree(cut);
        cut.InvokeAsync(() => cut.Find("#subject").Change(child.UserId.ToString())).GetAwaiter().GetResult();

        WaitFor(cut, "You are signing as the parent or guardian of");
        StringAssert.Contains(cut.Markup, "on behalf of Kid Kane");
        Assert.IsTrue(cut.Find("button.btn-primary").HasAttribute("disabled"));
    }

    [TestMethod]
    public async Task Guardian_CanSignForTheirDependent()
    {
        await using var db = NewContext();
        var (guardian, child, _) = await PoliciesTestData.AddFamilyAsync(db, "Gail Guardian", "Kid Kane");
        var document = await PoliciesTestData.AddDocumentAsync(db, "Family Waiver", audience: PolicyAudience.Everyone);
        var cut = Open(guardian, document.DocumentId, $"?for={child.UserId}");

        Field(cut, "#typedName", "Gail Guardian");
        Agree(cut);
        Sign(cut, "Sign");

        WaitFor(cut, "Signed for Kid Kane");
        await using var verify = NewContext();
        Assert.IsTrue(await verify.PolicyConsents.AnyAsync(c => c.MemberId == child.UserId && c.SignedByUserId == guardian.UserId));
    }

    [TestMethod]
    public async Task OlderVersion_ThatWasSigned_PointsToTheCurrentVersion()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db, "Old Signer");
        var old = await PoliciesTestData.AddDocumentAsync(db, "Rolling Waiver", "1.0", PolicyDocumentStatus.Superseded);
        var current = await PoliciesTestData.AddDocumentAsync(db, "Rolling Waiver", "2.0");
        old.EndedAt = DateTime.UtcNow.AddDays(-3);
        old.RetiredReason = "Replaced by version 2.";
        await db.SaveChangesAsync();
        await PoliciesTestData.AddConsentAsync(db, member.UserId, old, signatureName: "Old Signer");

        var cut = Open(member, old.DocumentId);

        StringAssert.Contains(cut.Markup, "This version is no longer in effect (since");
        StringAssert.Contains(cut.Markup, "Replaced by version 2.");
        StringAssert.Contains(cut.Markup, $"policies/{current.DocumentId}");
        StringAssert.Contains(cut.Markup, "View the current version.");
        Assert.AreEqual(0, cut.FindAll("#typedName").Count);
        StringAssert.Contains(cut.Markup, "Signatures on this version");
    }

    [TestMethod]
    public async Task RetiredDocument_WithNoSuccessor_HasNoLink()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var retired = await PoliciesTestData.AddDocumentAsync(db, "Gone Waiver", status: PolicyDocumentStatus.Retired);

        var cut = Open(manager, retired.DocumentId);

        StringAssert.Contains(cut.Markup, "This version is no longer in effect");
        Assert.IsFalse(cut.Markup.Contains("View the current version."));
        Assert.IsFalse(cut.Markup.Contains("(since"));
    }

    [TestMethod]
    public async Task Member_WithoutAnyApplicableSubject_SeesNoSignatureForm()
    {
        await using var db = NewContext();
        var member = await PoliciesTestData.AddMemberAsync(db);
        var document = await PoliciesTestData.AddDocumentAsync(db, "Youth Only Waiver", audience: PolicyAudience.Dependents);
        await PoliciesTestData.AddConsentAsync(db, member.UserId, document);

        var cut = Open(member, document.DocumentId);

        Assert.AreEqual(0, cut.FindAll("#typedName").Count);
        StringAssert.Contains(cut.Markup, "Signatures on this version");
    }
}
