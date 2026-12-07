namespace AdaptiveConf.Application.Contracts;

// RTCIceServer для фронтенду; береться з конфігу бекенда (Node:IceServers), за замовчуванням лише STUN
public sealed record IceServerConfig
{
    public required IReadOnlyList<string> Urls { get; init; }
    public string? Username { get; init; }
    public string? Credential { get; init; }
}
