using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;

namespace AdaptiveConf.Application.Contracts;

public sealed record JoinResult
{
    public required bool Success { get; init; }
    public required JoinFailure? Failure { get; init; }
    public required RoomState? Room { get; init; }

    public static JoinResult Ok(RoomState room) => new() { Success = true, Failure = null, Room = room };

    public static JoinResult Fail(JoinFailure failure, RoomState? room = null) =>
        new() { Success = false, Failure = failure, Room = room };
}
