namespace AdaptiveConf.Application.Room;

// Результат одного переходу автомата кімнати: стан до і після та що саме змінилось.
// За ним викликач вирішує, що розсилати (ParticipantJoined/Left, RoomStateChanged) і чи змінилась роль вузла.
public sealed record RoomTransition
{
    public required RoomState Previous { get; init; }
    public required RoomState Current { get; init; }
    public IReadOnlyList<ParticipantInfo> Joined { get; init; } = [];
    public IReadOnlyList<Guid> Left { get; init; } = [];

    // Кімната закрита: не лишилось вузла, здатного стати ретранслятором
    public bool Closed { get; init; }

    public bool Changed => Closed || !ReferenceEquals(Previous, Current);
    public bool EpochAdvanced => Current.Epoch > Previous.Epoch;
    public bool RelayChanged => Current.RelayId != Previous.RelayId;

    internal static RoomTransition None(RoomState state) => new() { Previous = state, Current = state };
}
