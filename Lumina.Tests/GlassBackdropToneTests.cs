using Lumina.Services.Theming;

namespace Lumina.Tests;

/// <summary>
/// 抓屏背景提色：两条捕获路径（GDI 采样 / WGC 逐帧）共用同一套公式，
/// 这里锁住"饱和度是否真的提上去了"与"极端值不越界"。
/// </summary>
public class GlassBackdropToneTests
{
    [Fact]
    public void Saturation_is_above_the_old_setting()
    {
        // 旧值 1.18 提色不足，模糊后的背景发灰；CSS/WinUI 常用 1.6–1.8，这里取折中值。
        Assert.True(GlassBackdropTone.Saturation >= 1.4);
        Assert.True(GlassBackdropTone.Saturation <= 1.8);
    }

    [Fact]
    public void Gray_uses_bt601_weights()
    {
        // 参数按 BGRA 排列（蓝、绿、红），这里用具名参数避免读错顺序。
        Assert.Equal(0, GlassBackdropTone.Gray(blue: 0, green: 0, red: 0), 3);
        Assert.Equal(255, GlassBackdropTone.Gray(blue: 255, green: 255, red: 255), 3);
        Assert.Equal(76.245, GlassBackdropTone.Gray(blue: 0, green: 0, red: 255), 3);
        Assert.Equal(149.685, GlassBackdropTone.Gray(blue: 0, green: 255, red: 0), 3);
        Assert.Equal(29.07, GlassBackdropTone.Gray(blue: 255, green: 0, red: 0), 3);
    }

    [Fact]
    public void Neutral_gray_only_gets_the_brightness_lift()
    {
        const double gray = 100;

        // 与灰度相同的通道不该被饱和度改变，只剩提亮。
        Assert.Equal((byte)(gray + GlassBackdropTone.Lift), GlassBackdropTone.Apply(gray, gray));
    }

    [Fact]
    public void Saturated_channel_is_pushed_away_from_gray()
    {
        const double gray = 120;

        var warm = GlassBackdropTone.Apply(180, gray);
        var cool = GlassBackdropTone.Apply(60, gray);

        Assert.True(warm > gray, "高于灰度的通道应被推得更亮");
        Assert.True(cool < gray, "低于灰度的通道应被压得更暗");
        Assert.True(warm - gray > 60, "提色幅度应大于原始差值（180-120）");
    }

    [Fact]
    public void Extremes_are_clamped()
    {
        Assert.Equal(255, GlassBackdropTone.Apply(255, 255));
        Assert.Equal(255, GlassBackdropTone.Apply(255, 200));
        Assert.Equal(0, GlassBackdropTone.Apply(0, 60));
    }
}
