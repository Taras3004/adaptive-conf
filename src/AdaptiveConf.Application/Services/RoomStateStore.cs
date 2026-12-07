using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;

namespace AdaptiveConf.Application.Services;

// Єдине джерело правди про кімнату і автомат переходів (ADR-0002). Єдиний писар RoomState.
// Інші компоненти лише повідомляють події. Усі зміни серіалізуються одним замком і перевіряють епоху.
// Після кожного переходу: публікація іншим вузлам (IRoomHubConnection), своєму фронтенду (IFrontendHubConnection),
// запис в аудит; після зміни relay — перерахунок Successors через RelayElector.
public sealed class RoomStateStore
{
    private readonly SemaphoreSlim gate = new(1, 1);

    private readonly IRoomHubConnection transport;
    private readonly IFrontendHubConnection media;
    private readonly IRelayElector relayElector;
    private readonly MetricsService metrics;
    private readonly AuditService audit;
    private readonly NodeIdentity self;
    private readonly RoomOptions options;
    private readonly TimeProvider time;

    private RoomState? state;

    public RoomStateStore(
        IRoomHubConnection transport,
        IFrontendHubConnection media,
        IRelayElector relayElector,
        MetricsService metrics,
        AuditService audit,
        NodeIdentity self,
        RoomOptions options,
        TimeProvider time)
    {
        this.transport = transport;
        this.media = media;
        this.relayElector = relayElector;
        this.metrics = metrics;
        this.audit = audit;
        this.self = self;
        this.options = options;
        this.time = time;
    }

    // null, доки вузол не створив кімнату і не увійшов у неї
    public RoomState? State => Volatile.Read(ref state);

    public EpochStatus CheckEpoch(long epoch) => throw new NotImplementedException();

    // Цей вузол створює кімнату і стає першим relay (у режимі Relay)
    public Task<RoomTransition> CreateAsync(string roomCode, CreateRoomRequest request, Uri? entryPoint,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    // Стан від іншого вузла: приймається, лише якщо епоха не нижча за поточну
    public Task<RoomTransition> ApplyRemoteStateAsync(RoomState incoming, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    // Вхід нового учасника (на вузлі, до якого він підключився)
    public Task<JoinResult> JoinAsync(JoinRequest request, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    // Явний вихід учасника
    public Task<RoomTransition> LeaveAsync(Guid participantId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    // ADR-0002, рядки 1–3: учасник / relay втрачений
    public Task<RoomTransition> MarkLostAsync(Guid participantId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    // ADR-0002, рядки 4–5: учасник повернувся
    public Task<RoomTransition> MarkReturnedAsync(Guid participantId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    // ADR-0002, рядок 6: видалити Lost довше за ReturnWindow; закрити кімнату, якщо вона в NoRelay
    public Task<RoomTransition> RemoveExpiredAsync(CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    // Перерахунок Successors через RelayElector: після зміни relay і періодично. Не в шляху failover.
    public Task<RoomTransition> RecalculateSuccessorsAsync(CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
