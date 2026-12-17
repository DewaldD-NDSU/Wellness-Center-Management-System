using System.Text.RegularExpressions;
using Wellness_Center_Management_System.Services;

namespace WCTests.Accounts;

[TestClass]
public sealed class AccountEmailTests
{
    [TestMethod]
    public void ForDependent_BuildsReadableAddressWithHouseholdAndSuffix()
    {
        var email = AccountEmail.ForDependent("Blake Smith", 4);

        StringAssert.Matches(email, new Regex(@"^blake\.smith\.h4\.[0-9a-f]{6}@dependents\.wellness\.local$"));
    }

    [TestMethod]
    [DataRow("  O'Brien-Jones!! ", "o.brien.jones")]
    [DataRow("A   B", "a.b")]
    [DataRow("--Al", "al")]
    [DataRow("Agent 007", "agent.007")]
    [DataRow("Zoë Lee", "zo.lee")]
    [DataRow("UPPER", "upper")]
    public void ForDependent_TurnsNamesIntoLowercaseDotSeparatedSlugs(string name, string expectedLocal)
    {
        var email = AccountEmail.ForDependent(name, 1);

        StringAssert.StartsWith(email, expectedLocal + ".h1.");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("!!!")]
    [DataRow("éé")]
    public void ForDependent_NameWithNoUsableCharacters_FallsBackToDependent(string name)
    {
        StringAssert.StartsWith(AccountEmail.ForDependent(name, 9), "dependent.h9.");
    }

    [TestMethod]
    public void ForDependent_LongName_IsCutToFortyCharacters()
    {
        var email = AccountEmail.ForDependent(new string('a', 60), 2);

        StringAssert.StartsWith(email, new string('a', 40) + ".h2.");
    }

    [TestMethod]
    public void ForDependent_CutThatEndsOnADot_DropsTheTrailingDot()
    {
        var email = AccountEmail.ForDependent(new string('a', 39) + " bbb", 2);

        StringAssert.StartsWith(email, new string('a', 39) + ".h2.");
    }

    [TestMethod]
    public void ForDependent_SameNameTwice_GivesDifferentAddresses()
    {
        Assert.AreNotEqual(AccountEmail.ForDependent("Sam Lee", 3), AccountEmail.ForDependent("Sam Lee", 3));
    }

    [TestMethod]
    public void ForDependent_ResultIsRecognisedAsPlaceholder()
    {
        Assert.IsTrue(AccountEmail.IsPlaceholder(AccountEmail.ForDependent("Sam Lee", 3)));
    }

    [TestMethod]
    [DataRow("kid@dependents.wellness.local", true)]
    [DataRow("KID@DEPENDENTS.WELLNESS.LOCAL", true)]
    [DataRow("kid@household.invalid", true)]
    [DataRow("kid@HOUSEHOLD.INVALID", true)]
    [DataRow("kid@gmail.com", false)]
    [DataRow("kid@notdependents.wellness.local", false)]
    [DataRow("dependents.wellness.local", false)]
    [DataRow("", false)]
    [DataRow(null, false)]
    public void IsPlaceholder_RecognisesBothPlaceholderDomains(string? email, bool expected)
    {
        Assert.AreEqual(expected, AccountEmail.IsPlaceholder(email));
    }

    [TestMethod]
    public void Display_PlaceholderEmail_ShowsNoEmailNote()
    {
        Assert.AreEqual("No email (dependent)", AccountEmail.Display("kid@dependents.wellness.local"));
        Assert.AreEqual("No email (dependent)", AccountEmail.Display("kid@household.invalid"));
    }

    [TestMethod]
    public void Display_RealEmail_IsShownAsIs()
    {
        Assert.AreEqual("pat@example.com", AccountEmail.Display("pat@example.com"));
    }

    [TestMethod]
    public void Display_NullEmail_IsEmptyText()
    {
        Assert.AreEqual(string.Empty, AccountEmail.Display(null));
    }
}
