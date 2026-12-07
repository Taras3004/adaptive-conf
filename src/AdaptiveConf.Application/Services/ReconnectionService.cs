namespace AdaptiveConf.Application.Services;

// Вікно повернення (RoomOptions.ReturnWindow): позначає повернення і видаляє прострочених Lost.
// Повернення фіксує HeartbeatService, коли пінг знову прийшов (control-зв'язок відновився сам
// або через новий ручний обмін). Адрес вузлів немає, тож активно «шукати» relay нема як і не потрібно.
public sealed class ReconnectionService
{
    private readonly RoomStateStore store;

    public ReconnectionService(RoomStateStore store)
    {
        this.store = store;
    }

    // Втрачений учасник знову відповів на heartbeat
    public Task HandleReturnedAsync(Guid participantId, CancellationToken cancellationToken = default) =>
        store.MarkReturnedAsync(participantId, cancellationToken);

    // Викликається періодично
    public Task ExpireAsync(CancellationToken cancellationToken = default) =>
        store.RemoveExpiredAsync(cancellationToken);
}
