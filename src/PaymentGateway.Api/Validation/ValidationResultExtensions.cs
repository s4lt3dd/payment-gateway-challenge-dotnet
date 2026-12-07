using System.Text.Json;

using FluentValidation.Results;

using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace PaymentGateway.Api.Validation;

public static class ValidationResultExtensions
{
    /// <summary>
    /// Converts validation failures into a <see cref="ModelStateDictionary"/>, ready for a 400 Problem Details response.
    /// </summary>
    /// <remarks>
    /// The validator works with C# property names ("CardNumber"). The contract says every error key is the JSON
    /// request field ("cardNumber"), so the conversion to camelCase happens here, at the HTTP edge, using the same
    /// naming policy as the JSON serializer.
    /// </remarks>
    public static ModelStateDictionary ToModelState(this ValidationResult result)
    {
        var modelState = new ModelStateDictionary();
        foreach (var failure in result.Errors)
        {
            modelState.AddModelError(JsonNamingPolicy.CamelCase.ConvertName(failure.PropertyName), failure.ErrorMessage);
        }

        return modelState;
    }
}