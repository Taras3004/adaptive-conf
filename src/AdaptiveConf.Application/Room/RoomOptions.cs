namespace AdaptiveConf.Application.Room;

public sealed record RoomOptions
{
    // Верхня межа кількості учасників кімнати (разом із ретранслятором)
    public int MaxParticipants { get; init; } = 8;
}
