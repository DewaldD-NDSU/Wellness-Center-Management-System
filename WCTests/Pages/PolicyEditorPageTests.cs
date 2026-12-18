using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wellness_Center_Management_System.Models;
using WCTests.Infrastructure;
using static WCTests.Policies.PoliciesTestData;
using PolicyEditorPage = Wellness_Center_Management_System.Components.Pages.PolicyEditor;

namespace WCTests.Pages;

[TestClass]
public sealed class PolicyEditorPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<PolicyEditorPage> Open(int? documentId = null)
    {
        var cut = Ctx.Render<PolicyEditorPage>(p => p.Add(x => x.DocumentId, documentId));
        cut.WaitForState(() => !cut.Markup.Contains("Loading..."), Patience);
        return cut;
    }

    private static void Set(IRenderedComponent<PolicyEditorPage> cut, string selector, object value) =>
        cut.InvokeAsync(() => cut.Find(selector).Change(value)).GetAwaiter().GetResult();

    private static void Type(IRenderedComponent<PolicyEditorPage> cut, string selector, string value) =>
        cut.InvokeAsync(() => cut.Find(selector).Input(value)).GetAwaiter().GetResult();

    private static void Save(IRenderedComponent<PolicyEditorPage> cut) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.Find("button.btn-primary").Click()).GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<PolicyEditorPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void FillValid(IRenderedComponent<PolicyEditorPage> cut, string name = "Pool Rules", string version = "1.0")
    {
        Type(cut, "#name", name);
        Type(cut, "#version", version);
        Type(cut, "#body", "Swimmers must shower before entering the pool and follow lifeguard directions.");
    }

    private string CurrentPath => new Uri(Ctx.Services.GetRequiredService<NavigationManager>().Uri).AbsolutePath;

    [TestMethod]
    public async Task NonManager_IsToldOnlyManagersCanEdit()
    {
        await using var db = NewContext();
        SignIn(await AddFrontDeskAsync(db));

        var cut = Open();

        StringAssert.Contains(cut.Markup, "Only managers can maintain waivers and policies.");
        Assert.AreEqual(0, cut.FindAll("#name").Count);
    }

    [TestMethod]
    public void AnonymousVisitor_IsToldOnlyManagersCanEdit()
    {
        SignOut();

        var cut = Open();

        StringAssert.Contains(cut.Markup, "Only managers can maintain waivers and policies.");
    }

    [TestMethod]
    public async Task NonManager_OpeningAnExistingDraft_StillSeesNoForm()
    {
        await using var db = NewContext();
        var draft = await AddDocumentAsync(db, status: PolicyDocumentStatus.Draft);
        SignIn(await AddFrontDeskAsync(db));

        var cut = Open(draft.DocumentId);

        StringAssert.Contains(cut.Markup, "Only managers can maintain waivers and policies.");
    }

    [TestMethod]
    public async Task NewDocument_ShowsTheBlankFormWithDefaults()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));

        var cut = Open();

        StringAssert.Contains(cut.Markup, "New waiver or policy");
        Assert.AreEqual("", cut.Find("#name").GetAttribute("value") ?? "");
        Assert.AreEqual("1.0", cut.Find("#version").GetAttribute("value"));
        Assert.AreEqual("12", cut.Find("#months").GetAttribute("value"));
        Assert.IsNull(cut.Find("#name").GetAttribute("disabled"));
        Assert.IsNotNull(cut.Find("#reaccept").GetAttribute("checked"));
        Assert.IsNull(cut.Find("#required").GetAttribute("checked"));
    }

    [TestMethod]
    public async Task Save_ANewDocument_CreatesATrimmedDraft_AndOpensIt()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        SignIn(manager);
        var cut = Open();

        Type(cut, "#name", "  Pool Rules  ");
        Type(cut, "#version", " 2.1 ");
        Type(cut, "#summary", "  Short summary  ");
        Type(cut, "#body", "  Swimmers must shower before entering the pool and follow lifeguard directions.  ");
        Type(cut, "#changes", "  Added a shower rule  ");
        Set(cut, "#kind", "Policy");
        Set(cut, "#audience", "Dependents");
        Set(cut, "#months", "24");
        Set(cut, "#required", true);
        Set(cut, "#reaccept", false);
        Save(cut);

        cut.WaitForAssertion(() => StringAssert.StartsWith(CurrentPath, "/policy-manager/"), Patience);
        await using var check = NewContext();
        var saved = await check.PolicyDocuments.AsNoTracking().SingleAsync();
        Assert.AreEqual("Pool Rules", saved.DocumentType);
        Assert.AreEqual("2.1", saved.Version);
        Assert.AreEqual("Short summary", saved.Summary);
        Assert.AreEqual("Added a shower rule", saved.ChangeSummary);
        Assert.AreEqual(PolicyKind.Policy, saved.Kind);
        Assert.AreEqual(PolicyAudience.Dependents, saved.Audience);
        Assert.AreEqual(24, saved.ValidMonths);
        Assert.IsTrue(saved.RequiredForParticipation);
        Assert.IsFalse(saved.RequiresReacceptance);
        Assert.AreEqual(PolicyDocumentStatus.Draft, saved.Status);
        Assert.AreEqual(manager.UserId, saved.CreatedById);
        Assert.AreEqual($"/policy-manager/{saved.DocumentId}", CurrentPath);
    }

    [TestMethod]
    public async Task Save_WithTheValidityBlank_StoresNoExpiry()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        var cut = Open();
        FillValid(cut);

        Set(cut, "#months", "");
        Save(cut);

        cut.WaitForAssertion(() => StringAssert.StartsWith(CurrentPath, "/policy-manager/"), Patience);
        await using var check = NewContext();
        Assert.IsNull((await check.PolicyDocuments.AsNoTracking().SingleAsync()).ValidMonths);
    }

    [TestMethod]
    [DataRow("A", "1.0", "Swimmers must shower before entering the pool.", "Give the document a name of 2 to 100 characters.")]
    [DataRow("Pool Rules", "", "Swimmers must shower before entering the pool.", "Give the document a version")]
    [DataRow("Pool Rules", "1.0", "Too short", "The document text is too short.")]
    public async Task Save_WithInvalidFields_ShowsTheProblem_AndStaysOnThePage(string name, string version, string body, string expected)
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        var cut = Open();
        Type(cut, "#name", name);
        Type(cut, "#version", version);
        Type(cut, "#body", body);

        Save(cut);

        WaitFor(cut, expected);
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-danger"));
        await using var check = NewContext();
        Assert.AreEqual(0, await check.PolicyDocuments.CountAsync());
    }

    [TestMethod]
    public async Task Save_WithAnOutOfRangeValidity_ShowsTheProblem()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        var cut = Open();
        FillValid(cut);

        Set(cut, "#months", "500");
        Save(cut);

        WaitFor(cut, "A signature can stay valid for 1 to 120 months");
    }

    [TestMethod]
    public async Task Save_WithATooLongSummary_ShowsTheProblem()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        var cut = Open();
        FillValid(cut);

        Type(cut, "#summary", new string('s', 301));
        Save(cut);

        WaitFor(cut, "The summary can be 300 characters at most.");
    }

    [TestMethod]
    public async Task Save_AVersionThatAlreadyExists_IsRefused()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        await AddDocumentAsync(db, "Pool Rules", "1.0", PolicyDocumentStatus.Active);
        var cut = Open();
        FillValid(cut, "Pool Rules", "1.0");

        Save(cut);

        WaitFor(cut, "Pool Rules already has a version 1.0. Choose a different version.");
    }

    [TestMethod]
    public async Task Save_WhenTheDocumentAlreadyHasADraft_IsRefused()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        await AddDocumentAsync(db, "Pool Rules", "1.0", PolicyDocumentStatus.Draft);
        var cut = Open();
        FillValid(cut, "Pool Rules", "2.0");

        Save(cut);

        WaitFor(cut, "Pool Rules already has a draft.");
    }

    [TestMethod]
    public async Task EditingADraft_PrefillsTheFormFromTheDocument()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        var draft = await AddDocumentAsync(db, "Pool Rules", "3.0", PolicyDocumentStatus.Draft, PolicyKind.Policy, PolicyAudience.Everyone,
            required: true, validMonths: 6, requiresReacceptance: false, changeSummary: "New lane rules", summary: "Lane etiquette");

        var cut = Open(draft.DocumentId);

        StringAssert.Contains(cut.Markup, "Edit draft");
        Assert.AreEqual("Pool Rules", cut.Find("#name").GetAttribute("value"));
        Assert.AreEqual("3.0", cut.Find("#version").GetAttribute("value"));
        Assert.AreEqual("6", cut.Find("#months").GetAttribute("value"));
        Assert.AreEqual("Lane etiquette", cut.Find("#summary").GetAttribute("value"));
        Assert.AreEqual("New lane rules", cut.Find("#changes").GetAttribute("value"));
        Assert.IsNull(cut.Find("#name").GetAttribute("disabled"), "a first draft may still be renamed");
        Assert.IsNotNull(cut.Find("#required").GetAttribute("checked"));
        Assert.IsNull(cut.Find("#reaccept").GetAttribute("checked"));
    }

    [TestMethod]
    public async Task EditingADraftOfAnExistingDocument_LocksTheName()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        await AddDocumentAsync(db, "Pool Rules", "1.0", PolicyDocumentStatus.Active);
        var draft = await AddDocumentAsync(db, "Pool Rules", "2.0", PolicyDocumentStatus.Draft);

        var cut = Open(draft.DocumentId);

        Assert.IsNotNull(cut.Find("#name").GetAttribute("disabled"));
    }

    [TestMethod]
    public async Task Save_AnEditedDraft_UpdatesItInPlace_AndStaysOnThePage()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        var draft = await AddDocumentAsync(db, "Pool Rules", "1.0", PolicyDocumentStatus.Draft);
        var cut = Open(draft.DocumentId);

        Type(cut, "#version", "1.1");
        Save(cut);

        WaitFor(cut, "Draft of Pool Rules 1.1 saved.");
        Assert.IsTrue(cut.Find(".alert").ClassList.Contains("alert-success"));
        Assert.IsFalse(CurrentPath.StartsWith("/policy-manager/", StringComparison.Ordinal), "an edit stays on the page");
        await using var check = NewContext();
        var saved = await check.PolicyDocuments.AsNoTracking().SingleAsync();
        Assert.AreEqual("1.1", saved.Version);
        Assert.AreEqual(draft.DocumentId, saved.DocumentId);
    }

    [TestMethod]
    public async Task EditingAPublishedDocument_IsNotAllowed()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        var active = await AddDocumentAsync(db, status: PolicyDocumentStatus.Active);

        var cut = Open(active.DocumentId);

        StringAssert.Contains(cut.Markup, "This document is not a draft, so it can't be edited.");
        Assert.AreEqual(0, cut.FindAll("#name").Count);
    }

    [TestMethod]
    public async Task EditingAnUnknownDocument_IsNotAllowed()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));

        var cut = Open(987654);

        StringAssert.Contains(cut.Markup, "This document is not a draft, so it can't be edited.");
    }

    [TestMethod]
    public async Task Save_WhenTheDraftWasDeletedMeanwhile_ReportsItMissing()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        var draft = await AddDocumentAsync(db, status: PolicyDocumentStatus.Draft);
        var cut = Open(draft.DocumentId);
        await db.PolicyDocuments.ExecuteDeleteAsync();

        Save(cut);

        WaitFor(cut, "That document could not be found.");
    }

    [TestMethod]
    public async Task Save_WhenTheDraftWasPublishedMeanwhile_IsRefused()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        var draft = await AddDocumentAsync(db, status: PolicyDocumentStatus.Draft);
        var cut = Open(draft.DocumentId);
        await db.PolicyDocuments.ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, PolicyDocumentStatus.Active));

        Save(cut);

        WaitFor(cut, "Only drafts can be edited.");
    }

    [TestMethod]
    public async Task Save_WhenTheManagerLostAccessMeanwhile_ShowsTheNotAllowedMessage()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        SignIn(manager);
        var cut = Open();
        FillValid(cut);
        await db.Staff.Where(s => s.UserId == manager.UserId).ExecuteUpdateAsync(u => u.SetProperty(s => s.Role, "Front Desk Associate"));

        Save(cut);

        WaitFor(cut, "Only managers can maintain policy documents.");
    }

    [TestMethod]
    public async Task Save_TheButtonIsEnabledAgainAfterwards()
    {
        await using var db = NewContext();
        SignIn(await AddManagerAsync(db));
        var cut = Open();
        Type(cut, "#name", "A");

        Save(cut);

        WaitFor(cut, "Give the document a name");
        Assert.IsNull(cut.Find("button.btn-primary").GetAttribute("disabled"));
    }
}
