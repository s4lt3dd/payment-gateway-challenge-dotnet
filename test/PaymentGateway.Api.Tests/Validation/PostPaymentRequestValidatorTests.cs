using FluentValidation.TestHelper;

using Microsoft.Extensions.Time.Testing;

using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Validation;

namespace PaymentGateway.Api.Tests.Validation;

public class PostPaymentRequestValidatorTests
{
    // "Now" is fixed at 15 June 2026 so expiry tests give the same result whenever they run.
    private const int CurrentYear = 2026;
    private const int CurrentMonth = 6;

    private readonly PostPaymentRequestValidator _validator =
        new(new FakeTimeProvider(new DateTimeOffset(CurrentYear, CurrentMonth, 15, 12, 0, 0, TimeSpan.Zero)));

    // Each test starts from a valid request and breaks only the field under test.
    private static PostPaymentRequest ValidRequest() => new()
    {
        CardNumber = "2222405343248877",
        ExpiryMonth = 4,
        ExpiryYear = CurrentYear + 1,
        Currency = "GBP",
        Amount = 1050,
        Cvv = "123"
    };

    [Fact]
    public void ValidRequest_HasNoErrors()
    {
        _validator.TestValidate(ValidRequest()).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void ReportsEveryInvalidFieldAtOnce()
    {
        var request = new PostPaymentRequest();

        var result = _validator.TestValidate(request);

        result.ShouldHaveValidationErrorFor(x => x.CardNumber);
        result.ShouldHaveValidationErrorFor(x => x.ExpiryMonth);
        result.ShouldHaveValidationErrorFor(x => x.ExpiryYear);
        result.ShouldHaveValidationErrorFor(x => x.Currency);
        result.ShouldHaveValidationErrorFor(x => x.Amount);
        result.ShouldHaveValidationErrorFor(x => x.Cvv);
    }

    // ---- Card number: required, 14-19 characters, digits only ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1234567890123")]          // 13 digits
    [InlineData("12345678901234567890")]   // 20 digits
    [InlineData("1234 5678 9012 3456")]    // spaces
    [InlineData("1234-5678-9012-3456")]    // dashes
    [InlineData("12345678901234a")]        // letter
    [InlineData("1234567890123\n")]        // trailing newline
    [InlineData("١٢٣٤٥٦٧٨٩٠١٢٣٤")]       // non-ASCII (Arabic-Indic) digits
    public void CardNumber_Invalid_HasError(string? cardNumber)
    {
        var request = ValidRequest();
        request.CardNumber = cardNumber;

        _validator.TestValidate(request).ShouldHaveValidationErrorFor(x => x.CardNumber).Only();
    }

    [Theory]
    [InlineData("12345678901234")]         // 14 digits
    [InlineData("1234567890123456789")]    // 19 digits
    [InlineData("0000000000000000")]       // leading zeros are kept because it's a string
    public void CardNumber_Valid_HasNoError(string cardNumber)
    {
        var request = ValidRequest();
        request.CardNumber = cardNumber;

        _validator.TestValidate(request).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void CardNumber_Missing_ReportsOnlyOneError()
    {
        var request = ValidRequest();
        request.CardNumber = null;

        var errors = _validator.TestValidate(request).Errors;

        Assert.Single(errors);
        Assert.Equal("Card number is required.", errors[0].ErrorMessage);
    }

    // ---- Expiry month: required, 1-12 ----

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(13)]
    [InlineData(-1)]
    public void ExpiryMonth_Invalid_HasErrorOnMonthOnly(int? month)
    {
        var request = ValidRequest();
        request.ExpiryMonth = month;

        _validator.TestValidate(request).ShouldHaveValidationErrorFor(x => x.ExpiryMonth).Only();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    public void ExpiryMonth_Valid_HasNoError(int month)
    {
        var request = ValidRequest();
        request.ExpiryMonth = month;

        _validator.TestValidate(request).ShouldNotHaveAnyValidationErrors();
    }

    // ---- Expiry year: required ----

    [Fact]
    public void ExpiryYear_Missing_HasErrorOnYearOnly()
    {
        var request = ValidRequest();
        request.ExpiryYear = null;

        _validator.TestValidate(request).ShouldHaveValidationErrorFor(x => x.ExpiryYear).Only();
    }

    [Theory]
    [InlineData(10000)]
    [InlineData(999999)]
    public void ExpiryYear_MoreThan4Digits_HasErrorOnYearOnly(int year)
    {
        var request = ValidRequest();
        request.ExpiryYear = year;

        _validator.TestValidate(request).ShouldHaveValidationErrorFor(x => x.ExpiryYear).Only();
    }

    [Fact]
    public void ExpiryYear_9999_HasNoError()
    {
        var request = ValidRequest();
        request.ExpiryYear = 9999;

        _validator.TestValidate(request).ShouldNotHaveAnyValidationErrors();
    }

    // ---- Expiry month + year together: must be in the future ----

    [Theory]
    [InlineData(CurrentMonth, CurrentYear)]        // this month: the card is valid until the end of it
    [InlineData(CurrentMonth + 1, CurrentYear)]    // next month
    [InlineData(1, CurrentYear + 1)]               // January next year
    public void Expiry_NotInPast_HasNoError(int month, int year)
    {
        var request = ValidRequest();
        request.ExpiryMonth = month;
        request.ExpiryYear = year;

        _validator.TestValidate(request).ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData(CurrentMonth - 1, CurrentYear)]    // last month
    [InlineData(12, CurrentYear - 1)]              // December last year
    [InlineData(1, 0)]                             // nonsense year: must not throw
    public void Expiry_InPast_HasErrorOnBothMonthAndYear(int month, int year)
    {
        var request = ValidRequest();
        request.ExpiryMonth = month;
        request.ExpiryYear = year;

        var result = _validator.TestValidate(request);

        result.ShouldHaveValidationErrorFor(x => x.ExpiryMonth)
            .WithErrorMessage("The expiry date must be in the future.");
        result.ShouldHaveValidationErrorFor(x => x.ExpiryYear)
            .WithErrorMessage("The expiry date must be in the future.");
        Assert.Equal(2, result.Errors.Count);
    }

    [Fact]
    public void Expiry_InvalidMonth_IsNotAlsoReportedAsExpired()
    {
        var request = ValidRequest();
        request.ExpiryMonth = 13;
        request.ExpiryYear = CurrentYear - 1;

        var result = _validator.TestValidate(request);

        result.ShouldHaveValidationErrorFor(x => x.ExpiryMonth)
            .WithErrorMessage("Expiry month must be between 1 and 12.");
        result.ShouldNotHaveValidationErrorFor(x => x.ExpiryYear);
    }

    // ---- Currency: required, one of the supported codes ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("JPY")]    // real ISO code, but not supported
    [InlineData("gbp")]    // ISO codes are uppercase
    [InlineData("GBPX")]
    [InlineData("GB")]
    public void Currency_Invalid_HasError(string? currency)
    {
        var request = ValidRequest();
        request.Currency = currency;

        _validator.TestValidate(request).ShouldHaveValidationErrorFor(x => x.Currency).Only();
    }

    [Theory]
    [InlineData("GBP")]
    [InlineData("USD")]
    [InlineData("EUR")]
    public void Currency_Supported_HasNoError(string currency)
    {
        var request = ValidRequest();
        request.Currency = currency;

        _validator.TestValidate(request).ShouldNotHaveAnyValidationErrors();
    }

    // ---- Amount: required, positive integer in minor units ----

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Amount_Invalid_HasError(int? amount)
    {
        var request = ValidRequest();
        request.Amount = amount;

        _validator.TestValidate(request).ShouldHaveValidationErrorFor(x => x.Amount).Only();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public void Amount_Valid_HasNoError(int amount)
    {
        var request = ValidRequest();
        request.Amount = amount;

        _validator.TestValidate(request).ShouldNotHaveAnyValidationErrors();
    }

    // ---- CVV: required, 3-4 characters, digits only ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("12345")]
    [InlineData("12a")]
    [InlineData("1 3")]
    public void Cvv_Invalid_HasError(string? cvv)
    {
        var request = ValidRequest();
        request.Cvv = cvv;

        _validator.TestValidate(request).ShouldHaveValidationErrorFor(x => x.Cvv).Only();
    }

    [Theory]
    [InlineData("123")]
    [InlineData("1234")]
    [InlineData("012")]    // leading zero is kept because it's a string
    public void Cvv_Valid_HasNoError(string cvv)
    {
        var request = ValidRequest();
        request.Cvv = cvv;

        _validator.TestValidate(request).ShouldNotHaveAnyValidationErrors();
    }
}