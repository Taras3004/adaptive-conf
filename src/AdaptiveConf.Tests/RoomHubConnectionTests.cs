using System.Text.Json;
using AdaptiveConf.API.Connections;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static AdaptiveConf.Tests.Rooms;

namespace AdaptiveConf.Tests;

// Адаптер RoomHubConnection з фейковим каналом (без SignalR і WebRTC)
public sealed class RoomHubConnectionTests
{
    private static readonly Guid R = G(1);
    private static readonly Guid A = G(2);
    private static readonly Guid Guest = G(5);

    private sealed class FakeNetwork : IPeerMessageSender
    {
        public List<PeerMessage> Sent { get; } = [];

        public Task SendToNetworkAsync(PeerMessage message, CancellationToken cancellationToken = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private static (RoomHubConnection Adapter, FakeNetwork Network) Adapter(Node node)
    {
        var services = new ServiceCollection().AddSingleton(node.Store).BuildServiceProvider();
        var network = new FakeNetwork();
        return (new RoomHubConnection(network, services, node.Self, NullLogger<RoomHubConnection>.Instance), network);
    }

    private static PeerMessage Msg<T>(PeerMessageType type, Guid from, Guid? to, T payload) => new()
    {
        Id = Guid.NewGuid(),
        From = from,
        To = to,
        Type = type,
        Ttl = PeerMessage.InitialTtl,
        Payload = JsonSerializer.Serialize(payload, RoomHubConnection.Json),
    };

    private static T Read<T>(PeerMessage message) => JsonSerializer.Deserialize<T>(message.Payload, RoomHubConnection.Json)!;

    [Fact]
    public async Task JoinRequest_OnNonRelay_IsForwardedToRelayOnBehalfOfGuest()
    {
        var a = await NodeWith(A, State(R, [P(R), P(A)], [A]));
        var (adapter, network) = Adapter(a);
        var incoming = Msg(PeerMessageType.JoinRequest, Guest, A, new JoinRequest { RoomCode = "ROOM42", Participant = P(Guest) });

        await adapter.HandleIncomingAsync(incoming);

        var forwarded = Assert.Single(network.Sent);
        Assert.Equal(PeerMessageType.JoinRequest, forwarded.Type);
        Assert.Equal(Guest, forwarded.From);
        Assert.Equal(R, forwarded.To);
        Assert.NotEqual(incoming.Id, forwarded.Id); // інакше дедуплікація ControlChannel його відкине
        Assert.Equal(incoming.Payload, forwarded.Payload);
    }

    [Fact]
    public async Task JoinRequest_OnRelay_AdmitsAndRepliesToGuest()
    {
        var relay = await NodeWith(R, State(R, [P(R), P(A)], [A]));
        var (adapter, network) = Adapter(relay);

        await adapter.HandleIncomingAsync(
            Msg(PeerMessageType.JoinRequest, Guest, R, new JoinRequest { RoomCode = "ROOM42", Participant = P(Guest) }));

        var reply = Assert.Single(network.Sent);
        Assert.Equal(PeerMessageType.JoinResult, reply.Type);
        Assert.Equal(Guest, reply.To);
        var result = Read<JoinResult>(reply);
        Assert.True(result.Success);
        Assert.Contains(result.Room!.Participants, p => p.Id == Guest);
        Assert.Contains(relay.State.Participants, p => p.Id == Guest);
    }

    [Fact]
    public async Task JoinRequest_InNoRelay_RejectedWithNoRelay()
    {
        var a = await NodeWith(A, State(R, [P(R), P(A)], []));
        await a.Store.MarkLostAsync(R);
        var (adapter, network) = Adapter(a);

        await adapter.HandleIncomingAsync(
            Msg(PeerMessageType.JoinRequest, Guest, A, new JoinRequest { RoomCode = "ROOM42", Participant = P(Guest) }));

        var reply = Assert.Single(network.Sent);
        Assert.Equal(JoinFailure.NoRelay, Read<JoinResult>(reply).Failure);
    }

    [Fact]
    public async Task JoinRequest_ForSomeoneElse_IsIgnored()
    {
        var relay = await NodeWith(R, State(R, [P(R)], []));
        var (adapter, network) = Adapter(relay);

        await adapter.HandleIncomingAsync(
            Msg(PeerMessageType.JoinRequest, Guest, R, new JoinRequest { RoomCode = "ROOM42", Participant = P(G(8)) }));

        Assert.Empty(network.Sent);
        Assert.DoesNotContain(relay.State.Participants, p => p.Id == G(8));
    }

    [Fact]
    public async Task JoinAsync_CompletesOnJoinResult_SentToAcceptor()
    {
        var guest = new Node(Guest);
        var (adapter, network) = Adapter(guest);
        var room = State(R, [P(R), P(Guest)], [Guest]);

        var join = adapter.JoinAsync(new JoinRequest { RoomCode = "ROOM42", Participant = P(Guest) }, A);
        var request = Assert.Single(network.Sent);
        Assert.Equal(A, request.To);

        await adapter.HandleIncomingAsync(Msg(PeerMessageType.JoinResult, R, Guest, JoinResult.Ok(room)));

        var result = await join;
        Assert.True(result.Success);
        Assert.Equal(R, result.Room!.RelayId);
    }

    [Fact]
    public async Task JoinAsync_WithoutReply_NoResponse()
    {
        var (adapter, _) = Adapter(new Node(Guest));
        adapter.JoinTimeout = TimeSpan.FromMilliseconds(50);

        var result = await adapter.JoinAsync(new JoinRequest { RoomCode = "ROOM42", Participant = P(Guest) }, A);

        Assert.Equal(JoinFailure.NoResponse, result.Failure);
    }

    [Fact]
    public async Task RoomState_AcceptedOnlyFromItsRelay()
    {
        var a = await NodeWith(A, State(R, [P(R), P(A)], [A]));
        var (adapter, _) = Adapter(a);
        var received = new List<RoomState>();
        adapter.RoomStateChanged += s =>
        {
            received.Add(s);
            return Task.CompletedTask;
        };
        var state = State(R, [P(R), P(A), P(Guest)], [A, Guest], epoch: 6);

        await adapter.HandleIncomingAsync(Msg(PeerMessageType.RoomState, Guest, null, state));
        Assert.Empty(received);

        await adapter.HandleIncomingAsync(Msg(PeerMessageType.RoomState, R, null, state));
        Assert.Single(received);
    }

    [Fact]
    public async Task PublishRoomState_OnlyByRelayOfThatState()
    {
        var a = await NodeWith(A, State(R, [P(R), P(A)], [A]));
        var (adapter, network) = Adapter(a);

        await adapter.PublishRoomStateAsync(State(R, [P(R), P(A)], [A]));
        Assert.Empty(network.Sent);

        await adapter.PublishRoomStateAsync(State(A, [P(R), P(A)], [], epoch: 6));
        var sent = Assert.Single(network.Sent);
        Assert.Null(sent.To);
        Assert.Equal(6, sent.Epoch);
    }

    [Fact]
    public async Task ParticipantLeft_FromRelay_EveryNodeHandsOverLocally()
    {
        var a = await NodeWith(A, State(R, [P(R), P(A)], [A]));
        var (adapter, _) = Adapter(a);

        await adapter.HandleIncomingAsync(Msg(PeerMessageType.ParticipantLeft, R, null, R));

        Assert.Equal(A, a.State.RelayId);
        Assert.DoesNotContain(a.State.Participants, p => p.Id == R);
    }

    [Fact]
    public async Task MediaSignal_SenderTakenFromEnvelopeNotPayload()
    {
        var a = await NodeWith(A, State(R, [P(R), P(A)], [A]));
        var (adapter, _) = Adapter(a);
        SignalEnvelope? received = null;
        adapter.SignalReceived += s =>
        {
            received = s;
            return Task.CompletedTask;
        };

        await adapter.HandleIncomingAsync(Msg(PeerMessageType.MediaSignal, R, A, new SignalEnvelope
        {
            FromParticipantId = G(9),
            ToParticipantId = A,
            Kind = SignalKind.Offer,
            Payload = "{}",
            Epoch = 5,
        }));

        Assert.Equal(R, received!.FromParticipantId);
    }
}

public sealed class RoomHubConnectionHandoverTests
{
    private static readonly Guid R = Rooms.G(1);
    private static readonly Guid A = Rooms.G(2);

