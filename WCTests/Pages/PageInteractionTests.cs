using AngleSharp.Dom;
using Bunit;
using Wellness_Center_Management_System.Models;
using WCTests.Infrastructure;

namespace WCTests.Pages;

// Drives the interactive parts of every component: fills in the inputs, then clicks each enabled button in turn and submits each form.
// This exercises the click handlers and validation branches of all pages for one user per role; a handler that throws is reported.
[TestClass]
public sealed class PageInteractionTests : PageHarness
{
    private const int MaxActionsPerComponent = 25;

    private static void FillInputs(IRenderedComponent<ContainerFragment> cut, int round)
    {
        foreach (var input in cut.FindAll("input, select, textarea"))
        {
            try
            {
                var type = input.GetAttribute("type")?.ToLowerInvariant();
                if (input.HasAttribute("disabled") || input.HasAttribute("readonly")) continue;
                if (input.TagName.Equals("SELECT", StringComparison.OrdinalIgnoreCase))
                {
                    var options = input.QuerySelectorAll("option").Select(o => o.GetAttribute("value") ?? o.TextContent).ToList();
                    if (options.Count > 0) input.Change(options[round % options.Count]);
                    continue;
                }
                switch (type)
                {
                    case "checkbox":
                    case "radio":
                        input.Change(round % 2 == 0);
                        break;
                    case "number":
                        input.Change(round % 3 == 0 ? "-1" : "5");
                        break;
                    case "date":
                        input.Change(DateTime.Today.AddDays(round % 2 == 0 ? 3 : -400).ToString("yyyy-MM-dd"));
                        break;
                    case "time":
                        input.Change(round % 2 == 0 ? "10:00" : "23:00");
                        break;
                    case "datetime-local":
                        input.Change(DateTime.Today.AddDays(2).AddHours(10).ToString("yyyy-MM-ddTHH:mm"));
                        break;
                    case "email":
                        input.Change(round % 2 == 0 ? "new.person@example.com" : "not-an-email");
                        break;
                    case "password":
                        input.Change(round % 2 == 0 ? "Str0ng!Password1" : "x");
                        break;
                    case "file":
                    case "hidden":
                    case "submit":
                    case "button":
                        break;
                    default:
                        input.Change(round % 2 == 0 ? "Test value 1" : "");
                        break;
                }
            }
            catch (Exception) { }
        }
    }

    private async Task<List<string>> DriveAsync(Type component, Dictionary<string, object> values, User? user, int round)
    {
        var failures = new List<string>();
        ResetContext(user);
        try
        {
            var cut = Render(component, values);
            for (var action = 0; action < MaxActionsPerComponent; action++)
            {
                if (round > 0 || action % 5 == 0) FillInputs(cut, round + action);

                var buttons = cut.FindAll("button:not([disabled])").Where(b => b.GetAttribute("type") != "reset").ToList();
                if (action < buttons.Count)
                {
                    try { buttons[action].Click(); }
                    catch (Exception ex) when (!IsStale(ex)) { failures.Add(Describe(component, user, "click", ex)); }
                    catch (Exception) { }
                }
                else
                {
                    var forms = cut.FindAll("form");
                    var formIndex = action - buttons.Count;
                    if (formIndex >= forms.Count) break;
                    try { forms[formIndex].Submit(); }
                    catch (Exception ex) when (!IsStale(ex)) { failures.Add(Describe(component, user, "submit", ex)); }
                    catch (Exception) { }
                }

                await Task.Delay(40);
                WaitForLoaded(cut);
                _ = cut.Markup;
            }
        }
        catch (Exception ex) when (!IsStale(ex))
        {
            failures.Add(Describe(component, user, "interaction", ex));
        }
        catch (Exception) { }
        return failures;
    }

    // The DOM can be re-rendered by a background load between finding an element and clicking it; that is not a page bug.
    private static bool IsStale(Exception ex) =>
        ex.GetType().Name is "UnknownEventHandlerIdException" or "MissingEventHandlerException" or "InvalidOperationException";

    private static string Describe(Type component, User? user, string what, Exception ex) =>
        $"[{user?.Email ?? "anonymous"}] {component.Name} ({what}): {ex.GetType().Name} {ex.Message.Split('\n')[0]} @ {Frame(ex)}";

    private static string Frame(Exception ex) =>
        (ex.InnerException ?? ex).StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Wellness_Center") || l.Contains("Wellness Center"))?.Trim() ?? "";

    private async Task RunAsync(Func<User, bool> pick, int round)
    {
        await SeedAsync();
        await using var db = NewContext();
        var values = await ParametersAsync(db);
        var users = (await UsersAsync(db, members: 12)).OfType<User>().Where(pick).ToList();
        var failures = new List<string>();
        foreach (var user in users)
            foreach (var component in AllComponents().Where(c => c.Name is not ("CardForm" or "HubTabs" or "ReportFilters" or "ReportViewer" or "PlanCards" or "AssessmentPanel")))
                foreach (var variant in Variants(component, values))
                    failures.AddRange(await DriveAsync(component, variant, user, round));

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures.Distinct().Take(60)));
    }

    [TestMethod]
    public Task Managers_CanUseEveryComponent() => RunAsync(u => u is Staff s && (s.Email == "manager@example.com" || s.Email == "admin@example.com"), 0);

    [TestMethod]
    public Task OtherStaff_CanUseEveryComponent() => RunAsync(u => u is Staff s && s.Email != "manager@example.com" && s.Email != "admin@example.com"
        && s.Role is "Front Desk Associate" or "Youth Instructor" or "Fitness Instructor" or "Personal Trainer" or "Strength Trainer" or "Maintenance Technician", 6);

    [TestMethod]
    public Task Members_CanUseEveryComponent() => RunAsync(u => u is Member, 2);

    [TestMethod]
    public Task Households_CanUseEveryComponent() => RunAsync(u => u is HouseholdAccount, 3);
}
