namespace Lumina.Services.Theming;

/// <summary>
/// 抓屏背景的提色规则：模糊会把邻近像素平均掉，颜色互相抵消后背景会发灰发闷，
/// 所以要在小图上把饱和度补回来，并轻微提亮以抵消染色层压暗。
///
/// 两条捕获路径（GDI 采样与 WGC 逐帧）必须用同一套公式，否则同一套皮肤在
/// "逐帧开/关"之间会出现色差。阈值取 1.5 而不是 CSS 常见的 1.8：
/// 桌面壁纸里常有肤色、品牌色等高饱和区域，1.8 会让它们过冲。
/// </summary>
public static class GlassBackdropTone
{
    /// <summary>饱和度增益；1.0 表示不提色。</summary>
    public const double Saturation = 1.5;

    /// <summary>亮度抬升（0–255 的加性偏移），用于抵消表面染色带来的压暗。</summary>
    public const double Lift = 2;

    /// <summary>
    /// 按 ITU-R BT.601 权重求灰度，与 WPF 的饱和度算法保持同一基准。
    /// 参数顺序按 BGRA 缓冲排列（蓝、绿、红），调用方直接顺序传值即可，不要按 RGB 习惯误用。
    /// </summary>
    public static double Gray(double blue, double green, double red) =>
        (0.299 * red) + (0.587 * green) + (0.114 * blue);

    /// <summary>围绕灰度做饱和度拉伸并提亮，结果限制在 0–255。</summary>
    public static byte Apply(double channel, double gray)
    {
        var boosted = gray + ((channel - gray) * Saturation) + Lift;
        return (byte)Math.Clamp((int)Math.Round(boosted), 0, 255);
    }
}
