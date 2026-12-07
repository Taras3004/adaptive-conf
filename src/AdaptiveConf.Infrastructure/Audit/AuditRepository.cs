using System.Globalization;
using AdaptiveConf.Application.Entities;
using AdaptiveConf.Application.Interfaces;
using Microsoft.Data.Sqlite;

namespace AdaptiveConf.Infrastructure.Audit;

// Мінімальний журнал подій кімнати в SQLite: одна таблиця, лише вставка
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
            """;
        command.ExecuteNonQuery();
    }

    public async Task AddAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO audit (at, room_code, epoch, event, participant_id, details)
            VALUES ($at, $room, $epoch, $event, $participant, $details);
            """;
        command.Parameters.AddWithValue("$at", entry.At.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$room", entry.RoomCode);
        command.Parameters.AddWithValue("$epoch", entry.Epoch);
        command.Parameters.AddWithValue("$event", entry.Event.ToString());
        command.Parameters.AddWithValue("$participant", (object?)entry.ParticipantId?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$details", (object?)entry.Details ?? DBNull.Value);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
