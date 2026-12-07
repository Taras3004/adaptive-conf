namespace AdaptiveConf.Application.Enums;

public enum ParticipantStatus
{
    Active,
    Lost, // мовчить > HeartbeatOptions.Timeout; видаляється після RoomOptions.ReturnWindow
}
