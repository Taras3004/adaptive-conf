using AdaptiveConf.Application.Entities;

namespace AdaptiveConf.Application.Interfaces;

// Порт компонента AuditRepository (SQLite)
public interface IAuditRepository
{
    Task AddAsync(AuditEntry entry, CancellationToken cancellationToken = default);
}
