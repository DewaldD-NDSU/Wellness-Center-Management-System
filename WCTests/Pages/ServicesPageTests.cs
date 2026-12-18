using Bunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using WCTests.Accounts;
using WCTests.Attendance;
using WCTests.Infrastructure;
using ServicesPage = Wellness_Center_Management_System.Components.Pages.Services;

namespace WCTests.Pages;

[TestClass]
public sealed class ServicesPageTests : PageTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private IRenderedComponent<ServicesPage> Open()
    {
        var cut = Ctx.Render<ServicesPage>();
        cut.WaitForState(() => !cut.Markup.Contains("Loading services..."), Patience);
        return cut;
    }

    private static void Press(IRenderedComponent<ServicesPage> cut, string exactText) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == exactText).Click())
            .GetAwaiter().GetResult(), Patience);

    private static void PressInRow(IRenderedComponent<ServicesPage> cut, string rowText, string text) =>
        cut.WaitForAssertion(() => cut.InvokeAsync(() => cut.FindAll("tr").Where(r => r.TextContent.Contains(rowText))
            .SelectMany(r => r.QuerySelectorAll("button")).First(b => b.TextContent.Trim() == text).Click()).GetAwaiter().GetResult(), Patience);

    private static void WaitFor(IRenderedComponent<ServicesPage> cut, string text) =>
        cut.WaitForAssertion(() => StringAssert.Contains(cut.Markup, text), Patience);

    private static void WaitForGone(IRenderedComponent<ServicesPage> cut, string text) =>
        cut.WaitForAssertion(() => Assert.IsFalse(cut.Markup.Contains(text), $"'{text}' should be gone"), Patience);

    // The form's inputs have no ids, so each one is found through its label.
    private static void Field(IRenderedComponent<ServicesPage> cut, string label, object value) =>
        cut.InvokeAsync(() => cut.Find("#service-form").QuerySelectorAll("label").First(l => l.TextContent.Trim() == label)
            .NextElementSibling!.Change(value)).GetAwaiter().GetResult();

    private static string? FieldValue(IRenderedComponent<ServicesPage> cut, string label)
    {
        var element = cut.Find("#service-form").QuerySelectorAll("label").First(l => l.TextContent.Trim() == label).NextElementSibling!;
        return element.GetAttribute("value") ?? element.TextContent;
    }

    private static void FillValid(IRenderedComponent<ServicesPage> cut, string name = "Aqua Fit")
    {
        Field(cut, "Service Name", name);
        Field(cut, "Description", "Low-impact water workout");
    }

    private async Task<ServiceCatalog> AddServiceRowAsync(string name = "Yoga", decimal price = 10m, bool available = true, string? qualifications = null,
        int ageMin = 0, int ageMax = ServiceCatalog.NoAgeLimit, int tier = 0)
    {
        await using var db = NewContext();
        var service = new ServiceCatalog { ServiceName = name, Description = "A class", Price = price, AgeMin = ageMin, AgeMax = ageMax, PrerequisiteTier = tier, ProviderQualifications = qualifications, IsAvailable = available };
        db.ServiceCatalogs.Add(service);
        await db.SaveChangesAsync();
        return service;
    }

    [TestMethod]
    public async Task Page_WithNoServices_ShowsTheEmptyState()
    {
        var cut = Open();

        StringAssert.Contains(cut.Markup, "No services have been added yet.");
        Assert.AreEqual(0, cut.FindAll("#service-form").Count);
    }

    [TestMethod]
    public void Page_WhenTheDatabaseFails_ShowsALoadingProblem()
    {
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(new AccountsThrowingFactory());

        var cut = Open();

        StringAssert.Contains(cut.Markup, "There was a problem loading services.");
    }

    [TestMethod]
    public async Task Page_ListsServicesWithSummaryCardsAndDescriptions()
    {
        await AddServiceRowAsync("Zumba", 12.5m, qualifications: "Licensed instructor", ageMin: 13, tier: 2);
        await AddServiceRowAsync("Archery", 40m, available: false, ageMin: 5, ageMax: 12);
        await AddServiceRowAsync("Open Swim");

        var cut = Open();

        var rows = cut.FindAll("tbody tr");
        Assert.AreEqual(3, rows.Count);
        Assert.IsTrue(rows[0].TextContent.Contains("Archery"));
        StringAssert.Contains(rows[0].TextContent, "Ages 5\u201312");
        StringAssert.Contains(rows[0].TextContent, "Not specified");
        StringAssert.Contains(rows[0].TextContent, "Unavailable");
        StringAssert.Contains(rows[0].TextContent, "Make Available");
        StringAssert.Contains(rows[1].TextContent, "All ages");
        StringAssert.Contains(rows[1].TextContent, "Any membership");
        StringAssert.Contains(rows[2].TextContent, "Ages 13 and higher");
        StringAssert.Contains(rows[2].TextContent, "Tier 2 or higher");
        StringAssert.Contains(rows[2].TextContent, "Licensed instructor");
        StringAssert.Contains(rows[2].TextContent, "Make Unavailable");
        StringAssert.Contains(cut.Markup, "dashboard-card attention");
        var cards = cut.FindAll(".dashboard-card h2").Select(h => h.TextContent.Trim()).ToList();
        CollectionAssert.AreEqual(new[] { "3", "2", "1" }, cards);
    }

    [TestMethod]
    public async Task Page_WithEveryServiceAvailable_DoesNotFlagAttention()
    {
        await AddServiceRowAsync("Open Swim");

        var cut = Open();

        Assert.IsFalse(cut.Markup.Contains("dashboard-card attention"));
    }

    [TestMethod]
    public void AddForm_OpensWithDefaults_AndCancelClosesIt()
    {
        var cut = Open();

        Press(cut, "+ Add Service");

        StringAssert.Contains(cut.Markup, "Add New Service");
        Assert.AreEqual("0", FieldValue(cut, "Minimum Age"));
        Assert.AreEqual(ServiceCatalog.NoAgeLimit.ToString(), FieldValue(cut, "Maximum Age"));
        StringAssert.Contains(cut.Find("#service-form").TextContent, "Save Service");

        Press(cut, "Cancel");

        Assert.AreEqual(0, cut.FindAll("#service-form").Count);
    }

    [TestMethod]
    public async Task AddForm_SavesANewService_AndRefreshesTheList()
    {
        var cut = Open();
        Press(cut, "+ Add Service");
        FillValid(cut, "  Aqua Fit  ");
        Field(cut, "Price", "18.75");
        Field(cut, "Minimum Age", "16");
        Field(cut, "Maximum Age", "65");
        Field(cut, "Required Membership Tier", "1");
        Field(cut, "Availability", false);
        Field(cut, "Provider Qualifications", "  Lifeguard certified  ");
        Press(cut, "Save Service");

        WaitFor(cut, "Aqua Fit");
        cut.WaitForAssertion(() => Assert.AreEqual(0, cut.FindAll("#service-form").Count), Patience);
        await using var db = NewContext();
        var saved = await db.ServiceCatalogs.AsNoTracking().SingleAsync();
        Assert.AreEqual("Aqua Fit", saved.ServiceName);
        Assert.AreEqual(18.75m, saved.Price);
        Assert.AreEqual(16, saved.AgeMin);
        Assert.AreEqual(65, saved.AgeMax);
        Assert.AreEqual(1, saved.PrerequisiteTier);
        Assert.IsFalse(saved.IsAvailable);
        Assert.AreEqual("Lifeguard certified", saved.ProviderQualifications);
    }

    [TestMethod]
    public void AddForm_WithoutANameOrDescription_AsksForThem()
    {
        var cut = Open();
        Press(cut, "+ Add Service");

        Press(cut, "Save Service");

        WaitFor(cut, "Please enter a service name and description.");
        StringAssert.Contains(cut.Markup, "validation-message");
    }

    [TestMethod]
    public void AddForm_WithATooShortNameOrLongDescription_ExplainsTheLimits()
    {
        var cut = Open();
        Press(cut, "+ Add Service");
        Field(cut, "Service Name", "A");
        Field(cut, "Description", "Fine description");

        Press(cut, "Save Service");
        WaitFor(cut, "Service name must be 2-100 characters and description 2-500 characters.");

        Field(cut, "Service Name", "Fine name");
        Field(cut, "Description", new string('d', 501));
        Press(cut, "Save Service");
        WaitFor(cut, "description 2-500 characters");
    }

    [TestMethod]
    public void AddForm_WithOverlongQualifications_IsRefused()
    {
        var cut = Open();
        Press(cut, "+ Add Service");
        FillValid(cut);
        Field(cut, "Provider Qualifications", new string('q', 501));

        Press(cut, "Save Service");

        WaitFor(cut, "Provider qualifications cannot exceed 500 characters.");
    }

    [TestMethod]
    public void AddForm_WithAnInvalidPrice_IsRefused()
    {
        var cut = Open();
        Press(cut, "+ Add Service");
        FillValid(cut);
        Field(cut, "Price", "-5");

        Press(cut, "Save Service");
        WaitFor(cut, "Please enter a valid service price.");

        Field(cut, "Price", "2000000");
        Press(cut, "Save Service");
        WaitFor(cut, "Please enter a valid service price.");
    }

    [TestMethod]
    public void AddForm_WithAnInvalidAgeRange_IsRefused()
    {
        var cut = Open();
        Press(cut, "+ Add Service");
        FillValid(cut);

        Field(cut, "Minimum Age", "-1");
        Press(cut, "Save Service");
        WaitFor(cut, "Please enter a valid age range.");

        Field(cut, "Minimum Age", "30");
        Field(cut, "Maximum Age", "20");
        Press(cut, "Save Service");
        WaitFor(cut, "Please enter a valid age range.");

        Field(cut, "Minimum Age", "0");
        Field(cut, "Maximum Age", "150");
        Press(cut, "Save Service");
        WaitFor(cut, "Please enter a valid age range.");
    }

    [TestMethod]
    public void AddForm_WithANegativeTier_IsRefused()
    {
        var cut = Open();
        Press(cut, "+ Add Service");
        FillValid(cut);
        Field(cut, "Required Membership Tier", "-2");

        Press(cut, "Save Service");

        WaitFor(cut, "Membership tier cannot be negative.");
    }

    [TestMethod]
    public async Task AddForm_WhenSavingFails_ShowsAProblemAndKeepsTheForm()
    {
        var faulty = new FaultyFactory(Factory);
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(faulty);
        var cut = Open();
        Press(cut, "+ Add Service");
        FillValid(cut);
        faulty.Fault = new InvalidOperationException("boom");

        Press(cut, "Save Service");

        WaitFor(cut, "There was a problem saving the service.");
        Assert.AreEqual(1, cut.FindAll("#service-form").Count);
        await using var db = NewContext();
        Assert.AreEqual(0, await db.ServiceCatalogs.CountAsync());
    }

    [TestMethod]
    public async Task EditForm_PrefillsTheRow_AndSavesChanges()
    {
        await AddServiceRowAsync("Yoga", 10m, qualifications: "Certified", ageMin: 13, tier: 1);
        var cut = Open();

        PressInRow(cut, "Yoga", "Edit");

        StringAssert.Contains(cut.Markup, "Edit Service");
        Assert.AreEqual("Yoga", FieldValue(cut, "Service Name"));
        Assert.AreEqual("13", FieldValue(cut, "Minimum Age"));
        Assert.AreEqual("1", FieldValue(cut, "Required Membership Tier"));
        StringAssert.Contains(cut.Find("#service-form").TextContent, "Save Changes");

        Field(cut, "Service Name", "Hot Yoga");
        Field(cut, "Provider Qualifications", " ");
        Press(cut, "Save Changes");

        cut.WaitForAssertion(() => Assert.AreEqual(0, cut.FindAll("#service-form").Count), Patience);
        WaitFor(cut, "Hot Yoga");
        await using var db = NewContext();
        var saved = await db.ServiceCatalogs.AsNoTracking().SingleAsync();
        Assert.AreEqual("Hot Yoga", saved.ServiceName);
        Assert.IsTrue(string.IsNullOrEmpty(saved.ProviderQualifications));
    }

    [TestMethod]
    public async Task EditForm_ForAServiceDeletedMeanwhile_SaysItCouldNotBeFound()
    {
        await AddServiceRowAsync("Yoga");
        var cut = Open();
        PressInRow(cut, "Yoga", "Edit");
        await using (var db = NewContext())
        {
            await db.ServiceCatalogs.ExecuteDeleteAsync();
        }

        Press(cut, "Save Changes");

        WaitFor(cut, "Service could not be found.");
    }

    [TestMethod]
    public async Task EditForm_ThenCancel_DiscardsChanges()
    {
        await AddServiceRowAsync("Yoga");
        var cut = Open();
        PressInRow(cut, "Yoga", "Edit");
        Field(cut, "Service Name", "Changed");

        Press(cut, "Cancel");

        Assert.AreEqual(0, cut.FindAll("#service-form").Count);
        StringAssert.Contains(cut.Markup, "Yoga");
        Assert.IsFalse(cut.Markup.Contains("Changed"));
    }

    [TestMethod]
    public async Task OpeningTheAddFormAfterEditing_StartsFresh_AndClearsOldErrors()
    {
        await AddServiceRowAsync("Yoga");
        var cut = Open();
        PressInRow(cut, "Yoga", "Edit");
        Field(cut, "Service Name", " ");
        Press(cut, "Save Changes");
        WaitFor(cut, "Please enter a service name and description.");

        Press(cut, "+ Add Service");

        StringAssert.Contains(cut.Markup, "Add New Service");
        Assert.IsFalse(cut.Markup.Contains("Please enter a service name"));
        Assert.AreEqual(string.Empty, FieldValue(cut, "Service Name") ?? string.Empty);
    }

    [TestMethod]
    public async Task Toggle_FlipsAvailabilityBothWays()
    {
        await AddServiceRowAsync("Yoga");
        var cut = Open();

        PressInRow(cut, "Yoga", "Make Unavailable");
        WaitFor(cut, "Make Available");
        await using (var db = NewContext())
        {
            Assert.IsFalse((await db.ServiceCatalogs.AsNoTracking().SingleAsync()).IsAvailable);
        }

        PressInRow(cut, "Yoga", "Make Available");
        WaitFor(cut, "Make Unavailable");
    }

    [TestMethod]
    public async Task Toggle_ForAServiceThatIsGone_JustRefreshes()
    {
        await AddServiceRowAsync("Yoga");
        var cut = Open();
        await using (var db = NewContext())
        {
            await db.ServiceCatalogs.ExecuteDeleteAsync();
        }

        PressInRow(cut, "Yoga", "Make Unavailable");

        WaitFor(cut, "No services have been added yet.");
    }

    [TestMethod]
    public async Task Toggle_WhenSavingFails_ShowsAProblem()
    {
        await AddServiceRowAsync("Yoga");
        var faulty = new FaultyFactory(Factory);
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(faulty);
        var cut = Open();
        faulty.Fault = new DbUpdateException("fail");

        PressInRow(cut, "Yoga", "Make Unavailable");

        WaitFor(cut, "There was a problem changing the service's availability.");
        StringAssert.Contains(cut.Markup, "alert-danger");
    }

    [TestMethod]
    public async Task Delete_RemovesAnUnusedService()
    {
        await AddServiceRowAsync("Yoga");
        await AddServiceRowAsync("Pilates");
        var cut = Open();

        PressInRow(cut, "Yoga", "Delete");

        WaitForGone(cut, "Yoga");
        StringAssert.Contains(cut.Markup, "Pilates");
        await using var db = NewContext();
        Assert.AreEqual(1, await db.ServiceCatalogs.CountAsync());
    }

    [TestMethod]
    public async Task Delete_ForAServiceThatIsGone_JustRefreshes()
    {
        await AddServiceRowAsync("Yoga");
        var cut = Open();
        await using (var db = NewContext())
        {
            await db.ServiceCatalogs.ExecuteDeleteAsync();
        }

        PressInRow(cut, "Yoga", "Delete");

        WaitFor(cut, "No services have been added yet.");
    }

    [TestMethod]
    public async Task Delete_OfAServiceInUse_ExplainsWhyAndKeepsIt()
    {
        var service = await AddServiceRowAsync("Yoga");
        var faulty = new FaultyFactory(Factory);
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(faulty);
        var cut = Open();
        faulty.Fault = new DbUpdateException("constraint");

        PressInRow(cut, "Yoga", "Delete");

        WaitFor(cut, "This service cannot be deleted because it may have scheduled sessions or related records.");
        await using var check = NewContext();
        Assert.AreEqual(1, await check.ServiceCatalogs.CountAsync());
    }

    [TestMethod]
    public async Task Delete_WhenTheDatabaseFailsUnexpectedly_ShowsAGenericProblem()
    {
        await AddServiceRowAsync("Yoga");
        var faulty = new FaultyFactory(Factory);
        Ctx.Services.AddSingleton<IDbContextFactory<WellnessCenterContext>>(faulty);
        var cut = Open();
        faulty.Fault = new InvalidOperationException("boom");

        PressInRow(cut, "Yoga", "Delete");

        WaitFor(cut, "There was a problem deleting the service.");
    }
}
