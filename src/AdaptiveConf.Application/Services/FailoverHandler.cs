namespace AdaptiveConf.Application.Services;

// Реагує на втрату учасника (від HeartbeatService) і просить Store виконати перехід.
// Якщо втрачений був relay, Store піднімає першого Active наступника; RelayElector у цьому шляху не запускається.
// Наступники перераховуються вже після публікації нового стану.
public sealed class FailoverHandler
{
    private readonly RoomStateStore store;

    public FailoverHandler(RoomStateStore store)
    {
        this.store = store;
    }

    public async Task HandleLostAsync(Guid participantId, CancellationToken cancellationToken = default)
    {
        var transition = await store.MarkLostAsync(participantId, cancellationToken);

        if (transition is { RelayChanged: true } && store.IsRelay)
        {
            await store.RecalculateSuccessorsAsync(cancellationToken);
        }
    }
}
