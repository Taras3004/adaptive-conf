using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Enums;
using static AdaptiveConf.Tests.Rooms;

namespace AdaptiveConf.Tests;

// Пільговий період нового учасника: 10 с або до першого heartbeat
public sealed class HeartbeatServiceTests
{
    private static readonly Guid R = G(1);
    private static readonly Guid A = G(2);

    [Fact]
    public async Task NewParticipant_WithoutHeartbeat_NotLostDuringGrace_LostAfter()
    {
        var relay = await NodeWith(R, State(R, [P(R), P(A)], [A]));

        await relay.Heartbeat.TickAsync(); // A вперше під наглядом
        relay.Time.Advance(TimeSpan.FromSeconds(9));
        await relay.Heartbeat.TickAsync();
        Assert.Equal(ParticipantStatus.Active, relay.ParticipantOf(A).Status);

        relay.Time.Advance(TimeSpan.FromSeconds(1.5));
        await relay.Heartbeat.TickAsync();
        Assert.Equal(ParticipantStatus.Lost, relay.ParticipantOf(A).Status);
    }

    [Fact]
    public async Task AfterFirstHeartbeat_RegularTimeoutApplies()
    {
        var relay = await NodeWith(R, State(R, [P(R), P(A)], [A]));
        await relay.Heartbeat.TickAsync();

        relay.Time.Advance(TimeSpan.FromSeconds(1));
        await relay.Heartbeat.HandleHeartbeatAsync(new Heartbeat { FromParticipantId = A, Epoch = 5, SentAt = relay.Time.Now });

        relay.Time.Advance(TimeSpan.FromSeconds(2.5)); // > Timeout 2 с, але < JoinGrace
        await relay.Heartbeat.TickAsync();

        Assert.Equal(ParticipantStatus.Lost, relay.ParticipantOf(A).Status);
    }

    [Fact]
    public async Task Participant_LosesRelay_FailoverToFirstSuccessor()
    {
        var a = await NodeWith(A, State(R, [P(R), P(A)], [A]));
        await a.Heartbeat.HandleHeartbeatAsync(new Heartbeat { FromParticipantId = R, Epoch = 5, SentAt = a.Time.Now });

        a.Time.Advance(TimeSpan.FromSeconds(2.5));
        await a.Heartbeat.TickAsync();

        Assert.Equal(A, a.State.RelayId);
        Assert.Equal(6, a.State.Epoch);
    }
}
