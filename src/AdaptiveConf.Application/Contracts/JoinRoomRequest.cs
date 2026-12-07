namespace AdaptiveConf.Application.Contracts;

// Від свого фронтенду (FrontendHubConnection.JoinRoom); EntryPoint і RoomCode беруться із запрошення
public sealed record JoinRoomRequest
{
    public required Uri EntryPoint { get; init; }
    public required string RoomCode { get; init; }
    public required string? Token { get; init; }
    public required string DisplayName { get; init; }
}
