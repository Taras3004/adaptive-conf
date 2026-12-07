namespace AdaptiveConf.Application.Enums;

public enum JoinFailure
{
    RoomNotFound,
    RejectedByHost,
    RoomFull,
    NoRelay,    // кімната в NoRelay: нових допусків немає (ADR-0002)
    NoResponse, // JoinResult не прийшов за тайм-аут
}
