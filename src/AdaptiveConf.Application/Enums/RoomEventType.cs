namespace AdaptiveConf.Application.Enums;

// Подія, що спричинила перехід RoomState; використовується в RoomTransition і аудиті
public enum RoomEventType
{
    Created,
    Joined,
    Left,
    Lost,
    Returned,
    Expired,
    RelayChanged,
    NoRelay,
    SuccessorsUpdated,
    StateReceived, // стан отримано від іншого вузла
    Closed,
}
