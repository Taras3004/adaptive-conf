using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Interfaces;

namespace AdaptiveConf.Application.Services;

// Агрегує метрики: свого фронтенду (MetricsReport), ОС (CPU — первинна), eligibility і інших вузлів.
// Свої агреговані метрики публікує віддаленим учасникам через RoomHubConnection.
// Singleton. Знімок — вхід для RelayElector.
public sealed class MetricsService
{
    private readonly ISystemMetricsReceiver systemMetrics;
    private readonly IEligibilityChecker eligibility;
    private readonly IRoomHubConnection roomHub;
    private readonly NodeIdentity self;

    public MetricsService(
        ISystemMetricsReceiver systemMetrics,
        IEligibilityChecker eligibility,
        IRoomHubConnection roomHub,
        NodeIdentity self)
    {
        this.systemMetrics = systemMetrics;
        this.eligibility = eligibility;
        this.roomHub = roomHub;
        this.self = self;
    }

    // Від свого фронтенду (StatsCollector → FrontendHubConnection)
    public Task ReportLocalAsync(MetricsReport report, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    // Від інших вузлів (RoomHubConnection)
    public void ReportRemote(NodeMetrics metrics) => throw new NotImplementedException();

    // Свої агреговані метрики → віддаленим учасникам (RoomHubConnection.SendMetricsAsync)
    public Task PublishLocalAsync(CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public NodeMetrics? GetLocal() => throw new NotImplementedException();

    // Останні метрики всіх відомих вузлів, включно зі своїм
    public IReadOnlyList<NodeMetrics> GetSnapshot() => throw new NotImplementedException();
}
