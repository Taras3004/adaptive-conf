using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Contracts.Commands;
using AdaptiveConf.Application.Entities;

namespace AdaptiveConf.Application.Interfaces;

// Порт компонента FrontendHubConnection: команди і дані для свого фронтенду (власника RTCPeerConnection).
// Реалізація (хаб FrontendHubConnection у API) — поза Application.
public interface IFrontendHubConnection
{
    Task ConnectToPeerAsync(ConnectToPeerCommand command, CancellationToken cancellationToken = default);

    Task DisconnectFromPeerAsync(DisconnectFromPeerCommand command, CancellationToken cancellationToken = default);

    Task SetRoleAsync(SetRoleCommand command, CancellationToken cancellationToken = default);

    // Віддалений offer/answer/ICE від іншого вузла
    Task DeliverSignalAsync(SignalEnvelope signal, CancellationToken cancellationToken = default);

    Task PublishRoomStateAsync(RoomState state, CancellationToken cancellationToken = default);
}
