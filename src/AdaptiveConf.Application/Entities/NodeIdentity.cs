namespace AdaptiveConf.Application.Entities;

// Локальний вузол. ParticipantId генерується один раз і не змінюється при реконекті.
public sealed record NodeIdentity
{
    public required Guid ParticipantId { get; init; }
    public required string DisplayName { get; init; }
    public required Uri Endpoint { get; init; } // адреса цього бекенду, досяжна для інших вузлів
}
