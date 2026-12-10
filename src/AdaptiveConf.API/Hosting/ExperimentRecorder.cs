using System.Globalization;
using System.Text;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Services;

namespace AdaptiveConf.API.Hosting;

// Запис даних для експериментів (Mesh vs Relay, час відновлення): консоль + CSV у робочому каталозі вузла.
// experiment-{port}-metrics.csv — рядок на кожне медіаз'єднання щосекунди;
// experiment-{port}-failover.csv — рядок на кожну зміну relay, яку бачив цей вузол.
// Лише спостерігає: нічого не змінює в стані кімнати.
public sealed class ExperimentRecorder
{
    private static readonly TimeSpan ConsoleEvery = TimeSpan.FromSeconds(5);

    private const string MetricsHeader =
        "time_utc,node,name,mode,role,active_participants,peer,local_candidate,remote_candidate,out_kbps,in_kbps,avail_out_kbps,rtt_ms,jitter_ms,loss_fraction,limitation,cpu_percent";

    private const string FailoverHeader =
        "time_utc,node,name,role_after,epoch,kind,old_relay,new_relay,last_heartbeat_utc,detected_utc,state_applied_utc,first_frame_utc,heartbeat_to_detect_ms,detect_to_state_ms,state_to_media_ms,total_ms";

    private readonly RoomStateStore store;
    private readonly MetricsService metrics;
    private readonly HeartbeatService heartbeat;
    private readonly FailoverHandler failover;
    private readonly NodeIdentity self;
    private readonly ILogger<ExperimentRecorder> logger;
    private readonly string metricsPath;
    private readonly string failoverPath;
    private readonly object fileLock = new();

    private DateTimeOffset lastConsoleAt = DateTimeOffset.MinValue;

    public ExperimentRecorder(
        RoomStateStore store,
        MetricsService metrics,
        HeartbeatService heartbeat,
        FailoverHandler failover,
        NodeIdentity self,
        ExperimentOptions options,
        ILogger<ExperimentRecorder> logger)
    {
        this.store = store;
        this.metrics = metrics;
        this.heartbeat = heartbeat;
        this.failover = failover;
        this.self = self;
        this.logger = logger;
        metricsPath = Path.GetFullPath($"experiment-{options.Port}-metrics.csv");
        failoverPath = Path.GetFullPath($"experiment-{options.Port}-failover.csv");
    }

