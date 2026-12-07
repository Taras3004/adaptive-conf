namespace AdaptiveConf.Application.Services;

// Вікно повернення (RoomOptions.ReturnWindow): позначає повернення, видаляє прострочених Lost
public sealed class ReconnectionService
{
    private readonly RoomStateStore store;

    public ReconnectionService(RoomStateStore store)
    {
        this.store = store;
    }

    // Втрачений учасник знову відповів на heartbeat
    public Task HandleReturnedAsync(Guid participantId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    // Викликається періодично
    public Task ExpireAsync(CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
