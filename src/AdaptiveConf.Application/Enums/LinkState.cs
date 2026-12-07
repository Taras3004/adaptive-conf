namespace AdaptiveConf.Application.Enums;

// Стан control-зв'язку з іншим вузлом (DataChannel), як його бачить ControlChannel
public enum LinkState
{
    Open,
    Closed,
    Failed,
}
