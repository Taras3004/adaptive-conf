namespace AdaptiveConf.Application.Options;

public sealed record ElectionOptions
{
    public double MaxCpuPercent { get; init; } = 85;
    // Згенеровано ШІ, не перевірено експериментом — уточнити за вимірюваннями.
    // RTT, за якого складова якості = 0. Орієнтир ITU-T G.114: ≤150 мс в один бік ще прийнятно для розмови.
    public double MaxRttMs { get; init; } = 300;

    // Згенеровано ШІ, не перевірено експериментом — уточнити за вимірюваннями.
    // Поширений поріг джитера для інтерактивного аудіо/відео.
    public double MaxJitterMs { get; init; } = 30;

    // Згенеровано ШІ, не перевірено експериментом — уточнити за вимірюваннями.
    // Частка втрачених пакетів (0..1); понад ~5 % якість відео помітно падає.
    public double MaxLossFraction { get; init; } = 0.05;

    public double PerStreamKbps { get; init; } = 1500;

    public double UplinkWeight { get; init; } = 0.4;
    public double QualityWeight { get; init; } = 0.4;
    public double CpuWeight { get; init; } = 0.2;
    public double EligibilityWeight { get; init; } = 0.5;

    public double SwitchThreshold { get; init; } = 0.15;
    public TimeSpan Cooldown { get; init; } = TimeSpan.FromSeconds(10);
}
