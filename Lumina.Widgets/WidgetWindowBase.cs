using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Lumina.Domain.Enums;
using Lumina.Services.Contracts;
using Lumina.Services.Theming;
using Lumina.Services.Widgets;
using Lumina.Widgets.Glass;
using Microsoft.Win32;

namespace Lumina.Widgets;

/// <summary>
/// 小组件窗口基类：透明无边框、置顶、整窗/空白区点击穿透、拖动与边缘吸附、
/// 显示器拓扑变化后的位置校正。具体卡片内容由派生窗口实现。
/// </summary>
public abstract class WidgetWindowBase : Window
{
    private const int WmNcHitTest = 0x0084;
    private const int HtTransparent = -1;
    private const double SnapThreshold = 18;

    /// <summary>
    /// 逐帧捕获的输出宽度区间。这里取**原生分辨率**（抓取区宽度 1:1）：
    /// 只要放大比例不是 1，WPF 显示时就要重采样一次，低分辨率放大正是"像素网格/颗粒"的来源。
    /// 参考实现（WindowsLiquidGlass / liquid-glass）也都是在原生分辨率上做高斯。
    /// 上限 900 是为了给 4K/高 DPI 的大组件兜底，避免单帧回读过大。
    /// </summary>
    private const int MinFrameBackdropWidth = 160;

    private const int MaxFrameBackdropWidth = 900;

    /// <summary>输出宽度相对抓取区宽度的比例：1.0 表示不缩放。</summary>
    private const double FrameBackdropScale = 1.0;

    /// <summary>采样模式的小图宽度。</summary>
    private const int SampledBackdropWidth = 240;

    private readonly Action<WidgetState> _stateChanged;
    private readonly Action<WidgetKind> _closed;

    private HwndSource? _source;
    private GlassRefreshScheduler? _glassScheduler;
    private DispatcherTimer? _dragRefreshTimer;
    private readonly WidgetBackdropSampler _glassSampler = new();
    private WgcGlassFrameSource? _frameSource;
    private bool _frameCaptureEnabled;
    private bool _captureBusy;
    private int _changeStreak;
    private int _frameBackdropWidth = 240;
    private bool _glassFallback;
    private byte[]? _lastBackdrop;
    private int _framePending;
    private int _driftFrames;
    private bool _suppressState;
    private bool _disposed;

    protected WidgetWindowBase(
        WidgetState state,
        Action<WidgetState> stateChanged,
        Action<WidgetKind> closed)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(stateChanged);
        ArgumentNullException.ThrowIfNull(closed);

        State = state;
        _stateChanged = stateChanged;
        _closed = closed;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SnapsToDevicePixels = true;

        Left = state.X;
        Top = state.Y;
        Width = state.Width;
        Height = state.Height;
        Opacity = state.Opacity;
        Topmost = state.Topmost;

