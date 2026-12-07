using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;

namespace AdaptiveConf.Application.Services;

// Вікно повернення (RoomOptions.ReturnWindow): позначає повернення, видаляє прострочених Lost
// і шукає, до кого підключитися, коли сам вузол залишився без relay.
public sealed class ReconnectionService
{
    private readonly RoomStateStore store;
    private readonly IRoomHubConnection roomHub;
    private readonly NodeIdentity self;
    private readonly HeartbeatOptions heartbeatOptions;

    public ReconnectionService(RoomStateStore store, IRoomHubConnection roomHub, NodeIdentity self, HeartbeatOptions heartbeatOptions)
    {
        this.store = store;
        this.roomHub = roomHub;
        this.self = self;
        this.heartbeatOptions = heartbeatOptions;
    }

    // Втрачений учасник знову відповів на heartbeat
    public Task HandleReturnedAsync(Guid participantId, CancellationToken cancellationToken = default) =>
        store.MarkReturnedAsync(participantId, cancellationToken);

    // Викликається періодично
    public Task ExpireAsync(CancellationToken cancellationToken = default) =>
        store.RemoveExpiredAsync(cancellationToken);

    // Викликається періодично. Два випадки, коли вузол сам має знайти, до кого підключитися:
    //  1) кімната в NoRelay: пробуємо колишнього relay і Lost наступників; перший досяжний стає relay (ADR, рядок 4);
    //  2) цей вузол relay, але всі інші Lost: імовірно, відрізаний саме він. Пробуємо увійти через наступників;
    //     якщо там вища епоха — приймаємо її і знижуємося до учасника.
    public async Task ProbeAsync(CancellationToken cancellationToken = default)
    {
        var s = store.State;

        if (s is null)
        {
            return;
        }

        if (s.Status == RoomStatus.NoRelay)
        {
            var candidates = new List<Guid>();
            if (store.FormerRelayId is { } former)
            {
                candidates.Add(former);
            }

            candidates.AddRange(s.Successors);

            foreach (var id in candidates.Distinct())
            {
                if (id == self.ParticipantId || Find(s, id) is not { } p)
                {
                    continue;
                }

                if (await TryConnectAsync(p.Endpoint, cancellationToken))
                {
                    await store.MarkReturnedAsync(id, cancellationToken);
                    return;
                }
            }

            return;
        }

        var others = s.Participants.Where(p => p.Id != self.ParticipantId).ToList();

        if (store.IsRelay && others.Count > 0 && others.All(p => p.Status == ParticipantStatus.Lost))
        {
            var me = Find(s, self.ParticipantId)!;
            var order = s.Successors.Concat(others.Select(p => p.Id)).Distinct();

            foreach (var id in order)
            {
                if (Find(s, id) is not { } p || !await TryConnectAsync(p.Endpoint, cancellationToken))
                {
                    continue;
                }

                var result = await roomHub.JoinAsync(new JoinRequest
                {
                    RoomCode = s.RoomCode,
                    Token = null,
                    Participant = me,
                    KnownState = s,
                }, cancellationToken);

                // Store сам вирішить, чи стан новіший (епоха / детермінований tie-break)
                if (result.Room is { } room && await store.ApplyRemoteStateAsync(room, cancellationToken) is not null)
                {
                    return;
                }
            }
        }
    }

    private async Task<bool> TryConnectAsync(Uri endpoint, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(heartbeatOptions.Interval);

        try
        {
            await roomHub.ConnectAsync(endpoint, timeout.Token);
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Недосяжний (тайм-аут або відмова з'єднання) — пробуємо наступного
            return false;
        }
    }

    private static Participant? Find(RoomState s, Guid id) => s.Participants.FirstOrDefault(p => p.Id == id);
}
