using System.Text.Json;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace PaymentGateway.Api.Validation;

/// <summary>
/// The 400 for a body that can't be deserialized (bad JSON, or a value of the wrong type), before the validator runs.
/// </summary>
/// <remarks>
/// ASP.NET's own messages quote the offending JSON, so "cvv": n7391 would echo the CVV back, and they name .NET types.
/// This keeps the field key but replaces every message. Validator errors don't come through here:
/// the controller calls ValidationProblem(modelState), which doesn't use this factory.
/// </remarks>
public static class UnreadableRequestResponse
{
    private const string BodyKey = "$";

    public static IActionResult Create(ActionContext context)
    {
        var errors = new ModelStateDictionary();
        foreach (var (key, entry) in context.ModelState)
        {
            if (entry.Errors.Count == 0)
            {
                continue;
            }

            // "$.amount" becomes "amount", so every key is a request field again. "$" or "" is the body as a whole.
            var field = key.StartsWith("$.") ? JsonNamingPolicy.CamelCase.ConvertName(key[2..]) : BodyKey;
            var message = field == BodyKey
                ? "The request body is not a valid payment request."
                : "The value has the wrong type or format.";
            errors.AddModelError(field, message);
        }

        // Field names only, never values, as in the controller's rejection log.
        var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(UnreadableRequestResponse));
        logger.LogInformation("Payment rejected: unreadable {Fields}", errors.Keys);

        // The factory adds type, title and traceId, so this 400 looks like every other one.
        var problemDetailsFactory = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();
        var problem = problemDetailsFactory.CreateValidationProblemDetails(context.HttpContext, errors);
        return new BadRequestObjectResult(problem) { ContentTypes = { "application/problem+json" } };
    }
}