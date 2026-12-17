namespace Wellness_Center_Management_System.Services.Payments
{
    // What the card reader (or the front desk) captures. It only ever lives in memory and goes straight to the gateway.
    public sealed record CardDetails(string Number, string Holder, int ExpiryMonth, int ExpiryYear, string SecurityCode);

    public sealed record TokenizeResult(bool Success, string? Token, string? Brand, string? Last4, string? Error);

    public sealed record GatewayResult(bool Success, string? Reference, string? FailureReason);

    // The boundary to the external payment processor. The application only ever handles the opaque tokens and
    // references it returns, so swapping in a real processor means implementing this interface and nothing else.
    public interface IPaymentGateway
    {
        // Exchanges raw card details for a token. The card details are not kept by the caller or the gateway.
        Task<TokenizeResult> TokenizeAsync(CardDetails card, CancellationToken cancellationToken = default);

        Task<GatewayResult> ChargeAsync(string paymentToken, decimal amount, string currency, string description,
            CancellationToken cancellationToken = default);

        Task<GatewayResult> RefundAsync(string chargeReference, decimal amount, string currency,
            CancellationToken cancellationToken = default);
    }
}
