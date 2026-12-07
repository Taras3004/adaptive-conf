using AdaptiveConf.Application.Enums;

namespace AdaptiveConf.Application.Contracts;

// Єдиний конверт між вузлами (площина керування). Переноситься DataChannel-ами Frontend (ControlChannel),
// який не розбирає Payload. Маршрутизація To/Ttl і дедуплікація за Id — у ControlChannel (docs/architecture.md).
public sealed record PeerMessage
{
    public const int InitialTtl = 2;

    public required Guid Id { get; init; }
    public required Guid From { get; init; }   // ParticipantId відправника (для пересланих — початкового)
    public Guid? To { get; init; }             // null = усім прямим зв'язкам, без пересилання далі
    public required PeerMessageType Type { get; init; }
    public long? Epoch { get; init; }
    public required int Ttl { get; init; }
    public required string Payload { get; init; } // JSON
}
