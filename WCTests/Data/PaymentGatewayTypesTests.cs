using Wellness_Center_Management_System.Services.Payments;

namespace WCTests.Data;

// The records that cross the payment-gateway boundary, and the contract an implementation of IPaymentGateway has to honour.
[TestClass]
public sealed class PaymentGatewayTypesTests
{
    [TestMethod]
    public void CardDetails_KeepsEveryField()
    {
        var card = new CardDetails("4242424242424242", "Avery Johnson", 12, 2030, "123");

        Assert.AreEqual("4242424242424242", card.Number);
        Assert.AreEqual("Avery Johnson", card.Holder);
        Assert.AreEqual(12, card.ExpiryMonth);
        Assert.AreEqual(2030, card.ExpiryYear);
        Assert.AreEqual("123", card.SecurityCode);
    }

    [TestMethod]
    public void CardDetails_HasValueEquality_AndWithCopiesOneField()
    {
        var card = new CardDetails("4242424242424242", "Avery", 12, 2030, "123");

        Assert.AreEqual(card, new CardDetails("4242424242424242", "Avery", 12, 2030, "123"));
        Assert.AreNotEqual(card, card with { SecurityCode = "999" });
        Assert.AreEqual(card.GetHashCode(), new CardDetails("4242424242424242", "Avery", 12, 2030, "123").GetHashCode());
        Assert.AreEqual(2031, (card with { ExpiryYear = 2031 }).ExpiryYear);
        Assert.AreEqual(2030, card.ExpiryYear);
    }

    [TestMethod]
    public void TokenizeResult_Success_CarriesTokenBrandAndLast4()
    {
        var result = new TokenizeResult(true, "tok_1", "Visa", "4242", null);

        Assert.IsTrue(result.Success);
        Assert.AreEqual("tok_1", result.Token);
        Assert.AreEqual("Visa", result.Brand);
        Assert.AreEqual("4242", result.Last4);
        Assert.IsNull(result.Error);
    }

    [TestMethod]
    public void TokenizeResult_Failure_CarriesOnlyTheError()
    {
        var result = new TokenizeResult(false, null, null, null, "Invalid card number.");

        Assert.IsFalse(result.Success);
        Assert.IsNull(result.Token);
        Assert.IsNull(result.Brand);
        Assert.IsNull(result.Last4);
        Assert.AreEqual("Invalid card number.", result.Error);
        Assert.AreEqual(result, new TokenizeResult(false, null, null, null, "Invalid card number."));
    }

    [TestMethod]
    public void GatewayResult_SuccessAndFailure()
    {
        var ok = new GatewayResult(true, "ch_1", null);
        var declined = new GatewayResult(false, null, "Declined");

        Assert.IsTrue(ok.Success);
        Assert.AreEqual("ch_1", ok.Reference);
        Assert.IsNull(ok.FailureReason);
        Assert.IsFalse(declined.Success);
        Assert.IsNull(declined.Reference);
        Assert.AreEqual("Declined", declined.FailureReason);
        Assert.AreNotEqual(ok, declined);
    }

    [TestMethod]
    public async Task IPaymentGateway_CanBeImplementedWithoutAnythingElse()
    {
        IPaymentGateway gateway = new StubGateway();

        var token = await gateway.TokenizeAsync(new CardDetails("4242424242424242", "A", 1, 2030, "123"));
        var charge = await gateway.ChargeAsync(token.Token!, 10m, "USD", "Test charge");
        var refund = await gateway.RefundAsync(charge.Reference!, 5m, "USD");

        Assert.IsTrue(token.Success);
        Assert.AreEqual("4242", token.Last4);
        Assert.AreEqual("ch_tok_4242", charge.Reference);
        Assert.AreEqual("re_ch_tok_4242", refund.Reference);
    }

    [TestMethod]
    public async Task IPaymentGateway_CancellationToken_IsOptionalAndHonouredByImplementations()
    {
        IPaymentGateway gateway = new StubGateway();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => gateway.ChargeAsync("tok", 1m, "USD", "x", cts.Token));
    }

    private sealed class StubGateway : IPaymentGateway
    {
        public Task<TokenizeResult> TokenizeAsync(CardDetails card, CancellationToken cancellationToken = default) =>
            Task.FromResult(new TokenizeResult(true, $"tok_{card.Number[^4..]}", "Visa", card.Number[^4..], null));

        public Task<GatewayResult> ChargeAsync(string paymentToken, decimal amount, string currency, string description,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new GatewayResult(true, $"ch_{paymentToken}", null));
        }

        public Task<GatewayResult> RefundAsync(string chargeReference, decimal amount, string currency,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new GatewayResult(true, $"re_{chargeReference}", null));
    }
}
