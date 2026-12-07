using AdaptiveConf.API.Hubs;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Contracts.Commands;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Interfaces;
using Microsoft.AspNetCore.SignalR;

namespace AdaptiveConf.API.Connections;

// Реалізація порту IFrontendHubConnection: усе, що Application надсилає своєму Angular.
// Також передає своєму ControlChannel PeerMessage від RoomHubConnection («надіслати в мережу»).
public sealed class FrontendHubConnection : IFrontendHubConnection, IPeerMessageSender
{
    private readonly IHubContext<FrontendHub, IFrontendHubClient> hub;

    public FrontendHubConnection(IHubContext<FrontendHub, IFrontendHubClient> hub)
    {
        this.hub = hub;
    }

    public Task ConnectToPeerAsync(ConnectToPeerCommand command, CancellationToken cancellationToken = default) =>
        hub.Clients.All.ConnectToPeer(command);

    public Task DisconnectFromPeerAsync(DisconnectFromPeerCommand command, CancellationToken cancellationToken = default) =>
        hub.Clients.All.DisconnectFromPeer(command);

    public Task SetRoleAsync(SetRoleCommand command, CancellationToken cancellationToken = default) =>
        hub.Clients.All.SetRole(command);

    public Task DeliverSignalAsync(SignalEnvelope signal, CancellationToken cancellationToken = default) =>
        hub.Clients.All.SignalReceived(signal);

    public Task PublishRoomStateAsync(RoomState state, CancellationToken cancellationToken = default) =>
        hub.Clients.All.RoomStateChanged(state);

    public Task SendToNetworkAsync(PeerMessage message, CancellationToken cancellationToken = default) =>
        hub.Clients.All.SendToNetwork(message);
}