    private sealed class FakeNetwork : IPeerMessageSender
    {
        public List<PeerMessage> Sent { get; } = [];

        public Task SendToNetworkAsync(PeerMessage message, CancellationToken cancellationToken = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task PlannedHandover_IsAnnouncedByPreviousRelay_AndAcceptedFromIt()
    {
        var relay = await Rooms.NodeWith(R, Rooms.State(R, [Rooms.P(R), Rooms.P(A)], [A]));
        var network = new FakeNetwork();
        var adapter = new RoomHubConnection(network, new ServiceCollection().AddSingleton(relay.Store).BuildServiceProvider(),
            relay.Self, NullLogger<RoomHubConnection>.Instance);

        await adapter.PublishRoomStateAsync(Rooms.State(R, [Rooms.P(R), Rooms.P(A)], [A]));
        await adapter.PublishRoomStateAsync(Rooms.State(A, [Rooms.P(R), Rooms.P(A)], [R], epoch: 6)); // R віддав роль A
        await adapter.PublishRoomStateAsync(Rooms.State(A, [Rooms.P(R), Rooms.P(A)], [R], epoch: 6)); // далі пише A

        Assert.Equal(2, network.Sent.Count);
        Assert.Equal(6, network.Sent[1].Epoch);

        // Учасник A приймає оголошення від свого поточного relay R, хоча relay у стані — він сам
        var a = await Rooms.NodeWith(A, Rooms.State(R, [Rooms.P(R), Rooms.P(A)], [A]));
        var onA = new RoomHubConnection(new FakeNetwork(), new ServiceCollection().AddSingleton(a.Store).BuildServiceProvider(),
            a.Self, NullLogger<RoomHubConnection>.Instance);
        RoomState? received = null;
        onA.RoomStateChanged += s =>
        {
            received = s;
            return Task.CompletedTask;
        };

        await onA.HandleIncomingAsync(network.Sent[1]);

        Assert.Equal(A, received?.RelayId);
    }
}
