using AdaptiveConf.Application.Enums;

namespace AdaptiveConf.Application.Contracts;

// Від свого фронтенду (FrontendHubConnection.CreateRoom)
public sealed record CreateRoomRequest
{
    public required string DisplayName { get; init; }
    public required TopologyMode Mode { get; init; }
}
