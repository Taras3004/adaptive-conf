using System.Collections.Concurrent;

namespace AdaptiveConf.Application.Services;

// Реагує на втрату учасника (від HeartbeatService) і просить Store виконати перехід.
// Якщо втрачений був relay, Store піднімає першого Active наступника; RelayElector у цьому шляху не запускається.
// Наступники перераховуються вже після публікації нового стану.
public sealed class FailoverHandler
{
    private readonly RoomStateStore store;
    private readonly TimeProvider time;

    // Коли цей вузол сам виявив втрату (для вимірювання failover)
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> detectedAt = new();

    public FailoverHandler(RoomStateStore store, TimeProvider time)
    {
        this.store = store;
        this.time = time;
    }

    public DateTimeOffset? DetectedAt(Guid participantId) =>
        detectedAt.TryGetValue(participantId, out var at) ? at : null;

    public async Task HandleLostAsync(Guid participantId, CancellationToken cancellationToken = default)
    {
        detectedAt[participantId] = time.GetUtcNow();
        var transition = await store.MarkLostAsync(participantId, cancellationToken);

        if (transition is { RelayChanged: true } && store.IsRelay)
        {
            await store.RecalculateSuccessorsAsync(cancellationToken);
        }
    }
}
