using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Lumina.Services.Theming;

namespace Lumina.Widgets;

/// <summary>
/// 屏幕像素坐标下的抓屏区域。四个 Pad 是这张图实际包含的外扩边距（像素），
/// 窗口贴到屏幕边缘时会被工作区裁掉：界面层必须按真实边距摆放背景图，
/// 否则会把裁窄的图横向拉满卡片，表现为"到边缘突然变成放大的极度模糊"。
/// </summary>
internal readonly record struct CaptureBounds(
    int Left,
    int Top,
    int Width,
    int Height,
    int PadLeft = 0,
    int PadTop = 0,
    int PadRight = 0,
    int PadBottom = 0);

/// <summary>
/// 组件玻璃层的背景采样器：抓屏、盒式降采样、提色，并判断画面是否变化。
/// 抓屏瞬间把自身窗口标记为“不参与捕获”，避免把组件拍进背景；
/// 降采样交给 GDI 的 HALFTONE 拉伸完成，只有 ~240px 的小图进入托管内存，
/// 因此 5–30fps 采样也不会产生大对象或明显 CPU 占用。
/// </summary>
internal sealed class WidgetBackdropSampler
{
    private const uint SrcCopy = 0x00CC0020;
    private const int Halftone = 4;

    private const uint WdaNone = 0x0;
    private const uint WdaExcludeFromCapture = 0x11;

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    /// <summary>扩散后的目标宽度（像素）：越小越“液态”，但颜色层次会减少。</summary>
    private const int DiffuseWidth = 240;

    /// <summary>单通道累计差值超过该值视为该像素发生了变化。</summary>
    private const int ChangeThreshold = 36;

    /// <summary>
    /// 判定"画面在动"的差异像素占比（千分比）。
    /// 取 1.5% 而不是旧版 3%：旧阈值配合"连续两帧"的判据，最坏要 0.8–1.2 秒才升到 30fps，
    /// 肉眼就是"背景卡住了"。占比达到 <see cref="ImmediatePermille"/> 时单帧即可升频，
    /// 低于它则仍要连续两帧，避免闪烁的光标、跳秒的时钟长期把采样顶在 30fps。
    /// </summary>
    internal const int ChangePermille = 15;

    /// <summary>达到该占比（4%）视为"确定在动"（滚动、视频、切页），单帧直接升频。</summary>
    internal const int ImmediatePermille = 40;

