using AdaptiveConf.Application.Contracts;

namespace AdaptiveConf.Application.Interfaces;

// Порт компонента SystemMetricsReceiver: CPU ОС (первинна метрика)
public interface ISystemMetricsReceiver
{
    Task<HostSample> SampleAsync(CancellationToken cancellationToken = default);
}
