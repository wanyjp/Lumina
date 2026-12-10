using System.Windows;
using System.Windows.Controls;

namespace Lumina.UI.Wpf.Vault;

/// <summary>
/// 四段密码强度条：编辑窗与详情页共用同一实现，避免两处各写一份。
/// 详情页在未显示密码时传 <c>hidden: true</c>，文案与旧版一致显示「已隐藏」。
/// </summary>
internal sealed class StrengthBar : StackPanel
{
    private readonly Border[] _segments = new Border[4];
    private readonly TextBlock _label;

    public StrengthBar()
    {
        Orientation = Orientation.Horizontal;
        Margin = new Thickness(0, 8, 0, 0);

        for (var index = 0; index < _segments.Length; index++)
        {
            var segment = new Border
            {
                Width = 34,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            segment.SetResourceReference(Border.BackgroundProperty, "Theme.LineBrush");
            _segments[index] = segment;
            Children.Add(segment);
        }

        _label = new TextBlock
        {
            Text = "未设置",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        _label.SetResourceReference(FrameworkElement.StyleProperty, "Theme.Text.Caption");
        Children.Add(_label);
    }

    public void Update(string? password, bool hidden = false) =>
        PasswordStrengthVisuals.Apply(_segments, _label, password, hidden);
}
