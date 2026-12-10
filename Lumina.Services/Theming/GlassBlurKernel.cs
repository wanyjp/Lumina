namespace Lumina.Services.Theming;

/// <summary>
/// 可分离高斯模糊的抽头表。
///
/// 为什么不能"少抽头 + 大间距"：抽头间距一旦接近 σ，核就退化成若干个孤立的冲击，
/// 相邻抽头之间只剩双线性插值，频域出现旁瓣。看得见的表现是按间距周期重复的纹理
/// ——间距 9px 就是"9 像素一格的颗粒/条纹"，压噪点、提分辨率都治不好。
/// 因此这里把间距限制在 0.5σ 以内，覆盖 ±3σ。
/// </summary>
public sealed class GlassBlurKernel
{
    /// <summary>着色器常量块里预留的抽头槽位。</summary>
    public const int MaxTaps = 32;

    /// <summary>抽头间距上限（相对 σ）。间距越接近 σ，核越像"若干孤立点 + 线性插值"，
    /// 表现为按间距周期出现的条纹；取 0.25σ 后相邻抽头严格重叠，等效核接近真高斯。</summary>
    public const double MaxSpacingRatio = 0.25;

    /// <summary>覆盖范围（相对 σ）：±3σ 已包含 99.7% 的能量。</summary>
    public const double RadiusRatio = 3;

    private readonly float[] _weights;

    private GlassBlurKernel(float spacing, int tapCount, float[] weights)
    {
        Spacing = spacing;
        TapCount = tapCount;
        _weights = weights;
    }

    /// <summary>抽头间距（目标纹理像素）。</summary>
    public float Spacing { get; }

    /// <summary>实际使用的抽头数（奇数，含中心）。</summary>
    public int TapCount { get; }

    /// <summary>归一化后的权重，长度固定为 <see cref="MaxTaps"/>，多余槽位为 0。</summary>
    public ReadOnlySpan<float> Weights => _weights;

    /// <summary>按目标尺寸下的 σ 生成抽头表。</summary>
    public static GlassBlurKernel Create(double sigma)
    {
        var safeSigma = Math.Max(0.5, sigma);
        var spacing = Math.Max(1.0, safeSigma * MaxSpacingRatio);

        // 覆盖 ±3σ：间距取 0.25σ 时 half = 12（共 25 个抽头）。
        // σ 很小时间距被下限 1.0 钳住，抽头数随之减少，仍在槽位以内。
        var half = Math.Min((MaxTaps - 1) / 2, Math.Max(1, (int)Math.Floor(RadiusRatio * safeSigma / spacing)));
        var count = (2 * half) + 1;

        var weights = new float[MaxTaps];
        var sum = 0.0;
        for (var i = 0; i < count; i++)
        {
            var distance = i * spacing / safeSigma;
            var weight = Math.Exp(-0.5 * distance * distance);
            weights[i] = (float)weight;
            sum += i == 0 ? weight : 2 * weight;
        }

        for (var i = 0; i < count; i++)
        {
            weights[i] = (float)(weights[i] / sum);
        }

        return new GlassBlurKernel((float)spacing, count, weights);
    }
}
