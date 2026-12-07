namespace AdaptiveConf.Application.Contracts;

// Серверні методи хабу FrontendHubConnection (викликає свій Angular-фронтенд)
public static class FrontendHubMethods
{
    public const string CreateRoom = nameof(CreateRoom);
    public const string JoinRoom = nameof(JoinRoom);
    public const string ReportMetrics = nameof(ReportMetrics);
    public const string SendSignal = nameof(SendSignal);
}
