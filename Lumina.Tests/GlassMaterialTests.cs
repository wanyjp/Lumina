using Lumina.Domain.Enums;
using Lumina.Services.Theming;

namespace Lumina.Tests;

/// <summary>
/// P0 玻璃材质参数：透明度、描边方向感与噪点强度的回归护栏。
/// 这些值直接决定"背景透不透得出来"，被随手改大就会退回"实心卡"。
/// </summary>
public class GlassMaterialTests
{
    [Fact]
    public void Liquid_glass_is_more_transparent_than_acrylic()
    {
        var acrylic = GlassMaterialTokens.Acrylic;
        var liquid = GlassMaterialTokens.LiquidGlass;

        Assert.True(liquid.TintOpacity < acrylic.TintOpacity);
        Assert.True(acrylic.TintOpacity <= 0.5, "亚克力染色超过 50% 会在浅色背景上退化为实心卡");
        // 2026-12-03 目标改为"看背景比挡背景重要"：液态玻璃允许降到 22%，
        // 深色壁纸上的文字对比改由清晰背景与描边承担，不再靠染色兜底。
        Assert.True(liquid.TintOpacity >= 0.18, "液态玻璃染色过低会完全退化成透明皮肤");
    }

    [Fact]
    public void Tint_opacity_stays_below_the_old_regression_point()
    {
        // 旧值：亚克力 0x9A≈0.60、液态玻璃 0x78≈0.47。两者都导致"背景几乎不透"。
        Assert.True(GlassMaterialTokens.Acrylic.TintOpacity < 0.60);
        Assert.True(GlassMaterialTokens.LiquidGlass.TintOpacity < 0.47);
    }

    [Fact]
    public void Liquid_glass_has_a_stronger_sheen_than_acrylic()
    {
        Assert.True(GlassMaterialTokens.LiquidGlass.SheenOpacity > GlassMaterialTokens.Acrylic.SheenOpacity);
        Assert.True(GlassMaterialTokens.LiquidGlass.SheenOpacity < 0.35, "高光过强会让整块发白");
    }

    [Theory]
    [InlineData(WidgetSkin.Acrylic)]
    [InlineData(WidgetSkin.LiquidGlass)]
    public void Rim_light_comes_from_the_top(WidgetSkin skin)
    {
        var material = GlassMaterialTokens.For(skin);

        Assert.True(material.RimTopAlpha > material.RimMidAlpha);
        Assert.True(material.RimBottomAlpha > material.RimMidAlpha);
        Assert.True(material.RimTopAlpha > material.RimBottomAlpha, "上缘应比下缘亮，才有受光方向");
    }

    [Theory]
    [InlineData(WidgetSkin.Acrylic)]
    [InlineData(WidgetSkin.LiquidGlass)]
    public void Every_strength_stays_in_range(WidgetSkin skin)
    {
        var material = GlassMaterialTokens.For(skin);

        Assert.InRange(material.TintOpacity, 0, 1);
        Assert.InRange(material.SheenOpacity, 0, 1);
        Assert.InRange(material.RimTopAlpha, 0, 1);
        Assert.InRange(material.RimMidAlpha, 0, 1);
        Assert.InRange(material.RimBottomAlpha, 0, 1);
        Assert.InRange(material.NoiseOpacity, 0, 1);
        Assert.InRange(material.Chroma, 0, 0.25);
        Assert.InRange(material.BlurSigma, 4, 16);
        Assert.InRange(material.EdgeGlow, 0, 1);
        Assert.InRange(material.EdgeGlowWidth, 1, 40);
        Assert.InRange(material.EdgeShade, 0, 0.5);
        Assert.InRange(material.FrostLift, 0, 0.3);
        Assert.InRange(material.FrostGain, 0.7, 1);
    }

    [Fact]
    public void Frosting_keeps_a_dark_backdrop_from_reading_as_black()
    {
        // 深色壁纸上背景亮度约 0.20。亚克力靠 25% 抬升避免"黑洞"；
        // 液态玻璃改为轻雾化（≥10% 即可），否则会把背景洗成一片毛玻璃。
        var acrylic = GlassMaterialTokens.Acrylic;
        var liquid = GlassMaterialTokens.LiquidGlass;

        var acrylicDark = (0.20 * acrylic.FrostGain) + acrylic.FrostLift;
        var liquidDark = (0.20 * liquid.FrostGain) + liquid.FrostLift;
        Assert.True(acrylicDark >= 0.20 * 1.25, $"亚克力对暗背景抬升不足：{acrylicDark:F3}");
        Assert.True(liquidDark >= 0.20 * 1.10, $"液态玻璃对暗背景抬升不足：{liquidDark:F3}");
        Assert.True(liquidDark < acrylicDark, "液态玻璃不应比亚克力更雾化");

        foreach (var material in new[] { acrylic, liquid })
        {
            var light = (1.0 * material.FrostGain) + material.FrostLift;
            Assert.True(light <= 1.0, $"{material} 把白底抬过了 1.0：{light:F3}");
        }
    }

    [Fact]
    public void Liquid_glass_has_visible_dispersion_and_rim_light()
    {
        var liquid = GlassMaterialTokens.LiquidGlass;
        var acrylic = GlassMaterialTokens.Acrylic;

        // 色散要能看见（参考实现是 2px 通道分离），但不能变成廉价的三色描边。
        Assert.True(liquid.Chroma > acrylic.Chroma);
        Assert.True(liquid.Chroma <= 0.2);
        Assert.True(liquid.EdgeGlow > acrylic.EdgeGlow);
        // 液态玻璃的背光侧不能再压暗成一圈黑框，厚度靠上缘高光和折射表达。
        Assert.True(liquid.EdgeShade <= acrylic.EdgeShade, "液态玻璃背光侧压暗过重会形成黑框");
        Assert.True(liquid.BlurSigma < acrylic.BlurSigma, "液态玻璃必须比亚克力清晰，否则两套材质都像毛玻璃");
    }

    [Fact]
    public void Noise_is_off_by_default_but_still_tunable()
    {
        // 噪点默认关闭：它是按屏幕 1:1 叠加的二值斑点，在平滑模糊面上必然读作颗粒。
        // 保留为非零的可调项时也不允许超过 0.2（约 1%），否则会再次出现颗粒感。
        Assert.InRange(GlassMaterialTokens.Acrylic.NoiseOpacity, 0.0, 0.2);
        Assert.InRange(GlassMaterialTokens.LiquidGlass.NoiseOpacity, 0.0, 0.2);
    }

    [Theory]
    [InlineData(WidgetSkin.Opaque)]
    [InlineData(WidgetSkin.Transparent)]
    public void Non_glass_skins_fall_back_to_acrylic(WidgetSkin skin)
    {
        // 不透明/透明皮肤不启用玻璃层，取用时也不应拿到 null 或 0。
        Assert.Equal(GlassMaterialTokens.Acrylic, GlassMaterialTokens.For(skin));
    }
}
