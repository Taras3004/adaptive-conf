using AdaptiveConf.Application.Enums;

namespace AdaptiveConf.Application.Entities;

// Одна участь цього вузла в кімнаті: від входу (створення) до виходу або останнього збереження
public sealed record SessionRecord
{
    public long Id { get; init; }
    public required string RoomCode { get; init; }
    public required TopologyMode Mode { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required DateTimeOffset LastSeenAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; } // null — застосунок закрито без виходу з кімнати
    public required int MaxParticipants { get; init; }
    public long BytesSent { get; init; }
    public long BytesReceived { get; init; }
}
