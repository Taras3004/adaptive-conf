using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;

namespace AdaptiveConf.Application.Interfaces;

// Типізований клієнт хабу RoomHubConnection: методи, які вузол викликає на інших вузлах кімнати.
// Не плутати з IRoomHubConnection — портом, через який з іншими вузлами працюють сервіси Application.
public interface IRoomHubClient
{
    Task SignalReceived(SignalEnvelope signal);

    Task RoomStateChanged(RoomState state);

    Task HeartbeatReceived(Heartbeat heartbeat);

    Task MetricsReceived(NodeMetrics metrics);
}
