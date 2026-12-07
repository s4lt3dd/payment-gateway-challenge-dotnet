using PaymentGateway.Api.Enums;

namespace PaymentGateway.Api.Models;

/// <summary>
/// A processed payment as the gateway stores it. Internal: merchants see a PaymentResponse instead.
/// </summary>
public record Payment
{
    public required Guid Id { get; init; }
    public required PaymentStatus Status { get; init; }
    public required string CardNumberLastFour { get; init; }
    public required int ExpiryMonth { get; init; }
    public required int ExpiryYear { get; init; }
    public required string Currency { get; init; }
    public required int Amount { get; init; }
    public string? AuthorizationCode { get; init; }
}