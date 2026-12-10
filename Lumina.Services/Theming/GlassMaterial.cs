using Lumina.Domain.Enums;

namespace Lumina.Services.Theming;

/// <summary>
/// 玻璃材质参数（唯一事实来源）：WPF 表面刷子、CPU 回退提色与后续 GPU 着色器都读这一份，
/// 避免"界面上是一套、回退捕获又是另一套"的观感漂移。
///
/// 这里只放与主题无关的**透明度与强度**；颜色仍由 <see cref="ThemePalette"/> 提供。
/// 这样做有两个好处：切换主题时刷子由动态资源自动更新，不会读到过期参数；
/// 同一套参数在深色/浅色下也保持一致，便于对照验收。
/// </summary>
public sealed record GlassMaterial
{
    /// <summary>表面染色透明度。越低越透，是"看不看得见底层内容"的主要旋钮。</summary>
    public required double TintOpacity { get; init; }

    /// <summary>左上镜面高光峰值透明度；亚克力只要一点点，液态玻璃明显一档。</summary>
    public required double SheenOpacity { get; init; }

    /// <summary>描边上缘（受光侧）透明度。</summary>
    public required double RimTopAlpha { get; init; }

    /// <summary>描边中段透明度，形成"上亮下暗"的方向感。</summary>
    public required double RimMidAlpha { get; init; }

    /// <summary>
    /// GPU 烘焙时的高斯 σ（输出纹理像素）。液态玻璃要保留"玻璃板"观感，
    /// 必须在边缘折射之外还能看清背景细节，因此 σ 明显小于亚克力的毛玻璃。
    /// </summary>
    public required double BlurSigma { get; init; }

    /// <summary>描边下缘（背光侧）透明度。</summary>
    public required double RimBottomAlpha { get; init; }

    /// <summary>磨砂噪点图层透明度；噪点贴图本身固定，等效振幅见 <see cref="GlassMaterialTokens"/>。</summary>
    public required double NoiseOpacity { get; init; }

    /// <summary>
    /// 边缘折射带宽度（DIP）：只有距边这么近的区域才弯光，中心保持平直。
    /// 0 表示不折射（亚克力），液态玻璃用它制造"玻璃板厚度"。
    /// </summary>
    public required double RefractBand { get; init; }

    /// <summary>
    /// 边缘最大位移（DIP）。0 表示纯模糊，不做折射。
    /// 参考实现（WindowsLiquidGlass 的 flow_width/strength、liquid-glass 的 Displacement 100）
    /// 都把弯光做成"宽带 + 大位移"，因此这里取 48 DIP 带 / 22 DIP 位移；
    /// 早期 14 / 6 的组合在 300×180 的卡片上几乎看不出来。
    /// </summary>
    public required double RefractStrength { get; init; }

    /// <summary>
    /// 色散强度：R/B 通道相对 G 的位移比例。参考实现里 2px 的通道分离靠它实现，
    /// 取 0.15 时在 6 DIP 位移下约 ±0.9 DIP，再大就会出现廉价的三色描边。
    /// </summary>
    public required double Chroma { get; init; }

    /// <summary>沿边高光强度（0–1）：借用光方向做一次菲涅尔式提亮，玻璃"厚度"主要靠它。</summary>
    public required double EdgeGlow { get; init; }

    /// <summary>沿边高光的作用宽度（DIP），从轮廓向内衰减。</summary>
    public required double EdgeGlowWidth { get; init; }

    /// <summary>
    /// 背光侧边缘的压暗强度（0–1）。亚克力用它做"上亮下暗"的厚度感；
    /// 液态玻璃只保留极轻压暗，避免出现近黑描边。
    /// </summary>
    public required double EdgeShade { get; init; }