    public void RecordMetrics(MetricsReport report)
    {
        if (store.State is not { Status: not RoomStatus.Closed } s || report.Links.Count == 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var role = store.IsRelay ? NodeRole.Relay : NodeRole.Participant;
        int active = s.Participants.Count(p => p.Status == ParticipantStatus.Active);
        double cpu = metrics.GetLocal()?.CpuPercent ?? double.NaN;

        var rows = new StringBuilder();
        foreach (var l in report.Links)
        {
            rows.AppendLine(Csv(now.ToString("O", CultureInfo.InvariantCulture), Short(self.ParticipantId), self.DisplayName,
                s.Mode, role, active, Short(l.PeerId), l.LocalCandidateType, l.RemoteCandidateType,
                l.OutboundKbps, l.InboundKbps, l.AvailableOutgoingKbps, l.RttMs, l.RemoteJitterMs ?? l.InboundJitterMs,
                l.FractionLost, l.Limitation, cpu));
        }
        Append(metricsPath, MetricsHeader, rows.ToString());

        if (now - lastConsoleAt >= ConsoleEvery)
        {
            lastConsoleAt = now;
            logger.LogInformation(
                "[METRICS] mode={Mode} role={Role} n={N} out={Out:F0}kbps in={In:F0}kbps rtt={Rtt:F0}ms jitter={Jitter:F1}ms loss={Loss:F2}% cpu={Cpu:F0}% pairs={Pairs}",
                s.Mode, role, active,
                report.Links.Sum(l => l.OutboundKbps ?? 0),
                report.Links.Sum(l => l.InboundKbps ?? 0),
                Avg(report.Links.Select(l => l.RttMs)),
                Avg(report.Links.Select(l => l.RemoteJitterMs ?? l.InboundJitterMs)),
                Avg(report.Links.Select(l => l.FractionLost)) * 100,
                cpu,
                string.Join(' ', report.Links.Select(l => $"{Short(l.PeerId)}:{Pair(l)}")));
        }
    }

    public void RecordFailover(FailoverReport report)
    {
        var lastHeartbeat = report.OldRelayId is { } old ? heartbeat.LastHeardFrom(old) : null;
        var detected = report.OldRelayId is { } o ? failover.DetectedAt(o) : null;

        // Виявлення, старше за попередній пінг, належить іншій події
        if (detected is { } d && lastHeartbeat is { } hb && d < hb)
        {
            detected = null;
        }

        double? hbToDetect = Ms(lastHeartbeat, detected);
        double? detectToState = Ms(detected, report.StateAppliedAt);
        double? stateToMedia = Ms(report.StateAppliedAt, report.FirstFrameAt);
        double? total = Ms(lastHeartbeat, report.FirstFrameAt);
        string kind = report.Planned ? "planned" : "failover";
        var role = store.IsRelay ? NodeRole.Relay : NodeRole.Participant;

        logger.LogWarning(
            "[FAILOVER] epoch={Epoch} kind={Kind} old={Old} new={New} role_after={Role} | last_heartbeat→detect={HbDetect}, detect→state={DetectState}, state→first_frame={StateMedia} | TOTAL={Total}",
            report.Epoch, kind, Short(report.OldRelayId), Short(report.NewRelayId), role,
            Fmt(hbToDetect), detected is null ? "n/a (стан від іншого вузла)" : Fmt(detectToState), Fmt(stateToMedia), Fmt(total));

        Append(failoverPath, FailoverHeader, Csv(DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Short(self.ParticipantId), self.DisplayName, role, report.Epoch, kind, Short(report.OldRelayId), Short(report.NewRelayId),
            Iso(lastHeartbeat), Iso(detected), Iso(report.StateAppliedAt), Iso(report.FirstFrameAt),
            hbToDetect, detectToState, stateToMedia, total) + Environment.NewLine);
    }

    private void Append(string path, string header, string text)
    {
        try
        {
            lock (fileLock)
            {
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, header + Environment.NewLine);
                }
                File.AppendAllText(path, text);
            }
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Cannot write {Path}", path);
        }
    }

    private static string Pair(LinkStats l) =>
        l.LocalCandidateType == CandidateType.Relay || l.RemoteCandidateType == CandidateType.Relay ? "relay"
        : l.LocalCandidateType is CandidateType.Srflx or CandidateType.Prflx || l.RemoteCandidateType is CandidateType.Srflx or CandidateType.Prflx ? "srflx"
        : l.LocalCandidateType == CandidateType.Host ? "host"
        : "unknown";

    private static double Avg(IEnumerable<double?> values)
    {
        var known = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        return known.Count > 0 ? known.Average() : double.NaN;
    }

    private static double? Ms(DateTimeOffset? from, DateTimeOffset? to) =>
        from is { } f && to is { } t ? Math.Round((t - f).TotalMilliseconds) : null;

    private static string Fmt(double? ms) => ms is { } v ? v.ToString("F0", CultureInfo.InvariantCulture) + " ms" : "n/a";

    private static string Iso(DateTimeOffset? at) => at?.ToString("O", CultureInfo.InvariantCulture) ?? "";

    private static string Short(Guid? id) => id?.ToString()[..8] ?? "";

    private static string Csv(params object?[] values) => string.Join(',', values.Select(v => v switch
    {
        null => "",
        double d when double.IsNaN(d) => "",
        double d => d.ToString("0.###", CultureInfo.InvariantCulture),
        string s when s.Contains(',') || s.Contains('"') => $"\"{s.Replace("\"", "\"\"")}\"",
        _ => Convert.ToString(v, CultureInfo.InvariantCulture),
    }));
}

public sealed record ExperimentOptions
{
    public required int Port { get; init; }
}
