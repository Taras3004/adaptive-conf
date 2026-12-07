namespace AdaptiveConf.Application.Enums;

public enum PeerMessageType
{
    Heartbeat,      // Backend → усім; не пересилається ніколи
    Metrics,        // Backend → усім, щосекунди
    RoomState,      // relay → усім
    JoinRequest,    // новачок → вузол, що прийняв рядок → relay
    JoinResult,     // relay → новачок
    ParticipantLeft, // вузол, що виходить → усім
    MediaSignal,    // SignalEnvelope медіа-з'єднань
    ControlSignal,  // offer/answer control-зв'язків; Backend їх не бачить
}
