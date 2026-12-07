using AdaptiveConf.Application.Contracts;

namespace AdaptiveConf.Application.Interfaces;

// Порт компонента EligibilityChecker: NAT-клас і придатність вузла бути relay
public interface IEligibilityChecker
{
    Task<EligibilityReport> CheckAsync(CancellationToken cancellationToken = default);
}
