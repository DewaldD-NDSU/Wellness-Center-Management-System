using Wellness_Center_Management_System.Models;
using WCTests.Infrastructure;

namespace WCTests.Pages;

// Renders every component as each kind of signed-in user (and as an anonymous visitor) against the development sample data.
// A component that throws while rendering or loading is reported together with the user that triggered it.
[TestClass]
public sealed class PageSmokeTests : PageHarness
{
    [TestMethod]
    public async Task EveryComponent_RendersForEachKindOfUser_WithoutThrowing()
    {
        await SeedAsync();
        await using var db = NewContext();
        var values = await ParametersAsync(db);
        var users = await UsersAsync(db, members: 6);

        var failures = new List<string>();
        foreach (var user in users)
        {
            foreach (var component in AllComponents())
            {
                foreach (var variant in Variants(component, values))
                {
                    ResetContext(user);
                    try
                    {
                        var cut = Render(component, variant);
                        await Task.Delay(30);
                        _ = cut.Markup;
                    }
                    catch (Exception ex)
                    {
                        failures.Add($"[{user?.Email ?? "anonymous"}] {component.Name}: {ex.GetType().Name} {ex.Message.Split('\n')[0]}");
                    }
                }
            }
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures.Distinct().Take(60)));
    }
}
