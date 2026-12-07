using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;

namespace AdaptiveConf.Application.Interfaces;

// Порт компонента RoomHubConnection: зв'язок з іншими вузлами кімнати (топологія «зірка» навколо relay).
// На relay реалізація розсилає повідомлення підключеним вузлам; на учаснику — шле їх relay.
// Реалізація (SignalR) — поза Application.
public interface IRoomHubConnection : IAsyncDisposable
{
    // Вихідне з'єднання з бекендом вузла endpoint (relay або кандидат під час відновлення)
    Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken = default);

    // Вхід у кімнату через вузол, до якого виконано ConnectAsync
    Task<JoinResult> JoinAsync(JoinRequest request, CancellationToken cancellationToken = default);

    // Вихід цього вузла: повідомити relay (якщо з'єднання є) і більше не перепідключатися до цієї кімнати
    // до наступного ConnectAsync
    Task LeaveAsync(CancellationToken cancellationToken = default);

    // Relay: доставити адресату; учасник: передати relay
    Task SendSignalAsync(SignalEnvelope signal, CancellationToken cancellationToken = default);

    // Relay: розіслати всім; учасник: передати relay
    Task SendHeartbeatAsync(Heartbeat heartbeat, CancellationToken cancellationToken = default);

    // Учасник: передати relay (електор працює на relay)
    Task SendMetricsAsync(NodeMetrics metrics, CancellationToken cancellationToken = default);

    // RoomStateStore → RoomHubConnection: «Publishes room state».
    // Relay: розіслати стан; учасник: переконатися, що підключений і увійшов до поточного relay.
    Task PublishRoomStateAsync(RoomState state, CancellationToken cancellationToken = default);

    event Func<SignalEnvelope, Task> SignalReceived;

    event Func<RoomState, Task> RoomStateChanged;

    event Func<Heartbeat, Task> HeartbeatReceived;

    // Метрики інших вузлів → MetricsService
    event Func<NodeMetrics, Task> MetricsReceived;

    event Func<Exception?, Task> Disconnected;
}
