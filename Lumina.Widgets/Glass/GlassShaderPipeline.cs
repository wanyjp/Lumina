using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Lumina.Services.Theming;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Lumina.Widgets.Glass;

/// <summary>
/// 玻璃材质的 GPU 烘焙管线：降采样 → 可分离高斯 → 边缘折射与饱和度补偿，最后回读为 BGRA 位图。
///
/// 为什么放在 GPU：分层窗口的 WPF 合成是软件管线，<c>BlurEffect</c> 会强制该视觉元素走软件光栅化
/// （实测 120fps 场景 961ms/s）。把逐像素运算挪到 GPU 后，CPU 侧只剩一次回读与一次纹理上传。
///
/// 失败策略：<see cref="TryCreate"/> 返回 false 时调用方应回退到原有的 CPU 降采样路径，
/// 观感降一档但不影响功能。
/// </summary>
internal sealed class GlassShaderPipeline : IDisposable
{
    private const string ShaderResourceName = "Lumina.Widgets.Glass.Shaders.Glass.hlsl";
    private const string PixelShaderProfile = "ps_4_0";
    private const string VertexShaderProfile = "vs_4_0";

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11VertexShader _vertexShader;
    private readonly ID3D11PixelShader _downsampleShader;
    private readonly ID3D11PixelShader _blurShader;
    private readonly ID3D11PixelShader _glassShader;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11RasterizerState _rasterizer;
    private readonly ID3D11Buffer _constants;

    private ID3D11Texture2D? _crop;
    private ID3D11ShaderResourceView? _cropView;
    private ID3D11Texture2D? _down;
    private ID3D11RenderTargetView? _downTarget;
    private ID3D11ShaderResourceView? _downView;
    private ID3D11Texture2D? _blurHorizontal;
    private ID3D11RenderTargetView? _blurHorizontalTarget;
    private ID3D11ShaderResourceView? _blurHorizontalView;
    private ID3D11Texture2D? _blurVertical;
    private ID3D11RenderTargetView? _blurVerticalTarget;
    private ID3D11ShaderResourceView? _blurVerticalView;
    private ID3D11Texture2D? _output;
    private ID3D11RenderTargetView? _outputTarget;
    private ID3D11Texture2D? _staging;

    private byte[] _pixels = Array.Empty<byte>();
    private GlassBlurKernel? _kernel;
    private float _kernelSigma = -1f;
    private int _cropWidth;
    private int _cropHeight;
    private int _targetWidth;
    private int _targetHeight;
    private bool _disposed;

    private GlassShaderPipeline(
        ID3D11Device device,
        ID3D11DeviceContext context,
        ID3D11VertexShader vertexShader,
        ID3D11PixelShader downsampleShader,
        ID3D11PixelShader blurShader,
        ID3D11PixelShader glassShader,
        ID3D11SamplerState sampler,
        ID3D11RasterizerState rasterizer,
        ID3D11Buffer constants)
    {
        _device = device;
        _context = context;
        _vertexShader = vertexShader;
        _downsampleShader = downsampleShader;
        _blurShader = blurShader;
        _glassShader = glassShader;
        _sampler = sampler;
        _rasterizer = rasterizer;
        _constants = constants;
    }

    /// <summary>最近一次失败的原因，用于在设置页说明"为什么退回 CPU 采样"。</summary>
    public string? FailureReason { get; private set; }

    public static bool TryCreate(
        ID3D11Device device,
        ID3D11DeviceContext context,
        out GlassShaderPipeline? pipeline,
        out string? failure)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(context);

        pipeline = null;
        failure = null;
        ID3D11VertexShader? vertexShader = null;
        ID3D11PixelShader? downsample = null;
        ID3D11PixelShader? blur = null;
        ID3D11PixelShader? glass = null;
        ID3D11SamplerState? sampler = null;
        ID3D11RasterizerState? rasterizer = null;
        ID3D11Buffer? constants = null;

