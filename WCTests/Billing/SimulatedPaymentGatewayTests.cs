using Wellness_Center_Management_System.Services.Payments;

namespace WCTests.Billing;

[TestClass]
public sealed class SimulatedPaymentGatewayTests
{
    private readonly SimulatedPaymentGateway gateway = new();

    private static CardDetails Card(
        string number = "4242424242424242", string holder = "Pat Member", int? month = null, int? year = null, string code = "123") =>
        new(number, holder, month ?? 12, year ?? DateTime.Now.Year + 2, code);

    private async Task AssertInvalidAsync(CardDetails card, string expectedError)
    {
        var result = await gateway.TokenizeAsync(card);
        Assert.IsFalse(result.Success);
        Assert.IsNull(result.Token);
        Assert.IsNull(result.Brand);
        Assert.IsNull(result.Last4);
        Assert.AreEqual(expectedError, result.Error);
    }

    // ---- TokenizeAsync -------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Tokenize_ValidVisa_ReturnsTokenWithBrandAndLastFour()
    {
        var result = await gateway.TokenizeAsync(Card());

        Assert.IsTrue(result.Success);
        Assert.AreEqual("tok_visa_4242_ok", result.Token);
        Assert.AreEqual("Visa", result.Brand);
        Assert.AreEqual("4242", result.Last4);
        Assert.IsNull(result.Error);
    }

    [TestMethod]
    public async Task Tokenize_IgnoresSpacesAndDashesInTheNumber()
    {
        var result = await gateway.TokenizeAsync(Card("4242 4242-4242 4242"));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("tok_visa_4242_ok", result.Token);
    }

    [TestMethod]
    public async Task Tokenize_TokenNeverContainsTheCardNumber()
    {
        var result = await gateway.TokenizeAsync(Card("5555555555554444"));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("tok_mastercard_4444_ok", result.Token);
        Assert.IsFalse(result.Token!.Contains("55555555"));
    }

    [TestMethod]
    [DataRow("4000000000000002", "declined")]
    [DataRow("4000000000009995", "funds")]
    [DataRow("4000000000000069", "expired")]
    [DataRow("4000000000000119", "error")]
    public async Task Tokenize_SandboxCards_CarryTheirOutcomeInTheToken(string number, string outcome)
    {
        var result = await gateway.TokenizeAsync(Card(number));

        Assert.IsTrue(result.Success);
        Assert.AreEqual($"tok_visa_{number[^4..]}_{outcome}", result.Token);
    }

    [TestMethod]
    [DataRow("4111111111111111", "Visa")]
    [DataRow("378282246310005", "Amex")]
    [DataRow("340000000000009", "Amex")]
    [DataRow("5555555555554444", "Mastercard")]
    [DataRow("5105105105105100", "Mastercard")]
    [DataRow("6011111111111117", "Discover")]
    public async Task Tokenize_DetectsBrandFromTheNumber(string number, string brand)
    {
        var result = await gateway.TokenizeAsync(Card(number));

        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual(brand, result.Brand);
        Assert.AreEqual($"tok_{brand.ToLowerInvariant()}_{number[^4..]}_ok", result.Token);
    }

    [TestMethod]
    [DataRow("51", "Mastercard")]
    [DataRow("55", "Mastercard")]
    [DataRow("50", "Card")]
    [DataRow("56", "Card")]
    [DataRow("2221", "Mastercard")]
    [DataRow("2720", "Mastercard")]
    [DataRow("2220", "Card")]
    [DataRow("2721", "Card")]
    [DataRow("65", "Discover")]
    [DataRow("3000", "Card")]
    [DataRow("35", "Card")]
    public async Task Tokenize_BrandRangeBoundaries(string prefix, string brand)
    {
        var result = await gateway.TokenizeAsync(Card(BillingTestData.LuhnNumber(prefix)));

        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual(brand, result.Brand);
    }

    [TestMethod]
    [DataRow(13)]
    [DataRow(16)]
    [DataRow(19)]
    public async Task Tokenize_AcceptsNumbersBetween13And19Digits(int length)
    {
        var result = await gateway.TokenizeAsync(Card(BillingTestData.LuhnNumber("4", length)));

        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual("Visa", result.Brand);
    }

