using AdaptiveConf.Application.Entities;

namespace AdaptiveConf.Application.Interfaces;

// Порт компонента AuditRepository (SQLite): журнал подій і сесій цього вузла
public interface IAuditRepository
{
    Task AddAsync(AuditEntry entry, CancellationToken cancellationToken = default);

    // Повертає Id нової сесії
    Task<long> StartSessionAsync(SessionRecord session, CancellationToken cancellationToken = default);

    Task UpdateSessionAsync(SessionRecord session, CancellationToken cancellationToken = default);

    // Останні сесії, новіші першими
    Task<IReadOnlyList<SessionRecord>> GetSessionsAsync(int limit, CancellationToken cancellationToken = default);

    // Події кімнати сесії в межах її часу, за зростанням часу
    Task<IReadOnlyList<AuditEntry>> GetSessionEntriesAsync(long sessionId, CancellationToken cancellationToken = default);
}
