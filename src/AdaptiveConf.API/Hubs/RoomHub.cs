using AdaptiveConf.API.Connections;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Services;
using Microsoft.AspNetCore.SignalR;

namespace AdaptiveConf.API.Hubs;

// Серверна частина компонента RoomHubConnection: сюди підключаються інші вузли, коли цей вузол — relay
public sealed class RoomHub : Hub<IRoomHubClient>
{
    private readonly RoomStateStore store;
    private readonly RoomHubConnection connection;

    public RoomHub(RoomStateStore store, RoomHubConnection connection)
    {
        this.store = store;
        this.connection = connection;
    }

    public async Task<JoinResult> JoinRoom(JoinRequest request)
    {
        var result = await store.JoinAsync(request, Context.ConnectionAborted);

        if (result.Success)
        {
            connection.Register(request.Participant.Id, Context.ConnectionId);
        }

        return result;
    }

    public async Task LeaveRoom()
    {
        if (connection.FindParticipant(Context.ConnectionId) is { } participantId)
        {
            connection.Unregister(Context.ConnectionId);
            await store.LeaveAsync(participantId, Context.ConnectionAborted);
        }
    }

    public Task SendSignal(SignalEnvelope signal)
    {
        // Відправник визначається за з'єднанням, а не за конвертом
        if (connection.FindParticipant(Context.ConnectionId) is not { } senderId ||
            store.CheckEpoch(signal.Epoch) == EpochStatus.Stale)
        {
            return Task.CompletedTask;
        }

        return connection.RouteAsync(signal with { FromParticipantId = senderId });
    }

    public Task SendHeartbeat(Heartbeat heartbeat) => connection.OnHeartbeatAsync(heartbeat);

    public Task ReportMetrics(NodeMetrics metrics) => connection.OnMetricsAsync(metrics);

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        // Втрату фіксує HeartbeatService, а не розрив з'єднання
        connection.Unregister(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