        SourceInitialized += OnSourceInitialized;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        DpiChanged += OnDpiChanged;
        SizeChanged += OnWindowSizeChanged;
        Loaded += (_, _) =>
        {
            ApplySkin();
            StartWidgetDump();
        };
    }

    public WidgetState State { get; private set; }

    protected abstract FrameworkElement InteractiveElement { get; }

    public void ApplyState(WidgetState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        _suppressState = true;
        try
        {
            State = state;
            Left = state.X;
            Top = state.Y;
            Width = state.Width;
            Height = state.Height;
            Opacity = state.Opacity;
            Topmost = state.Topmost;
        }
        finally
        {
            _suppressState = false;
        }

        ApplySkin();
    }

    /// <summary>内容装载后立即套用当前皮肤，避免首帧出现默认卡片底色。</summary>
    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        ApplySkin();
    }

    private void ApplySkin()
    {
        if (InteractiveElement is not Border card)
        {
            return;
        }

        WidgetSkinVisuals.Apply(card, State.Skin);

        var glass = (Content as IWidgetGlassView)?.GlassSurface;
        if (glass is null)
        {
            return;
        }

        if (SystemParameters.HighContrast
            || State.Skin is not (WidgetSkin.Acrylic or WidgetSkin.LiquidGlass))
        {
            glass.Clear();
            StopGlassSampling();
            StopFrameCapture();
            WidgetGlassCaptureStatus.ReportInactive(State.Kind);
            return;
        }

        glass.ApplySkin(State.Skin);

        // 逐帧捕获（实验）优先；起不来就回到 GDI 采样，功能不降级。
        if (FrameCaptureEnabled)
        {
            if (TryStartBakedCapture())
            {
                // 烘焙结果已带模糊与折射，再叠 BlurEffect 等于模糊两次。
                glass.BlurEnabled = false;

                // 抓屏改由采样节拍驱动（GDI 抓原尺寸 → GPU 烘焙），不再依赖 WGC 推帧。
                StartGlassSampling();
                UpdateFrameRegion();
                return;
            }

            // 启动失败时 TryStartFrameCapture 已记下回退原因，这里不要清掉它。
            glass.BlurEnabled = true;
            _frameSource?.Stop();
            RefreshGlassBackdrop();
            StartGlassSampling();
            return;
        }

        glass.BlurEnabled = true;
        StopFrameCapture();
        WidgetGlassCaptureStatus.ReportInactive(State.Kind);
        RefreshGlassBackdrop();
        StartGlassSampling();
    }

    /// <summary>
    /// 是否用 WGC 逐帧捕获替代 GDI 采样；由总设置的全局开关驱动。
    /// 只有亚克力/液态玻璃会真正用到它。
    /// </summary>
    public bool FrameCaptureEnabled
    {
        get => _frameCaptureEnabled;
        set
        {
            if (_frameCaptureEnabled == value)
            {
                return;
            }

            _frameCaptureEnabled = value;
            if (!_disposed)
            {
                ApplySkin();
            }
        }
    }

    /// <summary>
    /// 启动"GDI 抓屏 + GPU 烘焙"链路：只配置管线，不建立 WGC 会话。
    /// WGC 抓整屏时无法把本进程的分层窗口排除掉（实测会拍成黑块），GDI 可以。
    /// </summary>
    private bool TryStartBakedCapture()
    {
        if (_disposed || InteractiveElement is not Border card)
        {
            return false;
        }

        var bounds = WidgetBackdropSampler.Measure(this, card);
        var cardBounds = WidgetBackdropSampler.MeasureCard(card);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (bounds is null || cardBounds is null || hwnd == IntPtr.Zero)
        {
            return false;
        }

        _frameSource ??= new WgcGlassFrameSource();
        var dpi = VisualTreeHelper.GetDpi(card);
        var material = GlassMaterialTokens.For(State.Skin);
        _frameBackdropWidth = Math.Clamp(
            (int)Math.Round(bounds.Value.Width * FrameBackdropScale),
            MinFrameBackdropWidth,
            MaxFrameBackdropWidth);

        var configured = _frameSource.ConfigureBake(
            hwnd,
            bounds.Value,
            cardBounds.Value,
            _frameBackdropWidth,
            material,
            DesignTokens.RadiusLarge * dpi.DpiScaleX);

        if (configured)
        {
            WidgetGlassCaptureStatus.ReportActive(State.Kind);
        }
        else
        {
            WidgetGlassCaptureStatus.ReportFallback(
                State.Kind,
                _frameSource.FailureReason ?? "玻璃管线启动失败");
        }

        return configured;
    }

    private bool TryStartFrameCapture()
    {
        if (_disposed || InteractiveElement is not Border card)
        {
            return false;
        }

        if (_frameSource is { IsRunning: true })
        {
            return true;
        }

        var bounds = WidgetBackdropSampler.Measure(this, card);
        var cardBounds = WidgetBackdropSampler.MeasureCard(card);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (bounds is null || cardBounds is null || hwnd == IntPtr.Zero)
        {
            return false;
        }

        if (_frameSource is null)
        {
            var source = new WgcGlassFrameSource();
            source.FrameArrived += OnGlassFrame;
            source.Failed += OnFrameSourceFailed;
            _frameSource = source;
        }

        // 圆角与折射参数按 DPI 换算到屏幕像素：着色器只在卡片边缘做弯光，
        // 圆角半径算错会直接表现为"折射带跑偏"。
        var dpi = VisualTreeHelper.GetDpi(card);
        var material = GlassMaterialTokens.For(State.Skin);
        _frameBackdropWidth = Math.Clamp(
            (int)Math.Round(bounds.Value.Width * FrameBackdropScale),
            MinFrameBackdropWidth,
            MaxFrameBackdropWidth);

        var started = _frameSource.Start(
            hwnd,
            bounds.Value,
            cardBounds.Value,
            _frameBackdropWidth,
            material,
            DesignTokens.RadiusLarge * dpi.DpiScaleX);
        if (started)
        {
            WidgetGlassCaptureStatus.ReportActive(State.Kind);
        }
        else
        {
            WidgetGlassCaptureStatus.ReportFallback(
                State.Kind,
                _frameSource.FailureReason ?? "捕获启动失败");
        }

        return started;
    }

    private void StopFrameCapture()
    {
        _frameSource?.Stop();
        // 会话换了、组件挪了：清掉比较基准，下一帧必须重新上传。
        _lastBackdrop = null;
    }

    private void OnFrameSourceFailed()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed)
            {
                return;
            }

            var reason = _frameSource?.FailureReason ?? "捕获会话已中断";
            StopFrameCapture();
            WidgetGlassCaptureStatus.ReportFallback(State.Kind, reason);
            if (!SystemParameters.HighContrast
                && State.Skin is WidgetSkin.Acrylic or WidgetSkin.LiquidGlass)
            {
                if (Content is IWidgetGlassView view)
                {
                    view.GlassSurface.BlurEnabled = true;
                }

                StartGlassSampling();
                RefreshGlassBackdrop();
            }
        }));
    }

    /// <summary>逐帧帧到达：拷贝一份再交给界面线程，避免与下一帧写入竞争。</summary>
    private void OnGlassFrame(byte[] pixels, int width, int height)
    {
        if (_disposed || width <= 0 || height <= 0)
        {
            return;
        }

        var length = width * height * 4;
        if (pixels.Length < length)
        {
            return;
        }

        // 与上一张上传过的图比较：几乎没变就不上传。上传会触发一次整窗软件合成，
        // 桌面轻微变化（光标、光标闪烁、局部动画）不值得为它付这个代价。
        if (ShouldSkipUpload(pixels, length))
        {
            GlassFrameStatistics.Record("skip", 0);
            return;
        }

        // 上一帧还没被界面线程消费掉：直接丢这一帧，比排队或再拷一次都便宜。
        // 这也是"回读少一次拷贝"的前提——不再复制，就必须保证缓冲不会被提前覆盖。
        if (Interlocked.Exchange(ref _framePending, 1) == 1)
        {
            GlassFrameStatistics.Record("skip", 0);
            return;
        }

        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (_disposed)
                    {
                        return;
                    }

                    var uploadStarted = Stopwatch.GetTimestamp();
                    try
                    {
                        (Content as IWidgetGlassView)?.GlassSurface
                            .SetBackdrop(pixels, width, height, State.Skin);
                        RememberBackdrop(pixels, length);
                    }
                    finally
                    {
                        GlassFrameStatistics.Record("upload", Stopwatch.GetElapsedTime(uploadStarted).TotalMilliseconds);
                        Volatile.Write(ref _framePending, 0);
                    }
                }
                finally
                {
                    if (Volatile.Read(ref _framePending) == 1)
                    {
                        Volatile.Write(ref _framePending, 0);
                    }
                }
            }));
        }
        catch (TaskCanceledException)
        {
            Volatile.Write(ref _framePending, 0);
        }
    }

    /// <summary>组件移动/换屏后同步裁剪区域；跨显示器时重建会话。</summary>
    private void UpdateFrameRegion(bool refreshBackdrop = true)
    {
        if (_frameSource is not { IsRunning: true } || InteractiveElement is not Border card)
        {
            return;
        }

        var bounds = WidgetBackdropSampler.Measure(this, card);
        var cardBounds = WidgetBackdropSampler.MeasureCard(card);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (bounds is null
            || cardBounds is null
            || hwnd == IntPtr.Zero
            || !_frameSource.TryUpdateRegion(hwnd, bounds.Value, cardBounds.Value))
        {
            // 区域同步失败（跨屏、会话失效）时回到 CPU 采样，绝不重新拉起 WGC 会话：
            // WGC 会看到本进程的分层窗口，卡片区固定是黑块。
            StopFrameCapture();
            if (Content is IWidgetGlassView view)
            {
                view.GlassSurface.BlurEnabled = true;
            }

            StartGlassSampling();
            RefreshGlassBackdrop();
            return;
        }

        // 逐帧捕获只在画面内容变化时推帧，位置刚变时必须补一帧，
        // 否则玻璃会停在上一个位置的画面上等下一次内容变化。
        if (refreshBackdrop)
        {
            if (!_frameSource.IsBaked || !TryRefreshBakedFromCapture(_frameSource))
            {
                RefreshGlassBackdrop();
            }
        }
    }

    /// <summary>
    /// 抓取卡片背后的桌面画面并交给模糊层；失败时回退为不透明卡面。
    /// 抓屏与降采样在后台线程完成，界面线程只做一次像素上传，
    /// 因此 30fps 的高频采样也不会卡住拖动。背景帧比对发现画面在动时，
    /// 会通知调度器把节拍抬到高频。
    /// </summary>
    public void RefreshGlassBackdrop(bool force = false)
    {
        if (_disposed || !IsVisible)
        {
            return;
        }

        // 管线可用时统一走 "GDI 抓原尺寸 → GPU 烘焙"：静止与拖动同一条链路，
        // 观感一致，也不会出现 WGC 拍到自己导致的黑块。
        if (_frameSource is { IsBaked: true } baked && TryRefreshBakedFromCapture(baked))
        {
            return;
        }

        if (InteractiveElement is not Border card)
        {
            return;
        }

        var glass = (Content as IWidgetGlassView)?.GlassSurface;
        if (glass is null)
        {
            return;
        }

        if (SystemParameters.HighContrast
            || State.Skin is not (WidgetSkin.Acrylic or WidgetSkin.LiquidGlass))
        {
            glass.Clear();
            return;
        }

        var bounds = WidgetBackdropSampler.Measure(this, card);
        if (bounds is null || _captureBusy)
        {
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        // 只在上一帧抓屏失败后恢复皮肤底色，避免每帧重复设置资源。
        if (_glassFallback)
        {
            WidgetSkinVisuals.Apply(card, State.Skin);
            _glassFallback = false;
        }

        _captureBusy = true;
        var sampler = _glassSampler;
        var area = bounds.Value;
        var skin = State.Skin;
        var capturePadding = CapturePaddingDip(area, card);

        // 逐帧会话运行期间：GDI 只作为拖动时的补充，输出尺寸与 WGC 对齐，
        // 并且抓屏后仍保持“不参与捕获”，避免下一帧把组件自己拍进去。
        var frameCapture = _frameSource is { IsRunning: true };
        var widthLimit = frameCapture ? _frameBackdropWidth : SampledBackdropWidth;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var captured = false;
            var width = 0;
            var height = 0;
            var changePermille = 0;
            try
            {
                captured = sampler.TryCapture(
                    hwnd,
                    area,
                    out width,
                    out height,
                    out changePermille,
                    widthLimit);
            }
            catch (ExternalException)
            {
                captured = false;
            }

            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _captureBusy = false;
                    if (_disposed)
                    {
                        return;
                    }

                    try
                    {
                        ApplyCapturedBackdrop(captured, width, height, changePermille, force, glass, sampler, skin, capturePadding);
                    }
                    catch (Exception)
                    {
                        // 退出期界面资源已释放：不得让异常从调度回调逃出。
                    }
                }));
            }
            catch (Exception ex) when (ex is TaskCanceledException or InvalidOperationException)
            {
                // 调度器已关闭：复位忙标志，避免玻璃采样永久停摆。
                _captureBusy = false;
            }
        });
    }

    /// <summary>
    /// 应用一帧抓屏结果。<paramref name="changePermille"/> 是差异占比（千分比），
    /// 按幅度分两档决定升频：大面积变化（滚动/视频/切页，≥4%）单帧立即升频；
    /// 小面积变化（闪烁光标、跳秒时钟，1.5%–4%）仍要连续两帧，避免长期顶在 30fps 耗电。
    /// </summary>
    private void ApplyCapturedBackdrop(
        bool captured,
        int width,
        int height,
        int changePermille,
        bool force,
        WidgetGlassSurface glass,
        WidgetBackdropSampler sampler,
        WidgetSkin skin,
        Thickness capturePadding)
    {
        if (captured)
        {
            // 画面没变就不重复上传纹理，静止时只花一次缩小与比对的成本；
            // 拖动时位置在变，即使像素差异低于阈值也必须刷新。
            if (changePermille > 0 || force || !glass.HasFrame)
            {
                var uploadStarted = Stopwatch.GetTimestamp();
                glass.SetBackdrop(sampler.Pixels, width, height, skin, capturePadding);
                GlassFrameStatistics.Record("upload", Stopwatch.GetElapsedTime(uploadStarted).TotalMilliseconds);
            }

            if (changePermille >= WidgetBackdropSampler.ImmediatePermille)
            {
                _changeStreak = 0;
                _glassScheduler?.NotifyActivity();
            }
            else if (changePermille >= WidgetBackdropSampler.ChangePermille)
            {
                _changeStreak++;
                if (_changeStreak >= 2)
                {
                    _glassScheduler?.NotifyActivity();
                }
            }
            else
            {
                _changeStreak = 0;
            }

            return;
        }

        glass.Clear();
        _changeStreak = 0;
        _glassFallback = true;
        if (InteractiveElement is Border current)
        {
            WidgetSkinVisuals.ApplyFallback(current);
        }
    }

    /// <summary>
    /// 与上一张已上传的图做稀疏比较，决定这一帧要不要上传。
    ///
    /// 三条规则：
    /// ① 采样点完全没变 → 跳过（真正的静止，跳多久都安全）；
    /// ② 变化点少于 1% → 视为"噪声级变化"，先记一次漂移；
    /// ③ 漂移累计 6 帧（约 200ms）→ 强制上传一次。
    /// 第 ③ 条是必须的：渐变画面（视频淡入、壁纸缓慢过渡）每帧只差一点点，
    /// 只按单帧阈值判断会永远跳过，玻璃就冻在那儿了。
    /// </summary>
    private bool ShouldSkipUpload(byte[] pixels, int length)
    {
        var previous = _lastBackdrop;
        if (previous is null || previous.Length != length)
        {
            return false;
        }

        // 质数步长取样，避免采样点与行宽对齐后整列落空。
        const int stride = 131 * 4;
        var sampled = 0;
        var changed = 0;
        for (var i = 0; i + 2 < length; i += stride)
        {
            sampled++;
            if (Math.Abs(pixels[i] - previous[i]) > 3
                || Math.Abs(pixels[i + 1] - previous[i + 1]) > 3
                || Math.Abs(pixels[i + 2] - previous[i + 2]) > 3)
            {
                changed++;
            }
        }

        if (sampled == 0)
        {
            return false;
        }

        if (changed == 0)
        {
            _driftFrames = 0;
            return true;
        }

        if (changed * 100 < sampled)
        {
            _driftFrames++;
            return _driftFrames < 6;
        }

        _driftFrames = 0;
        return false;
    }

    private void RememberBackdrop(byte[] pixels, int length)
    {
        if (_lastBackdrop is null || _lastBackdrop.Length != length)
        {
            _lastBackdrop = new byte[length];
        }

        Buffer.BlockCopy(pixels, 0, _lastBackdrop, 0, length);
    }

    /// <summary>
    /// 调试用：LUMINA_DUMP_WIDGET=1 时把组件自身的可视树渲染成 PNG（灰底合成，便于看透明区）。
    /// 与截屏 API 无关，纯 WPF 渲染，不触发任何安全限制。
    /// </summary>
    private DispatcherTimer? _dumpTimer;
    private int _dumpIndex;

    private void StartWidgetDump()
    {
        if (Environment.GetEnvironmentVariable("LUMINA_DUMP_WIDGET") != "1" || _dumpTimer is not null)
        {
            return;
        }

        _dumpTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(3),
        };
        _dumpTimer.Tick += (_, _) =>
        {
            try
            {
                DumpWidgetPng();
            }
            catch (Exception)
            {
                // 诊断用途。
            }
        };
        _dumpTimer.Start();

    }

    private void DumpWidgetPng()
    {
        if (!IsVisible || ActualWidth < 8 || ActualHeight < 8)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var width = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        var bitmap = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);

        // 先铺中灰：组件的透明区域在 PNG 里需要可见，否则看起来像"全黑"。
        var backdrop = new DrawingVisual();
        using (var context = backdrop.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)), null, new Rect(0, 0, ActualWidth, ActualHeight));
        }

        bitmap.Render(backdrop);
        bitmap.Render(this);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        _dumpIndex++;
        var path = Path.Combine(Path.GetTempPath(), $"lumina-widget-{State.Kind}-{_dumpIndex:D3}.png");
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private void StartDragRefresh()
    {
        if (_disposed)
        {
            return;
        }

        if (_dragRefreshTimer is null)
        {
            _dragRefreshTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(33),
            };
            _dragRefreshTimer.Tick += (_, _) => RefreshWhileDragging();
        }

        if (!_dragRefreshTimer.IsEnabled)
        {
            _dragRefreshTimer.Start();
        }
    }

    private void StopDragRefresh() => _dragRefreshTimer?.Stop();

    /// <summary>把抓屏区域实际保留的外扩像素换算回 WPF 设备无关单位。</summary>
    private static Thickness CapturePaddingDip(CaptureBounds bounds, FrameworkElement card)
    {
        var dpi = VisualTreeHelper.GetDpi(card);
        return new Thickness(
            bounds.PadLeft / dpi.DpiScaleX,
            bounds.PadTop / dpi.DpiScaleY,
            bounds.PadRight / dpi.DpiScaleX,
            bounds.PadBottom / dpi.DpiScaleY);
    }

    /// <summary>诊断：源图里卡片矩形的平均亮度，用来区分"抓屏就是黑"与"管线输出黑"。</summary>
    private static double CardMean(byte[] pixels, int width, int height, CaptureBounds area, CaptureBounds card)
    {
        var left = Math.Clamp(card.Left - area.Left, 0, width - 1);
        var top = Math.Clamp(card.Top - area.Top, 0, height - 1);
        var right = Math.Clamp(left + card.Width, left + 1, width);
        var bottom = Math.Clamp(top + card.Height, top + 1, height);
        var stepX = Math.Max(1, (right - left) / 40);
        var stepY = Math.Max(1, (bottom - top) / 40);
        var sum = 0.0;
        var count = 0;
        for (var y = top; y < bottom; y += stepY)
        {
            var row = y * width * 4;
            for (var x = left; x < right; x += stepX)
            {
                var i = row + (x * 4);
                if (i + 2 >= pixels.Length)
                {
                    continue;
                }

                sum += (0.114 * pixels[i]) + (0.587 * pixels[i + 1]) + (0.299 * pixels[i + 2]);
                count++;
            }
        }

        return count == 0 ? 0 : sum / count;
    }

    /// <summary>
    /// 拖动中的一次刷新：先同步裁剪区域；GPU 烘焙可用时把 GDI 抓到的原尺寸像素
    /// 交给同一条管线，保证拖动与静止是同一套观感（否则拖动时是清晰未模糊的放大图，
    /// 边拖边闪），只有管线不可用时才退回原来的小图路径。
    /// </summary>
    private void RefreshWhileDragging()
    {
        if (_disposed)
        {
            return;
        }

        if (_frameSource is { IsRunning: true } source)
        {
            UpdateFrameRegion(refreshBackdrop: false);
            if (source.IsBaked && TryRefreshBakedFromCapture(source))
            {
                return;
            }
        }

        RefreshGlassBackdrop(force: true);
    }

    /// <summary>
    /// 无关位置的"补一帧"链路：GDI 抓原尺寸 → GPU 管线 → 上传纹理。
    /// 拖动中每 33ms 调用一次，松手与位置校正时各调用一次；
    /// 与 <see cref="RefreshGlassBackdrop"/> 共用 <c>_captureBusy</c>，两者不会并发。
    /// </summary>
    private bool TryRefreshBakedFromCapture(WgcGlassFrameSource source)
    {
        if (InteractiveElement is not Border card || _captureBusy)
        {
            return false;
        }

        var bounds = WidgetBackdropSampler.Measure(this, card);
        var cardRect = WidgetBackdropSampler.MeasureCard(card);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (bounds is null || cardRect is null || hwnd == IntPtr.Zero)
        {
            return false;
        }

        _captureBusy = true;
        var sampler = _glassSampler;
        var area = bounds.Value;
        var cardArea = cardRect.Value;
        var skin = State.Skin;
        var capturePadding = CapturePaddingDip(area, card);

        ThreadPool.QueueUserWorkItem(state =>
        {
            byte[]? copy = null;
            var length = 0;
            var width = 0;
            var height = 0;

            try
            {
                // 原尺寸抓取：管线的降采样与模糊都按屏幕像素工作，提前缩小会二次损失信息。
                var captured = sampler.TryCapture(
                        hwnd,
                        area,
                        out var capturedWidth,
                        out var capturedHeight,
                        out _,
                        area.Width,
                        raw: true);
                var cardMean = captured
                    ? CardMean(sampler.Pixels, capturedWidth, capturedHeight, area, cardArea)
                    : 0;
                var cropMean = captured
                    ? CardMean(sampler.Pixels, capturedWidth, capturedHeight, area, area)
                    : 0;
                GlassDiagnostics.Report(
                    $"gdi capture ok={captured} area=({area.Left},{area.Top},{area.Width},{area.Height}) "
                    + $"src={capturedWidth}x{capturedHeight} cardSrcMean={cardMean:F1} cropSrcMean={cropMean:F1}");

                // 自捕获挖洞：卡片区纯黑、周围却正常。这类帧不上屏，交给下一拍重抓；
                // 采样由独立节拍驱动，所以"跳过"不会像丢帧保持那样把画面冻住。
                if (captured && cardMean < 6 && cropMean > 25)
                {
                    GlassFrameStatistics.Record("hole", 0);
                    captured = false;
                }

                if (captured
                    && source.TryBakeFromBytes(
                        sampler.Pixels,
                        capturedWidth,
                        capturedHeight,
                        out var baked,
                        out var bakedWidth,
                        out var bakedHeight))
                {
                    length = bakedWidth * bakedHeight * 4;
                    copy = ArrayPool<byte>.Shared.Rent(length);
                    Buffer.BlockCopy(baked, 0, copy, 0, length);
                    width = bakedWidth;
                    height = bakedHeight;
                }
            }
            catch (ExternalException)
            {
                // 抓屏被系统拒绝：保持上一帧，不要让异常冒到线程池。
            }

            var pending = copy;
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _captureBusy = false;
                    try
                    {
                        if (_disposed || pending is null || width <= 0 || height <= 0)
                        {
                            return;
                        }

                        (Content as IWidgetGlassView)?.GlassSurface
                            .SetBackdrop(pending, width, height, skin, capturePadding);
                    }
                    finally
                    {
                        if (pending is not null)
                        {
                            ArrayPool<byte>.Shared.Return(pending);
                        }
                    }
                }));
            }
            catch (Exception ex) when (ex is TaskCanceledException or InvalidOperationException)
            {
                _captureBusy = false;
                if (pending is not null)
                {
                    ArrayPool<byte>.Shared.Return(pending);
                }
            }
        });

        return true;
    }

    private void StartGlassSampling()
    {
        if (_disposed)
        {
            return;
        }

        _glassScheduler ??= new GlassRefreshScheduler(() => RefreshGlassBackdrop());
        if (!_glassScheduler.IsRunning)
        {
            _glassScheduler.Start();
        }
    }

    private void StopGlassSampling()
    {
        _glassScheduler?.Stop();
        _changeStreak = 0;
    }

    protected void DragByCard()
    {
        StopGlassSampling();

        // 拖动过程中按 33ms 持续采样：逐帧捕获只在画面内容变化时推帧，
        // 组件自己在移动时系统并不会产帧，必须用 GDI 采样补上这一段。
        StartDragRefresh();
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标未按下或窗口状态变化时忽略。
        }
        finally
        {
            StopDragRefresh();
        }

        SnapToEdges();
        _glassScheduler?.NotifyActivity();

        if (_frameSource is { IsRunning: true } source)
        {
            UpdateFrameRegion(refreshBackdrop: false);

            // 松手后同样要走 GPU 烘焙：否则一张 240px 的原图会盖掉烘焙结果，
            // 表现为"松手瞬间变清晰"，之后要等到下一次内容变化才恢复。
            if (source.IsBaked && TryRefreshBakedFromCapture(source))
            {
                return;
            }

            RefreshGlassBackdrop();
            return;
        }

        RefreshGlassBackdrop();
        if (!SystemParameters.HighContrast
            && State.Skin is WidgetSkin.Acrylic or WidgetSkin.LiquidGlass)
        {
            StartGlassSampling();
        }
    }

    protected void SnapToEdges()
    {
        var workArea = WidgetScreen.GetWorkArea(this);
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        var left = Left;
        var top = Top;

        if (Math.Abs(left - workArea.Left) <= SnapThreshold)
        {
            left = workArea.Left;
        }
        else if (Math.Abs(workArea.Right - (left + width)) <= SnapThreshold)
        {
            left = workArea.Right - width;
        }

        if (Math.Abs(top - workArea.Top) <= SnapThreshold)
        {
            top = workArea.Top;
        }
        else if (Math.Abs(workArea.Bottom - (top + height)) <= SnapThreshold)
        {
            top = workArea.Bottom - height;
        }

        if (left != Left || top != Top)
        {
            Left = left;
            Top = top;
        }

        SaveStateFromWindow();
    }

    protected void SaveStateFromWindow()
    {
        if (_suppressState)
        {
            return;
        }

        State = State with
        {
            X = Left,
            Y = Top,
            Width = ActualWidth > 0 ? ActualWidth : Width,
            Height = ActualHeight > 0 ? ActualHeight : Height,
            Opacity = Opacity,
            Topmost = Topmost,
        };
        _stateChanged(State);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _source = (HwndSource)PresentationSource.FromVisual(this)!;
        _source.AddHook(WndProc);
        Dispatcher.BeginInvoke(new Action(ClampToVisibleArea));
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        Dispatcher.BeginInvoke(new Action(ClampToVisibleArea));
    }

    private void OnDpiChanged(object? sender, DpiChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        Dispatcher.BeginInvoke(new Action(ClampToVisibleArea));
    }

    /// <summary>唤醒或显示器配置变化后，由宿主主动把窗口收敛到当前屏幕可见区域。</summary>
    public void ConvergeToVisibleArea() => ClampToVisibleArea();

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed || _suppressState)
        {
            return;
        }

        // 内容驱动的尺寸变化：重新校正位置、抓取新区域的玻璃背景并持久化实际尺寸。
        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                ClampToVisibleArea();
                SaveStateFromWindow();
            }),
            DispatcherPriority.Background);
    }

    private void ClampToVisibleArea()
    {
        if (_disposed)
        {
            return;
        }

        var workArea = WidgetScreen.GetWorkArea(this);
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;

        // 自适应高度的窗口在首帧前可能还没有尺寸，等布局完成后的 SizeChanged 再校正。
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
        {
            return;
        }

        var (left, top) = WidgetPlacement.Clamp(
            Left,
            Top,
            width,
            height,
            new PlacementArea(workArea.Left, workArea.Top, workArea.Width, workArea.Height));

        if (Math.Abs(left - Left) > 0.5 || Math.Abs(top - Top) > 0.5)
        {
            Left = left;
            Top = top;
            SaveStateFromWindow();
        }

        if (_frameSource is { IsRunning: true })
        {
            UpdateFrameRegion();
            RefreshGlassBackdrop();
            return;
        }

        RefreshGlassBackdrop();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmNcHitTest)
        {
            return IntPtr.Zero;
        }

        if (State.ClickThrough)
        {
            handled = true;
            return new IntPtr(HtTransparent);
        }

        try
        {
            var screenX = unchecked((short)(long)lParam);
            var screenY = unchecked((short)(((long)lParam) >> 16));
            var point = PointFromScreen(new Point(screenX, screenY));
            var bounds = InteractiveElement
                .TransformToAncestor(this)
                .TransformBounds(new Rect(InteractiveElement.RenderSize));

            if (!bounds.Contains(point))
            {
                handled = true;
                return new IntPtr(HtTransparent);
            }
        }
        catch (InvalidOperationException)
        {
            // 窗口尚未完成布局时按默认可命中处理。
        }

        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        _disposed = true;
        _glassScheduler?.Dispose();
        _glassScheduler = null;
        _frameSource?.Dispose();
        _frameSource = null;
        _dragRefreshTimer?.Stop();
        _dragRefreshTimer = null;
        WidgetGlassCaptureStatus.ReportInactive(State.Kind);
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        DpiChanged -= OnDpiChanged;

        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }

        _closed(State.Kind);
        base.OnClosed(e);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            Close();
        }
    }
}
