using System;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using PaymentGateway.Api.Bank;
using PaymentGateway.Api.Enums;

using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PaymentGateway.Api.Tests.Bank;

public class BankClientTests : IDisposable
{
    private readonly WireMockServer _bank = WireMockServer.Start();
    private readonly CapturingLoggerProvider _logs = new();

    private static readonly BankAuthorizationRequest PaymentRequest = new()
    {
        CardNumber = "2222405343248877",
        ExpiryMonth = 4,
        ExpiryYear = 2030,
        Currency = "GBP",
        Amount = 1050,
        Cvv = "123"
    };

    public void Dispose() => _bank.Stop();

    [Fact]
    public async Task SendsRequestInBankFormat()
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(200).WithBodyAsJson(new { authorized = true, authorization_code = "abc" }));

        // Act
        await CreateClient(_bank.Url!).AuthorizeAsync(PaymentRequest, CancellationToken.None);

        // Assert
        using var sent = JsonDocument.Parse(_bank.LogEntries.Single().RequestMessage!.Body!);
        var body = sent.RootElement;
        Assert.Equal("2222405343248877", body.GetProperty("card_number").GetString());
        Assert.Equal("04/2030", body.GetProperty("expiry_date").GetString());
        Assert.Equal("GBP", body.GetProperty("currency").GetString());
        Assert.Equal(1050, body.GetProperty("amount").GetInt32());
        Assert.Equal("123", body.GetProperty("cvv").GetString());
    }

    [Fact]
    public async Task ReturnsAuthorizedIfBankAuthorizes()
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(200).WithBodyAsJson(new { authorized = true, authorization_code = "abc" }));

        // Act
        var result = await CreateClient(_bank.Url!).AuthorizeAsync(PaymentRequest, CancellationToken.None);

        // Assert
        Assert.Equal(BankAuthorizationOutcome.Authorized, result.Outcome);
        Assert.Equal("abc", result.AuthorizationCode);
    }

    [Fact]
    public async Task ReturnsDeclinedIfBankDeclines()
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(200).WithBodyAsJson(new { authorized = false, authorization_code = "" }));

        // Act
        var result = await CreateClient(_bank.Url!).AuthorizeAsync(PaymentRequest, CancellationToken.None);

        // Assert
        Assert.Equal(BankAuthorizationOutcome.Declined, result.Outcome);
        Assert.Null(result.AuthorizationCode);
    }

    [Theory]
    [InlineData(503)]
    [InlineData(400)]
    [InlineData(500)]
    public async Task ReturnsUnavailableIfBankReturnsError(int statusCode)
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(statusCode));

        // Act
        var result = await CreateClient(_bank.Url!).AuthorizeAsync(PaymentRequest, CancellationToken.None);

        // Assert
        Assert.Equal(BankAuthorizationOutcome.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task ReturnsUnavailableIfBankResponseIsUnreadable()
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(200).WithBody("not json"));

        // Act
        var result = await CreateClient(_bank.Url!).AuthorizeAsync(PaymentRequest, CancellationToken.None);

        // Assert
        Assert.Equal(BankAuthorizationOutcome.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task ReturnsTimedOutIfBankTimesOut()
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(200).WithDelay(TimeSpan.FromSeconds(1)));

        // Act
        var result = await CreateClient(_bank.Url!, TimeSpan.FromMilliseconds(200)).AuthorizeAsync(PaymentRequest, CancellationToken.None);

        // Assert
        Assert.Equal(BankAuthorizationOutcome.TimedOut, result.Outcome);
        Assert.DoesNotContain(_logs.Lines, line => line.Contains(PaymentRequest.CardNumber));
    }

    [Fact]
    public async Task ReturnsUnavailableIfBankIsUnreachable()
    {
        // Arrange
        var url = _bank.Url!;
        _bank.Stop();

        // Act
        var result = await CreateClient(url).AuthorizeAsync(PaymentRequest, CancellationToken.None);

        // Assert
        Assert.Equal(BankAuthorizationOutcome.Unavailable, result.Outcome);
        Assert.DoesNotContain(_logs.Lines, line => line.Contains(PaymentRequest.CardNumber));
    }

    [Theory]
    [InlineData("not json 4242424242424241 7391")]
    [InlineData("{\"authorized\": tru4242424242424241, \"cvv\": 7391}")]
    [InlineData("{\"4242424242424241\": 7391x}")]
    public async Task DoesNotLogUnreadableBankResponse(string body)
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(200).WithBody(body));

        // Act
        var result = await CreateClient(_bank.Url!).AuthorizeAsync(PaymentRequest, CancellationToken.None);

        // Assert
        Assert.Equal(BankAuthorizationOutcome.Unavailable, result.Outcome);
        Assert.NotEmpty(_logs.Lines);
        Assert.DoesNotContain(_logs.Lines, line => line.Contains("4242424242424241") || line.Contains("7391"));
    }

    [Fact]
    public async Task ThrowsIfCallerCancels()
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(200).WithDelay(TimeSpan.FromSeconds(1)));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        // Act & Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CreateClient(_bank.Url!).AuthorizeAsync(PaymentRequest, cancellation.Token));
    }

    [Fact]
    public async Task ReturnsUnavailableIfBankOmitsAuthorised()
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(200).WithBodyAsJson(new { authorization_code = "abc" }));

        // Act
        var result = await CreateClient(_bank.Url!).AuthorizeAsync(PaymentRequest, CancellationToken.None);

        // Assert
        Assert.Equal(BankAuthorizationOutcome.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task ReturnsAuthorizedIfBankOmitsCode()
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(200).WithBodyAsJson(new { authorized = true }));

        // Act
        var result = await CreateClient(_bank.Url!).AuthorizeAsync(PaymentRequest, CancellationToken.None);

        // Assert
        Assert.Equal(BankAuthorizationOutcome.Authorized, result.Outcome);
        Assert.Null(result.AuthorizationCode);
    }

    private void StubBank(IResponseBuilder response) =>
        _bank.Given(Request.Create().WithPath("/payments").UsingPost()).RespondWith(response);

    private BankClient CreateClient(string url, TimeSpan? timeout = null) =>
        new(new HttpClient { BaseAddress = new Uri(url), Timeout = timeout ?? TimeSpan.FromSeconds(5) },
            LoggerFactory.Create(logging => logging.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace)).CreateLogger<BankClient>());
}