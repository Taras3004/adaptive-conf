namespace AdaptiveConf.Application.Contracts;

// Серверні методи хабу RoomHubConnection (викликають інші вузли)
public static class RoomHubMethods
{
    public const string JoinRoom = nameof(JoinRoom);
    public const string LeaveRoom = nameof(LeaveRoom);
    public const string SendSignal = nameof(SendSignal);
    public const string SendHeartbeat = nameof(SendHeartbeat);
    public const string ReportMetrics = nameof(ReportMetrics);
}
