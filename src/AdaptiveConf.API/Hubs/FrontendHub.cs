using System.Security.Cryptography;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Services;
using Microsoft.AspNetCore.SignalR;

namespace AdaptiveConf.API.Hubs;

// Серверна частина компонента FrontendHubConnection: локальний хаб для свого Angular
public sealed class FrontendHub : Hub<IFrontendHubClient>
{
    private const string RoomCodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private readonly RoomStateStore store;
    private readonly IRoomHubConnection roomHub;
    private readonly MetricsService metrics;
    private readonly NodeIdentity self;

    public FrontendHub(RoomStateStore store, IRoomHubConnection roomHub, MetricsService metrics, NodeIdentity self)
    {
        this.store = store;
        this.roomHub = roomHub;
        this.metrics = metrics;
        this.self = self;
    }

    public override async Task OnConnectedAsync()
    {
        await base.OnConnectedAsync();
        await store.ResyncFrontendAsync(Context.ConnectionAborted);
    }

    public async Task<RoomState> CreateRoom(CreateRoomRequest request)
    {
        var code = RandomNumberGenerator.GetString(RoomCodeAlphabet, 6);
        var transition = await store.CreateAsync(code, request, Context.ConnectionAborted);
        return transition.Current;
    }

    // Вхід за запрошенням (EntryPoint + RoomCode). Якщо вузол із запрошення вже не relay,
    // він повертає актуальний стан, і ми один раз пробуємо справжнього relay.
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
            Token = request.Token,
            Participant = new Participant
            {
                Id = self.ParticipantId,
                DisplayName = request.DisplayName,
                Eligibility = eligibility.Eligibility,
                Endpoint = self.Endpoint,
            },
        };

        await roomHub.ConnectAsync(request.EntryPoint, ct);
        var result = await roomHub.JoinAsync(join, ct);

        if (result is { Failure: JoinFailure.NotRelay, Room: { RelayId: Guid relayId } room } &&
            room.Participants.FirstOrDefault(p => p.Id == relayId) is { } relay)
        {
            await roomHub.ConnectAsync(relay.Endpoint, ct);
            result = await roomHub.JoinAsync(join, ct);
        }

        if (result is { Success: true, Room: { } joined })
        {
            await store.ApplyRemoteStateAsync(joined, ct);
        }

        return result;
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
}
