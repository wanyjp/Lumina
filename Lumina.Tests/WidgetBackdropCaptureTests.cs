using System.Reflection;

namespace Lumina.Tests;

/// <summary>
/// 小组件玻璃抓屏区域的几何回归：贴到屏幕边缘时只能裁剪外扩，
/// 不能让界面层继续按完整外扩拉伸，否则背景会被横向放大并过度模糊。
/// 用反射访问内部纯函数，避免为测试改动生产可见性。
/// </summary>
public class WidgetBackdropCaptureTests
{
    [Fact]
    public void Capture_bounds_keep_full_padding_away_from_edges()
    {
        var bounds = FromCard(
            cardLeft: 100,
            cardTop: 120,
            cardWidth: 300,
            cardHeight: 200,
            padX: 42,
            padY: 42,
            virtualLeft: 0,
            virtualTop: 0,
            virtualWidth: 1920,
            virtualHeight: 1080);

        Assert.Equal(58, Value(bounds, "Left"));
        Assert.Equal(78, Value(bounds, "Top"));
        Assert.Equal(384, Value(bounds, "Width"));
        Assert.Equal(284, Value(bounds, "Height"));
        AssertPadding(bounds, 42, 42, 42, 42);
        AssertCardAligned(bounds, 100, 120, 300, 200);
    }

    [Theory]
    [InlineData(0, 100)]   // 左边缘
    [InlineData(100, 0)]   // 上边缘
    [InlineData(0, 0)]     // 左上角
    public void Capture_bounds_record_clipped_padding_at_screen_edges(int cardLeft, int cardTop)
    {
        var bounds = FromCard(cardLeft, cardTop, 300, 200, 42, 42, 0, 0, 1920, 1080);

        AssertPadding(
            bounds,
            cardLeft == 0 ? 0 : 42,
            cardTop == 0 ? 0 : 42,
            42,
            42);
        AssertCardAligned(bounds, cardLeft, cardTop, 300, 200);
        Assert.True(Value(bounds, "Width") >= 342);
        Assert.True(Value(bounds, "Height") >= 242);
    }

    [Fact]
    public void Capture_bounds_handle_negative_virtual_screen_origin()
    {
        // 副屏位于主屏左侧时，虚拟桌面左边界是负数。
        var bounds = FromCard(-1920, 0, 300, 200, 42, 42, -1920, 0, 1920, 1080);

        Assert.Equal(-1920, Value(bounds, "Left"));
        AssertPadding(bounds, 0, 0, 42, 42);
        AssertCardAligned(bounds, -1920, 0, 300, 200);
    }

    private static object FromCard(
        int cardLeft,
        int cardTop,
        int cardWidth,
        int cardHeight,
        int padX,
        int padY,
        int virtualLeft,
        int virtualTop,
        int virtualWidth,
        int virtualHeight)
    {
        var type = FindWidgetsAssembly()
            .GetType("Lumina.Widgets.WidgetBackdropSampler")
            ?? throw new InvalidOperationException("找不到 WidgetBackdropSampler");
        var method = type.GetMethod("FromCard", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new InvalidOperationException("找不到 FromCard");
        return method.Invoke(null,
        [
            cardLeft,
            cardTop,
            cardWidth,
            cardHeight,
            padX,
            padY,
            virtualLeft,
            virtualTop,
            virtualWidth,
            virtualHeight,
        ])!;
    }

    private static Assembly FindWidgetsAssembly()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Lumina.sln")))
            {
                foreach (var config in new[] { "Debug", "Release" })
                {
                    var path = Path.Combine(
                        directory.FullName,
                        "Lumina.Widgets",
                        "bin",
                        config,
                        "net10.0-windows10.0.19041.0",
                        "Lumina.Widgets.dll");
                    if (File.Exists(path))
                    {
                        return Assembly.LoadFrom(path);
                    }
                }
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("找不到 Lumina.Widgets.dll，请先构建解决方案");
    }

    private static int Value(object bounds, string name) =>
        (int)(bounds.GetType().GetProperty(name)?.GetValue(bounds)
            ?? throw new InvalidOperationException($"找不到属性 {name}"));

    private static void AssertPadding(object bounds, int left, int top, int right, int bottom)
    {
        Assert.Equal(left, Value(bounds, "PadLeft"));
        Assert.Equal(top, Value(bounds, "PadTop"));
        Assert.Equal(right, Value(bounds, "PadRight"));
        Assert.Equal(bottom, Value(bounds, "PadBottom"));
    }

    private static void AssertCardAligned(object bounds, int left, int top, int width, int height)
    {
        Assert.Equal(left, Value(bounds, "Left") + Value(bounds, "PadLeft"));
        Assert.Equal(top, Value(bounds, "Top") + Value(bounds, "PadTop"));
        Assert.Equal(
            left + width,
            Value(bounds, "Left") + Value(bounds, "Width") - Value(bounds, "PadRight"));
        Assert.Equal(
            top + height,
            Value(bounds, "Top") + Value(bounds, "Height") - Value(bounds, "PadBottom"));
    }
}
