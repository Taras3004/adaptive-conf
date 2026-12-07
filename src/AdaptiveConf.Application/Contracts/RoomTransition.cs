using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;

namespace AdaptiveConf.Application.Contracts;

// Результат одного переходу RoomStateStore: стан до і після та подія, що його спричинила.
// За ним Store вирішує, що публікувати (іншим вузлам, своєму фронтенду, в аудит).
public sealed record RoomTransition
{
    public required RoomState? Previous { get; init; } // null для створення/першого отриманого стану
    public required RoomState Current { get; init; }
    public required RoomEventType Event { get; init; }
    public Guid? ParticipantId { get; init; } // кого стосується подія (втрачений, повернувся, ...)

    public bool Changed => !ReferenceEquals(Previous, Current);
    public bool EpochAdvanced => Previous is null || Current.Epoch > Previous.Epoch;
    public bool RelayChanged => Previous?.RelayId != Current.RelayId;
}
