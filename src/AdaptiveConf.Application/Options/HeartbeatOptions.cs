namespace AdaptiveConf.Application.Options;

public sealed record HeartbeatOptions
{
    public TimeSpan Interval { get; init; } = TimeSpan.FromMilliseconds(500);

    // Мовчання довше за Timeout = учасник втрачений. Виявлення займає Timeout + до одного Interval,
    // тож щоб увесь failover вклався в бюджет ≤ 3 с, Timeout має бути помітно меншим за 3 с.
    // 2 с = 4 пропущені пінги поспіль; уточнити за вимірюваннями на живій мережі.
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(2);

    // Пільговий період вузла, від якого ще не було жодного пінгу (новий учасник будує control-зв'язки).
    // Діє до першого heartbeat від нього.
    public TimeSpan JoinGrace { get; init; } = TimeSpan.FromSeconds(10);
}
