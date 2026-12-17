namespace Wellness_Center_Management_System.Services.Payments
{
    // Stand-in for a real processor, since there is no card reader or merchant account in development.
    // Like a processor's sandbox, specific test card numbers produce specific outcomes:
    //   4242 4242 4242 4242  approved (Visa)         5555 5555 5555 4444  approved (Mastercard)
    //   4000 0000 0000 0002  declined                 4000 0000 0000 9995  insufficient funds
    //   4000 0000 0000 0069  expired card             4000 0000 0000 0119  processing error
    // Any other number that passes the Luhn check is approved.
    // The token is "tok_{brand}_{last4}_{outcome}". It carries no card number, so nothing sensitive is stored anywhere.
    public sealed class SimulatedPaymentGateway : IPaymentGateway
    {
        private static readonly TimeSpan Latency = TimeSpan.FromMilliseconds(400);

        private static readonly Dictionary<string, string> TestOutcomes = new()
        {
            ["4000000000000002"] = "declined",
            ["4000000000009995"] = "funds",
            ["4000000000000069"] = "expired",
            ["4000000000000119"] = "error"
        };

        private static readonly Dictionary<string, string> FailureMessages = new()
        {
            ["declined"] = "The card was declined by the issuing bank.",
            ["funds"] = "The card has insufficient funds.",
            ["expired"] = "The card has expired.",
            ["error"] = "The payment processor reported an error. Please try again."
        };

        public async Task<TokenizeResult> TokenizeAsync(CardDetails card, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Latency, cancellationToken);

            var number = new string((card.Number ?? string.Empty).Where(char.IsDigit).ToArray());
            if (string.IsNullOrWhiteSpace(card.Holder))
            {
                return Fail("Enter the name on the card.");
            }

            if (number.Length is < 13 or > 19 || !PassesLuhn(number))
            {
                return Fail("The card number is not valid.");
            }

            var now = DateTime.Now;
            if (card.ExpiryMonth is < 1 or > 12 || card.ExpiryYear < now.Year || card.ExpiryYear > now.Year + 20)
            {
                return Fail("The expiry date is not valid.");
            }

            if (card.ExpiryYear == now.Year && card.ExpiryMonth < now.Month)
            {
                return Fail("The card has expired.");
            }

            var code = card.SecurityCode ?? string.Empty;
            if (code.Length is < 3 or > 4 || !code.All(char.IsDigit))
            {
                return Fail("The security code is not valid.");
            }

            var brand = DetectBrand(number);
            var last4 = number[^4..];
            var outcome = TestOutcomes.GetValueOrDefault(number, "ok");
            return new TokenizeResult(true, $"tok_{brand.ToLowerInvariant()}_{last4}_{outcome}", brand, last4, null);
        }

        public async Task<GatewayResult> ChargeAsync(string paymentToken, decimal amount, string currency, string description,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(Latency, cancellationToken);

            if (amount <= 0)
            {
                return new GatewayResult(false, null, "The amount must be greater than zero.");
            }

            var parts = (paymentToken ?? string.Empty).Split('_');
            if (parts.Length != 4 || parts[0] != "tok")
            {
                return new GatewayResult(false, null, "The saved payment method is not valid.");
            }

            if (FailureMessages.TryGetValue(parts[3], out var message))
            {
                return new GatewayResult(false, null, message);
            }

            return new GatewayResult(true, $"ch_{Guid.NewGuid():N}"[..19], null);
        }

        public async Task<GatewayResult> RefundAsync(string chargeReference, decimal amount, string currency,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(Latency, cancellationToken);

            if (amount <= 0 || string.IsNullOrWhiteSpace(chargeReference))
            {
                return new GatewayResult(false, null, "The refund could not be matched to a payment.");
            }

            return new GatewayResult(true, $"re_{Guid.NewGuid():N}"[..19], null);
        }

        private static TokenizeResult Fail(string error) => new(false, null, null, null, error);

        private static bool PassesLuhn(string number)
        {
            var sum = 0;
            var doubleIt = false;
            for (var i = number.Length - 1; i >= 0; i--)
            {
                var digit = number[i] - '0';
                if (doubleIt)
                {
                    digit *= 2;
                    if (digit > 9)
                    {
                        digit -= 9;
                    }
                }

                sum += digit;
                doubleIt = !doubleIt;
            }

            return sum % 10 == 0;
        }

        private static string DetectBrand(string number)
        {
            if (number.StartsWith('4'))
            {
                return "Visa";
            }

            if (number.StartsWith("34") || number.StartsWith("37"))
            {
                return "Amex";
            }

            if (int.TryParse(number.AsSpan(0, 2), out var two) && two is >= 51 and <= 55)
            {
                return "Mastercard";
            }

            if (int.TryParse(number.AsSpan(0, 4), out var four) && four is >= 2221 and <= 2720)
            {
                return "Mastercard";
            }

            if (number.StartsWith("6011") || number.StartsWith("65"))
            {
                return "Discover";
            }

            return "Card";
        }
    }
}
