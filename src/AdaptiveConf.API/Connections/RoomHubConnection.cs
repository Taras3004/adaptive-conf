using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using AdaptiveConf.API.Hubs;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace AdaptiveConf.API.Connections;

// Реалізація порту IRoomHubConnection. Топологія «зірка» навколо relay:
//  - цей вузол relay: інші вузли підключені до його RoomHub; розсилка і маршрутизація через IHubContext;
//  - цей вузол учасник: одне вихідне SignalR-з'єднання до RoomHub поточного relay.
// Коли relay змінюється (failover, вибори), PublishRoomStateAsync у фоні перепідключає вузол до нового relay
// і повторно входить у кімнату з KnownState.
public sealed class RoomHubConnection : IRoomHubConnection
{
    public const string HubPath = "hubs/room";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private readonly IHubContext<RoomHub, IRoomHubClient> hub;
    private readonly NodeIdentity self;
    private readonly ILogger<RoomHubConnection> logger;

    // На relay: які вузли до нього підключені
    private readonly ConcurrentDictionary<Guid, string> connectionByParticipant = new();
    private readonly ConcurrentDictionary<string, Guid> participantByConnection = new();

    // На учаснику: вихідне з'єднання (зміни лише під connectGate)
    private readonly SemaphoreSlim connectGate = new(1, 1);
    private HubConnection? client;
    private Uri? clientEndpoint;
    private Guid? joinedRelayId;

    private RoomState? current;
    private string? leftRoomCode; // вузол вийшов із цієї кімнати: не перепідключатися до її relay
    private int syncRunning;
    private int syncRequested;

    public RoomHubConnection(IHubContext<RoomHub, IRoomHubClient> hub, NodeIdentity self, ILogger<RoomHubConnection> logger)
    {
        this.hub = hub;
        this.self = self;
        this.logger = logger;
    }

    public event Func<SignalEnvelope, Task>? SignalReceived;
    public event Func<RoomState, Task>? RoomStateChanged;
    public event Func<Heartbeat, Task>? HeartbeatReceived;
    public event Func<NodeMetrics, Task>? MetricsReceived;
    public event Func<Exception?, Task>? Disconnected;

    private bool IsRelay => Volatile.Read(ref current) is { Status: RoomStatus.Active } s && s.RelayId == self.ParticipantId;

    // ---------- IRoomHubConnection ----------

