using System.Diagnostics.CodeAnalysis;

using PaymentGateway.Api.Bank;
using PaymentGateway.Api.Enums;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Requests;

namespace PaymentGateway.Api.Services;

/// <summary>
/// Processes a validated payment: asks the bank, stores the result, returns it.
/// </summary>
/// <remarks>
/// No interface: tests go through the real app with WireMock as the bank, so nothing needs to fake this class.
/// </remarks>
public class PaymentService
{
    private readonly IBankClient _bankClient;
    private readonly IPaymentsRepository _paymentsRepository;
    private readonly ILogger<PaymentService> _logger;

    public PaymentService(IBankClient bankClient, IPaymentsRepository paymentsRepository, ILogger<PaymentService> logger)
    {
        _bankClient = bankClient;
        _paymentsRepository = paymentsRepository;
        _logger = logger;
    }

    /// <param name="request">Must already have passed validation.</param>
    /// <remarks>
    /// Takes no CancellationToken on purpose. Once we ask the bank, it may move money, so a merchant disconnecting
    /// must not abandon the call: we wait for the answer (bounded by the bank timeout) and record it.
    /// </remarks>
    public async Task<ProcessPaymentResult> ProcessAsync(PostPaymentRequest request)
    {
        // The request model is all-nullable so the validator can report every missing field.
        // By this point validation has passed, so ! and .Value are safe, and this is the only place they're needed.
        var bankAuthorizationRequest = new BankAuthorizationRequest
        {
            CardNumber = request.CardNumber!,
            ExpiryMonth = request.ExpiryMonth!.Value,
            ExpiryYear = request.ExpiryYear!.Value,
            Currency = request.Currency!,
            Amount = request.Amount!.Value,
            Cvv = request.Cvv!
        };

        var bankResult = await _bankClient.AuthorizeAsync(bankAuthorizationRequest, CancellationToken.None);

        if (bankResult.Outcome is BankAuthorizationOutcome.Unavailable or BankAuthorizationOutcome.TimedOut)
        {
            // Nothing is stored: we have no decision from the bank.
            // Information, not Warning: BankClient already logged the failure, so a second Warning would double-count it.
            _logger.LogInformation("Payment not created: bank {Outcome}", bankResult.Outcome);
            return bankResult.Outcome == BankAuthorizationOutcome.TimedOut
                ? ProcessPaymentResult.BankTimedOut()
                : ProcessPaymentResult.BankUnavailable();
        }

        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            Status = bankResult.Outcome == BankAuthorizationOutcome.Authorized ? PaymentStatus.Authorized : PaymentStatus.Declined,
            CardNumberLastFour = bankAuthorizationRequest.CardNumber[^4..],
            ExpiryMonth = bankAuthorizationRequest.ExpiryMonth,
            ExpiryYear = bankAuthorizationRequest.ExpiryYear,
            Currency = bankAuthorizationRequest.Currency,
            Amount = bankAuthorizationRequest.Amount,
            AuthorizationCode = bankResult.AuthorizationCode
        };

        _paymentsRepository.Add(payment);
        _logger.LogInformation("Payment {PaymentId} {Status}", payment.Id, payment.Status);

        return ProcessPaymentResult.Processed(payment);
    }
}

/// <summary>
/// What the controller needs to choose between 201, 502 and 504.
/// </summary>
/// <remarks>
/// Built only through the two factory methods, so "a payment" and "bank unavailable" can't both (or neither) be true.
/// </remarks>
public record ProcessPaymentResult
{
    public Payment? Payment { get; private init; }

    // Tells the compiler that when this is false, Payment is not null, so callers need no null checks.
    [MemberNotNullWhen(false, nameof(Payment))]
    public bool IsBankUnavailable { get; private init; }

    public static ProcessPaymentResult Processed(Payment payment) => new() { Payment = payment };

    // A kind of unavailable (still no payment), but the bank may have charged the card, so the merchant needs to know.
    public bool IsBankTimedOut { get; private init; }

    public static ProcessPaymentResult BankUnavailable() => new() { IsBankUnavailable = true };

    public static ProcessPaymentResult BankTimedOut() => new() { IsBankUnavailable = true, IsBankTimedOut = true };
}