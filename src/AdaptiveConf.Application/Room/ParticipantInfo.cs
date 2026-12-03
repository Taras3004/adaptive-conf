using AdaptiveConf.Application.Eligibility;

namespace AdaptiveConf.Application.Room
{
    public sealed record ParticipantInfo
    {
        public required Guid Id { get; init; }
        public required string DisplayName { get; init; }
        public required HostEligibility Eligibility { get; init; }
    }
}
