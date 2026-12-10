using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;

namespace AdaptiveConf.Application.Services;

public class RelayElector : IRelayElector
{
    private readonly ElectionOptions options = new ElectionOptions(); // TODO options pattern

    private sealed record Ranked(Guid Id, double Score); // TODO remove

    public RelayElectionResult Elect(ElectionInput input)
    {
        var candidates = input.Candidates.Where(c => c is not null).ToList();
        double requiredUploadKbps = RequiredUploadKbps(candidates.Count);

        var ranked = candidates
            .Where(PassesFilters)
            .Select(c => new Ranked(c.ParticipantId, Score(c, requiredUploadKbps)))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Id)
            .ToList();

        if (ranked.Count == 0)
        {
            return Result(ElectionOutcome.NoEligibleNode, null, ranked);
        }

        var best = ranked[0];

        Guid? currentId = input.CurrentRelayId;
        int currentIndex = currentId is null ? -1 : ranked.FindIndex(x => x.Id == currentId.Value);

        if (currentIndex < 0)
        {
            return Result(ElectionOutcome.Elected, best.Id, ranked);
        }

        var current = ranked[currentIndex];

        if (best.Id == current.Id)
        {
            return Result(ElectionOutcome.KeptCurrent, current.Id, ranked);
        }

        bool cooldownActive = input.LastSwitchAt is not null && input.Now - input.LastSwitchAt.Value < options.Cooldown;
        bool clearlyBetter = best.Score > current.Score * (1 + options.SwitchThreshold);

        return cooldownActive || !clearlyBetter
            ? Result(ElectionOutcome.KeptCurrent, current.Id, ranked)
            : Result(ElectionOutcome.Elected, best.Id, ranked);
    }

    // Жорсткий фільтр каналу — лише «здатен відправити хоча б один потік»: availableOutgoingBitrate — це оцінка
    // одного з'єднання, а не всього каналу вузла, тож повну потребу relay (N−1)²·b нею не перевірити.
    // Повна потреба враховується в оцінці (складова U).
    private bool PassesFilters(NodeMetrics nodeMetrics) =>
        nodeMetrics.Nat != NatClass.Symmetric &&
        nodeMetrics.CpuPercent <= options.MaxCpuPercent &&
        nodeMetrics.BrowserLimitation != QualityLimitationReason.Cpu &&
        nodeMetrics.AvailableUploadKbps >= options.PerStreamKbps;

    private double Score(NodeMetrics nodeMetrics, double requiredUploadKbps)
    {
        double uplink = requiredUploadKbps <= 0
            ? 1
            : Math.Clamp(nodeMetrics.AvailableUploadKbps / requiredUploadKbps / 2, 0, 1);

        double quality = (
            Goodness(nodeMetrics.UplinkRttMs, options.MaxRttMs) +
            Goodness(nodeMetrics.UplinkJitterMs, options.MaxJitterMs) +
            Goodness(nodeMetrics.UplinkLossFraction, options.MaxLossFraction)) / 3;

        double cpu = 1 - Math.Clamp(nodeMetrics.CpuPercent / 100, 0, 1);
        double reachable = nodeMetrics.Eligibility == HostEligibility.Eligible ? 1 : 0;

        return options.UplinkWeight * uplink +
            options.QualityWeight * quality +
            options.CpuWeight * cpu +
            options.EligibilityWeight * reachable;
    }

    // Вихідний трафік relay: кожному з N−1 учасників — потоки решти N−1 вузлів (N−2 переслані + власний)
    private double RequiredUploadKbps(int participantCount)
    {
        int otherParticipants = Math.Max(participantCount - 1, 0);
        return otherParticipants * otherParticipants * options.PerStreamKbps;
    }

    private static double Goodness(double value, double worst) =>
        worst > 0 ? 1 - Math.Clamp(value / worst, 0, 1) : 0;

    private static RelayElectionResult Result(ElectionOutcome outcome, Guid? relayId, List<Ranked> ranked) =>
    new()
    {
        Outcome = outcome,
        RelayId = relayId,
        CandidatesIdsSorted = ranked.Where(x => x.Id != relayId).Select(x => x.Id).ToList(),
    };
}
