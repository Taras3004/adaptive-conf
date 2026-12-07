using System.Collections.Concurrent;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;

namespace AdaptiveConf.Application.Services;

// Шле пінги, виявляє мовчання > Timeout (→ FailoverHandler) і повернення (→ ReconnectionService).
// Топологія «зірка»: relay слухає всіх Active учасників, учасник — лише relay.
// Таймерний цикл, що викликає TickAsync кожні Interval, живе поза Application.
public sealed class HeartbeatService
{
    private readonly IRoomHubConnection roomHub;
    private readonly RoomStateStore store;
    private readonly FailoverHandler failover;
    private readonly ReconnectionService reconnection;
    private readonly NodeIdentity self;
    private readonly HeartbeatOptions options;
    private readonly TimeProvider time;

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> lastSeen = new();
    private long observedEpoch;

    public HeartbeatService(
        IRoomHubConnection roomHub,
        RoomStateStore store,
        FailoverHandler failover,
        ReconnectionService reconnection,
        NodeIdentity self,
        HeartbeatOptions options,
        TimeProvider time)
    {
        this.roomHub = roomHub;
        this.store = store;
        this.failover = failover;
        this.reconnection = reconnection;
        this.self = self;
        this.options = options;
        this.time = time;
    }

    // Надіслати пінг і перевірити, хто мовчить довше за Timeout
    public async Task TickAsync(CancellationToken cancellationToken = default)
    {
        var s = store.State;

        if (s is null || s.Status != RoomStatus.Active)
        {
            return;
        }

        var now = time.GetUtcNow();

        // Нова епоха = нова топологія: кожен отримує повний Timeout на перепідключення
        if (Interlocked.Exchange(ref observedEpoch, s.Epoch) != s.Epoch)
        {
            lastSeen.Clear();
        }

        await roomHub.SendHeartbeatAsync(new Heartbeat
        {
            FromParticipantId = self.ParticipantId,
            Epoch = s.Epoch,
            SentAt = now,
        }, cancellationToken);

        foreach (var id in Watched(s))
        {
            var seen = lastSeen.GetOrAdd(id, now);

            if (now - seen > options.Timeout)
            {
                lastSeen.TryRemove(id, out _);
                await failover.HandleLostAsync(id, cancellationToken);
                return; // стан змінився; решту перевіримо на наступному тику
            }
        }
    }

    // Вхідний пінг від іншого вузла
    public async Task HandleHeartbeatAsync(Heartbeat heartbeat, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);

        if (store.State is not { } s || store.CheckEpoch(heartbeat.Epoch) == EpochStatus.Stale)
        {
            return;
        }

        lastSeen[heartbeat.FromParticipantId] = time.GetUtcNow();

        if (s.Participants.FirstOrDefault(p => p.Id == heartbeat.FromParticipantId) is { Status: ParticipantStatus.Lost })
        {
            await reconnection.HandleReturnedAsync(heartbeat.FromParticipantId, cancellationToken);
        }
    }

    private IEnumerable<Guid> Watched(RoomState s)
    {
        if (s.RelayId == self.ParticipantId)
        {
            return s.Participants
                .Where(p => p.Id != self.ParticipantId && p.Status == ParticipantStatus.Active)
                .Select(p => p.Id)
                .ToList();
        }

        return s.RelayId is { } relay ? [relay] : [];
    }
}
