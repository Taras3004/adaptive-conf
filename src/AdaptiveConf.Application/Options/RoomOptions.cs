namespace AdaptiveConf.Application.Options;

public sealed record RoomOptions
{
    // Верхня межа кількості учасників кімнати (разом із relay)
    public int MaxParticipants { get; init; } = 8;

    // Вікно повернення втраченого учасника (ADR-0002)
    public TimeSpan ReturnWindow { get; init; } = TimeSpan.FromSeconds(30);
}
