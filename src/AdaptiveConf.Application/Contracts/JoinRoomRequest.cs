namespace AdaptiveConf.Application.Contracts;

// Від свого фронтенду (FrontendHub.JoinRoom) — після того, як перший control-зв'язок відкрився.
// RoomCode і ViaParticipantId (вузол, що створив offer-запрошення) — з offer: JoinRequest іде йому (PeerMessage.To).
public sealed record JoinRoomRequest
{
    public required string RoomCode { get; init; }
    public required string DisplayName { get; init; }
    public required Guid ViaParticipantId { get; init; }
}
