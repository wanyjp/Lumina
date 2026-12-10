using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Lumina.Services.Widgets;

/// <summary>
/// 玻璃捕获的几何诊断出口：把裁剪区域、卡片位置、帧尺寸等按秒打一行 Debug 日志。
/// 边缘/跨屏这类问题只看数值最快；默认 Information 级别下不产生任何输出。
/// </summary>
public static class GlassDiagnostics
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static double _lastSeconds;
    private static ILogger? _logger;

    public static void Attach(ILogger? logger) => _logger = logger;

    /// <summary>调试输出是否启用；调用方据此跳过统计与字符串拼接。</summary>
    public static bool IsEnabled => _logger?.IsEnabled(LogLevel.Debug) == true;

    public static void Report(string message)
    {
        if (_logger is null || !_logger.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        var now = Clock.Elapsed.TotalSeconds;
        if (now - _lastSeconds < 1.0)
        {
            return;
        }

        _lastSeconds = now;
        _logger.LogDebug("几何诊断：{Message}", message);
    }
}
