using AdaptiveConf.Application.Enums;

namespace AdaptiveConf.Application.Entities;

public sealed record AuditEntry
{
    public required DateTimeOffset At { get; init; }
    public required string RoomCode { get; init; }
    public required long Epoch { get; init; }
    public required RoomEventType Event { get; init; }
    public Guid? ParticipantId { get; init; }
    public string? Details { get; init; }
}
