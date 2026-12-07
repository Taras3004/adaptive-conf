using System.Text.Json;
using System.Threading.Channels;
using System.Text.Json.Serialization;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Services;

namespace AdaptiveConf.API.Connections;

// Реалізація порту IRoomHubConnection (адаптер). Назва історична: міжвузлового хаба немає.
// Вихідні логічні повідомлення серіалізує в PeerMessage і віддає своєму Angular (ControlChannel шле їх DataChannel-ами).
// Вхідні PeerMessage (FrontendHub.ReceiveFromNetwork) розбирає і передає далі:
//  - стан, пінги, метрики, медіа-сигнали — подіями порту;
//  - JoinRequest: на relay — у RoomStateStore і відповідь JoinResult; на іншому вузлі — пересилає relay;
//  - ParticipantLeft: relay видаляє учасника; якщо вийшов сам relay — кожен вузол виконує перехід над своєю реплікою.
public sealed class RoomHubConnection : IRoomHubConnection
{
    public TimeSpan JoinTimeout { get; set; } = TimeSpan.FromSeconds(10);

    // Як у SignalR-протоколі: camelCase і enum рядками
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IPeerMessageSender network;
    private readonly IServiceProvider services;
    private readonly NodeIdentity self;
    private readonly ILogger<RoomHubConnection> logger;

    private TaskCompletionSource<JoinResult>? pendingJoin;

    // Останній стан, переданий на публікацію: якщо relay був цей вузол, а новий стан має іншого relay,
    // це плановий перехід, і оголошує його саме цей вузол (ADR-0002, п. 7)
    private RoomState? lastPublished;

    // Вхідні PeerMessage обробляються по одному в порядку надходження (ProcessIncomingAsync у NodeLoop),
    // а не всередині виклику хаба: інакше довгий виклик (JoinRoom чекає JoinResult) блокував би доставку.
    private readonly Channel<PeerMessage> incoming = Channel.CreateUnbounded<PeerMessage>(
        new UnboundedChannelOptions { SingleReader = true });

    // RoomStateStore залежить від цього порту, тож береться ліниво (інакше цикл у DI)
    public RoomHubConnection(IPeerMessageSender network, IServiceProvider services, NodeIdentity self,
        ILogger<RoomHubConnection> logger)
    {
        this.network = network;
        this.services = services;
        this.self = self;
        this.logger = logger;
    }

    public event Func<SignalEnvelope, Task>? SignalReceived;
    public event Func<RoomState, Task>? RoomStateChanged;
    public event Func<Heartbeat, Task>? HeartbeatReceived;
    public event Func<NodeMetrics, Task>? MetricsReceived;

    private RoomStateStore Store => services.GetRequiredService<RoomStateStore>();

    // ---------- IRoomHubConnection ----------

    public async Task<JoinResult> JoinAsync(JoinRequest request, Guid viaParticipantId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var waiter = new TaskCompletionSource<JoinResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref pendingJoin, waiter)?.TrySetCanceled(cancellationToken);

        try
        {
            await SendAsync(PeerMessageType.JoinRequest, request, viaParticipantId, null, cancellationToken);
            return await waiter.Task.WaitAsync(JoinTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            return JoinResult.Fail(JoinFailure.NoResponse);
        }
        finally
        {
            Interlocked.CompareExchange(ref pendingJoin, null, waiter);
        }
    }

    public Task LeaveAsync(CancellationToken cancellationToken = default) =>
        SendAsync(PeerMessageType.ParticipantLeft, self.ParticipantId, null, Store.State?.Epoch, cancellationToken);

    public Task SendSignalAsync(SignalEnvelope signal, CancellationToken cancellationToken = default) =>
        SendAsync(PeerMessageType.MediaSignal, signal, signal.ToParticipantId, signal.Epoch, cancellationToken);

    public Task SendHeartbeatAsync(Heartbeat heartbeat, CancellationToken cancellationToken = default) =>
        SendAsync(PeerMessageType.Heartbeat, heartbeat, null, heartbeat.Epoch, cancellationToken);

    public Task SendMetricsAsync(NodeMetrics metrics, CancellationToken cancellationToken = default) =>
        SendAsync(PeerMessageType.Metrics, metrics, null, Store.State?.Epoch, cancellationToken);

    // Розсилає relay цього стану (у межах епохи пише тільки він) або попередній relay, що оголошує плановий
    // перехід. Після втрати relay кожен вузол рахує перехід сам, а новий стан далі розсилає новий relay.
    public Task PublishRoomStateAsync(RoomState state, CancellationToken cancellationToken = default)
    {
        var previous = Interlocked.Exchange(ref lastPublished, state);
        bool isRelay = state.RelayId == self.ParticipantId;
        bool handsOver = previous is not null && previous.RoomCode == state.RoomCode && previous.RelayId == self.ParticipantId;

        return state.Status != RoomStatus.Closed && (isRelay || handsOver)
            ? SendAsync(PeerMessageType.RoomState, state, null, state.Epoch, cancellationToken)
            : Task.CompletedTask;
    }

