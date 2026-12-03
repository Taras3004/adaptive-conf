namespace AdaptiveConf.Application.Election
{
    public sealed record RelayElectionResult
    {
        public required ElectionOutcome Outcome { get; init; }
        public required Guid? RelayId { get; init; }
        public required IReadOnlyList<Guid> CandidatesIdsSorted { get; init; }
        public string? Reason { get; init; }
    }
}
