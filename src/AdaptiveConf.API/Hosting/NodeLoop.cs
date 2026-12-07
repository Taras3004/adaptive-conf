using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;
using AdaptiveConf.Application.Services;

namespace AdaptiveConf.API.Hosting;

// Таймери вузла і підписка на вхідні події RoomHubConnection.
// Два незалежні цикли: heartbeat (критичний для бюджету ≤3 с) не чекає на повільні перевірки досяжності.
public sealed class NodeLoop : BackgroundService
{
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromSeconds(1);
    private const int ElectionEveryTicks = 5;

    private readonly IRoomHubConnection roomHub;
    private readonly IFrontendHubConnection frontend;
    private readonly RoomStateStore store;
    private readonly HeartbeatService heartbeat;
    private readonly ReconnectionService reconnection;
    private readonly MetricsService metrics;
    private readonly HeartbeatOptions heartbeatOptions;
    private readonly ILogger<NodeLoop> logger;

    public NodeLoop(
        IRoomHubConnection roomHub,
        IFrontendHubConnection frontend,
        RoomStateStore store,
        HeartbeatService heartbeat,
        ReconnectionService reconnection,
        MetricsService metrics,
        HeartbeatOptions heartbeatOptions,
        ILogger<NodeLoop> logger)
    {
        this.roomHub = roomHub;
        this.frontend = frontend;
        this.store = store;
        this.heartbeat = heartbeat;
        this.reconnection = reconnection;
        this.metrics = metrics;
        this.heartbeatOptions = heartbeatOptions;
        this.logger = logger;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // RoomHubConnection → FrontendHubConnection (віддалені сигнали), → RoomStateStore (стан), → MetricsService
        roomHub.SignalReceived += signal =>
            store.CheckEpoch(signal.Epoch) == EpochStatus.Stale ? Task.CompletedTask : frontend.DeliverSignalAsync(signal);
        roomHub.RoomStateChanged += state => store.ApplyRemoteStateAsync(state);
        roomHub.HeartbeatReceived += hb => heartbeat.HandleHeartbeatAsync(hb);
        roomHub.MetricsReceived += m =>
        {
            metrics.ReportRemote(m);
            return Task.CompletedTask;
        };
        roomHub.Disconnected += ex =>
        {
            logger.LogInformation(ex, "Connection to relay closed");
            return Task.CompletedTask;
        };

        return base.StartAsync(cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(HeartbeatLoopAsync(stoppingToken), MaintenanceLoopAsync(stoppingToken));

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(heartbeatOptions.Interval);

        while (await WaitAsync(timer, ct))
        {
            await RunAsync("heartbeat", () => heartbeat.TickAsync(ct), ct);
        }
    }

    private async Task MaintenanceLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(MaintenanceInterval);
        long tick = 0;

        while (await WaitAsync(timer, ct))
        {
            tick++;
            await RunAsync("expire", () => reconnection.ExpireAsync(ct), ct);
            await RunAsync("probe", () => reconnection.ProbeAsync(ct), ct);
            await RunAsync("metrics", () => metrics.PublishLocalAsync(ct), ct);

            if (tick % ElectionEveryTicks == 0)
            {
                await RunAsync("election", () => store.RecalculateSuccessorsAsync(ct), ct);
            }
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task RunAsync(string name, Func<Task> action, CancellationToken ct)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Node loop step {Step} failed", name);
        }
    }
}
