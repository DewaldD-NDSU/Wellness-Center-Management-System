using Wellness_Center_Management_System.Components.Pages;
using Wellness_Center_Management_System.Services.Payments;

namespace WCTests.Data;

// CardEntry holds card fields only while a form is open and wipes the sensitive ones once the gateway has been called.
[TestClass]
public sealed class CardEntryTests
{
    [TestMethod]
    public void New_StartsEmptyWithAnExpiryTwoYearsOut()
    {
        var card = new CardEntry();

        Assert.AreEqual(string.Empty, card.Holder);
        Assert.AreEqual(string.Empty, card.Number);
        Assert.AreEqual(string.Empty, card.Cvc);
        Assert.AreEqual(12, card.Month);
        Assert.AreEqual(DateTime.Today.Year + 2, card.Year);
    }

    [TestMethod]
    public void ToDetails_CopiesEveryField()
    {
        var card = new CardEntry { Holder = "Avery Johnson", Number = "4242424242424242", Month = 7, Year = 2031, Cvc = "999" };

        var details = card.ToDetails();

        Assert.AreEqual("4242424242424242", details.Number);
        Assert.AreEqual("Avery Johnson", details.Holder);
        Assert.AreEqual(7, details.ExpiryMonth);
        Assert.AreEqual(2031, details.ExpiryYear);
        Assert.AreEqual("999", details.SecurityCode);
    }

    [TestMethod]
    public void ToDetails_IsASnapshot_LaterChangesAndClearDoNotAffectIt()
    {
        var card = new CardEntry { Holder = "A", Number = "4111111111111111", Cvc = "123" };
        var details = card.ToDetails();

        card.Clear();

        Assert.AreEqual("4111111111111111", details.Number);
        Assert.AreEqual("123", details.SecurityCode);
    }

    [TestMethod]
    public void Fill_SetsNumberAndDefaultExpiryAndCvcButKeepsTheHolder()
    {
        var card = new CardEntry { Holder = "Keep Me", Month = 3, Year = 2020, Cvc = "000" };

        card.Fill("4242424242424242");

        Assert.AreEqual("4242424242424242", card.Number);
        Assert.AreEqual(12, card.Month);
        Assert.AreEqual(DateTime.Today.Year + 2, card.Year);
        Assert.AreEqual("123", card.Cvc);
        Assert.AreEqual("Keep Me", card.Holder);
    }

    [TestMethod]
    public void Clear_WipesNumberAndCvcOnly()
    {
        var card = new CardEntry { Holder = "Avery", Number = "4242424242424242", Month = 5, Year = 2030, Cvc = "321" };

        card.Clear();

        Assert.AreEqual(string.Empty, card.Number);
        Assert.AreEqual(string.Empty, card.Cvc);
        Assert.AreEqual("Avery", card.Holder);
        Assert.AreEqual(5, card.Month);
        Assert.AreEqual(2030, card.Year);
    }

    [TestMethod]
    public void Reset_WithAHolder_ClearsTheCardAndSetsTheHolder()
    {
        var card = new CardEntry { Holder = "Old", Number = "4242424242424242", Cvc = "321" };

        card.Reset("New Holder");

        Assert.AreEqual("New Holder", card.Holder);
        Assert.AreEqual(string.Empty, card.Number);
        Assert.AreEqual(string.Empty, card.Cvc);
    }

    [TestMethod]
    public void Reset_WithoutAHolder_BlanksTheHolderToo()
    {
        var card = new CardEntry { Holder = "Old", Number = "4242424242424242", Cvc = "321" };

        card.Reset();

        Assert.AreEqual(string.Empty, card.Holder);
        Assert.AreEqual(string.Empty, card.Number);
        Assert.AreEqual(string.Empty, card.Cvc);
    }
}
