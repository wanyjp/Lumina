using Lumina.Services.Widgets;

namespace Lumina.Tests;

/// <summary>
/// 「录屏友好」三档：逐帧捕获必须让组件退出捕获，这个副作用消不掉，
/// 所以档位判定必须明确——尤其是智能档在远程会话里要让位，否则远程协助时用户
/// 完全看不到组件。
/// </summary>
public class GlassCapturePolicyTests
{
    [Theory]
    [InlineData(null, GlassRecordingMode.Smart)]
    [InlineData("", GlassRecordingMode.Smart)]
    [InlineData("smart", GlassRecordingMode.Smart)]
    [InlineData("QUALITY", GlassRecordingMode.Quality)]
    [InlineData(" compatible ", GlassRecordingMode.Compatible)]
    [InlineData("nonsense", GlassRecordingMode.Smart)]
    public void Parse_falls_back_to_smart(string? raw, GlassRecordingMode expected)
    {
        Assert.Equal(expected, GlassCapturePolicy.Parse(raw));
    }

    [Theory]
    [InlineData(GlassRecordingMode.Smart)]
    [InlineData(GlassRecordingMode.Quality)]
    [InlineData(GlassRecordingMode.Compatible)]
    public void Keys_round_trip(GlassRecordingMode mode)
    {
        Assert.Equal(mode, GlassCapturePolicy.Parse(GlassCapturePolicy.ToKey(mode)));
    }

    [Fact]
    public void Smart_yields_to_remote_sessions_only()
    {
        Assert.True(GlassCapturePolicy.ShouldUseFrameCapture(GlassRecordingMode.Smart, isRemoteSession: false));
        Assert.False(GlassCapturePolicy.ShouldUseFrameCapture(GlassRecordingMode.Smart, isRemoteSession: true));
    }

    [Fact]
    public void Quality_and_compatible_ignore_the_session_type()
    {
        Assert.True(GlassCapturePolicy.ShouldUseFrameCapture(GlassRecordingMode.Quality, isRemoteSession: true));
        Assert.True(GlassCapturePolicy.ShouldUseFrameCapture(GlassRecordingMode.Quality, isRemoteSession: false));
        Assert.False(GlassCapturePolicy.ShouldUseFrameCapture(GlassRecordingMode.Compatible, isRemoteSession: false));
        Assert.False(GlassCapturePolicy.ShouldUseFrameCapture(GlassRecordingMode.Compatible, isRemoteSession: true));
    }
}
