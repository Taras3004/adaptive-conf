using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;

namespace AdaptiveConf.Application.Interfaces;

// Порт компонента RoomHubConnection: зв'язок з іншими вузлами кімнати. Назва історична: міжвузлового хаба немає.
// Реалізація серіалізує повідомлення в PeerMessage і віддає їх своєму Frontend (ControlChannel → DataChannel-и).
public interface IRoomHubConnection
{
    // Новачок: JoinRequest вузлу, що прийняв рядок обміну (він перешле relay), і очікування JoinResult.
    // Без відповіді за тайм-аут — JoinResult.Fail(NoResponse).
    Task<JoinResult> JoinAsync(JoinRequest request, Guid viaParticipantId, CancellationToken cancellationToken = default);

    // Вихід цього вузла: ParticipantLeft усім
    Task LeaveAsync(CancellationToken cancellationToken = default);

    // MediaSignal адресату signal.ToParticipantId
    Task SendSignalAsync(SignalEnvelope signal, CancellationToken cancellationToken = default);

    // Усім прямим зв'язкам
    Task SendHeartbeatAsync(Heartbeat heartbeat, CancellationToken cancellationToken = default);

    // Усім прямим зв'язкам (метрики реплікуються на всі вузли)
    Task SendMetricsAsync(NodeMetrics metrics, CancellationToken cancellationToken = default);

    // RoomStateStore → RoomHubConnection: «Publishes room state». Розсилається лише стан, relay якого — цей вузол.
    Task PublishRoomStateAsync(RoomState state, CancellationToken cancellationToken = default);

    event Func<SignalEnvelope, Task> SignalReceived;

    // Стан від relay цього стану
    event Func<RoomState, Task> RoomStateChanged;

    event Func<Heartbeat, Task> HeartbeatReceived;

    // Метрики інших вузлів → MetricsService
    event Func<NodeMetrics, Task> MetricsReceived;
}
