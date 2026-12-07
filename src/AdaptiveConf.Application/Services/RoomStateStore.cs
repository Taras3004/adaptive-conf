using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Contracts.Commands;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;

namespace AdaptiveConf.Application.Services;

// Єдине джерело правди про кімнату і автомат переходів (ADR-0002). Єдиний писар RoomState.
// Інші компоненти лише повідомляють події. Зміни серіалізуються замком gate і перевіряють епоху.
//
// Кожен вузол виконує ті самі переходи над своєю реплікою. Таблиця ADR детермінована
// (перший Active зі Successors), тому всі вузли без голосування приходять до одного relay.
//
// Після переходу (вже поза gate, під publishGate): стан → іншим вузлам (RoomHubConnection),
// стан і команди → своєму фронтенду (FrontendHubConnection), подія → аудит.
public sealed class RoomStateStore
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly SemaphoreSlim publishGate = new(1, 1);

    private readonly IRoomHubConnection roomHub;
    private readonly IFrontendHubConnection frontend;
    private readonly IRelayElector relayElector;
    private readonly MetricsService metrics;
    private readonly AuditService audit;
    private readonly NodeIdentity self;
    private readonly RoomOptions options;
    private readonly TimeProvider time;

    private RoomState? state;

    // Порядок кандидатів з останніх виборів; з нього перераховуються Successors
    private IReadOnlyList<Guid> ranking = [];

    // Колишній relay: потрібен у стані NoRelay (ADR, рядок 4), бо RelayId там null
    private Guid? formerRelayId;

    private DateTimeOffset? lastSwitchAt;

    // Що вже відправлено своєму фронтенду (доступ лише під publishGate)
    private readonly Dictionary<Guid, (bool IsInitiator, NodeRole PeerRole)> connectedPeers = new();
    private NodeRole? publishedRole;

    public RoomStateStore(
        IRoomHubConnection roomHub,
        IFrontendHubConnection frontend,
        IRelayElector relayElector,
        MetricsService metrics,
        AuditService audit,
        NodeIdentity self,
        RoomOptions options,
        TimeProvider time)
    {
        this.roomHub = roomHub;
        this.frontend = frontend;
        this.relayElector = relayElector;
        this.metrics = metrics;
        this.audit = audit;
        this.self = self;
        this.options = options;
        this.time = time;
    }

    // null, доки вузол не створив кімнату і не увійшов у неї
    public RoomState? State => Volatile.Read(ref state);

    public bool IsRelay => State is { Status: RoomStatus.Active } s && s.RelayId == self.ParticipantId;

    public Guid? FormerRelayId => formerRelayId;

    public EpochStatus CheckEpoch(long epoch)
    {
        var s = State;

        if (s is null || epoch == s.Epoch)
        {
            return EpochStatus.Current;
        }

        return epoch < s.Epoch ? EpochStatus.Stale : EpochStatus.Ahead;
    }

    // ---------- Склад кімнати ----------

    // Цей вузол створює кімнату і стає першим relay (координатором)
    public async Task<RoomTransition> CreateAsync(string roomCode, CreateRoomRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roomCode);
        ArgumentNullException.ThrowIfNull(request);

        var eligibility = await metrics.GetEligibilityAsync(cancellationToken);
        RoomTransition transition;

        await gate.WaitAsync(cancellationToken);
        try
        {
            var before = state;

            if (before is not null && before.Status != RoomStatus.Closed)
            {
                throw new InvalidOperationException($"Node is already in room {before.RoomCode}.");
            }

            var host = new Participant
            {
                Id = self.ParticipantId,
                DisplayName = request.DisplayName,
                Eligibility = eligibility.Eligibility,
            };

            var after = new RoomState
            {
                RoomCode = roomCode,
                Epoch = 1,
                Mode = request.Mode,
                Status = RoomStatus.Active,
                RelayId = host.Id,
                Successors = [],
                Participants = [host],
            };

            ranking = [];
            formerRelayId = null;
            lastSwitchAt = null;

            transition = Commit(before, after, RoomEventType.Created, host.Id);
        }
        finally
        {
            gate.Release();
        }

        await PublishAsync(transition, cancellationToken);
        return transition;
    }

    // Вхід учасника; виконується лише на relay (інші вузли пересилають JoinRequest relay).
    // У NoRelay нових допусків немає.
    public async Task<JoinResult> JoinAsync(JoinRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Participant);

        JoinResult result;
        RoomTransition? transition = null;

        await gate.WaitAsync(cancellationToken);
        try
        {
            var before = state;

            if (before is null ||
                before.Status == RoomStatus.Closed ||
                !string.Equals(request.RoomCode, before.RoomCode, StringComparison.Ordinal))
            {
                return JoinResult.Fail(JoinFailure.RoomNotFound);
            }

            (result, var after, var eventType, var participantId) = Admit(before, request.Participant);

            if (!ReferenceEquals(after, before))
            {
                transition = Commit(before, after, eventType, participantId);
            }
        }
        finally
        {
            gate.Release();
        }

        if (transition is not null)
        {
            await PublishAsync(transition, cancellationToken);
        }

        return result;
    }

    // Явний вихід учасника
    public async Task<RoomTransition?> LeaveAsync(Guid participantId, CancellationToken cancellationToken = default)
    {
        RoomTransition? transition;

        await gate.WaitAsync(cancellationToken);
        try
        {
            var before = state;

            if (before is null || before.Status == RoomStatus.Closed || IndexOf(before.Participants, participantId) < 0)
            {
                return null;
            }

            // Relay іде: спершу той самий перехід, що й при втраті, потім видаляємо його
            var current = participantId == before.RelayId ? LoseRelay(before, participantId, out _) : before;

            var remaining = current.Participants.Where(p => p.Id != participantId).ToArray();
            var after = current with
            {
                Participants = remaining,
                Successors = current.Successors.Where(id => id != participantId).ToArray(),
            };

            transition = Commit(before, after, RoomEventType.Left, participantId);
        }
        finally
        {
            gate.Release();
        }

        await PublishAsync(transition, cancellationToken);
        return transition;
    }

    // Цей вузол вийшов із кімнати: локальна копія закривається (фронтенд отримує Closed і команди роз'єднання).
    // Іншим вузлам стан не розсилається: вони дізнаються з ParticipantLeft (relay видаляє учасника; якщо виходить
    // сам relay, кожен вузол виконує LeaveAsync(relay) над своєю реплікою, як при втраті).
    public async Task<RoomTransition?> CloseLocalAsync(CancellationToken cancellationToken = default)
    {
        RoomTransition? transition;

        await gate.WaitAsync(cancellationToken);
        try
        {
            var before = state;

            if (before is null || before.Status == RoomStatus.Closed)
            {
                return null;
            }

            ranking = [];
            formerRelayId = null;
            lastSwitchAt = null;

            transition = Commit(before, before with { Status = RoomStatus.Closed }, RoomEventType.Left, self.ParticipantId);
        }
        finally
        {
            gate.Release();
        }

        await PublishAsync(transition, cancellationToken);
        return transition;
    }

    // ---------- Втрата і повернення (ADR-0002) ----------

    // Рядки 1–3: учасник втрачений / relay втрачений (є або немає Active наступника).
    // RelayElector тут не запускається: бюджет ≤ 3 с.
    public async Task<RoomTransition?> MarkLostAsync(Guid participantId, CancellationToken cancellationToken = default)
    {
        RoomTransition? transition;

        await gate.WaitAsync(cancellationToken);
        try
        {
            var before = state;

            if (before is null || before.Status == RoomStatus.Closed)
            {
                return null;
            }

            var participant = Find(before.Participants, participantId);
            if (participant is null || participant.Status == ParticipantStatus.Lost || participantId == self.ParticipantId)
            {
                return null;
            }

            if (participantId != before.RelayId)
            {
                var after = before with { Participants = WithStatus(before.Participants, participantId, Lost()) };
                transition = Commit(before, after, RoomEventType.Lost, participantId);
            }
            else
            {
                var after = LoseRelay(before, participantId, out var eventType);
                transition = Commit(before, after, eventType, participantId);
            }
        }
        finally
        {
            gate.Release();
        }

        await PublishAsync(transition, cancellationToken);
        return transition;
    }

    // Рядки 4–5: учасник повернувся
    public async Task<RoomTransition?> MarkReturnedAsync(Guid participantId, CancellationToken cancellationToken = default)
    {
        RoomTransition? transition;

        await gate.WaitAsync(cancellationToken);
        try
        {
            var before = state;

            if (before is null || before.Status == RoomStatus.Closed)
            {
                return null;
            }

            var participant = Find(before.Participants, participantId);
            if (participant is null)
            {
                return null;
            }

            var participants = WithStatus(before.Participants, participantId, Active);

            if (before.Status == RoomStatus.NoRelay &&
                (participantId == formerRelayId || before.Successors.Contains(participantId)))
            {
                // Рядок 4: перший, хто повернувся з колишнього relay / наступників, стає relay
                var after = before with
                {
                    Epoch = before.Epoch + 1,
                    Status = RoomStatus.Active,
                    RelayId = participantId,
                    Participants = participants,
                    Successors = before.Successors.Where(id => id != participantId).ToArray(),
                };

                lastSwitchAt = time.GetUtcNow();
                transition = Commit(before, after, RoomEventType.RelayChanged, participantId);
            }
            else if (participant.Status == ParticipantStatus.Lost)
            {
                // Рядок 5: учасник за епохою сам побачить, хто зараз relay
                transition = Commit(before, before with { Participants = participants }, RoomEventType.Returned, participantId);
            }
            else
            {
                return null;
            }
        }
        finally
        {
            gate.Release();
        }

        await PublishAsync(transition, cancellationToken);
        return transition;
    }

    // Рядок 6: видалити Lost довше за ReturnWindow; якщо кімната в NoRelay — закрити її
    public async Task<RoomTransition?> RemoveExpiredAsync(CancellationToken cancellationToken = default)
    {
        RoomTransition? transition;

        await gate.WaitAsync(cancellationToken);
        try
        {
            var before = state;

            if (before is null || before.Status == RoomStatus.Closed)
            {
                return null;
            }

            var now = time.GetUtcNow();
            var expired = before.Participants
                .Where(p => p.Status == ParticipantStatus.Lost && p.LostSince is { } since && now - since >= options.ReturnWindow)
                .Select(p => p.Id)
                .ToHashSet();

            if (expired.Count == 0)
            {
                return null;
            }

            var after = before with
            {
                Participants = before.Participants.Where(p => !expired.Contains(p.Id)).ToArray(),
                Successors = before.Successors.Where(id => !expired.Contains(id)).ToArray(),
            };

            if (before.Status == RoomStatus.NoRelay)
            {
                after = after with { Status = RoomStatus.Closed };
                transition = Commit(before, after, RoomEventType.Closed);
            }
            else
            {
                transition = Commit(before, after, RoomEventType.Expired, expired.Count == 1 ? expired.First() : null);
            }
        }
        finally
        {
            gate.Release();
        }

        await PublishAsync(transition, cancellationToken);
        return transition;
    }

    // ---------- Стан від інших вузлів ----------

    // Нижча епоха ігнорується. Рівна приймається лише від поточного relay (він єдиний пише в межах епохи).
    public async Task<RoomTransition?> ApplyRemoteStateAsync(RoomState incoming, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(incoming);

        if (!IsConsistent(incoming))
        {
            return null;
        }

        RoomTransition? transition;

        await gate.WaitAsync(cancellationToken);
        try
        {
            var before = state;

            // Поза кімнатою приймається лише стан, у якому є цей вузол (напр. запізніла розсилка
            // після виходу, де нас уже немає, кімнату не «воскрешає»)
            if ((before is null || before.Status == RoomStatus.Closed) && Find(incoming.Participants, self.ParticipantId) is null)
            {
                return null;
            }

            if (before is not null && before.Status != RoomStatus.Closed)
            {
                if (incoming.RoomCode != before.RoomCode)
                {
                    return null;
                }

                // Рівна епоха і той самий relay: оновлення від relay (він єдиний пише в межах епохи)
                bool updateFromRelay = incoming.Epoch == before.Epoch &&
                                       incoming.RelayId == before.RelayId &&
                                       before.RelayId != self.ParticipantId &&
                                       !SameContent(before, incoming);

                if (!updateFromRelay && !Supersedes(incoming, before))
                {
                    return null;
                }
            }

            transition = Commit(before, Adopt(before, incoming), RoomEventType.StateReceived);
        }
        finally
        {
            gate.Release();
        }

        await PublishAsync(transition, cancellationToken);
        return transition;
    }

    // ---------- Вибори (лише на relay; після зміни relay і періодично) ----------

    public async Task<RoomTransition?> RecalculateSuccessorsAsync(CancellationToken cancellationToken = default)
    {
        if (!IsRelay)
        {
            return null;
        }

        var snapshot = metrics.GetSnapshot();
        RoomTransition? transition;

        await gate.WaitAsync(cancellationToken);
        try
        {
            var before = state;

            if (before is null || before.Status != RoomStatus.Active || before.RelayId != self.ParticipantId)
            {
                return null;
            }

            var active = before.Participants
                .Where(p => p.Status == ParticipantStatus.Active)
                .Select(p => p.Id)
                .ToHashSet();

            var result = relayElector.Elect(new ElectionInput
            {
                Candidates = snapshot.Where(m => active.Contains(m.ParticipantId)).ToList(),
                CurrentRelayId = before.RelayId,
                LastSwitchAt = lastSwitchAt,
                Now = time.GetUtcNow(),
            });

            ranking = result.CandidatesIdsSorted;

            var elected = result.RelayId is { } id ? Find(before.Participants, id) : null;

            // Без свіжих метрик поточного relay (напр. медіа-з'єднань ще немає) порівнювати нема з чим:
            // плановий перехід не робиться, лише оновлюються наступники
            bool relayMeasured = snapshot.Any(m => m.ParticipantId == before.RelayId);

            if (before.Mode == TopologyMode.Relay &&
                relayMeasured &&
                result.Outcome == ElectionOutcome.Elected &&
                elected is { Status: ParticipantStatus.Active } &&
                elected.Eligibility != HostEligibility.NotEligible &&
                elected.Id != before.RelayId)
            {
                // Плановий перехід: новий relay, нова епоха
                var after = before with
                {
                    Epoch = before.Epoch + 1,
                    RelayId = elected.Id,
                    Successors = ComputeSuccessors(before.Participants, elected.Id, ranking),
                };

                formerRelayId = before.RelayId;
                lastSwitchAt = time.GetUtcNow();
                transition = Commit(before, after, RoomEventType.RelayChanged, elected.Id);
            }
            else
            {
                var successors = ComputeSuccessors(before.Participants, before.RelayId, ranking);

                if (successors.SequenceEqual(before.Successors))
                {
                    return null;
                }

                transition = Commit(before, before with { Successors = successors }, RoomEventType.SuccessorsUpdated);
            }
        }
        finally
        {
            gate.Release();
        }

        await PublishAsync(transition, cancellationToken);
        return transition;
    }

    // Фронтенд (пере)підключився: надіслати стан і всі команди заново
    public async Task ResyncFrontendAsync(CancellationToken cancellationToken = default)
    {
        await publishGate.WaitAsync(cancellationToken);
        try
        {
            connectedPeers.Clear();
            publishedRole = null;

            if (State is { } s)
            {
                await frontend.PublishRoomStateAsync(s, cancellationToken);
                await SendCommandsAsync(s, cancellationToken);
            }
        }
        finally
        {
            publishGate.Release();
        }
    }

    // ---------- Внутрішнє ----------

    // Вхід учасника в стан current (на relay). Новий учасник додається в кінець: порядок Participants лише
    // додається, бо за ним вузли визначають, хто створює offer control-зв'язку.
    private (JoinResult Result, RoomState After, RoomEventType Event, Guid? ParticipantId) Admit(
        RoomState current, Participant participant)
    {
        if (current.Status == RoomStatus.NoRelay)
        {
            return (JoinResult.Fail(JoinFailure.NoRelay), current, RoomEventType.StateReceived, null);
        }

        if (current.RelayId != self.ParticipantId)
        {
            // Сюди не має доходити: RoomHubConnection пересилає запит relay
            return (JoinResult.Fail(JoinFailure.RoomNotFound), current, RoomEventType.StateReceived, null);
        }

        var incoming = participant with { Status = ParticipantStatus.Active, LostSince = null };
        int index = IndexOf(current.Participants, incoming.Id);
        Participant[] participants;
        RoomEventType eventType;

        if (index >= 0)
        {
            // Повторний вхід (новий ручний обмін після втрати мережі): місце в списку зберігається
            participants = [.. current.Participants];
            eventType = participants[index].Status == ParticipantStatus.Lost ? RoomEventType.Returned : RoomEventType.Joined;
            participants[index] = incoming;
        }
        else if (current.Participants.Count >= options.MaxParticipants)
        {
            return (JoinResult.Fail(JoinFailure.RoomFull), current, RoomEventType.StateReceived, null);
        }
        else
        {
            participants = [.. current.Participants, incoming];
            eventType = RoomEventType.Joined;
        }

        var after = current with
        {
            Participants = participants,
            Successors = ComputeSuccessors(participants, current.RelayId, ranking),
        };

        return (JoinResult.Ok(after), after, eventType, incoming.Id);
    }

    // Рядки 2–3: relay втрачений. Повертає новий стан; formerRelayId запам'ятовується.
    private RoomState LoseRelay(RoomState before, Guid relayId, out RoomEventType eventType)
    {
        var participants = WithStatus(before.Participants, relayId, Lost());
        var next = before.Successors.FirstOrDefault(id =>
            Find(participants, id) is { Status: ParticipantStatus.Active });

        formerRelayId = relayId;
        lastSwitchAt = time.GetUtcNow();

        if (next != Guid.Empty)
        {
            eventType = RoomEventType.RelayChanged;
            return before with
            {
                Epoch = before.Epoch + 1,
                RelayId = next,
                Participants = participants,
                Successors = before.Successors.Where(id => id != next).ToArray(),
            };
        }

        eventType = RoomEventType.NoRelay;
        return before with
        {
            Epoch = before.Epoch + 1,
            Status = RoomStatus.NoRelay,
            RelayId = null,
            Participants = participants,
        };
    }

    // Прийняти чужий стан; оновити локальні поля, що з нього випливають
    private RoomState Adopt(RoomState? before, RoomState incoming)
    {
        if (before is not null && before.RelayId != incoming.RelayId)
        {
            formerRelayId = before.RelayId ?? formerRelayId;
            lastSwitchAt = time.GetUtcNow();
        }

        ranking = incoming.Successors;
        return incoming;
    }

    private RoomTransition Commit(RoomState? before, RoomState after, RoomEventType eventType, Guid? participantId = null)
    {
        Volatile.Write(ref state, after);

        return new RoomTransition
        {
            Previous = before,
            Current = after,
            Event = eventType,
            ParticipantId = participantId,
        };
    }

    // Публікації серіалізовані; стан і команди беруться з найновішого State, тож порядок не губиться
    private async Task PublishAsync(RoomTransition transition, CancellationToken cancellationToken)
    {
        await publishGate.WaitAsync(cancellationToken);
        try
        {
            var s = State ?? transition.Current;

            await roomHub.PublishRoomStateAsync(s, cancellationToken);
            await frontend.PublishRoomStateAsync(s, cancellationToken);
            await SendCommandsAsync(s, cancellationToken);
            await audit.RecordAsync(transition, cancellationToken);
        }
        finally
        {
            publishGate.Release();
        }
    }

    // Команди фронтенду за різницею між бажаним і вже відправленим набором пірів
    private async Task SendCommandsAsync(RoomState s, CancellationToken cancellationToken)
    {
        var me = self.ParticipantId;
        var activeOthers = s.Participants
            .Where(p => p.Id != me && p.Status == ParticipantStatus.Active)
            .Select(p => p.Id)
            .ToList();

        var role = s.Mode == TopologyMode.Relay && s.Status == RoomStatus.Active && s.RelayId == me
            ? NodeRole.Relay
            : NodeRole.Participant;

        // ціль: пір → (чи цей вузол ініціює offer, роль піра)
        Dictionary<Guid, (bool IsInitiator, NodeRole PeerRole)> target = new();
        NodeRole PeerRole(Guid id) => s.Mode == TopologyMode.Relay && id == s.RelayId ? NodeRole.Relay : NodeRole.Participant;

        if (s.Status == RoomStatus.Active && Find(s.Participants, me) is not null)
        {
            if (s.Mode == TopologyMode.FullMesh)
            {
                foreach (var id in activeOthers)
                {
                    target[id] = (me.CompareTo(id) < 0, PeerRole(id));
                }
            }
            else if (s.RelayId == me)
            {
                foreach (var id in activeOthers)
                {
                    target[id] = (true, PeerRole(id));
                }
            }
            else if (s.RelayId is { } relay && activeOthers.Contains(relay))
            {
                target[relay] = (false, NodeRole.Relay);
            }
        }

        if (publishedRole != role)
        {
            await frontend.SetRoleAsync(new SetRoleCommand { Role = role, Epoch = s.Epoch }, cancellationToken);
            publishedRole = role;
        }

        // Пір зник або змінились параметри з'єднання (роль піра / хто ініціює) — з'єднання перестворюється
        var stale = connectedPeers
            .Where(c => !target.TryGetValue(c.Key, out var wanted) || wanted != c.Value)
            .Select(c => c.Key)
            .ToList();

        foreach (var peer in stale)
        {
            await frontend.DisconnectFromPeerAsync(new DisconnectFromPeerCommand { PeerId = peer, Epoch = s.Epoch }, cancellationToken);
            connectedPeers.Remove(peer);
        }

        foreach (var (peer, wanted) in target.Where(t => !connectedPeers.ContainsKey(t.Key)))
        {
            await frontend.ConnectToPeerAsync(new ConnectToPeerCommand
            {
                PeerId = peer,
                IsInitiator = wanted.IsInitiator,
                PeerRole = wanted.PeerRole,
                Epoch = s.Epoch,
            }, cancellationToken);
            connectedPeers[peer] = wanted;
        }
    }

    private Func<Participant, Participant> Lost()
    {
        var now = time.GetUtcNow();
        return p => p with { Status = ParticipantStatus.Lost, LostSince = now };
    }

    private static Participant Active(Participant p) => p with { Status = ParticipantStatus.Active, LostSince = null };

    private static Participant[] WithStatus(IReadOnlyList<Participant> participants, Guid id, Func<Participant, Participant> change) =>
        participants.Select(p => p.Id == id ? change(p) : p).ToArray();

    // Порядок наступників:
    //   1) за рейтингом виборів (ranking), лише присутні й придатні;
    //   2) решта Eligible у порядку входу;
    //   3) решта Unknown у порядку входу.
    // NotEligible (симетричний NAT) ніколи не стає relay. Lost лишаються в списку: при виборі наступника їх
    // пропускають, а в стані NoRelay їхнє повернення робить їх relay (ADR, рядок 4).
    internal static IReadOnlyList<Guid> ComputeSuccessors(IReadOnlyList<Participant> participants, Guid? relayId,
        IEnumerable<Guid> ranking)
    {
        var candidates = participants
            .Where(p => p.Id != relayId && p.Eligibility != HostEligibility.NotEligible)
            .ToList();

        var candidateIds = candidates.Select(p => p.Id).ToHashSet();
        var result = new List<Guid>(candidates.Count);
        var added = new HashSet<Guid>();

        foreach (var id in ranking)
        {
            if (candidateIds.Contains(id) && added.Add(id))
            {
                result.Add(id);
            }
        }

        foreach (var eligibility in new[] { HostEligibility.Eligible, HostEligibility.Unknown })
        {
            foreach (var p in candidates.Where(p => p.Eligibility == eligibility))
            {
                if (added.Add(p.Id))
                {
                    result.Add(p.Id);
                }
            }
        }

        return result;
    }

    internal static bool IsConsistent(RoomState s) =>
        !string.IsNullOrWhiteSpace(s.RoomCode) &&
        s.Epoch >= 1 &&
        s.Participants is { Count: > 0 } &&
        s.Participants.All(p => p is not null) &&
        s.Participants.Select(p => p.Id).Distinct().Count() == s.Participants.Count &&
        (s.Status != RoomStatus.Active || s.RelayId is not null) &&
        (s.RelayId is null || IndexOf(s.Participants, s.RelayId.Value) >= 0) &&
        s.Successors is not null &&
        s.Successors.Distinct().Count() == s.Successors.Count &&
        (s.RelayId is null || !s.Successors.Contains(s.RelayId.Value)) &&
        s.Successors.All(id => IndexOf(s.Participants, id) >= 0);

    // Чи стан incoming новіший за current. Вища епоха перемагає. Рівна епоха з різними relay виникає, коли
    // два вузли незалежно змінили relay (напр. плановий перехід і failover одночасно); тоді детерміновано
    // перемагає стан з relay (а не NoRelay), а серед двох relay — менший Guid. Так усі вузли сходяться до одного.
    internal static bool Supersedes(RoomState incoming, RoomState current)
    {
        if (incoming.Epoch != current.Epoch)
        {
            return incoming.Epoch > current.Epoch;
        }

        return (incoming.RelayId, current.RelayId) switch
        {
            ({ } a, { } b) => a.CompareTo(b) < 0,
            ({ }, null) => true,
            _ => false,
        };
    }

    private static bool SameContent(RoomState a, RoomState b) =>
        a.RoomCode == b.RoomCode &&
        a.Epoch == b.Epoch &&
        a.Mode == b.Mode &&
        a.Status == b.Status &&
        a.RelayId == b.RelayId &&
        a.Successors.SequenceEqual(b.Successors) &&
        a.Participants.SequenceEqual(b.Participants);

    private static int IndexOf(IReadOnlyList<Participant> participants, Guid id)
    {
        for (int i = 0; i < participants.Count; i++)
        {
            if (participants[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private static Participant? Find(IReadOnlyList<Participant> participants, Guid id)
    {
        int index = IndexOf(participants, id);
        return index >= 0 ? participants[index] : null;
    }
}
