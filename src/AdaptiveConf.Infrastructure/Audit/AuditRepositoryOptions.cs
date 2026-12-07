namespace AdaptiveConf.Infrastructure.Audit;

public sealed record AuditRepositoryOptions
{
    public string DatabasePath { get; init; } = "audit.db";
}
