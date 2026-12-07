namespace PaymentGateway.Api.Enums;

public enum BankAuthorizationOutcome
{
    Authorized,
    Declined,

    // The bank answered without a decision: an error status, an unreadable reply, or no connection at all.
    Unavailable,

    // The bank didn't answer in time, so we don't know whether it charged the card.
    TimedOut
}