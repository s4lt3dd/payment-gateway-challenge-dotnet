using System.Collections.Concurrent;

using PaymentGateway.Api.Models;
using PaymentGateway.Api.Models.Responses;

namespace PaymentGateway.Api.Services;

public class PaymentsRepository : IPaymentsRepository
{
    private readonly ConcurrentDictionary<Guid, Payment> _payments = new();

    public void Add(Payment payment)
    {
        _payments.TryAdd(payment.Id, payment);
    }

    public Payment? Get(Guid id)
    {
        _payments.TryGetValue(id, out Payment? payment);
        return payment;
    }
}