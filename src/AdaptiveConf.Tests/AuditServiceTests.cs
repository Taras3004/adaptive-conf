using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Services;
using AdaptiveConf.Infrastructure.Audit;
using static AdaptiveConf.Tests.Rooms;

namespace AdaptiveConf.Tests;

public sealed class AuditServiceTests
{
    private readonly FakeTime time = new();
    private readonly FakeAuditRepository repository = new();
    private readonly AuditService audit;

    public AuditServiceTests()
    {
        audit = new AuditService(repository, time);
    }

    private static RoomTransition T(RoomState state, RoomEventType e) =>
        new() { Previous = null, Current = state, Event = e };

    private static MetricsReport Traffic(double outKbps, double inKbps) => new()
    {
        ParticipantId = G(1),
        MeasuredAt = DateTimeOffset.UnixEpoch,
        Links =
        [
            new LinkStats
            {
                PeerId = G(2), LocalCandidateType = CandidateType.Host, RemoteCandidateType = CandidateType.Host,
                RttMs = 1, InboundJitterMs = 1, RemoteJitterMs = 1, FractionLost = 0,
                OutboundKbps = outKbps, InboundKbps = inKbps, AvailableOutgoingKbps = 5000,
                EncodeMsPerFrame = 1, Limitation = QualityLimitationReason.None,
            },
        ],
    };

    [Fact]
    public async Task Session_StartsOnFirstState_TracksMaxParticipants_EndsOnClose()
    {
        await audit.RecordAsync(T(State(G(1), [P(G(1))], []), RoomEventType.Created));
        time.Advance(TimeSpan.FromSeconds(30));
        await audit.RecordAsync(T(State(G(1), [P(G(1)), P(G(2)), P(G(3))], []), RoomEventType.Joined));
        await audit.RecordAsync(T(State(G(1), [P(G(1)), P(G(2))], []), RoomEventType.Left));
        time.Advance(TimeSpan.FromSeconds(30));
        await audit.RecordAsync(T(State(G(1), [P(G(1))], [], status: RoomStatus.Closed), RoomEventType.Closed));

        var session = Assert.Single(repository.Sessions.Values);
        Assert.Equal("ROOM42", session.RoomCode);
        Assert.Equal(3, session.MaxParticipants);
        Assert.Equal(TimeSpan.FromSeconds(60), session.EndedAt - session.StartedAt);
        Assert.Null(audit.Current);
        Assert.Equal(4, repository.Entries.Count);
    }

    [Fact]
    public async Task Traffic_IntegratesBitrateOverTime_AndIsSavedOnFlush()
    {
        await audit.RecordAsync(T(State(G(1), [P(G(1))], []), RoomEventType.Created));

        await audit.AddTrafficAsync(Traffic(outKbps: 1000, inKbps: 2000)); // перший звіт — 1 с
        time.Advance(TimeSpan.FromSeconds(2));
        await audit.AddTrafficAsync(Traffic(outKbps: 1000, inKbps: 2000)); // ще 2 с
        await audit.FlushAsync();

        var session = Assert.Single(repository.Sessions.Values);
        Assert.Equal(375_000, session.BytesSent); // 1000 кбіт/с × 3 с / 8
        Assert.Equal(750_000, session.BytesReceived);
    }

    [Fact]
    public async Task Traffic_OutsideRoom_IsIgnored()
    {
        await audit.AddTrafficAsync(Traffic(outKbps: 1000, inKbps: 1000));
        await audit.FlushAsync();

        Assert.Empty(repository.Sessions);
    }

    [Fact]
    public async Task SqliteRepository_RoundTrip_EntriesFilteredBySessionWindow()
    {
        var path = Path.Combine(Path.GetTempPath(), $"adaptiveconf-test-{Guid.NewGuid():N}.db");
        try
        {
            var repo = new AuditRepository(new AuditRepositoryOptions { DatabasePath = path });
            var t0 = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

            AuditEntry Entry(DateTimeOffset at, RoomEventType e) =>
                new() { At = at, RoomCode = "ROOM42", Epoch = 1, Event = e, ParticipantId = G(2), Details = "x" };

            await repo.AddAsync(Entry(t0.AddMinutes(-5), RoomEventType.Closed)); // попередня сесія
            long id = await repo.StartSessionAsync(new SessionRecord
            {
                RoomCode = "ROOM42", Mode = TopologyMode.Relay, StartedAt = t0, LastSeenAt = t0, MaxParticipants = 1,
            });
            await repo.AddAsync(Entry(t0, RoomEventType.Created));
            await repo.AddAsync(Entry(t0.AddSeconds(10), RoomEventType.Joined));
            await repo.UpdateSessionAsync(new SessionRecord
            {
                Id = id, RoomCode = "ROOM42", Mode = TopologyMode.Relay, StartedAt = t0, LastSeenAt = t0.AddSeconds(20),
                EndedAt = t0.AddSeconds(20), MaxParticipants = 2, BytesSent = 123, BytesReceived = 456,
            });

            var session = Assert.Single(await repo.GetSessionsAsync(10));
            Assert.Equal((2, 123L, 456L, t0.AddSeconds(20)), (session.MaxParticipants, session.BytesSent, session.BytesReceived, session.EndedAt!.Value));

            var entries = await repo.GetSessionEntriesAsync(id);
            Assert.Equal([RoomEventType.Created, RoomEventType.Joined], entries.Select(e => e.Event));
            Assert.Equal(G(2), entries[0].ParticipantId);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