    [TestMethod]
    [DataRow(12)]
    [DataRow(20)]
    public async Task Tokenize_RejectsNumbersOutsideTheLengthRange(int length) =>
        await AssertInvalidAsync(Card(BillingTestData.LuhnNumber("4", length)), "The card number is not valid.");

    [TestMethod]
    [DataRow("4242424242424241")]
    [DataRow("abcd")]
    [DataRow("")]
    public async Task Tokenize_RejectsNumbersThatFailTheLuhnCheckOrHaveNoDigits(string number) =>
        await AssertInvalidAsync(Card(number), "The card number is not valid.");

    [TestMethod]
    public async Task Tokenize_NullNumber_IsTreatedAsInvalidNumber() =>
        await AssertInvalidAsync(Card(null!), "The card number is not valid.");

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public async Task Tokenize_BlankHolder_IsRejectedBeforeTheNumberIsChecked(string? holder) =>
        await AssertInvalidAsync(Card(number: "1", holder: holder!), "Enter the name on the card.");

    [TestMethod]
    [DataRow(0)]
    [DataRow(13)]
    [DataRow(-1)]
    public async Task Tokenize_MonthOutOfRange_IsRejected(int month) =>
        await AssertInvalidAsync(Card(month: month), "The expiry date is not valid.");

    [TestMethod]
    public async Task Tokenize_PastYear_IsRejected() =>
        await AssertInvalidAsync(Card(year: DateTime.Now.Year - 1), "The expiry date is not valid.");

    [TestMethod]
    public async Task Tokenize_YearMoreThanTwentyAhead_IsRejected() =>
        await AssertInvalidAsync(Card(year: DateTime.Now.Year + 21), "The expiry date is not valid.");

    [TestMethod]
    public async Task Tokenize_YearExactlyTwentyAhead_IsAccepted()
    {
        var result = await gateway.TokenizeAsync(Card(year: DateTime.Now.Year + 20));

        Assert.IsTrue(result.Success, result.Error);
    }

    [TestMethod]
    public async Task Tokenize_EarlierMonthOfThisYear_IsExpired()
    {
        var now = DateTime.Now;
        if (now.Month == 1)
        {
            Assert.Inconclusive("No earlier month exists in January.");
        }

        await AssertInvalidAsync(Card(month: now.Month - 1, year: now.Year), "The card has expired.");
    }

    [TestMethod]
    public async Task Tokenize_CurrentMonthOfThisYear_IsStillValid()
    {
        var now = DateTime.Now;

        var result = await gateway.TokenizeAsync(Card(month: now.Month, year: now.Year));

        Assert.IsTrue(result.Success, result.Error);
    }

    [TestMethod]
    [DataRow("12")]
    [DataRow("12345")]
    [DataRow("")]
    [DataRow("12a")]
    [DataRow("abc")]
    public async Task Tokenize_BadSecurityCode_IsRejected(string code) =>
        await AssertInvalidAsync(Card(code: code), "The security code is not valid.");

    [TestMethod]
    public async Task Tokenize_NullSecurityCode_IsRejected() =>
        await AssertInvalidAsync(Card(code: null!), "The security code is not valid.");

    [TestMethod]
    [DataRow("123")]
    [DataRow("1234")]
    public async Task Tokenize_ThreeOrFourDigitSecurityCode_IsAccepted(string code)
    {
        var result = await gateway.TokenizeAsync(Card(code: code));

        Assert.IsTrue(result.Success, result.Error);
    }

