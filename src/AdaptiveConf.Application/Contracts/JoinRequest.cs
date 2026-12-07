using AdaptiveConf.Application.Entities;

namespace AdaptiveConf.Application.Contracts;

// Запит на вхід (PeerMessage JoinRequest): новачок → вузол, що прийняв рядок → relay
public sealed record JoinRequest
{
    public required string RoomCode { get; init; }
    public required Participant Participant { get; init; }
}
