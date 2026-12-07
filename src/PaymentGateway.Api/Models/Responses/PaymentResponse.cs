using PaymentGateway.Api.Enums;

namespace PaymentGateway.Api.Models.Responses;

/// <summary>
/// A payment as merchants see it, for both POST and GET. Replaces PostPaymentResponse and GetPaymentResponse.
/// </summary>
public record PaymentResponse
{
    public Guid Id { get; set; }
    public PaymentStatus Status { get; set; }
    public string? CardNumberLastFour { get; set; }
    public int ExpiryMonth { get; set; }
    public int ExpiryYear { get; set; }
    public string? Currency { get; set; }
    public int Amount { get; set; }

    public static PaymentResponse From(Payment payment)
    {
        var paymentResponse = new PaymentResponse
        {
            Id = payment.Id,
            Status = payment.Status,
            CardNumberLastFour = payment.CardNumberLastFour,
            ExpiryMonth = payment.ExpiryMonth,
            ExpiryYear = payment.ExpiryYear,
            Currency = payment.Currency,
            Amount = payment.Amount
        };

        return paymentResponse;
    }
}