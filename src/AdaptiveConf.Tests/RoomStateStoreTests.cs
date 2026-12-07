using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Options;
using static AdaptiveConf.Tests.Rooms;

namespace AdaptiveConf.Tests;

// Таблиця переходів ADR-0002 + допуск нових учасників (architecture.md, «Вхід нового учасника»)
public sealed class RoomStateStoreTests
{
    private static readonly Guid R = G(1);  // relay
    private static readonly Guid A = G(2);
    private static readonly Guid B = G(3);
    private static readonly Guid C = G(4);

    // ---------- Рядок 1: учасник втрачений (не relay) ----------

    [Fact]
    public async Task ParticipantLost_NotRelay_MarksLostWithTimestampAndKeepsEpoch()
    {
        var node = await NodeWith(R, State(R, [P(R), P(A), P(B)], [A, B]));

        var transition = await node.Store.MarkLostAsync(B);

        Assert.NotNull(transition);
        Assert.Equal(ParticipantStatus.Lost, node.ParticipantOf(B).Status);
        Assert.Equal(node.Time.Now, node.ParticipantOf(B).LostSince);
        Assert.Equal(5, node.State.Epoch);
        Assert.Equal(R, node.State.RelayId);
    }

    // ---------- Рядок 2: relay втрачений, є Active наступник ----------

    [Fact]
    public async Task RelayLost_WithActiveSuccessor_FirstActiveSuccessorBecomesRelay()
    {
        // Перший наступник B уже Lost, тож relay стає A
        var node = await NodeWith(A, State(R, [P(R), P(A), P(B, ParticipantStatus.Lost, DateTimeOffset.UnixEpoch)], [B, A]));

        await node.Store.MarkLostAsync(R);

        Assert.Equal(A, node.State.RelayId);
        Assert.Equal(6, node.State.Epoch);
        Assert.Equal(RoomStatus.Active, node.State.Status);
        Assert.Equal(ParticipantStatus.Lost, node.ParticipantOf(R).Status);
        Assert.DoesNotContain(A, node.State.Successors);
        Assert.True(node.Store.IsRelay);
    }

    // ---------- Рядок 3: relay втрачений, Active наступників немає ----------

    [Fact]
    public async Task RelayLost_NoActiveSuccessor_GoesToNoRelay()
    {
        var node = await NodeWith(A, State(R, [P(R), P(A), P(B, ParticipantStatus.Lost, DateTimeOffset.UnixEpoch)], [B]));

        await node.Store.MarkLostAsync(R);

        Assert.Equal(RoomStatus.NoRelay, node.State.Status);
        Assert.Null(node.State.RelayId);
        Assert.Equal(6, node.State.Epoch);
    }

    // ---------- Рядок 4: повернення в NoRelay колишнього relay або наступника ----------

    [Fact]
    public async Task ReturnInNoRelay_FormerRelay_BecomesRelayWithNewEpoch()
    {
        var node = await NodeWith(A, State(R, [P(R), P(A), P(B, ParticipantStatus.Lost, DateTimeOffset.UnixEpoch)], [B]));
        await node.Store.MarkLostAsync(R);

        await node.Store.MarkReturnedAsync(R);

        Assert.Equal(RoomStatus.Active, node.State.Status);
        Assert.Equal(R, node.State.RelayId);
        Assert.Equal(7, node.State.Epoch);
        Assert.Equal(ParticipantStatus.Active, node.ParticipantOf(R).Status);
    }

    // ---------- Рядок 5: повернення інакше ----------

    [Fact]
    public async Task ReturnOtherwise_BecomesActiveWithoutEpochChange()
    {
        var node = await NodeWith(R, State(R, [P(R), P(A), P(B)], [A, B]));
        await node.Store.MarkLostAsync(B);

        await node.Store.MarkReturnedAsync(B);

        Assert.Equal(ParticipantStatus.Active, node.ParticipantOf(B).Status);
        Assert.Null(node.ParticipantOf(B).LostSince);
        Assert.Equal(5, node.State.Epoch);
        Assert.Equal(R, node.State.RelayId);
    }

    // ---------- Рядок 6: вікно 30 с минуло ----------

    [Fact]
    public async Task Expired_AfterReturnWindow_ParticipantRemoved()
    {
        var node = await NodeWith(R, State(R, [P(R), P(A), P(B)], [A, B]));
        await node.Store.MarkLostAsync(B);

        node.Time.Advance(TimeSpan.FromSeconds(29));
        Assert.Null(await node.Store.RemoveExpiredAsync());

        node.Time.Advance(TimeSpan.FromSeconds(1));
        await node.Store.RemoveExpiredAsync();

        Assert.DoesNotContain(node.State.Participants, p => p.Id == B);
        Assert.DoesNotContain(B, node.State.Successors);
        Assert.Equal(RoomStatus.Active, node.State.Status);
    }

    [Fact]
    public async Task Expired_InNoRelay_ClosesRoom()
    {
        var node = await NodeWith(A, State(R, [P(R), P(A)], []));
        await node.Store.MarkLostAsync(R);
        Assert.Equal(RoomStatus.NoRelay, node.State.Status);

        node.Time.Advance(new RoomOptions().ReturnWindow);
        await node.Store.RemoveExpiredAsync();

        Assert.Equal(RoomStatus.Closed, node.State.Status);
    }

