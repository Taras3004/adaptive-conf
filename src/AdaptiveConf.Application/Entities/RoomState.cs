using AdaptiveConf.Application.Enums;

namespace AdaptiveConf.Application.Entities;

// Репліка стану кімнати; є в кожного учасника. Єдиний писар — RoomStateStore.
public sealed record RoomState
{
    public required string RoomCode { get; init; }
    public required long Epoch { get; init; }
    public required TopologyMode Mode { get; init; }
    public required RoomStatus Status { get; init; }

    // Relay = координатор кімнати: допускає нових учасників і єдиний пише стан у межах епохи.
    // У режимі Relay він же ретранслює медіа; у FullMesh — лише координує.
    // null лише в стані NoRelay.
    public required Guid? RelayId { get; init; }

    public required IReadOnlyList<Guid> Successors { get; init; } // упорядкований: перший Active стає relay
    public required IReadOnlyList<Participant> Participants { get; init; } // порядок входу; лише додається (визначає offerer control-зв'язків)
}
