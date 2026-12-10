using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lumina.UI.Wpf.Settings;

/// <summary>
/// 设置页的 ComboBox 弹出层是独立 Popup。内容区滚动时如果下拉仍展开，
/// Popup 会停在原屏幕坐标，与选择框错位；滚动过程中直接收起下拉最稳妥。
/// </summary>
internal static class SettingsDropdownBehavior
{
    public static void CloseOpenDropdowns(DependencyObject root)
    {
        if (root is ComboBox { IsDropDownOpen: true } combo)
        {
            combo.IsDropDownOpen = false;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            CloseOpenDropdowns(VisualTreeHelper.GetChild(root, index));
        }
    }
}
