using System.Diagnostics;
using System.Runtime.InteropServices;
using AdaptiveConf.Application.Contracts;
using AdaptiveConf.Application.Interfaces;

namespace AdaptiveConf.Infrastructure.Metrics;

// Завантаження CPU всієї ОС (первинна метрика електора) за різницею між двома замірами, згладжене EMA.
// Linux: /proc/stat; Windows: GetSystemTimes; інше: CPU цього процесу як наближення.
public sealed class SystemMetricsReceiver : ISystemMetricsReceiver
{
    private const double SmoothingFactor = 0.3;
    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(200);

    private readonly object sync = new();
    private readonly TimeProvider time;

    private (ulong Busy, ulong Total)? previous;
    private DateTimeOffset previousAt;
    private double? smoothed;

    public SystemMetricsReceiver(TimeProvider time)
    {
        this.time = time;
    }

    public async Task<HostSample> SampleAsync(CancellationToken cancellationToken = default)
    {
        bool needsBaseline;
        lock (sync)
        {
            needsBaseline = previous is null;
            if (needsBaseline)
            {
                previous = ReadTimes();
                previousAt = time.GetUtcNow();
            }
        }

        if (needsBaseline)
        {
            await Task.Delay(MinInterval, cancellationToken);
        }

        lock (sync)
        {
            var now = time.GetUtcNow();

            if (now - previousAt >= MinInterval || smoothed is null)
            {
                var current = ReadTimes();
                var (busy0, total0) = previous!.Value;
                ulong total = current.Total - total0;
                double instant = total == 0 ? 0 : 100.0 * (current.Busy - busy0) / total;

                smoothed = smoothed is null ? instant : SmoothingFactor * instant + (1 - SmoothingFactor) * smoothed.Value;
                previous = current;
                previousAt = now;
            }

            return new HostSample { At = now, CpuPercent = Math.Clamp(smoothed.Value, 0, 100), LinkSpeedMbps = null };
        }
    }

    private static (ulong Busy, ulong Total) ReadTimes()
    {
        if (OperatingSystem.IsLinux())
        {
            return ReadProcStat();
        }

        if (OperatingSystem.IsWindows() && GetSystemTimes(out var idle, out var kernel, out var user))
        {
            // kernel включає idle
            ulong total = kernel.Value + user.Value;
            return (total - idle.Value, total);
        }

        // Наближення: CPU цього процесу відносно часу стіни на всіх ядрах
        var process = Process.GetCurrentProcess();
        ulong busyTicks = (ulong)process.TotalProcessorTime.Ticks;
        ulong wallTicks = (ulong)(Environment.TickCount64 * TimeSpan.TicksPerMillisecond) * (ulong)Environment.ProcessorCount;
        return (busyTicks, wallTicks);
    }

    // Перший рядок: "cpu  user nice system idle iowait irq softirq steal guest guest_nice"
    private static (ulong Busy, ulong Total) ReadProcStat()
    {
        var line = File.ReadLines("/proc/stat").First();
        var values = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(ulong.Parse).ToArray();
        ulong idle = values[3] + values[4];
        ulong total = values.Aggregate(0UL, (sum, v) => sum + v);
        return (total - idle, total);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;

        public readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);
}
