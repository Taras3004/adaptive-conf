using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Contracts.Commands;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;
using AdaptiveConf.Application.Services;

namespace AdaptiveConf.Tests;

public sealed class FakeTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

public sealed class FakeRoomHub : IRoomHubConnection
{
    public List<RoomState> Published { get; } = [];
    public List<Heartbeat> Heartbeats { get; } = [];

    public event Func<SignalEnvelope, Task>? SignalReceived;
    public event Func<RoomState, Task>? RoomStateChanged;
    public event Func<Heartbeat, Task>? HeartbeatReceived;
    public event Func<NodeMetrics, Task>? MetricsReceived;

    public Task<JoinResult> JoinAsync(JoinRequest request, Guid viaParticipantId, CancellationToken cancellationToken = default) =>
        Task.FromResult(JoinResult.Fail(JoinFailure.NoResponse));

    public Task LeaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task SendSignalAsync(SignalEnvelope signal, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task SendHeartbeatAsync(Heartbeat heartbeat, CancellationToken cancellationToken = default)
    {
        Heartbeats.Add(heartbeat);
        return Task.CompletedTask;
    }

    public Task SendMetricsAsync(NodeMetrics metrics, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task PublishRoomStateAsync(RoomState state, CancellationToken cancellationToken = default)
    {
        Published.Add(state);
        return Task.CompletedTask;
    }

    // Щоб компілятор не скаржився на невикористані події
    public void Touch() => (SignalReceived, RoomStateChanged, HeartbeatReceived, MetricsReceived) = (null, null, null, null);
}

public sealed class FakeFrontend : IFrontendHubConnection
{
    public List<object> Commands { get; } = [];

    public Task ConnectToPeerAsync(ConnectToPeerCommand command, CancellationToken cancellationToken = default) => Add(command);
    public Task DisconnectFromPeerAsync(DisconnectFromPeerCommand command, CancellationToken cancellationToken = default) => Add(command);
    public Task SetRoleAsync(SetRoleCommand command, CancellationToken cancellationToken = default) => Add(command);
    public Task DeliverSignalAsync(SignalEnvelope signal, CancellationToken cancellationToken = default) => Add(signal);
    public Task PublishRoomStateAsync(RoomState state, CancellationToken cancellationToken = default) => Task.CompletedTask;

    private Task Add(object item)
    {
        Commands.Add(item);
        return Task.CompletedTask;
    }
}

public sealed class FakeAuditRepository : IAuditRepository
{
    public List<AuditEntry> Entries { get; } = [];

    public Dictionary<long, SessionRecord> Sessions { get; } = [];

    public Task AddAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }

    public Task<long> StartSessionAsync(SessionRecord session, CancellationToken cancellationToken = default)
    {
        long id = Sessions.Count + 1;
        Sessions[id] = session with { Id = id };
        return Task.FromResult(id);
    }

    public Task UpdateSessionAsync(SessionRecord session, CancellationToken cancellationToken = default)
    {
        Sessions[session.Id] = session;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SessionRecord>> GetSessionsAsync(int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SessionRecord>>(Sessions.Values.OrderByDescending(s => s.Id).Take(limit).ToList());

    public Task<IReadOnlyList<AuditEntry>> GetSessionEntriesAsync(long sessionId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AuditEntry>>(Entries);
}

public sealed class FakeSystemMetrics : ISystemMetricsReceiver
{
    public Task<HostSample> SampleAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new HostSample { At = DateTimeOffset.UnixEpoch, CpuPercent = 10 });
}

public sealed class FakeEligibility : IEligibilityChecker
{
    public Task<EligibilityReport> CheckAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new EligibilityReport
        {
            Eligibility = HostEligibility.Unknown,
            Nat = NatClass.Unknown,
            PublicEndpoint = null,
            Details = "test",
        });
}

// Store одного вузла з фейковими портами
public sealed class Node
{
    public Node(Guid id, RoomOptions? room = null, HeartbeatOptions? heartbeat = null)
    {
        Self = new NodeIdentity { ParticipantId = id, DisplayName = $"N-{id.ToString()[..4]}" };
        Metrics = new MetricsService(new FakeSystemMetrics(), new FakeEligibility(), RoomHub, Self, Time);
        Store = new RoomStateStore(RoomHub, Frontend, new RelayElector(), Metrics,
            new AuditService(new FakeAuditRepository(), Time), Self, room ?? new RoomOptions(), Time);
        Reconnection = new ReconnectionService(Store);
        Failover = new FailoverHandler(Store, Time);
        Heartbeat = new HeartbeatService(RoomHub, Store, Failover, Reconnection, Self, heartbeat ?? new HeartbeatOptions(), Time);
    }

    public NodeIdentity Self { get; }
    public Guid Id => Self.ParticipantId;
    public FakeTime Time { get; } = new();
    public FakeRoomHub RoomHub { get; } = new();
    public FakeFrontend Frontend { get; } = new();
    public MetricsService Metrics { get; }
    public RoomStateStore Store { get; }
    public ReconnectionService Reconnection { get; }
    public FailoverHandler Failover { get; }
    public HeartbeatService Heartbeat { get; }

    public RoomState State => Store.State ?? throw new InvalidOperationException("No state");

    public Participant ParticipantOf(Guid id) => State.Participants.Single(p => p.Id == id);
}

public static class Rooms
{
    // Детерміновані Guid, упорядковані: G(1) < G(2) < ...
    public static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    public static Participant P(Guid id, ParticipantStatus status = ParticipantStatus.Active, DateTimeOffset? lostSince = null) =>
        new()
        {
            Id = id,
            DisplayName = id.ToString()[^2..],
            Eligibility = HostEligibility.Unknown,
            Status = status,
            LostSince = lostSince,
        };

    public static RoomState State(Guid? relay, IEnumerable<Participant> participants, IEnumerable<Guid> successors,
        long epoch = 5, RoomStatus status = RoomStatus.Active, TopologyMode mode = TopologyMode.Relay) =>
        new()
        {
            RoomCode = "ROOM42",
            Epoch = epoch,
            Mode = mode,
            Status = status,
            RelayId = relay,
            Successors = successors.ToArray(),
            Participants = participants.ToArray(),
        };

    // Вузол з уже прийнятою реплікою стану (через ApplyRemoteStateAsync, як після JoinResult)
    public static async Task<Node> NodeWith(Guid self, RoomState state, RoomOptions? room = null, HeartbeatOptions? heartbeat = null)
    {
        var node = new Node(self, room, heartbeat);
        var applied = await node.Store.ApplyRemoteStateAsync(state);
        Assert.NotNull(applied);
        return node;
    }
}
