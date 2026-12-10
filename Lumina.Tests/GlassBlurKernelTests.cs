using Lumina.Services.Theming;

namespace Lumina.Tests;

/// <summary>
/// 高斯抽头表：间距必须足够密，否则核退化成若干孤立冲击，相邻抽头之间只剩双线性插值，
/// 表现为"按间距周期重复的颗粒/条纹"。这一组用例锁住三件事：
/// 间距不超过 0.5σ、权重归一、对称。
/// </summary>
public class GlassBlurKernelTests
{
    [Theory]
    [InlineData(12.0)]
    [InlineData(6.0)]
    [InlineData(20.0)]
    public void Spacing_stays_dense_enough(double sigma)
    {
        var kernel = GlassBlurKernel.Create(sigma);

        Assert.True(
            kernel.Spacing <= (sigma * GlassBlurKernel.MaxSpacingRatio) + 0.001,
            $"σ={sigma} 的抽头间距 {kernel.Spacing} 超过 0.25σ，会出现梳状伪影");
        Assert.True(kernel.Spacing >= 1.0, "间距小于 1 纹素没有意义，只会白花采样");
    }

    [Theory]
    [InlineData(12.0)]
    [InlineData(6.0)]
    public void Weights_are_normalized_and_symmetric(double sigma)
    {
        var kernel = GlassBlurKernel.Create(sigma);
        var weights = kernel.Weights;

        var sum = weights[0];
        for (var i = 1; i < kernel.TapCount; i++)
        {
            sum += 2 * weights[i];
        }

        Assert.Equal(1.0, sum, 3);

        for (var i = 0; i < kernel.TapCount; i++)
        {
            Assert.True(weights[i] > 0);
        }
    }

    [Fact]
    public void Tap_count_is_odd_and_within_the_constant_buffer()
    {
        var kernel = GlassBlurKernel.Create(12.0);

        Assert.True(kernel.TapCount % 2 == 1, "抽头数必须含中心点，为奇数");
        Assert.InRange(kernel.TapCount, 3, GlassBlurKernel.MaxTaps);
        Assert.Equal(GlassBlurKernel.MaxTaps, kernel.Weights.Length);
    }

    [Fact]
    public void Large_sigma_keeps_the_kernel_inside_the_constant_buffer()
    {
        // σ 很大时不能靠"放宽间距"来省槽位——那会让间距重新逼近 σ，梳状伪影回来。
        // 正确的约束是覆盖范围固定 ±3σ、间距 0.25σ，抽头数自然是 25。
        var kernel = GlassBlurKernel.Create(60);

        Assert.Equal(25, kernel.TapCount);
        Assert.True(kernel.Spacing <= (60 * GlassBlurKernel.MaxSpacingRatio) + 0.001);
    }

    [Fact]
    public void Degenerate_input_still_produces_a_usable_kernel()
    {
        var kernel = GlassBlurKernel.Create(0);

        Assert.True(kernel.TapCount >= 3);
        Assert.True(kernel.Spacing >= 1.0);
        Assert.True(kernel.Weights[0] > 0);
    }
}
