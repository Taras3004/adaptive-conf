using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;

namespace AdaptiveConf.Infrastructure.Eligibility;

// Заглушка (MoSCoW: реальне визначення NAT/UPnP скорочено). Вузол вважається Unknown:
// електор не відкидає його фільтром Symmetric, але й не дає бонусу Eligible.
public sealed class EligibilityChecker : IEligibilityChecker
{
    public Task<EligibilityReport> CheckAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new EligibilityReport
        {
            Eligibility = HostEligibility.Unknown,
            Nat = NatClass.Unknown,
            PublicEndpoint = null,
            Details = "NAT detection is not implemented (stub)",
        });
}