    public async Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken = default)
    {
        await connectGate.WaitAsync(cancellationToken);
        try
        {
            Volatile.Write(ref leftRoomCode, null); // явний вхід (у т.ч. повторний у ту саму кімнату)
            await ConnectCoreAsync(endpoint, cancellationToken);
        }
        finally
        {
            connectGate.Release();
        }
    }

    public async Task<JoinResult> JoinAsync(JoinRequest request, CancellationToken cancellationToken = default)
    {
        var connection = Volatile.Read(ref client) ?? throw new InvalidOperationException("Not connected to any node.");
        var result = await connection.InvokeAsync<JoinResult>(RoomHubMethods.JoinRoom, request, cancellationToken);

        if (result.Success)
        {
            joinedRelayId = result.Room?.RelayId;
        }

        return result;
    }

    public async Task LeaveAsync(CancellationToken cancellationToken = default)
    {
        // Ставиться до очікування на connectGate: фонова синхронізація, що чекає на нього, уже не перепідключиться
        Volatile.Write(ref leftRoomCode, Volatile.Read(ref current)?.RoomCode);

        await connectGate.WaitAsync(cancellationToken);
        try
        {
            if (client is { State: HubConnectionState.Connected } connection)
            {
                await connection.InvokeAsync(RoomHubMethods.LeaveRoom, cancellationToken);
            }

            await DisposeClientAsync();
        }
        finally
        {
            connectGate.Release();
        }
    }

    public Task SendSignalAsync(SignalEnvelope signal, CancellationToken cancellationToken = default) =>
        IsRelay ? RouteAsync(signal) : SendToRelayAsync(RoomHubMethods.SendSignal, signal, cancellationToken);

    public Task SendHeartbeatAsync(Heartbeat heartbeat, CancellationToken cancellationToken = default) =>
        IsRelay
            ? hub.Clients.All.HeartbeatReceived(heartbeat)
            : SendToRelayAsync(RoomHubMethods.SendHeartbeat, heartbeat, cancellationToken);

    public Task SendMetricsAsync(NodeMetrics metrics, CancellationToken cancellationToken = default) =>
        IsRelay ? Task.CompletedTask : SendToRelayAsync(RoomHubMethods.ReportMetrics, metrics, cancellationToken);

    public async Task PublishRoomStateAsync(RoomState state, CancellationToken cancellationToken = default)
    {
        var previous = Interlocked.Exchange(ref current, state);

        // Розсилає поточний relay, а при передачі ролі — і попередній: його клієнти ще підключені до нього
        // і мають дізнатися про новий relay, інакше вони вирішать, що relay втрачено.
        bool isRelay = state.Status == RoomStatus.Active && state.RelayId == self.ParticipantId;
        bool wasRelay = previous is { Status: RoomStatus.Active } && previous.RelayId == self.ParticipantId;

        if (isRelay || wasRelay)
        {
            await hub.Clients.All.RoomStateChanged(state);
        }

        if (NeedsSync(state))
        {
            ScheduleSync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await connectGate.WaitAsync();
        try
        {
            await DisposeClientAsync();
        }
        finally
        {
            connectGate.Release();
        }
    }

    // ---------- Серверна сторона (викликає RoomHub, коли цей вузол relay) ----------

    public void Register(Guid participantId, string connectionId)
    {
        if (connectionByParticipant.TryGetValue(participantId, out var old))
        {
            participantByConnection.TryRemove(old, out _);
        }

        connectionByParticipant[participantId] = connectionId;
        participantByConnection[connectionId] = participantId;
    }

    public void Unregister(string connectionId)
    {
        if (participantByConnection.TryRemove(connectionId, out var participantId))
        {
            connectionByParticipant.TryRemove(new KeyValuePair<Guid, string>(participantId, connectionId));
        }
    }

    public Guid? FindParticipant(string connectionId) =>
        participantByConnection.TryGetValue(connectionId, out var id) ? id : null;

    public Task RouteAsync(SignalEnvelope signal)
    {
        if (signal.ToParticipantId == self.ParticipantId)
        {
            return RaiseAsync(SignalReceived, signal);
        }

        if (connectionByParticipant.TryGetValue(signal.ToParticipantId, out var connectionId))
        {
            return hub.Clients.Client(connectionId).SignalReceived(signal);
        }

        logger.LogDebug("Signal to unknown participant {ParticipantId} dropped", signal.ToParticipantId);
        return Task.CompletedTask;
    }

    public Task OnHeartbeatAsync(Heartbeat heartbeat) => RaiseAsync(HeartbeatReceived, heartbeat);

    public Task OnMetricsAsync(NodeMetrics metrics) => RaiseAsync(MetricsReceived, metrics);

    // ---------- Учасник: з'єднання з relay ----------

    private bool NeedsSync(RoomState state)
    {
        if (state.Status != RoomStatus.Active || state.RelayId is not { } relayId ||
            state.RoomCode == Volatile.Read(ref leftRoomCode))
        {
            return false;
        }

        if (relayId == self.ParticipantId)
        {
            return Volatile.Read(ref client) is not null; // став relay: вихідне з'єднання більше не потрібне
        }

        return joinedRelayId != relayId ||
               Volatile.Read(ref client) is not { State: HubConnectionState.Connected } ||
               state.Participants.All(p => p.Id != self.ParticipantId);
    }

    // Фонова синхронізація не блокує публікацію стану в Store (інакше Store чекав би сам на себе).
    // Помилки обробляються всередині SyncLoopAsync.
    private void ScheduleSync()
    {
        Volatile.Write(ref syncRequested, 1);

        if (Interlocked.CompareExchange(ref syncRunning, 1, 0) == 0)
        {
            _ = Task.Run(SyncLoopAsync);
        }
    }

    private async Task SyncLoopAsync()
    {
        while (true)
        {
            Volatile.Write(ref syncRequested, 0);

            try
            {
                await SyncAsync();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to (re)join relay; retrying in {Delay}", RetryDelay);
                await Task.Delay(RetryDelay);

                if (Volatile.Read(ref current) is { } state && NeedsSync(state))
                {
                    Volatile.Write(ref syncRequested, 1);
                }
            }

            Volatile.Write(ref syncRunning, 0);

            if (Volatile.Read(ref syncRequested) == 0 || Interlocked.CompareExchange(ref syncRunning, 1, 0) != 0)
            {
                return;
            }
        }
    }

    private async Task SyncAsync()
    {
        JoinResult? result = null;

        await connectGate.WaitAsync();
        try
        {
            // Завжди працюємо з найновішим станом, а не з тим, що спричинив запуск
            if (Volatile.Read(ref current) is not { } state || !NeedsSync(state))
            {
                return;
            }

            if (state.RelayId == self.ParticipantId)
            {
                await DisposeClientAsync();
                return;
            }

            var relay = state.Participants.First(p => p.Id == state.RelayId);

            using (var timeout = new CancellationTokenSource(ConnectTimeout))
            {
                await ConnectCoreAsync(relay.Endpoint, timeout.Token);
            }

            var me = state.Participants.FirstOrDefault(p => p.Id == self.ParticipantId) ?? new Participant
            {
                Id = self.ParticipantId,
                DisplayName = self.DisplayName,
                Eligibility = HostEligibility.Unknown,
                Endpoint = self.Endpoint,
            };

            result = await client!.InvokeAsync<JoinResult>(RoomHubMethods.JoinRoom, new JoinRequest
            {
                RoomCode = state.RoomCode,
                Token = null,
                Participant = me,
                KnownState = state,
            });

            joinedRelayId = result.Success ? result.Room?.RelayId : null;
            logger.LogInformation("Joined relay {RelayId} at {Endpoint}: {Success} {Failure}",
                relay.Id, relay.Endpoint, result.Success, result.Failure);
        }
        finally
        {
            connectGate.Release();
        }

        // Поза connectGate: Store прийме стан і знову викличе PublishRoomStateAsync
        if (result?.Room is { } room)
        {
            await RaiseAsync(RoomStateChanged, room);
        }
    }

    private async Task ConnectCoreAsync(Uri endpoint, CancellationToken cancellationToken)
    {
        if (client is { State: HubConnectionState.Connected } && clientEndpoint == endpoint)
        {
            return;
        }

        await DisposeClientAsync();

        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(endpoint, HubPath))
            .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .Build();

        connection.On<SignalEnvelope>(nameof(IRoomHubClient.SignalReceived), s => RaiseAsync(SignalReceived, s));
        connection.On<RoomState>(nameof(IRoomHubClient.RoomStateChanged), s => RaiseAsync(RoomStateChanged, s));
        connection.On<Heartbeat>(nameof(IRoomHubClient.HeartbeatReceived), h => RaiseAsync(HeartbeatReceived, h));
        connection.On<NodeMetrics>(nameof(IRoomHubClient.MetricsReceived), m => RaiseAsync(MetricsReceived, m));
        connection.Closed += async ex =>
        {
            if (ReferenceEquals(Volatile.Read(ref client), connection))
            {
                joinedRelayId = null;
            }

            await RaiseAsync(Disconnected, ex);
        };

        try
        {
            await connection.StartAsync(cancellationToken);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        Volatile.Write(ref client, connection);
        clientEndpoint = endpoint;
        joinedRelayId = null;
    }

    private async Task DisposeClientAsync()
    {
        var old = Interlocked.Exchange(ref client, null);
        clientEndpoint = null;
        joinedRelayId = null;

        if (old is not null)
        {
            await old.DisposeAsync();
        }
    }

    private async Task SendToRelayAsync<T>(string method, T payload, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref client) is not { State: HubConnectionState.Connected } connection || joinedRelayId is null)
        {
            return; // між relay (failover у процесі): повідомлення втрачається, як і в мережі
        }

        try
        {
            await connection.SendAsync(method, payload, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "{Method} to relay failed", method);
        }
    }

    private async Task RaiseAsync<T>(Func<T, Task>? handlers, T argument)
    {
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<Func<T, Task>>())
        {
            try
            {
                await handler(argument);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Handler for {Type} failed", typeof(T).Name);
            }
        }
    }
}
