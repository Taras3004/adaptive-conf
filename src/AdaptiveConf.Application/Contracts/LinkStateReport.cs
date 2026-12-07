using AdaptiveConf.Application.Enums;

namespace AdaptiveConf.Application.Contracts;

// Від свого фронтенду: підказка про стан control-зв'язку. Остаточне рішення про втрату — за HeartbeatService.
public sealed record LinkStateReport
{
    public required Guid PeerId { get; init; }
    public required LinkState State { get; init; }
}
