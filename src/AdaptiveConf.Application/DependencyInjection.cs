using AdaptiveConf.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace AdaptiveConf.Application;

public static class DependencyInjection
{
    public static void AddApplicationDependencies(this IServiceCollection services)
    {
        services.AddSingleton<RoomStateStore>();
        services.AddSingleton<MetricsService>();
        services.AddSingleton<AuditService>();
        services.AddSingleton<FailoverHandler>();
        services.AddSingleton<ReconnectionService>();
        services.AddSingleton<HeartbeatService>();
    }
}
