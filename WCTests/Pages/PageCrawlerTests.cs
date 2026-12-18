using AngleSharp.Dom;
using Bunit;
using Wellness_Center_Management_System.Models;
using WCTests.Infrastructure;

namespace WCTests.Pages;

// A deeper sweep than PageInteractionTests: every pass fills the forms with values that pass validation, then presses a different button each time,
// so the multi-step flows (open a form, save it, edit the saved row, delete it) are walked rather than only the first screen.
[TestClass]
public sealed class PageCrawlerTests : PageHarness
{
    private const int Actions = 70;

    private static string TextFor(string key, int pass) => key switch
    {
        _ when key.Contains("email") => $"crawler{pass}@example.com",
        _ when key.Contains("phone") || key.Contains("contact") && key.Contains("number") => "701-555-0100",
        _ when key.Contains("password") || key.Contains("confirm") || key.Contains("current") || key.Contains("new") && key.Length < 6 => "Str0ng!Password1",
        _ when key.Contains("card") || key.Contains("number") => "4242 4242 4242 4242",
        _ when key.Contains("cvc") => "123",
        _ when key.Contains("reason") || key.Contains("description") || key.Contains("message") || key.Contains("body") || key.Contains("detail") || key.Contains("note")
            => $"A reasonably long text that satisfies the validation rules, pass {pass}.",
        _ when key.Contains("url") || key.Contains("link") => "https://example.com/page",
        _ => $"Crawler value {pass}"
    };

    private static void Fill(IRenderedComponent<ContainerFragment> cut, int pass)
    {
        var index = 0;
        foreach (var input in cut.FindAll("input, select, textarea"))
        {
            index++;
            try
            {
                if (input.HasAttribute("disabled") || input.HasAttribute("readonly")) continue;
                var key = ((input.GetAttribute("id") ?? "") + (input.GetAttribute("name") ?? "") + (input.GetAttribute("aria-label") ?? "")).ToLowerInvariant();

                if (input.TagName.Equals("SELECT", StringComparison.OrdinalIgnoreCase))
                {
                    var options = input.QuerySelectorAll("option").Select(o => o.GetAttribute("value") ?? o.TextContent).ToList();
                    var usable = options.Where(o => !string.IsNullOrWhiteSpace(o)).ToList();
                    if (usable.Count > 0) input.Change(usable[(pass + index) % usable.Count]);
                    else if (options.Count > 0) input.Change(options[0]);
                    continue;
                }

                switch (input.GetAttribute("type")?.ToLowerInvariant())
                {
                    case "checkbox":
                        input.Change((pass + index) % 2 == 0);
                        break;
                    case "radio":
                        if (index % 3 == pass % 3) input.Change(true);
                        break;
                    case "number":
                        input.Change(key.Contains("month") ? "12" : key.Contains("year") ? (DateTime.Today.Year + 2).ToString()
                            : key.Contains("age") ? "30" : key.Contains("fee") || key.Contains("price") || key.Contains("amount") ? "25"
                            : pass % 4 == 3 ? "0" : "6");
                        break;
                    case "date":
                        input.Change(DateTime.Today.AddDays(pass % 2 == 0 ? 3 + pass : -20).ToString("yyyy-MM-dd"));
                        break;
                    case "time":
                        input.Change(pass % 2 == 0 ? "10:00" : "14:30");
                        break;
                    case "datetime-local":
                        input.Change(DateTime.Today.AddDays(2 + pass).AddHours(10).ToString("yyyy-MM-ddTHH:mm"));
                        break;
                    case "month":
                        input.Change(DateTime.Today.ToString("yyyy-MM"));
                        break;
                    case "file":
                    case "hidden":
                    case "submit":
                    case "button":
                    case "range":
                    case "color":
                        break;
                    default:
                        input.Change(TextFor(key, pass));
                        break;
                }
            }
            catch (Exception) { }
        }
    }

    private static bool IsStale(Exception ex) =>
        ex.GetType().Name is "UnknownEventHandlerIdException" or "MissingEventHandlerException" or "InvalidOperationException";

    private static string Describe(Type component, User user, string what, Exception ex) =>
        $"[{user.Email}] {component.Name} ({what}): {ex.GetType().Name} {ex.Message.Split('\n')[0]} @ " +
        ((ex.InnerException ?? ex).StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Wellness_Center") || l.Contains("Wellness Center"))?.Trim() ?? "");

    private async Task<List<string>> CrawlAsync(Type component, Dictionary<string, object> values, User user, int pass)
    {
        var failures = new List<string>();
        ResetContext(user);
        try
        {
            var cut = Render(component, values);
            for (var action = 0; action < Actions; action++)
            {
                if (action % 3 == 0) Fill(cut, pass + action);

                var buttons = cut.FindAll("button:not([disabled]), a[role='button'], input[type='submit']")
                    .Where(b => b.GetAttribute("type") != "reset").ToList();
                var forms = cut.FindAll("form");
                var targets = buttons.Count + forms.Count;
                if (targets == 0) break;

                // A different stride per pass so the passes press the buttons in different orders.
                var pick = (action * (3 + 2 * (pass % 4)) + pass) % targets;
                try
                {
                    if (pick < buttons.Count) buttons[pick].Click();
                    else forms[pick - buttons.Count].Submit();
                }
                catch (Exception ex) when (!IsStale(ex)) { failures.Add(Describe(component, user, "action", ex)); }
                catch (Exception) { }

                await Task.Delay(30);
                WaitForLoaded(cut);
                _ = cut.Markup;
            }
        }
        catch (Exception ex) when (!IsStale(ex))
        {
            failures.Add(Describe(component, user, "crawl", ex));
        }
        catch (Exception) { }
        return failures;
    }

    private async Task RunAsync(Func<User, bool> pick, int take, int pass)
    {
        await SeedAsync();
        await using var db = NewContext();
        var values = await ParametersAsync(db);
        var users = (await UsersAsync(db, members: 12)).OfType<User>().Where(pick).Take(take).ToList();
        var failures = new List<string>();
        foreach (var user in users)
            foreach (var component in AllComponents())
                foreach (var variant in Variants(component, values))
                    failures.AddRange(await CrawlAsync(component, variant, user, pass));

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures.Distinct().Take(60)));
    }

    [TestMethod]
    public Task Administrator_Crawl() => RunAsync(u => u is Staff s && s.Email == "admin@example.com", 1, 0);

    [TestMethod]
    public Task Manager_Crawl() => RunAsync(u => u is Staff s && s.Email == "manager@example.com", 1, 1);

    [TestMethod]
    public Task Manager_CrawlAgain() => RunAsync(u => u is Staff s && s.Email == "manager@example.com", 1, 2);

    [TestMethod]
    public Task FrontDeskAndInstructors_Crawl() => RunAsync(u => u is Staff s && s.Role is "Front Desk Associate" or "Fitness Instructor" or "Youth Instructor", 3, 3);

    [TestMethod]
    public Task TrainerAndMaintenance_Crawl() => RunAsync(u => u is Staff s && s.Role is "Personal Trainer" or "Maintenance Technician" or "Strength Trainer", 3, 4);

    [TestMethod]
    public Task Members_Crawl() => RunAsync(u => u is Member, 3, 5);

    [TestMethod]
    public Task Households_Crawl() => RunAsync(u => u is HouseholdAccount, 2, 6);
}
