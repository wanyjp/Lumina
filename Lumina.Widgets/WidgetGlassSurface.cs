using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Lumina.Domain.Enums;
using Lumina.Services.Theming;

namespace Lumina.Widgets;

/// <summary>
/// 组件卡片的实时模糊底层：显示抓屏得到的桌面画面并做高斯模糊，按卡片圆角裁剪。
/// 位于卡片背后，不参与命中测试，因此不影响拖动、点击穿透与圆角。
/// 表面质感由三层叠加：扩散后的背景、极细噪点（磨砂颗粒）与边缘反光。
/// </summary>
public sealed class WidgetGlassSurface : Border
{
    private readonly Grid _root;
    private readonly Viewbox _viewbox;
    private readonly Image _image;
    private readonly BlurEffect _blur;
    private readonly Border _grain;
    private WriteableBitmap? _backdrop;
    private double _clipWidth;
    private double _clipHeight;
    private double _clipRadius;

    public WidgetGlassSurface()
    {
        IsHitTestVisible = false;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        SnapsToDevicePixels = true;

        _blur = new BlurEffect
        {
            Radius = 14,
            KernelType = KernelType.Gaussian,
            RenderingBias = RenderingBias.Performance,
        };

        _image = new Image
        {
            Stretch = Stretch.Fill,
            Effect = _blur,
            IsHitTestVisible = false,
            // 背景位图本身是低分辨率放大显示：关掉像素对齐，避免按物理像素取整后
            // 出现 1px 跳格（拖动或动画时表现为网格感）。
            SnapsToDevicePixels = false,
        };

        // 先在小图上做高斯模糊、再由 Viewbox 放大：分层窗口走软件合成，
        // 模糊代价与像素数成正比，按 240px 原尺寸模糊能省下约三分之二的 CPU。
        // 负边距必须与本次抓屏实际外扩一致；贴到屏幕边缘时外扩会被裁掉，
        // 固定 -42 会把裁窄的图横向放大，表现为边缘处突然过度模糊。
        _viewbox = new Viewbox
        {
            Stretch = Stretch.Fill,
            Child = _image,
            Margin = new Thickness(-42),
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(_viewbox, BitmapScalingMode.Linear);

        // 磨砂颗粒：极低透明度的明暗斑点，避免大面积模糊看起来像纯色块。
        // 用预渲染的噪点位图平铺，避免每帧重新栅格化上千个几何图形。
        // 强度由材质令牌给出（GlassMaterialTokens.NoiseOpacity），两套皮肤只在描边与高光上有差别。
        _grain = new Border
        {
            Background = CreateGrainBrush(),
            IsHitTestVisible = false,
            Opacity = GlassMaterialTokens.For(WidgetSkin.Acrylic).NoiseOpacity,
        };

        _root = new Grid();
        _root.Children.Add(_viewbox);
        _root.Children.Add(_grain);
        Child = _root;

        SizeChanged += (_, _) => UpdateClip();
        Loaded += (_, _) => UpdateClip();
    }

    public bool IsActive => Visibility == Visibility.Visible;

    /// <summary>是否已经有一帧背景可显示（用于跳过重复上传）。</summary>
    public bool HasFrame => _backdrop is not null && Visibility == Visibility.Visible;

    /// <summary>
    /// 逐帧捕获模式下由像素级降采样 + 双线性放大完成柔化，关掉高斯模糊可以省下
    /// 分层窗口软件合成里最贵的一笔开销。
    /// </summary>
    public bool BlurEnabled
    {
        get => _image.Effect is not null;
        set => _image.Effect = value ? _blur : null;
    }

    /// <summary>
    /// 按本次抓屏实际保留的外扩边距摆放背景图（单位 DIP）。
    /// 四周都未被裁剪时等价于构造时的 -42；贴到屏幕边缘时某侧为 0，
    /// 避免把裁窄的图拉伸到卡片尺寸。
    /// </summary>
    public void SetCapturePadding(Thickness paddingDip)
    {
        _viewbox.Margin = new Thickness(
            -Math.Max(0, paddingDip.Left),
            -Math.Max(0, paddingDip.Top),
            -Math.Max(0, paddingDip.Right),
            -Math.Max(0, paddingDip.Bottom));
    }

    /// <summary>应用皮肤对应的模糊半径与磨砂颗粒强度；不改变当前画面。</summary>
    public void ApplySkin(WidgetSkin skin)
    {
        // GPU 烘焙不可用时仍保持两套材质的差异：液态玻璃只做轻模糊，
        // 背景细节必须可辨；亚克力继续用较重的毛玻璃模糊。
        _blur.Radius = skin == WidgetSkin.LiquidGlass ? 5 : 7;

        // 噪点为 0 时直接折叠：WPF 仍会为透明度为 0 的图层生成绘制指令，
        // 每帧白跑一遍没必要。
        var noise = GlassMaterialTokens.For(skin).NoiseOpacity;
        _grain.Opacity = noise;
        _grain.Visibility = noise > 0.001 ? Visibility.Visible : Visibility.Collapsed;

        if (Visibility == Visibility.Visible)
        {
            UpdateClip();
        }
    }

    /// <summary>
    /// 写入一帧背景像素。内部复用同一个 <see cref="WriteableBitmap"/>，
    /// 高频采样时只有像素上传开销，不会每帧分配新的位图。
    /// </summary>
    public void SetBackdrop(
        byte[] pixels,
        int width,
        int height,
        WidgetSkin skin,
        Thickness? capturePaddingDip = null)
    {
        if (pixels is null || width <= 0 || height <= 0 || pixels.Length < width * height * 4)
        {
            Clear();
            return;
        }

        // WGC 帧仍按四周 42 DIP 外扩；GDI/烘焙帧把实际裁剪后的边距传进来。
        SetCapturePadding(capturePaddingDip ?? new Thickness(42));

        if (_backdrop is null
            || _backdrop.PixelWidth != width
            || _backdrop.PixelHeight != height)
        {
            _backdrop = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        }

        // 必须每帧显式绑定：切到不透明/透明时 Clear() 会把 Image.Source 置空，
        // 若只在新建位图时绑定，位图尺寸没变就不会重新挂上，像素写进了无人显示的图，
        // 表现为切回玻璃皮肤后背景清晰、没有模糊层。
        _image.Source = _backdrop;

        ApplySkin(skin);
        _backdrop.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        Visibility = Visibility.Visible;
        UpdateClip();

        // 诊断：这一帧真正贴上去的图是什么亮度/反差。用来区分"图本身黑"与"图没贴上"。
        if (!Lumina.Services.Widgets.GlassDiagnostics.IsEnabled)
        {
            return;
        }

        var stride = Math.Max(4, (width * height / 4096) * 4);
        double sum = 0;
        double sumSq = 0;
        double sumRed = 0;
        double sumGreen = 0;
        double sumBlue = 0;
        var count = 0;
        for (var i = 0; i + 2 < width * height * 4; i += stride)
        {
            double blue = pixels[i];
            double green = pixels[i + 1];
            double red = pixels[i + 2];
            var luma = (0.114 * blue) + (0.587 * green) + (0.299 * red);
            sum += luma;
            sumSq += luma * luma;
            sumRed += red;
            sumGreen += green;
            sumBlue += blue;
            count++;
        }

        var mean = count == 0 ? 0 : sum / count;
        var deviation = count == 0 ? 0 : Math.Sqrt(Math.Max(0, (sumSq / count) - (mean * mean)));
        Lumina.Services.Widgets.GlassDiagnostics.Report(
            $"surface upload {width}x{height} mean={mean:F1} sd={deviation:F1} "
            + $"rgb=({(count == 0 ? 0 : sumRed / count):F0},{(count == 0 ? 0 : sumGreen / count):F0},{(count == 0 ? 0 : sumBlue / count):F0}) "
            + $"blur={(_image.Effect is not null)}");
    }

    public void Clear()
    {
        _image.Source = null;
        _backdrop = null;
        Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// 按圆角裁剪。每帧上传背景都会走这里，尺寸与半径都没变时直接返回，
    /// 避免 30fps 下每帧新建 <see cref="RectangleGeometry"/> 产生无谓的 GC 压力。
    /// </summary>
    private void UpdateClip()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var radius = CornerRadius.TopLeft;
        if (Clip is not null
            && Math.Abs(_clipWidth - ActualWidth) < 0.5
            && Math.Abs(_clipHeight - ActualHeight) < 0.5
            && Math.Abs(_clipRadius - radius) < 0.5)
        {
            return;
        }

        _clipWidth = ActualWidth;
        _clipHeight = ActualHeight;
        _clipRadius = radius;
        Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), radius, radius);
    }

    /// <summary>
    /// 48×48 平铺的噪点笔刷，明暗各半。单像素 Alpha 取 8–18（平均约 5%），
    /// 配合图层透明度 ~0.55 得到约 2.8% 的等效振幅——接近系统亚克力的 2%–4%；
    /// 旧值（4–13 × 0.18 ≈ 0.6%）几乎看不见，磨砂感主要靠它撑起来。
    /// </summary>
    private static Brush CreateGrainBrush()
    {
        const int tile = 48;
        const int stride = tile * 4;
        var pixels = new byte[stride * tile];
        var random = new Random(20261112);
        for (var i = 0; i < tile * tile; i++)
        {
            var alpha = (byte)(8 + random.Next(11));
            var white = random.Next(2) == 0;
            var index = i * 4;
            pixels[index] = white ? (byte)0xFF : (byte)0x00;
            pixels[index + 1] = white ? (byte)0xFF : (byte)0x00;
            pixels[index + 2] = white ? (byte)0xFF : (byte)0x00;
            pixels[index + 3] = alpha;
        }

        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(
            tile,
            tile,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        bitmap.Freeze();

        var grain = new ImageBrush(bitmap)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, tile, tile),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
        grain.Freeze();
        return grain;
    }
}
