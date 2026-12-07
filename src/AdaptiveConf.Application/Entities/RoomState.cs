using AdaptiveConf.Application.Enums;

namespace AdaptiveConf.Application.Entities;

// Репліка стану кімнати; є в кожного учасника. Єдиний писар — RoomStateStore.
public sealed record RoomState
{
    public required string RoomCode { get; init; }
    public required long Epoch { get; init; }
    public required TopologyMode Mode { get; init; }
    public required RoomStatus Status { get; init; }
    public required Guid? RelayId { get; init; } // null у FullMesh і в стані NoRelay
    public required IReadOnlyList<Guid> Successors { get; init; } // упорядкований: перший Active стає relay
    public required IReadOnlyList<Participant> Participants { get; init; }
    public required Uri? EntryPoint { get; init; } // куди заходять нові учасники; null, якщо вхід зараз неможливий
}
