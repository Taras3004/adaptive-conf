using AdaptiveConf.Application.Election;
using AdaptiveConf.Application.Eligibility;
using AdaptiveConf.Application.Signaling;

namespace AdaptiveConf.Application.Room;

// Автомат стану кімнати. Чиста логіка без I/O і без часу: однакові вхідні дані дають
// однаковий результат на будь-якому вузлі, тому всі вузли однаково обчислюють наступника.
//
// Інваріанти RoomState:
//   - Participants упорядковані за часом входу; RelayId завжди серед них;
//   - Successors: учасники без ретранслятора і без NotEligible (симетричний NAT), без повторів;
//   - Epoch зростає лише при зміні ретранслятора (вибори, failover, вихід ретранслятора).
//     Вхід/вихід звичайного учасника епоху не змінює, щоб не відкидати сигнали між іншими вузлами.
//
// Використання:
//   - координатор (хост кімнати): Admit, Remove, ApplyElection, SetEntryPoint, ValidateSignal/Heartbeat;
//   - звичайний вузол: ApplyRemoteState, CheckEpoch, NextRelay, TakeOver (при відмові ретранслятора).
//
// Потокобезпечний: зміни серіалізуються локом, State читається без блокування (незмінний record).
public sealed class RoomStateMachine
{
    private readonly object sync = new();
    private readonly RoomOptions options;
    private RoomState state;
    private bool closed;

    // Порядок кандидатів з останніх виборів (CandidatesIdsSorted). Зберігається окремо від Successors,
    // щоб при вході/виході учасників наступники перераховувались за рейтингом, а не за старим списком,
    // куди вузли потрапили лише за порядком входу.
    private IReadOnlyList<Guid> ranking;

    private RoomStateMachine(RoomState state, RoomOptions options)
    {
        this.state = state;
        this.options = options;
        ranking = state.Successors;
    }

    public RoomState State => Volatile.Read(ref state);

    public bool IsClosed => Volatile.Read(ref closed);

    // Новий вузол створює кімнату і стає її координатором та початковим ретранслятором
    public static RoomStateMachine Create(string roomCode, ParticipantInfo host, Uri? entryPoint, RoomOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roomCode);
        ArgumentNullException.ThrowIfNull(host);

        var initial = new RoomState
        {
            RoomCode = roomCode,
            Epoch = 1,
            RelayId = host.Id,
            Successors = [],
            Participants = [host],
            EntryPoint = entryPoint,
        };

