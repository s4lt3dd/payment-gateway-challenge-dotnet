namespace PaymentGateway.Api.Validation;

/// <summary>
/// The ISO 4217 currency codes the gateway accepts. The brief limits a submission to at most three.
/// </summary>
public static class SupportedCurrencies
{
    // Matching is exact (ordinal): ISO codes are uppercase, so "gbp" is rejected rather than silently accepted.
    public static readonly IReadOnlyList<string> Codes = ["GBP", "USD", "EUR"];
}