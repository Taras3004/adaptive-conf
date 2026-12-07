using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Contracts.Commands;
using AdaptiveConf.Application.Entities;

namespace AdaptiveConf.Application.Interfaces;

// Типізований клієнт хабу FrontendHubConnection: методи, які бекенд викликає на своєму Angular (BackendHubClient).
// Не плутати з IFrontendHubConnection — портом, через який до фронтенду звертаються сервіси Application.
public interface IFrontendHubClient
{
    Task SignalReceived(SignalEnvelope signal);

    Task ConnectToPeer(ConnectToPeerCommand command);

    Task DisconnectFromPeer(DisconnectFromPeerCommand command);

    Task SetRole(SetRoleCommand command);

    Task RoomStateChanged(RoomState state);

    // PeerMessage, який ControlChannel має надіслати в мережу
    Task SendToNetwork(PeerMessage message);
}
