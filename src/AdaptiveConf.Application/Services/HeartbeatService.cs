using System.Collections.Concurrent;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;

namespace AdaptiveConf.Application.Services;

// Шле пінги всім прямим зв'язкам, виявляє мовчання > Timeout (→ FailoverHandler) і повернення (→ ReconnectionService).
// Пінги отримують усі, але стежать за «зіркою»: relay — за всіма Active учасниками, учасник — лише за relay.
// Вузол, від якого ще не було пінгу (новий учасник), має пільговий період JoinGrace.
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

    // Для вузлів, від яких ще не було пінгу, тут дедлайн пільгового періоду мінус Timeout
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> lastSeen = new();

    // Час останнього реального пінгу від вузла (не видаляється при втраті) — для вимірювання failover
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> lastHeard = new();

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

        // Після зміни relay новий relay уже знає свіжість усіх: пінги ходять повною сіткою control-зв'язків

        await roomHub.SendHeartbeatAsync(new Heartbeat
        {
            FromParticipantId = self.ParticipantId,
            Epoch = s.Epoch,
            SentAt = now,
        }, cancellationToken);

        foreach (var id in Watched(s))
        {
            var seen = lastSeen.GetOrAdd(id, now + options.JoinGrace - options.Timeout);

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

        var now = time.GetUtcNow();
        lastSeen[heartbeat.FromParticipantId] = now;
        lastHeard[heartbeat.FromParticipantId] = now;

        if (s.Participants.FirstOrDefault(p => p.Id == heartbeat.FromParticipantId) is { Status: ParticipantStatus.Lost })
        {
            await reconnection.HandleReturnedAsync(heartbeat.FromParticipantId, cancellationToken);
        }
    }

    public DateTimeOffset? LastHeardFrom(Guid participantId) =>
        lastHeard.TryGetValue(participantId, out var at) ? at : null;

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
