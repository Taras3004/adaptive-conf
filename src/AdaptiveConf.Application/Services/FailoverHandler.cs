namespace AdaptiveConf.Application.Services;

// Реагує на втрату учасника (від HeartbeatService) і просить Store виконати перехід.
// Якщо втрачений був relay, Store піднімає першого Active наступника; RelayElector тут не запускається.
public sealed class FailoverHandler
{
    private readonly RoomStateStore store;

    public FailoverHandler(RoomStateStore store)
    {
        this.store = store;
    }

    public Task HandleLostAsync(Guid participantId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
