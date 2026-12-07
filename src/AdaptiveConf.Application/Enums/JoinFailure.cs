namespace AdaptiveConf.Application.Enums;

public enum JoinFailure
{
    RoomNotFound,
    InvalidToken,
    RejectedByHost,
    RoomFull,
    NotRelay, // вузол не є relay кімнати; JoinResult.Room вказує на актуальний relay
}
