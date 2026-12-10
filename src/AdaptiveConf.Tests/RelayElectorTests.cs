using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Services;
using static AdaptiveConf.Tests.Rooms;

namespace AdaptiveConf.Tests;

public sealed class RelayElectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private readonly RelayElector elector = new();

    private static NodeMetrics M(Guid id, double rttMs = 50, double cpu = 20, double uploadKbps = 20_000,
        NatClass nat = NatClass.Cone, HostEligibility eligibility = HostEligibility.Eligible) =>
        new()
        {
            ParticipantId = id,
            MeasuredAt = Now,
            CpuPercent = cpu,
            BrowserLimitation = QualityLimitationReason.None,
            AvailableUploadKbps = uploadKbps,
            CurrentUploadKbps = 0,
            UplinkRttMs = rttMs,
            UplinkJitterMs = 5,
            UplinkLossFraction = 0,
            Nat = nat,
            Eligibility = eligibility,
        };

    private RelayElectionResult Elect(Guid? current, DateTimeOffset? lastSwitch, params NodeMetrics[] candidates) =>
        elector.Elect(new ElectionInput { Candidates = candidates, CurrentRelayId = current, LastSwitchAt = lastSwitch, Now = Now });

    [Fact]
    public void CurrentRelayAbsent_BestIsElected()
    {
        var result = Elect(G(9), null, M(G(1), rttMs: 200), M(G(2), rttMs: 20));

        Assert.Equal(ElectionOutcome.Elected, result.Outcome);
        Assert.Equal(G(2), result.RelayId);
    }

    [Fact]
    public void SlightlyBetterCandidate_KeepsCurrent()
    {
        var result = Elect(G(1), null, M(G(1), rttMs: 60), M(G(2), rttMs: 50));

        Assert.Equal(ElectionOutcome.KeptCurrent, result.Outcome);
        Assert.Equal(G(1), result.RelayId);
    }

    [Fact]
    public void ClearlyBetterCandidate_Switches()
    {
        var result = Elect(G(1), null, M(G(1), rttMs: 290, cpu: 80, eligibility: HostEligibility.Unknown), M(G(2), rttMs: 10));

        Assert.Equal(ElectionOutcome.Elected, result.Outcome);
        Assert.Equal(G(2), result.RelayId);
    }

    [Fact]
    public void ClearlyBetterCandidate_DuringCooldown_KeepsCurrent()
    {
        var result = Elect(G(1), Now.AddSeconds(-3),
            M(G(1), rttMs: 290, cpu: 80, eligibility: HostEligibility.Unknown), M(G(2), rttMs: 10));

        Assert.Equal(ElectionOutcome.KeptCurrent, result.Outcome);
        Assert.Equal(G(1), result.RelayId);
    }

    [Fact]
    public void SymmetricNatWithHugeUplink_IsFilteredOut()
    {
        var result = Elect(null, null, M(G(1), uploadKbps: 1_000_000, nat: NatClass.Symmetric), M(G(2), rttMs: 250));

        Assert.Equal(G(2), result.RelayId);
        Assert.DoesNotContain(G(1), result.CandidatesIdsSorted);
    }

    [Fact]
    public void TwoIdenticalCandidates_SmallerGuidWins_RegardlessOfOrder()
    {
        var first = Elect(null, null, M(G(7)), M(G(3)));
        var second = Elect(null, null, M(G(3)), M(G(7)));

        Assert.Equal(G(3), first.RelayId);
        Assert.Equal(G(3), second.RelayId);
    }

    [Fact]
    public void UplinkBelowOneStream_IsFilteredOut()
    {
        var result = Elect(null, null, M(G(1), uploadKbps: 1_000), M(G(2), rttMs: 250));

        Assert.Equal(G(2), result.RelayId);
        Assert.DoesNotContain(G(1), result.CandidatesIdsSorted);
    }

    [Fact]
    public void UplinkBelowFullRelayNeed_PassesFilter_LargerUplinkRanksHigher()
    {
        // N = 4: потреба relay (N−1)²·b = 13 500 кбіт/с; обидва нижче неї, але понад один потік
        var result = Elect(null, null, M(G(1), uploadKbps: 3_000), M(G(2), uploadKbps: 9_000), M(G(3), uploadKbps: 2_000), M(G(4), uploadKbps: 1_600));

        Assert.Equal(ElectionOutcome.Elected, result.Outcome);
        Assert.Equal(G(2), result.RelayId);
        Assert.Equal([G(1), G(3), G(4)], result.CandidatesIdsSorted);
    }
}