    /// <summary>
    /// 雾化抬升（0–0.3）：把背景的暗部整体抬起一点，模拟玻璃内部的散射光。
    /// 0 表示完全忠实还原背景——深色壁纸下面板会与背景同黑，看起来像"洞"而不是玻璃。
    /// </summary>
    public required double FrostLift { get; init; }

    /// <summary>
    /// 雾化增益（0.7–1.0）：略压高光，避免白底上整块面板发糊发白。
    /// 与 <see cref="FrostLift"/> 组成一条仿射曲线：out = in × gain + lift。
    /// </summary>
    public required double FrostGain { get; init; }
}

/// <summary>
/// 四套皮肤到 <see cref="GlassMaterial"/> 的映射。
///
/// 取值依据（P0 调校，2026-12-01）：
/// 旧值把染色压在 47%–60%，浅色主题下"白底叠白"直接退化为实心卡；
/// 现降到 29%–46%，把透明度还给底层内容，靠 <see cref="GlassBackdropTone"/> 的饱和度补偿
/// 与更细的噪点补回质感。低于 0.30 时深色壁纸上的深色文字对比不足，因此液态玻璃取 0.34 作为下限。
///
/// 噪点（2026-12-02 三次调整 0.55 → 0.30 → 0.12 → 0）：这是按屏幕 1:1 叠加的**二值**斑点，
/// 在平滑的模糊面上必然读作"颗粒感"，三轮反馈都指向它，因此默认关闭。
/// 位置保留为可调项：若在极平滑的渐变上看到色带，可调到 0.05–0.08 做抖动用。
/// 磨砂感由模糊本身提供，不再靠噪点。
///
/// 2026-12-03 液态玻璃再调：用户反馈两套材质都像同一块毛玻璃，背景细节看不清。
/// 亚克力继续承担"磨砂"定位；液态玻璃降低染色与雾化、缩小高斯 σ，
/// 把透明度还给屏幕内容，靠边缘折射、色散与受光描边体现玻璃质感。
/// </summary>
public static class GlassMaterialTokens
{
    /// <summary>不透明/透明皮肤不使用玻璃层，返回亚克力参数兜底，避免调用方判空。</summary>
    public static GlassMaterial For(WidgetSkin skin) => skin switch
    {
        WidgetSkin.LiquidGlass => LiquidGlass,
        _ => Acrylic,
    };

    /// <summary>亚克力：背景更沉，文字最稳；仍是四套皮肤里"最像系统材质"的一档。</summary>
    public static GlassMaterial Acrylic { get; } = new()
    {
        TintOpacity = 0.46,
        SheenOpacity = 0.10,
        RimTopAlpha = 0.26,
        RimMidAlpha = 0.04,
        RimBottomAlpha = 0.15,
        BlurSigma = 12,
        NoiseOpacity = 0.0,
        RefractBand = 30,
        RefractStrength = 0,
        Chroma = 0.06,
        EdgeGlow = 0.16,
        EdgeGlowWidth = 14,
        EdgeShade = 0.12,
        FrostLift = 0.14,
        FrostGain = 0.82,
    };

    /// <summary>液态玻璃：低遮挡、轻雾化，靠折射与高光而非磨砂辨认材质。</summary>
    public static GlassMaterial LiquidGlass { get; } = new()
    {
        TintOpacity = 0.22,
        SheenOpacity = 0.16,
        RimTopAlpha = 0.32,
        RimMidAlpha = 0.05,
        RimBottomAlpha = 0.18,
        BlurSigma = 6.5,
        NoiseOpacity = 0.0,
        RefractBand = 56,
        RefractStrength = 26,
        Chroma = 0.14,
        EdgeGlow = 0.34,
        EdgeGlowWidth = 26,
        // 背光侧压暗会沿卡片下缘形成一圈黑框；液态玻璃改为极轻压暗，
        // 厚度靠上缘高光与折射表达，不再靠下缘阴影。
        EdgeShade = 0.05,
        FrostLift = 0.04,
        FrostGain = 0.96,
    };
}
