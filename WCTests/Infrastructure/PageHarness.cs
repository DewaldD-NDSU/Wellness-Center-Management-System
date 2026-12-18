using System.Reflection;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using WCTests.Data;

namespace WCTests.Infrastructure;

// Shared plumbing for the tests that drive every page against the development sample data: finds the components, supplies route
// parameters from real rows, renders a component with the cascading HttpContext and waits for its data to load.
public abstract class PageHarness : PageTestBase
{
    protected static readonly Assembly WebAssembly = typeof(User).Assembly;

    protected static IEnumerable<Type> RoutablePages() => WebAssembly.GetTypes()
        .Where(t => typeof(IComponent).IsAssignableFrom(t) && t.GetCustomAttributes<RouteAttribute>().Any())
        .OrderBy(t => t.Name);

    // Every component of the site that can be rendered on its own: the pages, the tab bodies hosted by the hub pages, the layout parts.
    protected static IEnumerable<Type> AllComponents() => WebAssembly.GetTypes()
        .Where(t => typeof(IComponent).IsAssignableFrom(t) && !t.IsAbstract && !t.IsGenericTypeDefinition && !t.IsNested
                    && t.Namespace != null && t.Namespace.StartsWith("Wellness_Center_Management_System.Components")
                    && t.Name is not ("App" or "Routes" or "ReconnectModal" or "CardForm" or "HubTabs" or "ReportFilters" or "ReportViewer" or "PlanCards" or "AssessmentPanel") && !t.Name.StartsWith('<'))
        .OrderBy(t => t.Name);

    protected async Task SeedAsync()
    {
        await using var db = NewContext();
        SeedData.Initialize(DataTestData.SeedProvider(db));
    }

    protected static Type ReportKindType => WebAssembly.GetTypes().First(t => t.IsEnum && t.Name == "ReportKind");

    protected static async Task<Dictionary<string, object>> ParametersAsync(WellnessCenterContext db) => new()
    {
        ["SessionId"] = await db.ProgramSessions.IgnoreQueryFilters().OrderBy(s => s.SessionId).Select(s => s.SessionId).FirstAsync(),
        ["TicketId"] = await db.MaintenanceTickets.OrderBy(t => t.TicketId).Select(t => t.TicketId).FirstAsync(),
        ["DocumentId"] = await db.PolicyDocuments.OrderBy(d => d.DocumentId).Select(d => d.DocumentId).FirstAsync(),
        ["TransactionId"] = await db.BillingRecords.OrderBy(b => b.TransactionId).Select(b => b.TransactionId).FirstAsync(),
        ["TrainerId"] = await db.Staff.Where(s => s.Role.Contains("Trainer")).OrderBy(s => s.UserId).Select(s => s.UserId).FirstAsync(),
        ["KindName"] = Enum.GetNames(ReportKindType).First(),
        ["Body"] = (RenderFragment)(b => b.AddContent(0, "page body"))
    };

    // The same page can behave differently for different route values (every report kind has its own body).
    protected static IEnumerable<Dictionary<string, object>> Variants(Type page, Dictionary<string, object> values)
    {
        if (page.Name == "ReportRunner")
        {
            foreach (var kind in Enum.GetNames(ReportKindType))
                yield return new Dictionary<string, object>(values) { ["KindName"] = kind };
            yield return new Dictionary<string, object>(values) { ["KindName"] = "not-a-report" };
        }
        else
        {
            yield return values;
        }
    }

    protected IRenderedComponent<ContainerFragment> Render(Type component, Dictionary<string, object> values)
    {
        var parameters = component.GetProperties()
            .Where(p => p.GetCustomAttribute<ParameterAttribute>() != null && values.ContainsKey(p.Name))
            .ToDictionary(p => p.Name, p => values[p.Name]);
        var cut = Ctx.Render<ContainerFragment>(p => p.Add(c => c.Content, (RenderFragment)(builder =>
        {
            builder.OpenComponent<CascadingValue<HttpContext>>(0);
            builder.AddAttribute(1, "Value", HttpContext);
            builder.AddAttribute(2, "ChildContent", (RenderFragment)(inner =>
            {
                inner.OpenComponent(0, component);
                var sequence = 1;
                foreach (var (name, value) in parameters)
                    inner.AddAttribute(sequence++, name, value);
                inner.CloseComponent();
            }));
            builder.CloseComponent();
        })));
        WaitForLoaded(cut);
        return cut;
    }

    protected static void WaitForLoaded<T>(IRenderedComponent<T> cut) where T : IComponent
    {
        try { cut.WaitForState(() => !cut.Markup.Contains("Loading"), TimeSpan.FromSeconds(8)); }
        catch (Exception ex) when (ex.GetType().Name.StartsWith("Wait")) { }
    }

    // A fresh bUnit context for the next component; the user is signed in again because the context owns the auth state.
    protected void ResetContext(User? user)
    {
        try { DisposePageContext(); } catch (Exception) { }
        InitializePageContext();
        if (user is null) SignOut(); else SignIn(user);
    }

    protected async Task<List<User?>> UsersAsync(WellnessCenterContext db, int members)
    {
        var users = new List<User?> { null };
        users.AddRange(await db.Staff.AsNoTracking().OrderBy(s => s.UserId).ToListAsync());
        users.AddRange(await db.Members.AsNoTracking().OrderBy(m => m.UserId).Take(members).ToListAsync());
        users.AddRange(await db.HouseholdAccounts.AsNoTracking().ToListAsync());
        return users;
    }
}

// A trivial host component so the harness can render an arbitrary RenderFragment.
public sealed class ContainerFragment : ComponentBase
{
    [Parameter] public RenderFragment? Content { get; set; }

    protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder) => builder.AddContent(0, Content);
}