        try
        {
            // 常量块必须正好 4 个 16 字节寄存器；尺寸对不上说明结构体与 HLSL 已经脱节，
            // 与其让画面花屏，不如当场失败并回退 CPU 路径。
            var constantSize = Marshal.SizeOf<GlassConstants>();
            if (constantSize != 240)
            {
                throw new InvalidOperationException(
                    $"着色器常量块尺寸异常：{constantSize} 字节（应为 240），GlassConstants 与 Glass.hlsl 不一致");
            }

            var source = LoadShaderSource();

            var vsBlob = Compile(source, "VSFullscreen", VertexShaderProfile);
            var downBlob = Compile(source, "PSDownsample", PixelShaderProfile);
            var blurBlob = Compile(source, "PSBlur", PixelShaderProfile);
            var glassBlob = Compile(source, "PSGlass", PixelShaderProfile);

            vertexShader = device.CreateVertexShader(vsBlob);
            downsample = device.CreatePixelShader(downBlob);
            blur = device.CreatePixelShader(blurBlob);
            glass = device.CreatePixelShader(glassBlob);

            sampler = device.CreateSamplerState(SamplerDescription.LinearClamp);
            rasterizer = device.CreateRasterizerState(RasterizerDescription.CullNone);
            constants = device.CreateBuffer(new BufferDescription(
                (uint)Marshal.SizeOf<GlassConstants>(),
                BindFlags.ConstantBuffer,
                ResourceUsage.Dynamic,
                CpuAccessFlags.Write));

            pipeline = new GlassShaderPipeline(
                device,
                context,
                vertexShader,
                downsample,
                blur,
                glass,
                sampler,
                rasterizer,
                constants);
            return true;
        }
        catch (Exception ex)
        {
            // 编译失败、驱动不支持 ps_4_0、d3dcompiler 缺失都会走到这里：整体回退 CPU 路径，
            // 并把原因留给调用方上报设置页（用户能看到"为什么退回采样"）。
            failure = ex.Message;
            vertexShader?.Dispose();
            downsample?.Dispose();
            blur?.Dispose();
            glass?.Dispose();
            sampler?.Dispose();
            rasterizer?.Dispose();
            constants?.Dispose();
            return false;
        }
    }

    /// <summary>
    /// 烘焙一帧。<paramref name="source"/> 是显示器捕获纹理，按 <paramref name="request"/> 的描述裁剪。
    /// 返回的像素缓冲在下次调用前有效，调用方需要自行拷贝。
    /// </summary>
    public bool Render(
        ID3D11Texture2D source,
        in GlassRenderRequest request,
        in GlassMaterial material,
        out byte[] pixels,
        out int width,
        out int height)
    {
        pixels = Array.Empty<byte>();
        width = 0;
        height = 0;

        if (_disposed
            || request.CropWidth < 8
            || request.CropHeight < 8
            || request.TargetWidth < 8
            || request.TargetHeight < 8)
        {
            return false;
        }

        try
        {
            EnsureTargets(request);
            if (_crop is null || _cropView is null
                || _down is null || _downTarget is null || _downView is null
                || _blurHorizontal is null || _blurHorizontalTarget is null || _blurHorizontalView is null
                || _blurVertical is null || _blurVerticalTarget is null || _blurVerticalView is null
                || _output is null || _outputTarget is null
                || _staging is null)
            {
                return false;
            }

            // 1) 把捕获帧的目标区域拷到自有的裁剪纹理，之后所有采样都停留在 GPU 上。
            _context.CopySubresourceRegion(
                _crop,
                0,
                0,
                0,
                0,
                source,
                0,
                new Box(
                    request.CropLeft,
                    request.CropTop,
                    0,
                    request.CropLeft + request.CropWidth,
                    request.CropTop + request.CropHeight,
                    1));

            return RunPasses(request, out pixels, out width, out height);
        }
        catch (Exception ex)
        {
            FailureReason = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 从 CPU 像素烘焙一帧。拖动期间 WGC 不推帧（组件自身被排除，移动不改变捕获内容），
    /// 只能由 GDI 抓一帧；走同一条 GPU 管线，观感才能与静止时一致——
    /// 否则拖动时是"清晰未模糊"，静止时是"烘焙过的模糊"，两者交替就表现为闪烁。
    /// </summary>
    public bool RenderFromBytes(
        byte[] sourcePixels,
        int sourceWidth,
        int sourceHeight,
        in GlassRenderRequest request,
        out byte[] pixels,
        out int width,
        out int height)
    {
        pixels = Array.Empty<byte>();
        width = 0;
        height = 0;

        if (_disposed
            || sourcePixels is null
            || sourceWidth != request.CropWidth
            || sourceHeight != request.CropHeight
            || sourcePixels.Length < sourceWidth * sourceHeight * 4)
        {
            return false;
        }

        try
        {
            EnsureTargets(request);
            if (_crop is null)
            {
                return false;
            }

            UploadCrop(sourcePixels, sourceWidth, sourceHeight);
            return RunPasses(request, out pixels, out width, out height);
        }
        catch (Exception ex)
        {
            FailureReason = ex.Message;
            return false;
        }
    }

    private unsafe void UploadCrop(byte[] pixels, int width, int height)
    {
        if (_crop is null)
        {
            return;
        }

        fixed (byte* pointer = pixels)
        {
            _context.UpdateSubresource(
                _crop,
                0,
                null,
                (IntPtr)pointer,
                (uint)(width * 4),
                (uint)(width * height * 4));
        }
    }

    private bool RunPasses(
        in GlassRenderRequest request,
        out byte[] pixels,
        out int width,
        out int height)
    {
        pixels = Array.Empty<byte>();
        width = 0;
        height = 0;

        if (_cropView is null
            || _down is null || _downTarget is null || _downView is null
            || _blurHorizontal is null || _blurHorizontalTarget is null || _blurHorizontalView is null
            || _blurVertical is null || _blurVerticalTarget is null || _blurVerticalView is null
            || _output is null || _outputTarget is null
            || _staging is null)
        {
            return false;
        }

        var kernel = GetKernel(request.BlurSigma);
        var constants = new GlassConstants
        {
            TargetSize = new Vector2(request.TargetWidth, request.TargetHeight),
            CropSize = new Vector2(request.CropWidth, request.CropHeight),
            CardOffset = new Vector2(request.CardLeft, request.CardTop),
            CardSize = new Vector2(request.CardWidth, request.CardHeight),
            CornerRadius = request.CornerRadius,
            RefractBand = Math.Max(1f, request.RefractBand),
            RefractStrength = Math.Max(0f, request.RefractStrength),
            Chroma = Math.Clamp(request.Chroma, 0f, 0.25f),
            Saturation = Math.Clamp(request.Saturation, 1f, 2.5f),
            TapSpacing = Math.Max(0.5f, kernel.Spacing),
            TapCount = kernel.TapCount,
            FrostLift = Math.Clamp(request.FrostLift, 0f, 0.3f),
            FrostGain = Math.Clamp(request.FrostGain, 0.5f, 1f),
            // 光来自左上（与 WPF 刷子的高光方向一致），屏幕坐标下 +y 朝下。
            LightX = -0.55f,
            LightY = -0.83f,
            EdgeGlow = Math.Clamp(request.EdgeGlow, 0f, 1f),
            EdgeGlowWidth = Math.Max(1f, request.EdgeGlowWidth),
            EdgeShade = Math.Clamp(request.EdgeShade, 0f, 1f),
            Weights0 = PackWeights(kernel.Weights, 0),
            Weights1 = PackWeights(kernel.Weights, 4),
            Weights2 = PackWeights(kernel.Weights, 8),
            Weights3 = PackWeights(kernel.Weights, 12),
            Weights4 = PackWeights(kernel.Weights, 16),
            Weights5 = PackWeights(kernel.Weights, 20),
            Weights6 = PackWeights(kernel.Weights, 24),
            Weights7 = PackWeights(kernel.Weights, 28),
        };

        // 1) 降采样到目标尺寸：2×2 盒式，避免高对比边缘出现摩尔纹。
        Draw(_downTarget, _cropView, _downsampleShader, constants);

        // 2) 可分离高斯：先横向再纵向，σ 固定 6 纹素（见 Glass.hlsl）。
        constants.BlurDirectionX = 1f;
        constants.BlurDirectionY = 0f;
        Draw(_blurHorizontalTarget, _downView, _blurShader, constants);

        constants.BlurDirectionX = 0f;
        constants.BlurDirectionY = 1f;
        Draw(_blurVerticalTarget, _blurHorizontalView, _blurShader, constants);

        // 3) 边缘折射 + 色散 + 饱和度补偿。
        constants.BlurDirectionX = 0f;
        constants.BlurDirectionY = 0f;
        Draw(_outputTarget, _blurVerticalView, _glassShader, constants, _downView);

        // 解绑渲染目标与 SRV：下一帧会把同一张纹理重新绑定为渲染目标，
        // 保留只读视图会与写入视图冲突。空数组重载用来表达"不绑任何目标"。
        _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>(), null);
        _context.PSSetShaderResource(0, null!);
        _context.PSSetShaderResource(1, null!);

        _context.CopyResource(_staging, _output);
        Readback(request.TargetWidth, request.TargetHeight);

        pixels = _pixels;
        width = request.TargetWidth;
        height = request.TargetHeight;
        return true;
    }

    /// <summary>按 σ 取抽头表；σ 只在尺寸/DPI 变化时才变，缓存避免每帧重算 16 次 exp。</summary>
    private GlassBlurKernel GetKernel(float sigma)
    {
        var safe = Math.Max(0.5f, sigma);
        if (_kernel is not null && Math.Abs(_kernelSigma - safe) < 0.01f)
        {
            return _kernel;
        }

        _kernel = GlassBlurKernel.Create(safe);
        _kernelSigma = safe;
        return _kernel;
    }

    private static Vector4 PackWeights(ReadOnlySpan<float> weights, int offset) =>
        new(
            offset < weights.Length ? weights[offset] : 0f,
            offset + 1 < weights.Length ? weights[offset + 1] : 0f,
            offset + 2 < weights.Length ? weights[offset + 2] : 0f,
            offset + 3 < weights.Length ? weights[offset + 3] : 0f);

    private void Draw(
        ID3D11RenderTargetView target,
        ID3D11ShaderResourceView source,
        ID3D11PixelShader shader,
        GlassConstants constants,
        ID3D11ShaderResourceView? secondary = null)
    {
        WriteConstants(constants);

        _context.OMSetRenderTargets(target, null);
        _context.RSSetViewport(0, 0, (float)_targetWidth, (float)_targetHeight);
        _context.RSSetState(_rasterizer);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_vertexShader);
        _context.VSSetConstantBuffer(0, _constants);
        _context.PSSetShader(shader);
        _context.PSSetConstantBuffer(0, _constants);
        _context.PSSetShaderResource(0, source);
        _context.PSSetShaderResource(1, secondary!);
        _context.PSSetSampler(0, _sampler);
        _context.Draw(3, 0);
    }

    private void WriteConstants(GlassConstants constants)
    {
        var mapped = _context.Map(_constants, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        try
        {
            Marshal.StructureToPtr(constants, mapped.DataPointer, false);
        }
        finally
        {
            _context.Unmap(_constants, 0);
        }
    }

    private void Readback(int width, int height)
    {
        var size = width * height * 4;
        if (_pixels.Length != size)
        {
            _pixels = new byte[size];
        }

        if (_staging is null)
        {
            return;
        }

        var mapped = _context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var rowBytes = width * 4;
            if (mapped.RowPitch == rowBytes)
            {
                Marshal.Copy(mapped.DataPointer, _pixels, 0, size);
                return;
            }

            for (var row = 0; row < height; row++)
            {
                var source = IntPtr.Add(mapped.DataPointer, row * (int)mapped.RowPitch);
                Marshal.Copy(source, _pixels, row * rowBytes, rowBytes);
            }
        }
        finally
        {
            _context.Unmap(_staging, 0);
        }
    }

    private void EnsureTargets(in GlassRenderRequest request)
    {
        if (_cropWidth == request.CropWidth
            && _cropHeight == request.CropHeight
            && _targetWidth == request.TargetWidth
            && _targetHeight == request.TargetHeight)
        {
            return;
        }

        ReleaseTargets();

        _crop = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)request.CropWidth,
            Height = (uint)request.CropHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        });
        _cropView = _device.CreateShaderResourceView(_crop);

        _down = CreateRenderTarget(request.TargetWidth, request.TargetHeight);
        _downTarget = _device.CreateRenderTargetView(_down);
        _downView = _device.CreateShaderResourceView(_down);

        _blurHorizontal = CreateRenderTarget(request.TargetWidth, request.TargetHeight);
        _blurHorizontalTarget = _device.CreateRenderTargetView(_blurHorizontal);
        _blurHorizontalView = _device.CreateShaderResourceView(_blurHorizontal);

        _blurVertical = CreateRenderTarget(request.TargetWidth, request.TargetHeight);
        _blurVerticalTarget = _device.CreateRenderTargetView(_blurVertical);
        _blurVerticalView = _device.CreateShaderResourceView(_blurVertical);

        _output = CreateRenderTarget(request.TargetWidth, request.TargetHeight);
        _outputTarget = _device.CreateRenderTargetView(_output);

        _staging = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)request.TargetWidth,
            Height = (uint)request.TargetHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        });

        _cropWidth = request.CropWidth;
        _cropHeight = request.CropHeight;
        _targetWidth = request.TargetWidth;
        _targetHeight = request.TargetHeight;
    }

    private ID3D11Texture2D CreateRenderTarget(int width, int height) => _device.CreateTexture2D(new Texture2DDescription
    {
        Width = (uint)width,
        Height = (uint)height,
        MipLevels = 1,
        ArraySize = 1,
        Format = Format.B8G8R8A8_UNorm,
        SampleDescription = new SampleDescription(1, 0),
        Usage = ResourceUsage.Default,
        BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
        CPUAccessFlags = CpuAccessFlags.None,
        MiscFlags = ResourceOptionFlags.None,
    });

    private void ReleaseTargets()
    {
        _cropView?.Dispose();
        _cropView = null;
        _crop?.Dispose();
        _crop = null;

        _downView?.Dispose();
        _downView = null;
        _downTarget?.Dispose();
        _downTarget = null;
        _down?.Dispose();
        _down = null;

        _blurHorizontalView?.Dispose();
        _blurHorizontalView = null;
        _blurHorizontalTarget?.Dispose();
        _blurHorizontalTarget = null;
        _blurHorizontal?.Dispose();
        _blurHorizontal = null;

        _blurVerticalView?.Dispose();
        _blurVerticalView = null;
        _blurVerticalTarget?.Dispose();
        _blurVerticalTarget = null;
        _blurVertical?.Dispose();
        _blurVertical = null;

        _outputTarget?.Dispose();
        _outputTarget = null;
        _output?.Dispose();
        _output = null;

        _staging?.Dispose();
        _staging = null;

        _cropWidth = 0;
        _cropHeight = 0;
        _targetWidth = 0;
        _targetHeight = 0;
    }

    private static string LoadShaderSource()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(ShaderResourceName)
            ?? throw new InvalidOperationException($"未找到着色器资源 {ShaderResourceName}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static byte[] Compile(string source, string entryPoint, string profile)
    {
        // 参数顺序是（源码, 入口, 源文件名, 编译目标 profile）——文件名在前、profile 在后，
        // 写反会得到 "unrecognized compiler target 'Glass.hlsl'"。
        var bytecode = Compiler.Compile(
            source,
            entryPoint,
            "Glass.hlsl",
            profile,
            ShaderFlags.OptimizationLevel3,
            EffectFlags.None);
        return bytecode.ToArray();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleaseTargets();
        _constants.Dispose();
        _rasterizer.Dispose();
        _sampler.Dispose();
        _glassShader.Dispose();
        _blurShader.Dispose();
        _downsampleShader.Dispose();
        _vertexShader.Dispose();
    }
}
