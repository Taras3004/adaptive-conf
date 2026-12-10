namespace AdaptiveConf.Application.Contracts;

// Серверні методи хабу FrontendHubConnection (викликає свій Angular-фронтенд)
public static class FrontendHubMethods
{
    public const string GetNode = nameof(GetNode);
    public const string CreateRoom = nameof(CreateRoom);
    public const string JoinRoom = nameof(JoinRoom);
    public const string LeaveRoom = nameof(LeaveRoom);
    public const string ReportMetrics = nameof(ReportMetrics);
    public const string SendSignal = nameof(SendSignal);
    public const string ReceiveFromNetwork = nameof(ReceiveFromNetwork); // PeerMessage, отриманий ControlChannel з мережі
    public const string LinkStateChanged = nameof(LinkStateChanged);
    public const string GetIceServers = nameof(GetIceServers);
    public const string GetSessions = nameof(GetSessions); // журнал сесій (SQLite)
    public const string GetSessionEvents = nameof(GetSessionEvents);
    public const string ReportFailover = nameof(ReportFailover); // вимірювання часу відновлення (експеримент)
}
