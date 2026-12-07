using FluentValidation;

using PaymentGateway.Api.Models.Requests;

namespace PaymentGateway.Api.Validation;

/// <summary>
/// The rules from the README's POST /api/payments table. A request that fails any rule is Rejected:
/// the bank is never called and nothing is stored.
/// </summary>
public class PostPaymentRequestValidator : AbstractValidator<PostPaymentRequest>
{
    // [0-9] rather than \d: in .NET, \d also matches non-ASCII digits such as Arabic-Indic numerals.
    // \z rather than $: $ also matches just before a trailing newline, so "123\n" would pass.
    private const string DigitsOnly = @"^[0-9]+\z";

    private readonly TimeProvider _timeProvider;

    public PostPaymentRequestValidator(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;

        // Cascade(Stop) reports only the first failure per field, e.g. "required" rather than "required" + "too short" + "digits only".
        RuleFor(x => x.CardNumber)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Card number is required.")
            .Length(14, 19).WithMessage("Card number must be between 14 and 19 digits.")
            .Matches(DigitsOnly).WithMessage("Card number must contain only digits.");

        RuleFor(x => x.ExpiryMonth)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Expiry month is required.")
            .InclusiveBetween(1, 12).WithMessage("Expiry month must be between 1 and 12.");

        // No arbitrary "within N years" cap: the limit comes from the bank's "MM/yyyy" format, which can't hold a fifth digit.
        // Past years are caught by the expiry rule below.
        RuleFor(x => x.ExpiryYear)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Expiry year is required.")
            .LessThanOrEqualTo(9999).WithMessage("Expiry year must be 4 digits.");

        // Neither field is wrong on its own, the combination is, so the failure is reported against both (README, option C).
        // Only checked once both fields are individually valid, so a bad month isn't also reported as "expired".
        RuleFor(x => x)
            .Custom((request, context) =>
            {
                if (request.ExpiryMonth is not { } month || request.ExpiryYear is not { } year || month is < 1 or > 12)
                {
                    return;
                }

                if (!IsInFuture(month, year))
                {
                    const string message = "The expiry date must be in the future.";
                    context.AddFailure(nameof(PostPaymentRequest.ExpiryMonth), message);
                    context.AddFailure(nameof(PostPaymentRequest.ExpiryYear), message);
                }
            });

        RuleFor(x => x.Currency)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Currency is required.")
            .Must(currency => SupportedCurrencies.Codes.Contains(currency, StringComparer.Ordinal))
            .WithMessage($"Currency must be one of: {string.Join(", ", SupportedCurrencies.Codes)}.");

        RuleFor(x => x.Amount)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Amount is required.")
            .GreaterThan(0).WithMessage("Amount must be greater than 0.");

        RuleFor(x => x.Cvv)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("CVV is required.")
            .Length(3, 4).WithMessage("CVV must be 3 or 4 digits.")
            .Matches(DigitsOnly).WithMessage("CVV must contain only digits.");
    }

    // A card is valid until the end of its expiry month, so the current month still counts as "in the future".
    // Comparing (year, month) avoids building a DateTime, which would throw for years like 0 or 10000.
    private bool IsInFuture(int month, int year)
    {
        var now = _timeProvider.GetUtcNow();
        return year > now.Year || (year == now.Year && month >= now.Month);
    }
}