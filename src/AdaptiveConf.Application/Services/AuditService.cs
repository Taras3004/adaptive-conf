using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Interfaces;

namespace AdaptiveConf.Application.Services;

// Журнал подій кімнати: перетворює переходи Store на AuditEntry і передає в репозиторій
public sealed class AuditService
{
    private readonly IAuditRepository repository;
    private readonly TimeProvider time;

    public AuditService(IAuditRepository repository, TimeProvider time)
    {
        this.repository = repository;
        this.time = time;
    }

    public Task RecordAsync(RoomTransition transition, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