    // ---------- Допуск нових учасників ----------

    [Fact]
    public async Task Join_InNoRelay_IsRejected()
    {
        var node = await NodeWith(A, State(R, [P(R), P(A)], []));
        await node.Store.MarkLostAsync(R);

        var result = await node.Store.JoinAsync(new JoinRequest { RoomCode = "ROOM42", Participant = P(C) });

        Assert.False(result.Success);
        Assert.Equal(JoinFailure.NoRelay, result.Failure);
        Assert.DoesNotContain(node.State.Participants, p => p.Id == C);
    }

    [Fact]
    public async Task Join_OnRelay_AppendsToEndAndRejoinKeepsPosition()
    {
        var node = await NodeWith(R, State(R, [P(R), P(A), P(B)], [A, B]));

        var joined = await node.Store.JoinAsync(new JoinRequest { RoomCode = "ROOM42", Participant = P(C) });

        Assert.True(joined.Success);
        Assert.Equal([R, A, B, C], node.State.Participants.Select(p => p.Id));

        // A втратив мережу і повернувся новим ручним обміном з тим самим ParticipantId: порядок не змінюється
        await node.Store.MarkLostAsync(A);
        var rejoined = await node.Store.JoinAsync(new JoinRequest { RoomCode = "ROOM42", Participant = P(A) });

        Assert.True(rejoined.Success);
        Assert.Equal([R, A, B, C], node.State.Participants.Select(p => p.Id));
        Assert.Equal(ParticipantStatus.Active, node.ParticipantOf(A).Status);
    }

    [Fact]
    public async Task Join_WhenFull_IsRejected()
    {
        var node = await NodeWith(R, State(R, [P(R), P(A)], [A]), new RoomOptions { MaxParticipants = 2 });

        var result = await node.Store.JoinAsync(new JoinRequest { RoomCode = "ROOM42", Participant = P(C) });

        Assert.Equal(JoinFailure.RoomFull, result.Failure);
    }

    [Fact]
    public async Task Join_WrongRoomCode_RoomNotFound()
    {
        var node = await NodeWith(R, State(R, [P(R)], []));

        var result = await node.Store.JoinAsync(new JoinRequest { RoomCode = "OTHER1", Participant = P(C) });

        Assert.Equal(JoinFailure.RoomNotFound, result.Failure);
    }

    // ---------- Стан від інших вузлів (ADR-0002, п. 8) ----------

    [Fact]
    public async Task RemoteState_LowerEpoch_Ignored()
    {
        var node = await NodeWith(A, State(R, [P(R), P(A)], [A], epoch: 5));

        var result = await node.Store.ApplyRemoteStateAsync(State(R, [P(R), P(A), P(B)], [A, B], epoch: 4));

        Assert.Null(result);
        Assert.Equal(2, node.State.Participants.Count);
    }

    [Fact]
    public async Task RemoteState_EqualEpochDifferentRelays_SmallerGuidWins()
    {
        // A і B незалежно стали relay в епосі 6; переможе A (менший Guid) на обох вузлах
        var onB = await NodeWith(B, State(B, [P(R, ParticipantStatus.Lost, DateTimeOffset.UnixEpoch), P(A), P(B)], [A], epoch: 6));
        var onA = await NodeWith(A, State(A, [P(R, ParticipantStatus.Lost, DateTimeOffset.UnixEpoch), P(A), P(B)], [B], epoch: 6));

        Assert.NotNull(await onB.Store.ApplyRemoteStateAsync(onA.State));
        Assert.Null(await onA.Store.ApplyRemoteStateAsync(onB.State));

        Assert.Equal(A, onB.State.RelayId);
        Assert.Equal(A, onA.State.RelayId);
    }

    // ---------- Вихід ----------

    [Fact]
    public async Task RelayLeaves_FirstActiveSuccessorTakesOverAndRelayRemoved()
    {
        var node = await NodeWith(A, State(R, [P(R), P(A), P(B)], [A, B]));

        await node.Store.LeaveAsync(R);

        Assert.Equal(A, node.State.RelayId);
        Assert.Equal(6, node.State.Epoch);
        Assert.Equal([A, B], node.State.Participants.Select(p => p.Id));
    }
}

public sealed class PlannedElectionTests
{
    [Fact]
    public async Task RelayWithoutMetrics_IsNotReplacedByPlannedElection()
    {
        var r = Rooms.G(1);
        var a = Rooms.G(2);
        var node = await Rooms.NodeWith(r, Rooms.State(r, [Rooms.P(r), Rooms.P(a)], [a]));
        node.Metrics.ReportRemote(new AdaptiveConf.Application.Entities.NodeMetrics
        {
            ParticipantId = a,
            MeasuredAt = node.Time.Now,
            CpuPercent = 5,
            BrowserLimitation = QualityLimitationReason.None,
            AvailableUploadKbps = 50_000,
            CurrentUploadKbps = 0,
            UplinkRttMs = 10,
            UplinkJitterMs = 1,
            UplinkLossFraction = 0,
            Nat = NatClass.Cone,
            Eligibility = HostEligibility.Eligible,
        });

        await node.Store.RecalculateSuccessorsAsync();

        Assert.Equal(r, node.State.RelayId);
        Assert.Equal(5, node.State.Epoch);
    }
}
