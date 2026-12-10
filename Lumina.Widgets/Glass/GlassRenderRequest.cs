using System.Numerics;
using System.Runtime.InteropServices;

namespace Lumina.Widgets.Glass;

/// <summary>
/// 着色器常量缓冲（<c>b0</c>）。必须与 <c>Shaders/Glass.hlsl</c> 的 <c>cbuffer Params</c> 逐字段对齐：
/// HLSL 按 16 字节寄存器打包，float 不能跨寄存器，所以这里显式排成「4 行 × 4 个 float」，
/// 共 64 字节。改动任何字段都要同步改 HLSL 与单测，否则参数会整体错位且画面表现为花屏。
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct GlassConstants
{
    public Vector2 TargetSize;      // 第 1 行：输出尺寸、裁剪源尺寸
    public Vector2 CropSize;

    public Vector2 CardOffset;      // 第 2 行：卡片左上角（输出像素）、卡片尺寸
    public Vector2 CardSize;

    public float CornerRadius;      // 第 3 行：圆角、折射带宽、最大位移、色散
    public float RefractBand;
    public float RefractStrength;
    public float Chroma;

    public float Saturation;        // 第 4 行：饱和度、高斯方向、抽头间距
    public float BlurDirectionX;
    public float BlurDirectionY;
    public float TapSpacing;

    public float TapCount;          // 第 5 行：实际抽头数、雾化曲线（其余为对齐占位）
    public float FrostLift;
    public float FrostGain;
    public float Padding2;

    public float LightX;            // 第 6 行：光方向（单位向量）、沿边高光强度与宽度
    public float LightY;
    public float EdgeGlow;
    public float EdgeGlowWidth;

    public float EdgeShade;         // 第 7 行：背光侧压暗强度（其余为对齐占位）
    public float Padding3;
    public float Padding4;
    public float Padding5;

    public Vector4 Weights0;        // 第 8–15 行：32 个归一化权重
    public Vector4 Weights1;
    public Vector4 Weights2;
    public Vector4 Weights3;
    public Vector4 Weights4;
    public Vector4 Weights5;
    public Vector4 Weights6;
    public Vector4 Weights7;
}

/// <summary>
/// 一次玻璃烘焙的输入。长度单位统一为**输出纹理像素**（调用方已按 DPI 换算），
/// 避免着色器里再做一次缩放导致两套单位混用。
/// <paramref name="BlurSigma"/> 是目标纹理下的高斯 σ：抽头间距与权重由
/// <see cref="GlassBlurKernel"/> 按它现算，保证间距不超过 0.5σ。
/// </summary>
internal readonly record struct GlassRenderRequest(
    int CropLeft,
    int CropTop,
    int CropWidth,
    int CropHeight,
    int TargetWidth,
    int TargetHeight,
    float CardLeft,
    float CardTop,
    float CardWidth,
    float CardHeight,
    float CornerRadius,
    float RefractBand,
    float RefractStrength,
    float Chroma,
    float Saturation,
    float BlurSigma,
    float EdgeGlow,
    float EdgeGlowWidth,
    float EdgeShade,
    float FrostLift,
    float FrostGain);