        return new RoomStateMachine(initial, options ?? new RoomOptions());
    }

    // Стан, отриманий від координатора (після входу) або переданий наступнику (handover)
    public static RoomStateMachine FromState(RoomState state, RoomOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (!IsConsistent(state, out var error))
        {
            throw new ArgumentException($"Inconsistent room state: {error}", nameof(state));
        }

        return new RoomStateMachine(state, options ?? new RoomOptions());
    }

    // ---------- Епохи і перевірка вхідних повідомлень ----------

    public EpochStatus CheckEpoch(long epoch) => CheckEpoch(State, epoch);

    // senderId береться з підключення (не з конверта), щоб вузол не міг підробити відправника
    public MessageVerdict ValidateSignal(Guid senderId, SignalEnvelope signal)
    {
        ArgumentNullException.ThrowIfNull(signal);

        var snapshot = State;

        if (IsClosed)
        {
            return MessageVerdict.RoomClosed;
        }

        var epochVerdict = ToVerdict(CheckEpoch(snapshot, signal.Epoch));
        if (epochVerdict != MessageVerdict.Accepted)
        {
            return epochVerdict;
        }

        if (!Contains(snapshot.Participants, senderId))
        {
            return MessageVerdict.UnknownSender;
        }

        if (signal.ToParticipantId == senderId)
        {
            return MessageVerdict.SelfAddressed;
        }

        return Contains(snapshot.Participants, signal.ToParticipantId)
            ? MessageVerdict.Accepted
            : MessageVerdict.UnknownRecipient;
    }

    public MessageVerdict ValidateHeartbeat(Heartbeat heartbeat)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);

        var snapshot = State;

        if (IsClosed)
        {
            return MessageVerdict.RoomClosed;
        }

        var epochVerdict = ToVerdict(CheckEpoch(snapshot, heartbeat.Epoch));
        if (epochVerdict != MessageVerdict.Accepted)
        {
            return epochVerdict;
        }

        return Contains(snapshot.Participants, heartbeat.FromParticipantId)
            ? MessageVerdict.Accepted
            : MessageVerdict.UnknownSender;
    }

    // ---------- Координатор: склад кімнати ----------

    public (JoinResult Result, RoomTransition Transition) Admit(JoinRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Participant);

        lock (sync)
        {
            var before = state;

            if (closed || !string.Equals(request.RoomCode, before.RoomCode, StringComparison.Ordinal))
            {
                return (JoinResult.Fail(JoinFailure.RoomNotFound), RoomTransition.None(before));
            }

            var incoming = request.Participant;
            int index = IndexOf(before.Participants, incoming.Id);
            ParticipantInfo[] participants;
            IReadOnlyList<ParticipantInfo> joined;

            if (index >= 0)
            {
                // Повторний вхід того ж учасника (перепідключення): оновлюємо дані, місце в черзі зберігається
                if (before.Participants[index] == incoming)
                {
                    return (JoinResult.Ok(before), RoomTransition.None(before));
                }

                participants = [.. before.Participants];
                participants[index] = incoming;
                joined = [];
            }
            else
            {
                if (before.Participants.Count >= options.MaxParticipants)
                {
                    return (JoinResult.Fail(JoinFailure.RoomFull), RoomTransition.None(before));
                }

                participants = [.. before.Participants, incoming];
                joined = [incoming];
            }

            var after = before with
            {
                Participants = participants,
                Successors = ComputeSuccessors(participants, before.RelayId, ranking),
            };

            var transition = Commit(before, after, joined: joined);
            return (JoinResult.Ok(after), transition);
        }
    }

    // Вихід або виключення учасника (явний LeaveRoom чи тайм-аут heartbeat).
    // Якщо йде ретранслятор, його місце займає перший наступник з новою епохою.
    public RoomTransition Remove(Guid participantId)
    {
        lock (sync)
        {
            var before = state;

            if (closed || !Contains(before.Participants, participantId))
            {
                return RoomTransition.None(before);
            }

            if (participantId == before.RelayId)
            {
                Guid? next = before.Successors.Count > 0 ? before.Successors[0] : null;
                return ReplaceRelay(before, participantId, next, entryPoint: null);
            }

            var remaining = Without(before.Participants, participantId);
            var after = before with
            {
                Participants = remaining,
                Successors = ComputeSuccessors(remaining, before.RelayId, ranking),
            };

            return Commit(before, after, left: [participantId]);
        }
    }

    // ---------- Координатор: результат виборів ----------

    // Новий ретранслятор отримує нову епоху; EntryPoint скидається, доки новий хост не підніме хаб
    // і не викличе SetEntryPoint. Якщо ретранслятор не змінився, оновлюється лише порядок наступників.
    public RoomTransition ApplyElection(RelayElectionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        lock (sync)
        {
            var before = state;

            if (closed)
            {
                return RoomTransition.None(before);
            }

            ranking = result.CandidatesIdsSorted ?? [];

            if (result.Outcome == ElectionOutcome.Elected &&
                result.RelayId is Guid elected &&
                elected != before.RelayId)
            {
                var candidate = Find(before.Participants, elected);

                // Обраний вузол уже пішов або непридатний (симетричний NAT): результат застарів, ігноруємо
                if (candidate is null || candidate.Eligibility == HostEligibility.NotEligible)
                {
                    return RoomTransition.None(before);
                }

                var after = before with
                {
                    Epoch = before.Epoch + 1,
                    RelayId = elected,
                    Successors = ComputeSuccessors(before.Participants, elected, ranking),
                    EntryPoint = null,
                };

                return Commit(before, after);
            }

            // KeptCurrent або NoEligibleNode (для нього ranking порожній і діє порядок входу)
            var successors = ComputeSuccessors(before.Participants, before.RelayId, ranking);

            return successors.SequenceEqual(before.Successors)
                ? RoomTransition.None(before)
                : Commit(before, before with { Successors = successors });
        }
    }

    public RoomTransition SetEntryPoint(Uri? entryPoint)
    {
        lock (sync)
        {
            var before = state;

            return closed || Equals(before.EntryPoint, entryPoint)
                ? RoomTransition.None(before)
                : Commit(before, before with { EntryPoint = entryPoint });
        }
    }

    // ---------- Failover ----------

    // Детермінований наступний ретранслятор: перший у Successors, хто не вважається недосяжним.
    // null означає, що замінити ретранслятор нікому.
    public Guid? NextRelay(IReadOnlyCollection<Guid>? unreachable = null)
    {
        foreach (var id in State.Successors)
        {
            if (unreachable is null || !unreachable.Contains(id))
            {
                return id;
            }
        }

        return null;
    }

    // Вузол selfId переймає роль ретранслятора після відмови failedRelayId.
    // Викликається тим вузлом, для якого NextRelay(...) == selfId.
    public RoomTransition TakeOver(Guid failedRelayId, Guid selfId, Uri? entryPoint)
    {
        lock (sync)
        {
            var before = state;

            // Стан уже пішов далі (ретранслятор змінився інакше): нічого не робимо
            if (closed || before.RelayId != failedRelayId)
            {
                return RoomTransition.None(before);
            }

            if (!before.Successors.Contains(selfId))
            {
                throw new InvalidOperationException($"Participant {selfId} is not a successor in epoch {before.Epoch}.");
            }

            return ReplaceRelay(before, failedRelayId, selfId, entryPoint);
        }
    }

    // ---------- Звичайний вузол: стан від координатора ----------

    // Приймає RoomState від координатора, якщо він не застарів.
    // Конфлікт однакових епох з різними ретрансляторами (два наступники одночасно перейняли роль)
    // розв'язується детерміновано: перемагає менший RelayId. Порядок станів у межах однієї епохи
    // гарантує одне SignalR-з'єднання з координатором.
    public RoomTransition ApplyRemoteState(RoomState incoming)
    {
        ArgumentNullException.ThrowIfNull(incoming);

        lock (sync)
        {
            var before = state;

            if (!string.Equals(incoming.RoomCode, before.RoomCode, StringComparison.Ordinal) ||
                !IsConsistent(incoming, out _) ||
                incoming.Epoch < before.Epoch)
            {
                return RoomTransition.None(before);
            }

            if (incoming.Epoch == before.Epoch &&
                incoming.RelayId != before.RelayId &&
                incoming.RelayId.CompareTo(before.RelayId) > 0)
            {
                return RoomTransition.None(before);
            }

            if (!closed && SameContent(before, incoming))
            {
                return RoomTransition.None(before);
            }

            closed = false;
            ranking = incoming.Successors;

            var joined = incoming.Participants.Where(p => !Contains(before.Participants, p.Id)).ToArray();
            var left = before.Participants.Where(p => !Contains(incoming.Participants, p.Id)).Select(p => p.Id).ToArray();

            return Commit(before, incoming, joined, left);
        }
    }

    // ---------- Внутрішнє ----------

    private RoomTransition ReplaceRelay(RoomState before, Guid oldRelayId, Guid? newRelayId, Uri? entryPoint)
    {
        var remaining = Without(before.Participants, oldRelayId);

        // Немає придатного наступника: кімната закривається. Вузли з симетричним NAT
        // однаково не з'єднаються між собою без TURN, тож продовжувати сесію немає сенсу.
        if (newRelayId is null || remaining.Length == 0)
        {
            closed = true;

            var closedState = before with
            {
                Participants = remaining,
                Successors = [],
                EntryPoint = null,
            };

            Volatile.Write(ref state, closedState);

            return new RoomTransition
            {
                Previous = before,
                Current = closedState,
                Left = [oldRelayId],
                Closed = true,
            };
        }

        // Порядок наступників зберігається з попередньої епохи, щоб усі вузли бачили ту саму чергу
        var after = before with
        {
            Epoch = before.Epoch + 1,
            RelayId = newRelayId.Value,
            Participants = remaining,
            Successors = ComputeSuccessors(remaining, newRelayId.Value, before.Successors),
            EntryPoint = entryPoint,
        };

        ranking = after.Successors;

        return Commit(before, after, left: [oldRelayId]);
    }

    private RoomTransition Commit(
        RoomState before,
        RoomState after,
        IReadOnlyList<ParticipantInfo>? joined = null,
        IReadOnlyList<Guid>? left = null)
    {
        Volatile.Write(ref state, after);

        return new RoomTransition
        {
            Previous = before,
            Current = after,
            Joined = joined ?? [],
            Left = left ?? [],
        };
    }

    // Порядок наступників:
    //   1) за рейтингом виборів (ranking), лише присутні й придатні;
    //   2) решта Eligible у порядку входу;
    //   3) решта Unknown у порядку входу.
    // NotEligible (симетричний NAT) ретранслятором не стає ніколи (ТЗ, п. 4.8).
    internal static IReadOnlyList<Guid> ComputeSuccessors(
        IReadOnlyList<ParticipantInfo> participants,
        Guid relayId,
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

    internal static bool IsConsistent(RoomState s, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(s.RoomCode)) error = "empty room code";
        else if (s.Epoch < 1) error = "epoch must be positive";
        else if (s.Participants is null || s.Participants.Count == 0) error = "no participants";
        else if (s.Participants.Any(p => p is null)) error = "null participant";
        else if (s.Participants.Select(p => p.Id).Distinct().Count() != s.Participants.Count) error = "duplicate participants";
        else if (!Contains(s.Participants, s.RelayId)) error = "relay is not a participant";
        else if (s.Successors is null) error = "successors missing";
        else if (s.Successors.Distinct().Count() != s.Successors.Count) error = "duplicate successors";
        else if (s.Successors.Contains(s.RelayId)) error = "relay listed as successor";
        else if (s.Successors.Any(id => !Contains(s.Participants, id))) error = "successor is not a participant";

        return error is null;
    }

    private static bool SameContent(RoomState a, RoomState b) =>
        a.RoomCode == b.RoomCode &&
        a.Epoch == b.Epoch &&
        a.RelayId == b.RelayId &&
        Equals(a.EntryPoint, b.EntryPoint) &&
        a.Successors.SequenceEqual(b.Successors) &&
        a.Participants.SequenceEqual(b.Participants);

    private static EpochStatus CheckEpoch(RoomState s, long epoch) =>
        epoch == s.Epoch ? EpochStatus.Current
        : epoch < s.Epoch ? EpochStatus.Stale
        : EpochStatus.Ahead;

    private static MessageVerdict ToVerdict(EpochStatus status) => status switch
    {
        EpochStatus.Stale => MessageVerdict.StaleEpoch,
        EpochStatus.Ahead => MessageVerdict.FutureEpoch,
        _ => MessageVerdict.Accepted,
    };

    private static int IndexOf(IReadOnlyList<ParticipantInfo> participants, Guid id)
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

    private static bool Contains(IReadOnlyList<ParticipantInfo> participants, Guid id) => IndexOf(participants, id) >= 0;

    private static ParticipantInfo? Find(IReadOnlyList<ParticipantInfo> participants, Guid id)
    {
        int index = IndexOf(participants, id);
        return index >= 0 ? participants[index] : null;
    }

    private static ParticipantInfo[] Without(IReadOnlyList<ParticipantInfo> participants, Guid id) =>
        participants.Where(p => p.Id != id).ToArray();
}
