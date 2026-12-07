using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Interfaces;
using Hardware.Info;

namespace AdaptiveConf.Infrastructure.Metrics;

// CPU всієї ОС (первинна метрика електора) — Hardware.Info: WMI на Windows, /proc/stat на Linux; згладжується EMA.
//
// Замір CPU блокує потік на MeasurementDelay, а перша ініціалізація WMI на Windows може тривати секунди,
// тому заміри робляться у фоні, а SampleAsync повертає останній готовий результат.
public sealed class SystemMetricsReceiver : ISystemMetricsReceiver
{
    private const double SmoothingFactor = 0.3;
    private const int MeasurementDelayMs = 500;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);

    private readonly IHardwareInfo hardware = new HardwareInfo();
    private readonly TimeProvider time;
    private readonly object sync = new();

    private Task refreshing;
    private HostSample? last;
    private double? smoothed;

    public SystemMetricsReceiver(TimeProvider time)
    {
        this.time = time;

        // Прогрів: перший замір починається одразу під час старту вузла
        refreshing = Task.Run(Refresh);
    }

    public async Task<HostSample> SampleAsync(CancellationToken cancellationToken = default)
    {
        Task pending;

        lock (sync)
        {
            if (refreshing.IsCompleted && (last is null || time.GetUtcNow() - last.At >= RefreshInterval))
            {
                refreshing = Task.Run(Refresh);
            }

            if (last is not null)
            {
                return last;
            }

            pending = refreshing;
        }

        // Лише до першого заміру: далі завжди повертається кешований результат
        await pending.WaitAsync(cancellationToken);

        lock (sync)
        {
            return last ?? throw new InvalidOperationException("CPU sample is not available.");
        }
    }

    // Викликається лише з одного фонового завдання одночасно (HardwareInfo не потокобезпечний)
    private void Refresh()
    {
        hardware.RefreshCPUList(includePercentProcessorTime: true, millisecondsDelayBetweenTwoMeasurements: MeasurementDelayMs);

        // Кілька фізичних процесорів — середнє
        double instant = hardware.CpuList.Count > 0 ? hardware.CpuList.Average(c => (double)c.PercentProcessorTime) : 0;

        lock (sync)
        {
            smoothed = smoothed is null ? instant : SmoothingFactor * instant + (1 - SmoothingFactor) * smoothed.Value;
            last = new HostSample
            {
                At = time.GetUtcNow(),
                CpuPercent = Math.Clamp(smoothed.Value, 0, 100),
            };
        }
    }
}
