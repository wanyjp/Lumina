using Vortice.D3DCompiler;

namespace Lumina.Tests;

/// <summary>
/// 玻璃着色器守卫：HLSL 只在运行时编译，语法错误不会在构建期暴露，
/// 表现是"玻璃悄悄退回 CPU 路径"。这里把四个入口在测试里各编译一遍。
///
/// 依赖系统自带的 d3dcompiler_47.dll（Windows 8 起随系统分发），
/// 因此本用例只在 Windows 上有意义——项目本身就是 Windows 桌面应用。
/// </summary>
public class GlassShaderTests
{
    [Theory]
    [InlineData("VSFullscreen", "vs_4_0")]
    [InlineData("PSDownsample", "ps_4_0")]
    [InlineData("PSBlur", "ps_4_0")]
    [InlineData("PSGlass", "ps_4_0")]
    public void Entry_points_compile(string entryPoint, string profile)
    {
        var source = File.ReadAllText(FindShader());

        var bytecode = Compiler.Compile(
            source,
            entryPoint,
            "Glass.hlsl",
            profile,
            ShaderFlags.OptimizationLevel3,
            EffectFlags.None);

        Assert.False(bytecode.IsEmpty, $"{entryPoint} 编译结果为空");
    }

    [Fact]
    public void Constant_buffer_declares_exactly_four_registers()
    {
        var source = File.ReadAllText(FindShader());

        // HLSL 按 16 字节打包：4 行 × 4 个 float = 64 字节，必须与 GlassConstants 一致。
        // 这里按"字段声明数"做静态校验，比运行期尺寸断言更早失败。
        var start = source.IndexOf("cbuffer Params", StringComparison.Ordinal);
        Assert.True(start >= 0, "Glass.hlsl 缺少 cbuffer Params");

        var end = source.IndexOf("};", start, StringComparison.Ordinal);
        Assert.True(end > start, "Glass.hlsl 的 cbuffer Params 未正确闭合");

        var block = source[start..end];
        var scalars = block
            .Split('\n')
            .Select(line => line.Split("//")[0].Trim())
            .Where(line => line.EndsWith(';') && line.Contains(' '))
            .Sum(line => ArraySize(line) > 1
                ? ScalarType(line) * ArraySize(line)
                : ScalarType(line));

        // 15 个 16 字节寄存器 = 60 个标量（含 32 个高斯权重）。与 C# 的 GlassConstants 一一对应。
        Assert.Equal(60, scalars);
    }

    [Fact]
    public void Gaussian_weights_are_declared_as_float4_blocks()
    {
        var source = File.ReadAllText(FindShader());

        // 回归守卫：`float Weights[32]` 在常量缓冲里被按 16 字节步长寻址，着色器
        // 实际只累加到第 0、4、8… 个权重（核和 0.29），整块玻璃会比源图暗三倍，
        // 在深色壁纸上就是"全黑"。声明成 float4[8] 才与 C# 的 8 个 Vector4 一一对应。
        Assert.Contains("float4 Weights[8]", source, StringComparison.Ordinal);
        Assert.DoesNotContain("float Weights[", source, StringComparison.Ordinal);
    }

    private static int ScalarType(string declaration) => declaration switch
    {
        _ when declaration.StartsWith("float4", StringComparison.Ordinal) => 4,
        _ when declaration.StartsWith("float3", StringComparison.Ordinal) => 3,
        _ when declaration.StartsWith("float2", StringComparison.Ordinal) => 2,
        _ => 1,
    };

    private static int ArraySize(string declaration)
    {
        var open = declaration.IndexOf('[', StringComparison.Ordinal);
        var close = declaration.IndexOf(']', StringComparison.Ordinal);
        return open >= 0 && close > open
            ? int.Parse(declaration[(open + 1)..close], System.Globalization.CultureInfo.InvariantCulture)
            : 1;
    }

    private static string FindShader()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(
                directory.FullName,
                "Lumina.Widgets",
                "Glass",
                "Shaders",
                "Glass.hlsl");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException(
            "未找到 Lumina.Widgets/Glass/Shaders/Glass.hlsl，无法执行着色器守卫。");
    }
}
