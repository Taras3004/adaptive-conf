using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;

namespace AdaptiveConf.Application.Services;

// Локальний журнал вузла: перетворює переходи Store на AuditEntry, веде поточну сесію
// (тривалість, максимум учасників, обсяг трафіку) і віддає історію для UI.
// Трафік інтегрується з бітрейтів, які щосекунди надсилає StatsCollector.
public sealed class AuditService
{
    private static readonly TimeSpan MaxTrafficGap = TimeSpan.FromSeconds(5);

    private readonly IAuditRepository repository;
    private readonly TimeProvider time;
    private readonly SemaphoreSlim gate = new(1, 1);

    private SessionRecord? session;
    private DateTimeOffset? lastTrafficAt;
    private double bytesSent;
    private double bytesReceived;
    private bool dirty;

    public AuditService(IAuditRepository repository, TimeProvider time)
    {
        this.repository = repository;
        this.time = time;
    }

    public SessionRecord? Current => Volatile.Read(ref session);

    public async Task RecordAsync(RoomTransition transition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transition);

        var s = transition.Current;
        var now = time.GetUtcNow();

        await gate.WaitAsync(cancellationToken);
        try
        {
            await repository.AddAsync(new AuditEntry
            {
                At = now,
                RoomCode = s.RoomCode,
                Epoch = s.Epoch,
                Event = transition.Event,
                ParticipantId = transition.ParticipantId,
                Details = $"status={s.Status}; relay={s.RelayId?.ToString() ?? "none"}; participants={s.Participants.Count}",
            }, cancellationToken);

            if (session is not null && session.RoomCode != s.RoomCode)
            {
                await EndSessionAsync(now, cancellationToken);
            }

            if (s.Status == RoomStatus.Closed)
            {
                await EndSessionAsync(now, cancellationToken);
                return;
            }

            if (session is null)
            {
                var started = new SessionRecord
                {
                    RoomCode = s.RoomCode,
                    Mode = s.Mode,
                    StartedAt = now,
                    LastSeenAt = now,
                    MaxParticipants = s.Participants.Count,
                };
                session = started with { Id = await repository.StartSessionAsync(started, cancellationToken) };
                bytesSent = bytesReceived = 0;
                lastTrafficAt = null;
                return;
            }

            session = Snapshot(now) with { MaxParticipants = Math.Max(session.MaxParticipants, s.Participants.Count) };
            await repository.UpdateSessionAsync(session, cancellationToken);
            dirty = false;
        }
        finally
        {
            gate.Release();
        }
    }

    // Бітрейти всіх медіаз'єднань за останній інтервал StatsCollector
    public async Task AddTrafficAsync(MetricsReport report, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);

        var now = time.GetUtcNow();

        await gate.WaitAsync(cancellationToken);
        try
        {
            if (session is null)
            {
                return;
            }

            // Перший звіт сесії або пауза (вікно у фоні) — не більше MaxTrafficGap
            var seconds = lastTrafficAt is { } last
                ? Math.Clamp((now - last).TotalSeconds, 0, MaxTrafficGap.TotalSeconds)
                : 1;
            lastTrafficAt = now;

            bytesSent += report.Links.Sum(l => l.OutboundKbps ?? 0) * 1000 / 8 * seconds;
            bytesReceived += report.Links.Sum(l => l.InboundKbps ?? 0) * 1000 / 8 * seconds;
            dirty = true;
        }
        finally
        {
            gate.Release();
        }
    }

    // Періодичне збереження поточної сесії (NodeLoop): трафік і час останньої активності
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (session is null || !dirty)
            {
                return;
            }

            session = Snapshot(time.GetUtcNow());
            await repository.UpdateSessionAsync(session, cancellationToken);
            dirty = false;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<SessionRecord>> GetSessionsAsync(int limit, CancellationToken cancellationToken = default)
    {
        var stored = await repository.GetSessionsAsync(limit, cancellationToken);

        // Поточна сесія — з незбереженим трафіком
        var current = Current;
        return current is null ? stored : stored.Select(s => s.Id == current.Id ? Snapshot(time.GetUtcNow(), current) : s).ToList();
    }

    public Task<IReadOnlyList<AuditEntry>> GetSessionEntriesAsync(long sessionId, CancellationToken cancellationToken = default) =>
        repository.GetSessionEntriesAsync(sessionId, cancellationToken);

    private async Task EndSessionAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (session is null)
        {
            return;
        }

        await repository.UpdateSessionAsync(Snapshot(now) with { EndedAt = now }, cancellationToken);
        session = null;
        dirty = false;
    }

    private SessionRecord Snapshot(DateTimeOffset now, SessionRecord? of = null) => (of ?? session!) with
    {
        LastSeenAt = now,
        BytesSent = (long)bytesSent,
        BytesReceived = (long)bytesReceived,
    };
}