    private byte[] _stage = Array.Empty<byte>();
    private byte[] _pixels = Array.Empty<byte>();
    private byte[] _lastPixels = Array.Empty<byte>();
    private int _frameCount;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr deviceContext,
        ref BitmapInfo info,
        uint usage,
        out IntPtr bits,
        IntPtr section,
        uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr gdiObject);

    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(
        IntPtr destination,
        int destinationX,
        int destinationY,
        int destinationWidth,
        int destinationHeight,
        IntPtr source,
        int sourceX,
        int sourceY,
        int sourceWidth,
        int sourceHeight,
        uint rasterOperation);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr deviceContext, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool SetBrushOrgEx(IntPtr deviceContext, int x, int y, IntPtr previous);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr gdiObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr deviceContext);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    /// <summary>
    /// 最近一次抓屏的结果：默认是降采样 + 提色后的小图；
    /// <c>raw</c> 模式下是原尺寸、未提色的像素（供 GPU 管线二次加工）。
    /// </summary>
    public byte[] Pixels => _lastPixels;

    /// <summary>
    /// 纯几何计算：卡片矩形按四个方向外扩后被虚拟屏幕裁剪的结果。
    /// 独立成方法便于单测边缘/负坐标显示器场景，不依赖 WPF 窗口。
    /// </summary>
    internal static CaptureBounds FromCard(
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
        var cardRight = cardLeft + cardWidth;
        var cardBottom = cardTop + cardHeight;
        var left = Math.Max(virtualLeft, cardLeft - padX);
        var top = Math.Max(virtualTop, cardTop - padY);
        var right = Math.Min(virtualLeft + virtualWidth, cardRight + padX);
        var bottom = Math.Min(virtualTop + virtualHeight, cardBottom + padY);

        return new CaptureBounds(
            left,
            top,
            Math.Max(0, right - left),
            Math.Max(0, bottom - top),
            Math.Max(0, cardLeft - left),
            Math.Max(0, cardTop - top),
            Math.Max(0, right - cardRight),
            Math.Max(0, bottom - cardBottom));
    }

    /// <summary>
    /// 计算卡片四周外扩 <paramref name="padding"/> DIP 的屏幕像素区域（须在 UI 线程调用）。
    /// </summary>
    public static CaptureBounds? Measure(Window window, FrameworkElement card, int padding = 42)
    {
        if (card.ActualWidth < 8 || card.ActualHeight < 8)
        {
            return null;
        }

        Point origin;
        try
        {
            origin = card.PointToScreen(new Point(0, 0));
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        var dpi = VisualTreeHelper.GetDpi(card);
        var width = (int)Math.Ceiling(card.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(card.ActualHeight * dpi.DpiScaleY);
        var padX = (int)Math.Round(padding * dpi.DpiScaleX);
        var padY = (int)Math.Round(padding * dpi.DpiScaleY);

        var virtualLeft = GetSystemMetrics(SmXVirtualScreen);
        var virtualTop = GetSystemMetrics(SmYVirtualScreen);
        var virtualWidth = GetSystemMetrics(SmCxVirtualScreen);
        var virtualHeight = GetSystemMetrics(SmCyVirtualScreen);
        if (virtualWidth <= 0 || virtualHeight <= 0)
        {
            return null;
        }

        var bounds = FromCard(
            (int)Math.Round(origin.X),
            (int)Math.Round(origin.Y),
            width,
            height,
            padX,
            padY,
            virtualLeft,
            virtualTop,
            virtualWidth,
            virtualHeight);
        if (bounds.Width < 8 || bounds.Height < 8)
        {
            return null;
        }

        return bounds;
    }

    /// <summary>
    /// 计算卡片自身的屏幕像素矩形（不含外扩）。着色器用它定位圆角与折射带：
    /// 折射只允许发生在卡片边缘，中心必须保持平直。
    /// </summary>
    public static CaptureBounds? MeasureCard(FrameworkElement card)
    {
        if (card.ActualWidth < 4 || card.ActualHeight < 4)
        {
            return null;
        }

        Point origin;
        try
        {
            origin = card.PointToScreen(new Point(0, 0));
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        var dpi = VisualTreeHelper.GetDpi(card);
        return new CaptureBounds(
            (int)Math.Round(origin.X),
            (int)Math.Round(origin.Y),
            (int)Math.Ceiling(card.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(card.ActualHeight * dpi.DpiScaleY));
    }

    /// <summary>
    /// 抓取指定区域并生成小尺寸背景。可在后台线程调用。
    /// <paramref name="changePermille"/> 表示与上一帧相比差异像素的千分比（0–1000），
    /// 调用方据此决定是立即升频（真实运动）还是要求连续两帧（局部闪烁）。
    /// <paramref name="widthLimit"/> 与烘焙路径共用同一套降采样比例，避免两条路径
    /// 产出不同尺寸的纹理；
    /// <paramref name="raw"/> 为 true 时按原尺寸抓取且不做提色，交给 GPU 管线统一处理
    /// （拖动期间用，保证与 WGC 帧同一套观感）。
    /// </summary>
    public bool TryCapture(
        IntPtr hwnd,
        CaptureBounds bounds,
        out int width,
        out int height,
        out int changePermille,
        int widthLimit = DiffuseWidth,
        bool raw = false)
    {
        width = 0;
        height = 0;
        changePermille = 0;
        if (hwnd == IntPtr.Zero || bounds.Width < 8 || bounds.Height < 8)
        {
            return false;
        }

        var factor = raw
            ? 1
            : Math.Max(1, (int)Math.Round(bounds.Width / (double)Math.Max(48, widthLimit)));
        var targetWidth = Math.Max(4, bounds.Width / factor);
        var targetHeight = Math.Max(4, bounds.Height / factor);
        var bufferSize = targetWidth * targetHeight * 4;
        if (_stage.Length < bufferSize)
        {
            _stage = new byte[bufferSize];
        }

        var screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero)
        {
            return false;
        }

        var memory = IntPtr.Zero;
        var dib = IntPtr.Zero;
        var previous = IntPtr.Zero;
        var captured = false;
        var excluded = false;
        try
        {
            // 实测 GetDC(NULL) + BitBlt 在本机（Win11 26100）仍会把分层窗口拍进去：
            // 导出的烘焙帧里出现组件自己的蓝色卡片与三个按钮，形成自捕获回授，
            // 表现为"背景是白的、组件却是蓝的，而且看不到屏幕背景"。
            // 抓屏期间临时给自身窗口加 WDA_EXCLUDEFROMCAPTURE，让 DWM 在 BitBlt 中跳过它；
            // 抓完立即恢复，避免长期影响录屏可见性。DwmFlush 等一帧合成再取像素。
            excluded = SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture);
            DwmFlush();

            memory = CreateCompatibleDC(screen);
            if (memory == IntPtr.Zero)
            {
                return false;
            }

            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = 40,
                    Width = targetWidth,
                    Height = -targetHeight,
                    Planes = 1,
                    BitCount = 32,
                    Compression = 0,
                },
            };
            dib = CreateDIBSection(screen, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero)
            {
                return false;
            }

            previous = SelectObject(memory, dib);
            SetStretchBltMode(memory, Halftone);
            SetBrushOrgEx(memory, 0, 0, IntPtr.Zero);
            captured = StretchBlt(
                memory,
                0,
                0,
                targetWidth,
                targetHeight,
                screen,
                bounds.Left,
                bounds.Top,
                bounds.Width,
                bounds.Height,
                SrcCopy);
            if (!captured)
            {
                return false;
            }

            Marshal.Copy(bits, _stage, 0, bufferSize);
        }
        finally
        {
            // 无论抓屏成功与否都恢复亲和性；否则窗口会在录屏/远程里持续消失。
            if (excluded)
            {
                SetWindowDisplayAffinity(hwnd, WdaNone);
            }

            if (previous != IntPtr.Zero && memory != IntPtr.Zero)
            {
                SelectObject(memory, previous);
            }

            if (dib != IntPtr.Zero)
            {
                DeleteObject(dib);
            }

            if (memory != IntPtr.Zero)
            {
                DeleteDC(memory);
            }

            ReleaseDC(IntPtr.Zero, screen);
        }

        if (!captured)
        {
            return false;
        }

        width = targetWidth;
        height = targetHeight;

        if (raw)
        {
            // 原尺寸、未提色：饱和度与折射由 GPU 管线统一处理，避免二次提色。
            _lastPixels = _stage;
            changePermille = 0;
            return true;
        }

        changePermille = Enrich(targetWidth, targetHeight, bufferSize);
        _lastPixels = _pixels;
        return true;
    }

    /// <summary>
    /// 对已经缩小到 ~240px 的画面做提色提亮，并与上一帧比对得出差异占比（千分比）。
    /// 只有几万个像素，成本可以忽略。首帧没有可比对象，返回 0。
    /// </summary>
    private int Enrich(int width, int height, int size)
    {
        if (_pixels.Length != size)
        {
            _pixels = new byte[size];
            _frameCount = 0;
        }

        var differing = 0;
        var compared = 0;
        for (var index = 0; index < size; index += 4)
        {
            double blue = _stage[index];
            double green = _stage[index + 1];
            double red = _stage[index + 2];
            var gray = GlassBackdropTone.Gray(blue, green, red);
            var nextBlue = GlassBackdropTone.Apply(blue, gray);
            var nextGreen = GlassBackdropTone.Apply(green, gray);
            var nextRed = GlassBackdropTone.Apply(red, gray);

            if (_frameCount > 0)
            {
                var delta = Math.Abs(nextBlue - _pixels[index])
                    + Math.Abs(nextGreen - _pixels[index + 1])
                    + Math.Abs(nextRed - _pixels[index + 2]);
                if (delta > ChangeThreshold)
                {
                    differing++;
                }

                compared++;
            }

            _pixels[index] = nextBlue;
            _pixels[index + 1] = nextGreen;
            _pixels[index + 2] = nextRed;
            _pixels[index + 3] = 0xFF;
        }

        _frameCount++;

        // 千分比：调用方按幅度分档决定单帧升频还是要求连续两帧。
        return compared == 0 ? 0 : differing * 1000 / compared;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Color;
    }
}
