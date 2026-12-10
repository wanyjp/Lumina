using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Lumina.Services.Widgets;

/// <summary>
/// 玻璃烘焙的开销统计（进程内共享，线程安全）。
///
/// 组件侧只管把每帧耗时丢进来；这里按秒汇总并写一行 Debug 日志，包含：
/// 各阶段帧数与平均单帧耗时、进程 CPU 的每秒增量（ms/s）。
/// 进程 CPU 是判断"整体开销"最直接的数：静止时应接近 0，背景动画时才有明显抬升。
///
/// 日志级别默认 Information 会把这些记录过滤掉，需要时用环境变量
/// <c>LUMINA_LOG_LEVEL=Debug</c> 启动即可看到。
/// </summary>
public static class GlassFrameStatistics
{
    private static readonly object Sync = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly Dictionary<string, (int Frames, double TotalMs)> Buckets = [];
    private static ILogger? _logger;
    private static Timer? _heartbeat;
    private static double _lastReportSeconds;
    private static long _lastCpuMs;

    /// <summary>由装配层注入日志出口；未注入时静默丢弃。</summary>
    public static void Attach(ILogger? logger)
    {
        lock (Sync)
        {
            _logger = logger;
            if (logger is null)
            {
                _heartbeat?.Dispose();
                _heartbeat = null;
                return;
            }

            _lastReportSeconds = Clock.Elapsed.TotalSeconds;
            _lastCpuMs = 0;
            // 心跳必须独立于帧：静止桌面时 WGC 不推帧，没有心跳就完全看不到基线开销。
            _heartbeat ??= new Timer(_ => Flush(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
    }

    /// <summary>记录一次耗时。<paramref name="stage"/> 用于区分来源（wgc / gdi / upload）。</summary>
    public static void Record(string stage, double elapsedMs)
    {
        lock (Sync)
        {
            Buckets.TryGetValue(stage, out var current);
            Buckets[stage] = (current.Frames + 1, current.TotalMs + elapsedMs);
        }
    }

    /// <summary>按秒汇总并写一行 Debug 日志；没有帧时也会写，用来看静止基线。</summary>
    public static void Flush()
    {
        // 默认 Information 级别下 Debug 是关闭的：心跳不能白白每秒拼一次字符串，
        // 所以先看级别，不启用就只清空计数直接返回。
        if (_logger?.IsEnabled(LogLevel.Debug) != true)
        {
            lock (Sync)
            {
                Buckets.Clear();
                _lastReportSeconds = Clock.Elapsed.TotalSeconds;
                _lastCpuMs = 0;
            }

            return;
        }

        string line;
        ILogger? logger;

        lock (Sync)
        {
            var now = Clock.Elapsed.TotalSeconds;
            var window = now - _lastReportSeconds;
            if (window <= 0)
            {
                return;
            }

            _lastReportSeconds = now;

            using var process = Process.GetCurrentProcess();
            var cpuMs = (long)process.TotalProcessorTime.TotalMilliseconds;
            var cpuDelta = _lastCpuMs == 0 ? 0 : cpuMs - _lastCpuMs;
            _lastCpuMs = cpuMs;

            var stages = Buckets
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}={pair.Value.Frames}f/{pair.Value.TotalMs / Math.Max(1, pair.Value.Frames):F2}ms/帧")
                .ToArray();

            Buckets.Clear();
            logger = _logger;
            line = stages.Length == 0
                ? $"玻璃烘焙统计（{window:F1}s）：静止无帧；进程 CPU {cpuDelta}ms/s"
                : $"玻璃烘焙统计（{window:F1}s）：{string.Join("，", stages)}；进程 CPU {cpuDelta}ms/s";
        }

        logger?.LogDebug("{Statistics}", line);
    }

    /// <summary>清空累计状态（会话重建、退出时调用）。</summary>
    public static void Reset()
    {
        lock (Sync)
        {
            Buckets.Clear();
            _lastReportSeconds = Clock.Elapsed.TotalSeconds;
            _lastCpuMs = 0;
        }
    }
}