    // ---------- Вхідні (FrontendHub.ReceiveFromNetwork) ----------

    public void Enqueue(PeerMessage message) => incoming.Writer.TryWrite(message);

    public async Task ProcessIncomingAsync(CancellationToken cancellationToken)
    {
        await foreach (var message in incoming.Reader.ReadAllAsync(cancellationToken))
        {
            try
            {
                await HandleIncomingAsync(message, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Handling {Type} from {From} failed", message.Type, message.From);
            }
        }
    }

    public async Task HandleIncomingAsync(PeerMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        // ControlChannel віддає Backend лише адресовані цьому вузлу; ControlSignal Backend не стосуються
        if (message.From == self.ParticipantId || message.To is { } to && to != self.ParticipantId)
        {
            return;
        }

        try
        {
            switch (message.Type)
            {
                case PeerMessageType.Heartbeat when Read<Heartbeat>(message) is { } heartbeat &&
                                                    heartbeat.FromParticipantId == message.From:
                    await RaiseAsync(HeartbeatReceived, heartbeat);
                    break;

                case PeerMessageType.Metrics when Read<NodeMetrics>(message) is { } metrics &&
                                                  metrics.ParticipantId == message.From:
                    await RaiseAsync(MetricsReceived, metrics);
                    break;

                // Стан приймається від relay цього стану або від поточного relay (оголошення планового переходу)
                case PeerMessageType.RoomState when Read<RoomState>(message) is { } state &&
                                                    (state.RelayId == message.From || Store.State?.RelayId == message.From):
                    await RaiseAsync(RoomStateChanged, state);
                    break;

                case PeerMessageType.MediaSignal when Read<SignalEnvelope>(message) is { } signal:
                    await RaiseAsync(SignalReceived, signal with { FromParticipantId = message.From });
                    break;

                case PeerMessageType.JoinRequest when Read<JoinRequest>(message) is { } request:
                    await HandleJoinRequestAsync(message, request, cancellationToken);
                    break;

                case PeerMessageType.JoinResult when Read<JoinResult>(message) is { } result:
                    Volatile.Read(ref pendingJoin)?.TrySetResult(result);
                    break;

                case PeerMessageType.ParticipantLeft:
                    await HandleLeftAsync(message.From, cancellationToken);
                    break;
            }
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Malformed {Type} message from {From}", message.Type, message.From);
        }
    }

    private async Task HandleJoinRequestAsync(PeerMessage message, JoinRequest request, CancellationToken cancellationToken)
    {
        // Вузол входить лише сам за себе
        if (request.Participant?.Id != message.From)
        {
            return;
        }

        var store = Store;

        if (store.IsRelay)
        {
            var result = await store.JoinAsync(request, cancellationToken);
            logger.LogInformation("Join of {ParticipantId}: {Success} {Failure}", message.From, result.Success, result.Failure);
            await SendAsync(PeerMessageType.JoinResult, result, message.From, result.Room?.Epoch, cancellationToken);
            return;
        }

        if (store.State is { Status: RoomStatus.Active, RelayId: { } relayId } s && s.RoomCode == request.RoomCode)
        {
            // Рядок прийняв не relay: переслати relay від імені новачка (відповідь повернеться новачкові flood-ом)
            await network.SendToNetworkAsync(new PeerMessage
            {
                Id = Guid.NewGuid(),
                From = message.From,
                To = relayId,
                Type = PeerMessageType.JoinRequest,
                Epoch = s.Epoch,
                Ttl = PeerMessage.InitialTtl,
                Payload = message.Payload,
            }, cancellationToken);
            return;
        }

        var failure = store.State is { Status: RoomStatus.NoRelay } ? JoinFailure.NoRelay : JoinFailure.RoomNotFound;
        await SendAsync(PeerMessageType.JoinResult, JoinResult.Fail(failure), message.From, null, cancellationToken);
    }

    private async Task HandleLeftAsync(Guid participantId, CancellationToken cancellationToken)
    {
        var store = Store;

        // Учасника видаляє relay; вихід самого relay кожен вузол обробляє сам, як втрату (ADR-0002, п. 7)
        if (store.State is { } s && (store.IsRelay || s.RelayId == participantId))
        {
            await store.LeaveAsync(participantId, cancellationToken);
        }
    }

    // ---------- Внутрішнє ----------

    private Task SendAsync<T>(PeerMessageType type, T payload, Guid? to, long? epoch, CancellationToken cancellationToken) =>
        network.SendToNetworkAsync(new PeerMessage
        {
            Id = Guid.NewGuid(),
            From = self.ParticipantId,
            To = to,
            Type = type,
            Epoch = epoch,
            Ttl = PeerMessage.InitialTtl,
            Payload = JsonSerializer.Serialize(payload, Json),
        }, cancellationToken);

    private static T? Read<T>(PeerMessage message) => JsonSerializer.Deserialize<T>(message.Payload, Json);

    private static async Task RaiseAsync<T>(Func<T, Task>? handlers, T value)
    {
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<Func<T, Task>>())
        {
            await handler(value);
        }
    }
}
