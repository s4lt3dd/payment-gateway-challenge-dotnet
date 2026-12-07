namespace PaymentGateway.Api.Models.Requests;

/// <summary>
/// A merchant's request to process a card payment.
/// </summary>
/// <remarks>
/// Every property is nullable on purpose. This model only carries what the merchant sent, and
/// <see cref="Validation.PostPaymentRequestValidator"/> is the single place that decides what is missing or invalid.
/// If the model enforced "required" itself (with the C# <c>required</c> keyword or non-nullable types),
/// deserialization would fail first. The merchant would get a "$" error key, an internal type name, and only
/// the first problem instead of every invalid field.
/// A non-nullable <c>int</c> would also turn a missing value into 0, which can't be told apart from a 0 that was actually sent.
/// </remarks>
public class PostPaymentRequest
{
    public string? CardNumber { get; set; }
    public int? ExpiryMonth { get; set; }
    public int? ExpiryYear { get; set; }
    public string? Currency { get; set; }
    public int? Amount { get; set; }
    public string? Cvv { get; set; }
}