    [TestMethod]
    public async Task Tokenize_CancelledToken_Throws()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => gateway.TokenizeAsync(Card(), cts.Token));
    }

    // ---- ChargeAsync ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Charge_GoodToken_ReturnsAChargeReference()
    {
        var result = await gateway.ChargeAsync("tok_visa_4242_ok", 49.99m, "USD", "Gold membership");

        Assert.IsTrue(result.Success);
        Assert.IsNull(result.FailureReason);
        Assert.AreEqual(19, result.Reference!.Length);
        Assert.StartsWith("ch_", result.Reference);
    }

    [TestMethod]
    public async Task Charge_EachCall_GetsAUniqueReference()
    {
        var first = await gateway.ChargeAsync("tok_visa_4242_ok", 1m, "USD", "a");
        var second = await gateway.ChargeAsync("tok_visa_4242_ok", 1m, "USD", "a");

        Assert.AreNotEqual(first.Reference, second.Reference);
    }

    [TestMethod]
    public async Task Charge_SmallestPositiveAmount_IsAccepted()
    {
        var result = await gateway.ChargeAsync("tok_visa_4242_ok", 0.01m, "USD", "tiny");

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task Charge_UnknownOutcomeWord_IsTreatedAsApproved()
    {
        var result = await gateway.ChargeAsync("tok_visa_4242_whatever", 5m, "USD", "x");

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-5)]
    public async Task Charge_ZeroOrNegativeAmount_Fails(int amount)
    {
        var result = await gateway.ChargeAsync("tok_visa_4242_ok", amount, "USD", "x");

        Assert.IsFalse(result.Success);
        Assert.IsNull(result.Reference);
        Assert.AreEqual("The amount must be greater than zero.", result.FailureReason);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("garbage")]
    [DataRow("tok_visa_4242")]
    [DataRow("tok_visa_4242_ok_extra")]
    [DataRow("xyz_visa_4242_ok")]
    public async Task Charge_MalformedToken_Fails(string? token)
    {
        var result = await gateway.ChargeAsync(token!, 10m, "USD", "x");

        Assert.IsFalse(result.Success);
        Assert.IsNull(result.Reference);
        Assert.AreEqual("The saved payment method is not valid.", result.FailureReason);
    }

    [TestMethod]
    [DataRow("declined", "The card was declined by the issuing bank.")]
    [DataRow("funds", "The card has insufficient funds.")]
    [DataRow("expired", "The card has expired.")]
    [DataRow("error", "The payment processor reported an error. Please try again.")]
    public async Task Charge_SandboxOutcomeTokens_FailWithTheirMessage(string outcome, string message)
    {
        var result = await gateway.ChargeAsync($"tok_visa_0002_{outcome}", 10m, "USD", "x");

        Assert.IsFalse(result.Success);
        Assert.IsNull(result.Reference);
        Assert.AreEqual(message, result.FailureReason);
    }

    [TestMethod]
    public async Task Charge_AmountIsCheckedBeforeTheToken()
    {
        var result = await gateway.ChargeAsync("garbage", 0m, "USD", "x");

        Assert.AreEqual("The amount must be greater than zero.", result.FailureReason);
    }

    [TestMethod]
    public async Task Charge_CancelledToken_Throws()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => gateway.ChargeAsync("tok_visa_4242_ok", 1m, "USD", "x", cts.Token));
    }

    // ---- RefundAsync ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Refund_ValidReference_ReturnsRefundReference()
    {
        var result = await gateway.RefundAsync("ch_abc", 10m, "USD");

        Assert.IsTrue(result.Success);
        Assert.IsNull(result.FailureReason);
        Assert.AreEqual(19, result.Reference!.Length);
        Assert.StartsWith("re_", result.Reference);
    }

    [TestMethod]
    [DataRow(0, "ch_abc")]
    [DataRow(-1, "ch_abc")]
    [DataRow(10, null)]
    [DataRow(10, "")]
    [DataRow(10, "   ")]
    public async Task Refund_BadAmountOrReference_Fails(int amount, string? reference)
    {
        var result = await gateway.RefundAsync(reference!, amount, "USD");

        Assert.IsFalse(result.Success);
        Assert.IsNull(result.Reference);
        Assert.AreEqual("The refund could not be matched to a payment.", result.FailureReason);
    }

    [TestMethod]
    public async Task Refund_CancelledToken_Throws()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => gateway.RefundAsync("ch_abc", 1m, "USD", cts.Token));
    }
}
