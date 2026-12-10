using AdaptiveConf.API.Connections;
using AdaptiveConf.Application.Enums;
using AdaptiveConf.Application.Interfaces;
using AdaptiveConf.Application.Options;
using AdaptiveConf.Application.Services;

namespace AdaptiveConf.API.Hosting;

// Таймери вузла і підписка на вхідні події RoomHubConnection.
// Два незалежні цикли: heartbeat (критичний для бюджету ≤3 с) не чекає на обслуговування.
public sealed class NodeLoop : BackgroundService
{
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromSeconds(1);
    private const int ElectionEveryTicks = 5;

    private readonly IRoomHubConnection roomHub;
    private readonly RoomHubConnection network;
    private readonly IFrontendHubConnection frontend;
    private readonly RoomStateStore store;
    private readonly HeartbeatService heartbeat;
    private readonly ReconnectionService reconnection;
    private readonly MetricsService metrics;
    private readonly AuditService audit;
    private readonly HeartbeatOptions heartbeatOptions;
    private readonly ILogger<NodeLoop> logger;

    public NodeLoop(
        IRoomHubConnection roomHub,
        RoomHubConnection network,
        IFrontendHubConnection frontend,
        RoomStateStore store,
        HeartbeatService heartbeat,
        ReconnectionService reconnection,
        MetricsService metrics,
        AuditService audit,
        HeartbeatOptions heartbeatOptions,
        ILogger<NodeLoop> logger)
    {
        this.roomHub = roomHub;
        this.network = network;
        this.frontend = frontend;
        this.store = store;
        this.heartbeat = heartbeat;
        this.reconnection = reconnection;
        this.metrics = metrics;
        this.audit = audit;
        this.heartbeatOptions = heartbeatOptions;
        this.logger = logger;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // RoomHubConnection → FrontendHubConnection (віддалені сигнали), → RoomStateStore (стан), → MetricsService
        roomHub.SignalReceived += signal =>
            store.CheckEpoch(signal.Epoch) == EpochStatus.Stale ? Task.CompletedTask : frontend.DeliverSignalAsync(signal, cancellationToken);
        roomHub.RoomStateChanged += state => store.ApplyRemoteStateAsync(state, cancellationToken);
        roomHub.HeartbeatReceived += hb => heartbeat.HandleHeartbeatAsync(hb, cancellationToken);
        roomHub.MetricsReceived += m =>
        {
            metrics.ReportRemote(m);
            return Task.CompletedTask;
        };

        return base.StartAsync(cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(HeartbeatLoopAsync(stoppingToken), MaintenanceLoopAsync(stoppingToken), IncomingLoopAsync(stoppingToken));

    // Вхідні PeerMessage з мережі (через свій ControlChannel), по одному в порядку надходження
    private async Task IncomingLoopAsync(CancellationToken ct)
    {
        try
        {
            await network.ProcessIncomingAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // зупинка вузла
        }
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(heartbeatOptions.Interval);

        while (await WaitAsync(timer, ct))
        {
            await RunAsync("heartbeat", () => heartbeat.TickAsync(ct));
        }
    }

    private async Task MaintenanceLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(MaintenanceInterval);
        long tick = 0;

        while (await WaitAsync(timer, ct))
        {
            tick++;
            await RunAsync("expire", () => reconnection.ExpireAsync(ct));
            await RunAsync("metrics", () => metrics.PublishLocalAsync(ct));

            if (tick % ElectionEveryTicks == 0)
            {
                await RunAsync("election", () => store.RecalculateSuccessorsAsync(ct));
                await RunAsync("audit", () => audit.FlushAsync(ct));
            }
        }
    }

    // Закриття застосунку без виходу з кімнати: зберегти трафік і час сесії
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await RunAsync("audit", () => audit.FlushAsync(CancellationToken.None));
        await base.StopAsync(cancellationToken);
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

    private async Task RunAsync(string name, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Node loop step {Step} failed", name);
        }
    }
}
