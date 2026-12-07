using AdaptiveConf.Application.Contracts;

namespace AdaptiveConf.API.Connections;

// Шов між адаптерами RoomHubConnection → FrontendHubConnection («надіслати в мережу» через свій Angular).
// Окремий інтерфейс лише для тестів адаптера без SignalR.
public interface IPeerMessageSender
{
    Task SendToNetworkAsync(PeerMessage message, CancellationToken cancellationToken = default);
}
