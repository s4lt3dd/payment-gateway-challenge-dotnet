using PaymentGateway.Api.Enums;
namespace PaymentGateway.Api.Bank;

/// <summary>
/// Talks to the acquiring bank. The only place that knows the bank's contract.
/// </summary>
public interface IBankClient
{
    Task<BankAuthorizationResult> AuthorizeAsync(BankAuthorizationRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// What the gateway asks the bank to authorize, in the gateway's own terms (not the bank's format).
/// </summary>
public record BankAuthorizationRequest
{
    public required string CardNumber { get; init; }
    public required int ExpiryMonth { get; init; }
    public required int ExpiryYear { get; init; }
    public required string Currency { get; init; }
    public required int Amount { get; init; }
    public required string Cvv { get; init; }
}

/// <summary>
/// The outcome of asking the bank to authorize a payment.
/// </summary>
public record BankAuthorizationResult
{
    public required BankAuthorizationOutcome Outcome { get; init; }

    public string? AuthorizationCode { get; init; }
}