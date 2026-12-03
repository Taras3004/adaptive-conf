namespace AdaptiveConf.Application.Room;

// Чому вхідне повідомлення (сигнал, heartbeat) прийняте або відкинуте
public enum MessageVerdict
{
    Accepted,
    RoomClosed,
    StaleEpoch,
    FutureEpoch,
    UnknownSender,
    UnknownRecipient,
    SelfAddressed,
}
