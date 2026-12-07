using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using PaymentGateway.Api.Controllers;
using PaymentGateway.Api.Enums;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Services;

using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PaymentGateway.Api.Tests;

public class PaymentsControllerTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    // WireMock stands in for the bank in the POST tests.
    private readonly WireMockServer _bank = WireMockServer.Start();

    // Disposing the factory also disposes every factory derived from it with WithWebHostBuilder.
    private readonly WebApplicationFactory<PaymentsController> _factory = new();

    public void Dispose()
    {
        _factory.Dispose();
        _bank.Stop();
    }

    private static readonly object ValidPayment = new
    {
        cardNumber = "2222405343248877",
        expiryMonth = 4,
        expiryYear = 2099,
        currency = "GBP",
        amount = 1050,
        cvv = "123"
    };

    // If the bank URL is read before this override applies, the app still calls localhost:8080.
    private HttpClient CreateClientWithBank(string bankTimeout = "00:00:10") =>
        _factory
            .WithWebHostBuilder(builder => builder
                .UseSetting("Bank:BaseUrl", _bank.Url)
                .UseSetting("Bank:Timeout", bankTimeout)
                .ConfigureServices(services => services.AddSingleton<ILoggerProvider>(_logs)))
            .CreateClient();

    // Every log line from the app, so tests can check card data never reaches the logs.
    private readonly CapturingLoggerProvider _logs = new();

    private void StubBank(IResponseBuilder response) =>
        _bank.Given(Request.Create().WithPath("/payments").UsingPost()).RespondWith(response);

    private void StubBankAuthorizes(bool authorized) =>
        StubBank(Response.Create().WithStatusCode(200).WithBodyAsJson(new { authorized, authorization_code = authorized ? "abc" : "" }));

    [Fact]
    public async Task RetrievesAPaymentSuccessfully()
    {
        // Arrange
        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            ExpiryYear = 2028,
            ExpiryMonth = 5,
            Amount = 5000,
            CardNumberLastFour = "4245",
            Currency = "GBP",
            Status = PaymentStatus.Authorized
        };

        var paymentsRepository = new PaymentsRepository();
        paymentsRepository.Add(payment);

        var client = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services
                .AddSingleton<IPaymentsRepository>(paymentsRepository)))
            .CreateClient();

        // Act
        var response = await client.GetAsync($"/api/payments/{payment.Id}");
        var paymentResponse = await response.Content.ReadFromJsonAsync<PaymentResponse>(Json);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(paymentResponse);
        Assert.Equal(payment.Id, paymentResponse?.Id);
        Assert.Equal(payment.ExpiryYear, paymentResponse?.ExpiryYear);
        Assert.Equal(payment.ExpiryMonth, paymentResponse?.ExpiryMonth);
        Assert.Equal(payment.Amount, paymentResponse?.Amount);
        Assert.Equal(payment.Currency, paymentResponse?.Currency);
        Assert.Equal(payment.CardNumberLastFour, paymentResponse?.CardNumberLastFour);
        Assert.Equal(payment.Status, paymentResponse?.Status);
    }

    [Fact]
    public async Task Returns404IfPaymentNotFound()
    {
        // Arrange
        var client = _factory.CreateClient();

        // Act
        var response = await client.GetAsync($"/api/Payments/{Guid.NewGuid()}");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Returns400IfPaymentIsInvalid()
    {
        // Arrange
        var client = _factory.CreateClient();
        var body = new
        {
            cardNumber = "abc",
            expiryMonth = 1,
            expiryYear = 2020,
            currency = "GBP",
            amount = 1050
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/Payments", body);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(problem.RootElement.TryGetProperty("traceId", out _));

        var errorKeys = problem.RootElement.GetProperty("errors").EnumerateObject().Select(e => e.Name).Order();
        Assert.Equal(["cardNumber", "cvv", "expiryMonth", "expiryYear"], errorKeys);
    }

    [Fact]
    public async Task Returns201IfBankAuthorizes()
    {
        // Arrange
        StubBankAuthorizes(true);
        var client = CreateClientWithBank();

        // Act
        var response = await client.PostAsJsonAsync("/api/Payments", ValidPayment);
        var payment = await response.Content.ReadFromJsonAsync<PaymentResponse>(Json);

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(payment);
        Assert.Equal(PaymentStatus.Authorized, payment!.Status);
        Assert.Equal("8877", payment.CardNumberLastFour);
        Assert.Equal(4, payment.ExpiryMonth);
        Assert.Equal(2099, payment.ExpiryYear);
        Assert.Equal("GBP", payment.Currency);
        Assert.Equal(1050, payment.Amount);
        Assert.EndsWith($"/api/payments/{payment.Id}", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Returns201IfBankDeclines()
    {
        // Arrange
        StubBankAuthorizes(false);
        var client = CreateClientWithBank();

        // Act
        var response = await client.PostAsJsonAsync("/api/Payments", ValidPayment);
        var payment = await response.Content.ReadFromJsonAsync<PaymentResponse>(Json);

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(PaymentStatus.Declined, payment?.Status);
    }

    [Fact]
    public async Task Returns502IfBankUnavailable()
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(503));
        var client = CreateClientWithBank();

        // Act
        var response = await client.PostAsJsonAsync("/api/Payments", ValidPayment);

        // Assert
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Returns504IfBankTimesOut()
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(200).WithDelay(TimeSpan.FromSeconds(1)));
        var client = CreateClientWithBank(bankTimeout: "00:00:00.2");

        // Act
        var response = await client.PostAsJsonAsync("/api/payments", ValidPayment);

        // Assert
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task DoesNotCallBankIfPaymentIsInvalid()
    {
        // Arrange
        var client = CreateClientWithBank();

        // Act
        var response = await client.PostAsJsonAsync("/api/Payments", new { cardNumber = "abc" });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_bank.LogEntries);
    }

    [Fact]
    public async Task CreatedPaymentCanBeRetrieved()
    {
        // Arrange
        StubBankAuthorizes(true);
        var client = CreateClientWithBank();
        var created = await client.PostAsJsonAsync("/api/Payments", ValidPayment);
        var createdPayment = await created.Content.ReadFromJsonAsync<PaymentResponse>(Json);

        // Act
        var response = await client.GetAsync(created.Headers.Location);
        var retrievedPayment = await response.Content.ReadFromJsonAsync<PaymentResponse>(Json);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(createdPayment, retrievedPayment);
    }

    [Fact]
    public async Task ResponseNeverContainsCardNumberOrCvv()
    {
        // Arrange
        StubBankAuthorizes(true);
        var client = CreateClientWithBank();

        // Act
        var response = await client.PostAsJsonAsync("/api/Payments", ValidPayment);
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);

        // Assert
        var fields = json.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        Assert.DoesNotContain("2222405343248877", body);
        Assert.NotEmpty(_logs.Lines);
        Assert.DoesNotContain(_logs.Lines, line => line.Contains("2222405343248877"));
        Assert.DoesNotContain("cardNumber", fields);
        Assert.DoesNotContain("cvv", fields);
        Assert.DoesNotContain("authorizationCode", fields);
        Assert.Equal("Authorized", json.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Returns400IfAmountIsAString()
    {
        // Arrange
        var client = CreateClientWithBank();
        var body = new { cardNumber = "2222405343248877", expiryMonth = 4, expiryYear = 2099, currency = "GBP", amount = "1050", cvv = "123" };

        // Act
        var response = await client.PostAsJsonAsync("/api/payments", body);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_bank.LogEntries);
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("amount", out _));
    }

    [Theory]
    [InlineData("{\"cardNumber\": \"4242424242424241\", \"cvv\": n7391}")]
    [InlineData("{\"cardNumber\": \"4242424242424241\", \"cvv\": \"7391\", \"amount\": \"ten\"}")]
    [InlineData("\"4242424242424241 7391\"")]
    public async Task UnreadableRequestDoesNotEchoCardData(string json)
    {
        // Arrange
        var client = CreateClientWithBank();

        // Act
        var response = await client.PostAsync("/api/payments", new StringContent(json, Encoding.UTF8, "application/json"));
        var body = await response.Content.ReadAsStringAsync();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("traceId", body);
        Assert.DoesNotContain("4242424242424241", body);
        Assert.DoesNotContain("7391", body);
        Assert.DoesNotContain("System.", body);
        Assert.DoesNotContain("PaymentGateway.", body);
        Assert.NotEmpty(_logs.Lines);
        Assert.DoesNotContain(_logs.Lines, line => line.Contains("4242424242424241") || line.Contains("7391"));
        Assert.Empty(_bank.LogEntries);
    }

    [Fact]
    public async Task Returns404ProblemIfIdIsNotAGuid()
    {
        // Arrange
        var client = _factory.CreateClient();

        // Act
        var response = await client.GetAsync("/api/payments/abc");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task StoresPaymentIfMerchantDisconnects()
    {
        // Arrange
        StubBank(Response.Create().WithStatusCode(200).WithDelay(TimeSpan.FromMilliseconds(500))
            .WithBodyAsJson(new { authorized = true, authorization_code = "abc" }));
        var client = CreateClientWithBank();
        await client.GetAsync("/health"); // start the server first, so the disconnect lands mid-request
        using var disconnect = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.PostAsJsonAsync("/api/payments", ValidPayment, disconnect.Token));

        // Assert: the bank call finishes after the merchant has gone, and the payment is still recorded.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!_logs.Lines.Any(IsStoredPayment) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.Contains(_logs.Lines, IsStoredPayment);

        static bool IsStoredPayment(string line) => line.StartsWith("Payment ") && line.Contains(" Authorized");
    }
}