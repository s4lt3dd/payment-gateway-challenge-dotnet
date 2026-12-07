using System.Diagnostics;
using System.Net;
using System.Text.Json;

using PaymentGateway.Api.Enums;

namespace PaymentGateway.Api.Bank;

public class BankClient : IBankClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<BankClient> _logger;
    private static readonly JsonSerializerOptions BankJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    // One template for every HTTP response, so a single query on Outcome or StatusCode finds all bank calls.
    private const string ResponseTemplate = "Bank authorization {Outcome}: status {StatusCode} in {ElapsedMs} ms";

    // HttpClient comes from AddHttpClient<IBankClient, BankClient>, with its BaseAddress already set from config.
    public BankClient(HttpClient httpClient, ILogger<BankClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<BankAuthorizationResult> AuthorizeAsync(BankAuthorizationRequest request, CancellationToken cancellationToken)
    {
        // Never log request or bankRequest: they contain the card number and CVV.
        var start = Stopwatch.GetTimestamp();
        double ElapsedMs() => Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        var bankRequest = new BankPaymentRequest
        {
            CardNumber = request.CardNumber,
            ExpiryDate = $"{request.ExpiryMonth:D2}/{request.ExpiryYear}",
            Currency = request.Currency,
            Amount = request.Amount,
            Cvv = request.Cvv
        };

        try
        {
            var response = await _httpClient.PostAsJsonAsync("payments", bankRequest, BankJson, cancellationToken);

            var statusCode = (int)response.StatusCode;

            // Warning: the bank failed, as it sometimes will. Nothing is wrong with our code.
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                _logger.LogWarning(ResponseTemplate, BankAuthorizationOutcome.Unavailable, statusCode, ElapsedMs());
                return Unavailable();
            }

            // Error: e.g. a 400, which our validation should prevent. Someone needs to look at this.
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError(ResponseTemplate, BankAuthorizationOutcome.Unavailable, statusCode, ElapsedMs());
                return Unavailable();
            }

            var body = await response.Content.ReadFromJsonAsync<BankPaymentResponse>(BankJson, cancellationToken);
            if (body is null)
            {
                _logger.LogError("Bank authorization {Outcome}: status {StatusCode} with an empty body in {ElapsedMs} ms",
                    BankAuthorizationOutcome.Unavailable, statusCode, ElapsedMs());
                return Unavailable();
            }

            if (body.Authorized is not bool authorised)
            {
                _logger.LogError("Bank authorization {Outcome}: status {StatusCode} without an authorized flag in {ElapsedMs} ms",
                    BankAuthorizationOutcome.Unavailable, statusCode, ElapsedMs());
                return Unavailable();
            }

            var outcome = authorised ? BankAuthorizationOutcome.Authorized : BankAuthorizationOutcome.Declined;
            _logger.LogInformation(ResponseTemplate, outcome, statusCode, ElapsedMs());

            // Still Authorized: the bank has reserved the money, so a 502 would make the merchant retry and charge twice.
            if (authorised && string.IsNullOrEmpty(body.AuthorizationCode))
            {
                _logger.LogWarning("Bank authorization {Outcome} without an authorization code", outcome);
            }

            return new BankAuthorizationResult
            {
                Outcome = outcome,
                AuthorizationCode = authorised ? body.AuthorizationCode : null
            };
        }
        catch (HttpRequestException ex)
        {
            // Couldn't reach the bank at all.
            _logger.LogWarning(ex, "Bank authorization {Outcome}: request failed after {ElapsedMs} ms",
                BankAuthorizationOutcome.Unavailable, ElapsedMs());
            return Unavailable();
        }
        catch (JsonException ex)
        {
            // A 2xx with a body we can't read: the bank broke its contract.
            // Not ex, ex.Message or ex.Path: they can quote the bank's raw text, which could include card data. The position is safe.
            _logger.LogError("Bank authorization {Outcome}: unreadable response ({ExceptionType} at line {LineNumber}, byte {BytePosition}) after {ElapsedMs} ms",
                BankAuthorizationOutcome.Unavailable, ex.GetType().Name, ex.LineNumber, ex.BytePositionInLine, ElapsedMs());
            return Unavailable();
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient timed out; our caller didn't cancel. We don't know whether the bank charged the card.
            // Its own outcome, not Unavailable: the merchant must not retry blindly, or the shopper could be charged twice.
            _logger.LogWarning(ex, "Bank authorization {Outcome}: no response after {ElapsedMs} ms",
                BankAuthorizationOutcome.TimedOut, ElapsedMs());
            return new BankAuthorizationResult { Outcome = BankAuthorizationOutcome.TimedOut };
        }
    }

    private static BankAuthorizationResult Unavailable() => new() { Outcome = BankAuthorizationOutcome.Unavailable };

    // The bank's contract. Private so nothing outside this class can depend on it.
    private record BankPaymentRequest
    {
        public required string CardNumber { get; init; }
        public required string ExpiryDate { get; init; } // "MM/yyyy"
        public required string Currency { get; init; }
        public required int Amount { get; init; }
        public required string Cvv { get; init; }
    }

    private record BankPaymentResponse
    {
        public bool? Authorized { get; init; }
        public string? AuthorizationCode { get; init; } // may be absent when declined
    }
}