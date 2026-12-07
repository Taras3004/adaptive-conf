using System.Security.Cryptography;
using AdaptiveConf.API.Connections;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Services;
using Microsoft.AspNetCore.SignalR;

namespace AdaptiveConf.API.Hubs;

// Серверна частина компонента FrontendHubConnection: локальний хаб для свого Angular (лише loopback)
public sealed class FrontendHub : Hub<IFrontendHubClient>
{
    private const string RoomCodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private readonly RoomStateStore store;
    private readonly IRoomHubConnection roomHub;
    private readonly RoomHubConnection network;
    private readonly MetricsService metrics;
    private readonly IReadOnlyList<IceServerConfig> iceServers;
    private readonly NodeIdentity self;
    private readonly ILogger<FrontendHub> logger;

    public FrontendHub(
        RoomStateStore store,
        IRoomHubConnection roomHub,
        RoomHubConnection network,
        MetricsService metrics,
        IReadOnlyList<IceServerConfig> iceServers,
        NodeIdentity self,
        ILogger<FrontendHub> logger)
    {
        this.store = store;
        this.roomHub = roomHub;
        this.network = network;
        this.metrics = metrics;
        this.iceServers = iceServers;
        this.self = self;
        this.logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        await base.OnConnectedAsync();
        await store.ResyncFrontendAsync(Context.ConnectionAborted);
    }

    // Фронтенду потрібен свій ParticipantId (позначка «ви», offer/answer, маршрутизація ControlChannel)
    public NodeIdentity GetNode() => self;

    public IReadOnlyList<IceServerConfig> GetIceServers() => iceServers;

    public async Task<RoomState> CreateRoom(CreateRoomRequest request)
    {
        var code = RandomNumberGenerator.GetString(RoomCodeAlphabet, 6);
        var transition = await store.CreateAsync(code, request, Context.ConnectionAborted);
        return transition.Current;
    }

    // Викликається після того, як перший control-зв'язок (ручний обмін offer/answer) відкрився.
    // JoinRequest іде вузлу, що створив offer; якщо він не relay, він перешле запит relay.
    public async Task<JoinResult> JoinRoom(JoinRoomRequest request)
    {
        var ct = Context.ConnectionAborted;

        if (store.State is { Status: not RoomStatus.Closed } current)
        {
            throw new HubException($"Already in room {current.RoomCode}.");
        }

        var eligibility = await metrics.GetEligibilityAsync(ct);
        var join = new JoinRequest
        {
            RoomCode = request.RoomCode,
            Participant = new Participant
            {
                Id = self.ParticipantId,
                DisplayName = request.DisplayName,
                Eligibility = eligibility.Eligibility,
            },
        };

        var result = await roomHub.JoinAsync(join, request.ViaParticipantId, ct);

        if (result is { Success: true, Room: { } joined })
        {
            await store.ApplyRemoteStateAsync(joined, ct);
        }

        return result;
    }

    // Вихід цього вузла: ParticipantLeft усім. Якщо виходить relay, він спершу сам виконує передачу ролі
    // (кожен вузол робить те саме над своєю реплікою), потім локальна копія закривається.
    public async Task LeaveRoom()
    {
        var ct = Context.ConnectionAborted;

        if (store.State is not { Status: not RoomStatus.Closed })
        {
            return;
        }

        bool wasRelay = store.IsRelay;

        await roomHub.LeaveAsync(ct);

        if (wasRelay)
        {
            await store.LeaveAsync(self.ParticipantId, ct);
        }

        await store.CloseLocalAsync(ct);
    }

    public async Task SendSignal(SignalEnvelope signal)
    {
        if (store.State is null || store.CheckEpoch(signal.Epoch) == EpochStatus.Stale)
        {
            return;
        }

        // Відправник — завжди цей вузол, а не те, що прийшло з фронтенду
        await roomHub.SendSignalAsync(signal with { FromParticipantId = self.ParticipantId }, Context.ConnectionAborted);
    }

    public Task ReportMetrics(MetricsReport report) =>
        metrics.ReportLocalAsync(report with { ParticipantId = self.ParticipantId }, Context.ConnectionAborted);

    // ControlChannel отримав PeerMessage з мережі, адресований цьому вузлу
    public void ReceiveFromNetwork(PeerMessage message) => network.Enqueue(message);

    // Should: підказка для швидшого виявлення втрати; поки лише журнал, остаточне слово за HeartbeatService
    public Task LinkStateChanged(LinkStateReport report)
    {
        logger.LogInformation("Control link to {PeerId}: {State}", report.PeerId, report.State);
        return Task.CompletedTask;
    }
}
