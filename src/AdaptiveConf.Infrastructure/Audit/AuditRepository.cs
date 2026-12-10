using System.Globalization;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using Microsoft.Data.Sqlite;

namespace AdaptiveConf.Infrastructure.Audit;

// Локальний журнал вузла в SQLite: події кімнати (audit) і сесії (sessions).
// Час зберігається рядком ISO 8601 в UTC, тож порівняння рядків = порівняння часу.
public sealed class AuditRepository : IAuditRepository
{
    private readonly string connectionString;

    public AuditRepository(AuditRepositoryOptions options)
    {
        connectionString = new SqliteConnectionStringBuilder { DataSource = options.DatabasePath }.ToString();

        using var connection = new SqliteConnection(connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS audit (
                id             INTEGER PRIMARY KEY AUTOINCREMENT,
                at             TEXT    NOT NULL,
                room_code      TEXT    NOT NULL,
                epoch          INTEGER NOT NULL,
                event          TEXT    NOT NULL,
                participant_id TEXT,
                details        TEXT
            );
            CREATE TABLE IF NOT EXISTS sessions (
                id               INTEGER PRIMARY KEY AUTOINCREMENT,
                room_code        TEXT    NOT NULL,
                mode             TEXT    NOT NULL,
                started_at       TEXT    NOT NULL,
                last_seen_at     TEXT    NOT NULL,
                ended_at         TEXT,
                max_participants INTEGER NOT NULL,
                bytes_sent       INTEGER NOT NULL DEFAULT 0,
                bytes_received   INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS ix_audit_room_at ON audit (room_code, at);
            """;
        command.ExecuteNonQuery();
    }

    public async Task AddAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO audit (at, room_code, epoch, event, participant_id, details)
            VALUES ($at, $room, $epoch, $event, $participant, $details);
            """;
        command.Parameters.AddWithValue("$at", Format(entry.At));
        command.Parameters.AddWithValue("$room", entry.RoomCode);
        command.Parameters.AddWithValue("$epoch", entry.Epoch);
        command.Parameters.AddWithValue("$event", entry.Event.ToString());
        command.Parameters.AddWithValue("$participant", (object?)entry.ParticipantId?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$details", (object?)entry.Details ?? DBNull.Value);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<long> StartSessionAsync(SessionRecord session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO sessions (room_code, mode, started_at, last_seen_at, ended_at, max_participants, bytes_sent, bytes_received)
            VALUES ($room, $mode, $started, $lastSeen, $ended, $max, $sent, $received);
            SELECT last_insert_rowid();
            """;
        AddSessionParameters(command, session);

        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    public async Task UpdateSessionAsync(SessionRecord session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE sessions
            SET mode = $mode, last_seen_at = $lastSeen, ended_at = $ended, max_participants = $max,
                bytes_sent = $sent, bytes_received = $received
            WHERE id = $id;
            """;
        AddSessionParameters(command, session);
        command.Parameters.AddWithValue("$id", session.Id);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SessionRecord>> GetSessionsAsync(int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, room_code, mode, started_at, last_seen_at, ended_at, max_participants, bytes_sent, bytes_received
            FROM sessions ORDER BY id DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var result = new List<SessionRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new SessionRecord
            {
                Id = reader.GetInt64(0),
                RoomCode = reader.GetString(1),
                Mode = Enum.Parse<TopologyMode>(reader.GetString(2)),
                StartedAt = Parse(reader.GetString(3)),
                LastSeenAt = Parse(reader.GetString(4)),
                EndedAt = reader.IsDBNull(5) ? null : Parse(reader.GetString(5)),
                MaxParticipants = reader.GetInt32(6),
                BytesSent = reader.GetInt64(7),
                BytesReceived = reader.GetInt64(8),
            });
        }

        return result;
    }

    public async Task<IReadOnlyList<AuditEntry>> GetSessionEntriesAsync(long sessionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // Незакрита сесія: до кінця журналу (last_seen_at оновлюється лише періодично)
        command.CommandText = """
            SELECT a.at, a.room_code, a.epoch, a.event, a.participant_id, a.details
            FROM audit a JOIN sessions s ON s.id = $id
            WHERE a.room_code = s.room_code AND a.at >= s.started_at AND a.at <= COALESCE(s.ended_at, '9999')
            ORDER BY a.id;
            """;
        command.Parameters.AddWithValue("$id", sessionId);

        var result = new List<AuditEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new AuditEntry
            {
                At = Parse(reader.GetString(0)),
                RoomCode = reader.GetString(1),
                Epoch = reader.GetInt64(2),
                Event = Enum.Parse<RoomEventType>(reader.GetString(3)),
                ParticipantId = reader.IsDBNull(4) ? null : Guid.Parse(reader.GetString(4)),
                Details = reader.IsDBNull(5) ? null : reader.GetString(5),
            });
        }

        return result;
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static void AddSessionParameters(SqliteCommand command, SessionRecord session)
    {
        command.Parameters.AddWithValue("$room", session.RoomCode);
        command.Parameters.AddWithValue("$mode", session.Mode.ToString());
        command.Parameters.AddWithValue("$started", Format(session.StartedAt));
        command.Parameters.AddWithValue("$lastSeen", Format(session.LastSeenAt));
        command.Parameters.AddWithValue("$ended", session.EndedAt is { } ended ? Format(ended) : DBNull.Value);
        command.Parameters.AddWithValue("$max", session.MaxParticipants);
        command.Parameters.AddWithValue("$sent", session.BytesSent);
        command.Parameters.AddWithValue("$received", session.BytesReceived);
    }

    private static string Format(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset Parse(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
