using System.Collections.Concurrent;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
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

    private readonly ConcurrentDictionary<Guid, NodeMetrics> latest = new();
    private readonly Lazy<Task<EligibilityReport>> eligibilityReport;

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

        // Перевірка NAT дорога і результат не змінюється за час сесії: виконується один раз
        eligibilityReport = new Lazy<Task<EligibilityReport>>(() => this.eligibility.CheckAsync());
    }

    public Task<EligibilityReport> GetEligibilityAsync(CancellationToken cancellationToken = default) =>
        eligibilityReport.Value.WaitAsync(cancellationToken);

    // Від свого фронтенду (StatsCollector → FrontendHubConnection)
    public async Task ReportLocalAsync(MetricsReport report, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);

        var host = await systemMetrics.SampleAsync(cancellationToken);
        var eligible = await GetEligibilityAsync(cancellationToken);
        var links = report.Links ?? [];

        latest[self.ParticipantId] = new NodeMetrics
        {
            ParticipantId = self.ParticipantId,
            MeasuredAt = report.MeasuredAt,
            CpuPercent = host.CpuPercent,
            BrowserLimitation = Limitation(links),
            AvailableUploadKbps = links.Max(l => l.AvailableOutgoingKbps) ?? 0,
            CurrentUploadKbps = links.Sum(l => l.OutboundKbps ?? 0),
            UplinkRttMs = Average(links.Select(l => l.RttMs)),
            UplinkJitterMs = Average(links.Select(l => l.RemoteJitterMs ?? l.InboundJitterMs)),
            UplinkLossFraction = Average(links.Select(l => l.FractionLost)),
            Nat = eligible.Nat,
            Eligibility = eligible.Eligibility,
        };
    }

    // Від інших вузлів (RoomHubConnection)
    public void ReportRemote(NodeMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);

        if (metrics.ParticipantId != self.ParticipantId)
        {
            latest[metrics.ParticipantId] = metrics;
        }
    }

    // Свої агреговані метрики → віддаленим учасникам (на relay порт нічого не надсилає)
    public async Task PublishLocalAsync(CancellationToken cancellationToken = default)
    {
        if (GetLocal() is { } local)
        {
            await roomHub.SendMetricsAsync(local, cancellationToken);
        }
    }

    public NodeMetrics? GetLocal() => latest.TryGetValue(self.ParticipantId, out var local) ? local : null;

    // Останні метрики всіх відомих вузлів, включно зі своїм
    public IReadOnlyList<NodeMetrics> GetSnapshot() => latest.Values.ToList();

    // CPU — найважливіша причина (жорсткий фільтр електора); інакше найчастіша серед з'єднань
    private static QualityLimitationReason Limitation(IReadOnlyList<LinkStats> links)
    {
        if (links.Any(l => l.Limitation == QualityLimitationReason.Cpu))
        {
            return QualityLimitationReason.Cpu;
        }

        return links
            .Where(l => l.Limitation != QualityLimitationReason.None)
            .GroupBy(l => l.Limitation)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault(QualityLimitationReason.None);
    }

    private static double Average(IEnumerable<double?> values)
    {
        var known = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        return known.Count > 0 ? known.Average() : 0;
    }
}
