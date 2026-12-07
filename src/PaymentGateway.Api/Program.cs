using System.Text.Json.Serialization;

using FluentValidation;

using Microsoft.AspNetCore.Mvc.Formatters;

using PaymentGateway.Api.Bank;
using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Services;
using PaymentGateway.Api.Validation;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// The validator reports missing fields, so the implicit [Required] on the request parameter would only add a stray "request" error key.
builder.Services
    .AddControllers(options =>
    {
        options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
        // No endpoint returns plain text; without this, Swagger offers text/plain as the default response type.
        options.OutputFormatters.RemoveType<StringOutputFormatter>();
    })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        // ASP.NET's web defaults accept "100" for a number; a payment contract should be strict about types.
        options.JsonSerializerOptions.NumberHandling = JsonNumberHandling.Strict;
    })
    .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = UnreadableRequestResponse.Create);
builder.Services.AddRouting(options => options.LowercaseUrls = true);
// Gives errors with no body of their own (e.g. a 404 for /api/payments/abc) a Problem Details body.
builder.Services.AddProblemDetails();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddSingleton<IPaymentsRepository, PaymentsRepository>();
builder.Services.AddScoped<PaymentService>();

// TimeProvider is injected so tests can control "now" with a FakeTimeProvider.
builder.Services.AddSingleton(TimeProvider.System);
// Singleton: the validator holds no per-request state, so one instance can be shared.
builder.Services.AddSingleton<IValidator<PostPaymentRequest>, PostPaymentRequestValidator>();

var baseUrl = builder.Configuration["Bank:BaseUrl"]
    ?? throw new InvalidOperationException("Bank:BaseUrl is missing.");

// From config so it can be tuned per environment without a rebuild, and shortened in tests.
var bankTimeout = builder.Configuration.GetValue("Bank:Timeout", TimeSpan.FromSeconds(10));

builder.Services.AddHttpClient<IBankClient, BankClient>(client =>
{
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = bankTimeout;
});

// Liveness only: it doesn't call the bank, so a bank outage can't get a healthy gateway restarted.
builder.Services.AddHealthChecks();

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// No UseHttpsRedirection: in a container, TLS ends at the load balancer in front of the gateway,
// and the container only listens on HTTP. `dotnet run` still offers HTTPS through launchSettings.
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health");

app.Run();