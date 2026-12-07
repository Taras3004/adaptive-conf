using AdaptiveConf.Application.Entities;

namespace AdaptiveConf.Application.Contracts;

// Запит на вхід від іншого вузла (node → node)
public sealed record JoinRequest
{
    public required string RoomCode { get; init; }
    public required string? Token { get; init; }
    public required Participant Participant { get; init; }

    // Стан, який знає вузол, що входить (повторний вхід після зміни relay). Хост приймає його, якщо епоха вища.
    public RoomState? KnownState { get; init; }
}
