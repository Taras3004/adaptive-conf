using AdaptiveConf.Application.Enums;

namespace AdaptiveConf.Application.Entities;

public sealed record Participant
{
    public required Guid Id { get; init; } // стабільний ParticipantId, не SignalR ConnectionId
    public required string DisplayName { get; init; }
    public required HostEligibility Eligibility { get; init; }
    public ParticipantStatus Status { get; init; } = ParticipantStatus.Active;
    public DateTimeOffset? LostSince { get; init; }
}
