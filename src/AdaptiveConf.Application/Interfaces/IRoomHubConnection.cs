using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;

namespace AdaptiveConf.Application.Interfaces;

// Порт компонента RoomHubConnection: зв'язок з іншими вузлами кімнати.
// Реалізація (SignalR) — поза Application.
public interface IRoomHubConnection : IAsyncDisposable
{
    Task ConnectAsync(Uri entryPoint, CancellationToken cancellationToken = default);

    Task<JoinResult> JoinAsync(JoinRequest request, CancellationToken cancellationToken = default);

    Task LeaveAsync(CancellationToken cancellationToken = default);

    Task SendSignalAsync(SignalEnvelope signal, CancellationToken cancellationToken = default);

    Task SendHeartbeatAsync(Heartbeat heartbeat, CancellationToken cancellationToken = default);

    Task SendMetricsAsync(NodeMetrics metrics, CancellationToken cancellationToken = default);

    // RoomStateStore → RoomHubConnection: «Publishes room state»
    Task PublishRoomStateAsync(RoomState state, CancellationToken cancellationToken = default);

    event Func<SignalEnvelope, Task> SignalReceived;

    event Func<RoomState, Task> RoomStateChanged;

    event Func<Heartbeat, Task> HeartbeatReceived;

    // Метрики інших вузлів → MetricsService
    event Func<NodeMetrics, Task> MetricsReceived;

    event Func<Exception?, Task> Disconnected;
}
