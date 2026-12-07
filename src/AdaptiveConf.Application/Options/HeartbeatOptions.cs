namespace AdaptiveConf.Application.Options;

public sealed record HeartbeatOptions
{
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(1);

    // Мовчання довше за Timeout = учасник втрачений (бюджет failover ≤ 3 с)
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);
}
