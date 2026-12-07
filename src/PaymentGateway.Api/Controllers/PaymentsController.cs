using FluentValidation;

using Microsoft.AspNetCore.Mvc;

using PaymentGateway.Api.Models.Requests;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Services;
using PaymentGateway.Api.Validation;

namespace PaymentGateway.Api.Controllers;

[Route("api/[controller]")]
[ApiController]
public class PaymentsController : ControllerBase
{
    private readonly IPaymentsRepository _paymentsRepository;
    private readonly IValidator<PostPaymentRequest> _validator;
    private readonly PaymentService _paymentService;
    private readonly ILogger<PaymentsController> _logger;

    public PaymentsController(IPaymentsRepository paymentsRepository, IValidator<PostPaymentRequest> validator, PaymentService paymentService, ILogger<PaymentsController> logger)
    {
        _paymentsRepository = paymentsRepository;
        _validator = validator;
        _paymentService = paymentService;
        _logger = logger;
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(PaymentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public ActionResult<PaymentResponse> GetPayment(Guid id)
    {
        var payment = _paymentsRepository.Get(id);

        return payment is null ? NotFound() : Ok(PaymentResponse.From(payment));
    }

    [HttpPost]
    [ProducesResponseType(typeof(PaymentResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<PaymentResponse>> PostPayment(PostPaymentRequest request)
    {
        var validationResult = _validator.Validate(request);
        if (!validationResult.IsValid)
        {
            var modelState = validationResult.ToModelState();
            // Field names only, matching the response's error keys: never log values, which include the card number and CVV.
            _logger.LogInformation("Payment rejected: invalid {Fields}", modelState.Keys);
            return ValidationProblem(modelState);
        }

        var result = await _paymentService.ProcessAsync(request);

        // In both cases nothing was stored. The status tells the merchant whether a retry is safe.
        if (result.IsBankUnavailable)
        {
            return result.IsBankTimedOut
                ? Problem(statusCode: StatusCodes.Status504GatewayTimeout, title: "Gateway Timeout",
                    detail: "The bank did not respond in time, so the outcome is unknown. Retrying may charge the card twice.")
                : Problem(statusCode: StatusCodes.Status502BadGateway, title: "Bad Gateway",
                    detail: "The bank could not process the payment. No payment was created.");
        }

        return CreatedAtAction(nameof(GetPayment), new { id = result.Payment.Id }, PaymentResponse.From(result.Payment));
    }
}