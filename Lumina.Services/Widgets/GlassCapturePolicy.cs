using System.Runtime.InteropServices;

namespace Lumina.Services.Widgets;

/// <summary>录屏友好档位：决定玻璃层是否用 WGC 逐帧捕获。</summary>
public enum GlassRecordingMode
{
    /// <summary>智能（默认）：本地桌面用逐帧捕获；检测到远程会话自动回退到采样，组件仍可见。</summary>
    Smart = 0,

    /// <summary>质感优先：始终逐帧捕获，组件在任何捕获里都不可见。</summary>
    Quality = 1,

    /// <summary>兼容优先：始终走采样，组件始终可见，帧率与质感降一档。</summary>
    Compatible = 2,
}

/// <summary>
/// 「录屏友好」三档的判定规则。
///
/// 逐帧捕获必须对自身窗口常驻 <c>WDA_EXCLUDEFROMCAPTURE</c>（否则玻璃会把自己拍进背景，
/// 形成回授），代价是组件在任何录屏/直播/远程画面里都消失。这个副作用无法在"整屏捕获"
/// 模式下消除，只能交给用户按场景取舍，因此做成三档而不是简单开关。
/// </summary>
public static class GlassCapturePolicy
{
    public const string SmartKey = "smart";

    public const string QualityKey = "quality";

    public const string CompatibleKey = "compatible";

    /// <summary>解析配置值；未知值回落到智能档，保证旧配置不破坏启动。</summary>
    public static GlassRecordingMode Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        QualityKey => GlassRecordingMode.Quality,
        CompatibleKey => GlassRecordingMode.Compatible,
        _ => GlassRecordingMode.Smart,
    };

    /// <summary>配置稳定键（写入设置时使用）。</summary>
    public static string ToKey(GlassRecordingMode mode) => mode switch
    {
        GlassRecordingMode.Quality => QualityKey,
        GlassRecordingMode.Compatible => CompatibleKey,
        _ => SmartKey,
    };

    /// <summary>
    /// 当前是否应使用逐帧捕获。<paramref name="isRemoteSession"/> 来自
    /// <see cref="RemoteSession.IsActive"/>：远程桌面/协助时整场都在被捕获，
    /// 智能档必须回退，否则用户在远程画面里完全看不到组件。
    /// </summary>
    public static bool ShouldUseFrameCapture(GlassRecordingMode mode, bool isRemoteSession) => mode switch
    {
        GlassRecordingMode.Quality => true,
        GlassRecordingMode.Compatible => false,
        _ => !isRemoteSession,
    };
}

/// <summary>当前进程是否运行在远程桌面会话中（RDP / 远程协助）。</summary>
public static class RemoteSession
{
    private const int SmRemoteSession = 0x1000;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    public static bool IsActive
    {
        get
        {
            if (!OperatingSystem.IsWindows())
            {
                return false;
            }

            try
            {
                return GetSystemMetrics(SmRemoteSession) != 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }
        }
    }
}
