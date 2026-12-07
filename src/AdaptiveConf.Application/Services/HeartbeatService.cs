using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;

namespace AdaptiveConf.Application.Services;

// Шле пінги іншим учасникам, виявляє мовчання > Timeout (→ FailoverHandler) і повернення (→ ReconnectionService).
// Таймерний цикл, що викликає TickAsync кожні Interval, живе поза Application.
public sealed class HeartbeatService
{
    private readonly IRoomHubConnection transport;
    private readonly RoomStateStore store;
    private readonly FailoverHandler failover;
    private readonly ReconnectionService reconnection;
    private readonly NodeIdentity self;
    private readonly HeartbeatOptions options;
    private readonly TimeProvider time;

    public HeartbeatService(
        IRoomHubConnection transport,
        RoomStateStore store,
        FailoverHandler failover,
        ReconnectionService reconnection,
        NodeIdentity self,
        HeartbeatOptions options,
        TimeProvider time)
    {
        this.transport = transport;
        this.store = store;
        this.failover = failover;
        this.reconnection = reconnection;
        this.self = self;
        this.options = options;
        this.time = time;
    }

    // Надіслати пінг і перевірити, хто мовчить довше за Timeout
    public Task TickAsync(CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    // Вхідний пінг від іншого вузла (подія IRoomHubConnection.HeartbeatReceived)
    public Task HandleHeartbeatAsync(Heartbeat heartbeat, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
