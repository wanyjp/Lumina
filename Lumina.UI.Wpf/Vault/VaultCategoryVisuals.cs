using System.Windows.Media;
using Lumina.Domain.Enums;

namespace Lumina.UI.Wpf.Vault;

/// <summary>
/// 类别的图标字与配色：选择页与后续可能出现的类别标记共用。
/// 图标用一个汉字而不是图标字体，避免依赖特定字体版本；配色按枚举值稳定循环。
/// </summary>
internal static class VaultCategoryVisuals
{
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0x5B, 0x8D, 0xEF),
        Color.FromRgb(0xE0, 0xA6, 0x3C),
        Color.FromRgb(0x4C, 0xAF, 0x7D),
        Color.FromRgb(0xC7, 0x7D, 0xFF),
        Color.FromRgb(0xE0, 0x6C, 0x75),
        Color.FromRgb(0x45, 0xB8, 0xC4),
        Color.FromRgb(0x8E, 0x9A, 0xAF),
        Color.FromRgb(0xD9, 0x8C, 0x5F),
    ];

    private static readonly Dictionary<VaultCategory, (Brush Background, Brush Foreground)> Cache = [];

    public static string Glyph(VaultCategory category) => category switch
    {
        VaultCategory.Login => "登",
        VaultCategory.SecureNote => "备",
        VaultCategory.BankCard => "卡",
        VaultCategory.Identity => "身",
        VaultCategory.ApiCredential => "接",
        VaultCategory.Document => "文",
        VaultCategory.SshKey => "钥",
        VaultCategory.Membership => "会",
        VaultCategory.CryptoWallet => "包",
        VaultCategory.MedicalRecord => "医",
        VaultCategory.Reward => "奖",
        VaultCategory.Password => "密",
        VaultCategory.OutdoorLicense => "户",
        VaultCategory.Passport => "照",
        VaultCategory.Database => "库",
        VaultCategory.Wifi => "网",
        VaultCategory.Server => "服",
        VaultCategory.Email => "邮",
        VaultCategory.SocialSecurity => "社",
        VaultCategory.SoftwareLicense => "软",
        VaultCategory.BankAccount => "账",
        VaultCategory.DriverLicense => "驾",
        VaultCategory.IdDocument => "证",
        _ => "·",
    };

    public static Brush IconBackground(VaultCategory category) => Get(category).Background;

    public static Brush IconForeground(VaultCategory category) => Get(category).Foreground;

    private static (Brush Background, Brush Foreground) Get(VaultCategory category)
    {
        if (Cache.TryGetValue(category, out var cached))
        {
            return cached;
        }

        var color = Palette[Math.Abs((int)category) % Palette.Length];

        var foreground = new SolidColorBrush(color);
        foreground.Freeze();

        var background = new SolidColorBrush(Color.FromArgb(38, color.R, color.G, color.B));
        background.Freeze();

        var pair = ((Brush)background, (Brush)foreground);
        Cache[category] = pair;
        return pair;
    }
}
