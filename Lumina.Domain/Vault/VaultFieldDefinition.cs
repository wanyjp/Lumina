namespace Lumina.Domain.Vault;

/// <summary>条目字段的录入方式，决定编辑窗使用哪种控件。</summary>
public enum VaultFieldInput
{
    /// <summary>单行文本。</summary>
    Text = 0,

    /// <summary>敏感值：默认遮罩，可逐字段显示。</summary>
    Secret = 1,

    /// <summary>多行文本（备注类）。</summary>
    Multiline = 2,

    /// <summary>多行敏感值（助记词、私钥）：编辑时按多行文本录入，详情页默认遮罩。</summary>
    SecretMultiline = 3,
}

/// <summary>
/// 字段落库位置。核心列沿用 P3-07 的既有列，保证旧条目仍可读取；
/// <see cref="Custom"/> 表示类别专属字段，统一进入加密的 <c>enc_fields</c>。
/// </summary>
public enum VaultFieldSlot
{
    Custom = 0,
    Username = 1,
    Password = 2,
    Url = 3,
    Note = 4,
}

/// <summary>字段格式约束，保存前由 <see cref="VaultFieldValidator"/> 校验。</summary>
public enum VaultFieldFormat
{
    None = 0,
    Email = 1,
    CardNumber = 2,
    Expiry = 3,
    SecurityCode = 4,
    Digits = 5,
    Port = 6,
}

/// <summary>
/// 类别字段定义：一个类别由有序的若干字段描述，编辑窗与详情页都据此渲染，
/// 避免在 UI 中为每个类别重复硬编码标签与控件。
/// </summary>
public sealed record VaultFieldDefinition
{
    /// <summary>稳定键名，类别内唯一；专属字段同时作为加密 JSON 的键。</summary>
    public required string Key { get; init; }

    /// <summary>界面展示名称。</summary>
    public required string Label { get; init; }

    public VaultFieldInput Input { get; init; } = VaultFieldInput.Text;

    public VaultFieldSlot Slot { get; init; } = VaultFieldSlot.Custom;

    public VaultFieldFormat Format { get; init; } = VaultFieldFormat.None;

    /// <summary>输入提示；为空时不显示。</summary>
    public string? Placeholder { get; init; }

    /// <summary>最大字符数，0 表示不限制。</summary>
    public int MaxLength { get; init; } = 200;

    /// <summary>是否为需要遮罩的敏感值。</summary>
    public bool IsSensitive =>
        Input is VaultFieldInput.Secret or VaultFieldInput.SecretMultiline;

    /// <summary>是否按多行控件录入。</summary>
    public bool IsMultiline =>
        Input is VaultFieldInput.Multiline or VaultFieldInput.SecretMultiline;

    /// <summary>是否写入类别专属加密字段。</summary>
    public bool IsCustom => Slot == VaultFieldSlot.Custom;

    /// <summary>是否为密码主字段（提供强度评估与生成器）。</summary>
    public bool IsPrimaryPassword => Slot == VaultFieldSlot.Password;
}

/// <summary>
/// 字段校验：只做「有值时的格式与长度」检查，不强制类别字段必填。
/// 旧条目可能在新增字段上为空，强制必填会让历史数据无法再次保存。
/// </summary>
public static class VaultFieldValidator
{
    public static string? Validate(VaultFieldDefinition field, string? value)
    {
        ArgumentNullException.ThrowIfNull(field);

        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (field.MaxLength > 0 && text.Length > field.MaxLength)
        {
            return $"{field.Label}最多 {field.MaxLength} 个字符。";
        }

        return field.Format switch
        {
            VaultFieldFormat.Email => ValidateEmail(field, text),
            VaultFieldFormat.CardNumber => ValidateCardNumber(field, text),
            VaultFieldFormat.Expiry => ValidateExpiry(field, text),
            VaultFieldFormat.SecurityCode => ValidateSecurityCode(field, text),
            VaultFieldFormat.Digits => IsDigits(text) ? null : $"{field.Label}只能包含数字。",
            VaultFieldFormat.Port => ValidatePort(field, text),
            _ => null,
        };
    }

    private static string? ValidateEmail(VaultFieldDefinition field, string text)
    {
        var at = text.IndexOf('@');
        if (at <= 0
            || at != text.LastIndexOf('@')
            || at == text.Length - 1
            || text.Any(char.IsWhiteSpace))
        {
            return $"{field.Label}不是有效的邮箱地址。";
        }

        var domain = text[(at + 1)..];
        return domain.Contains('.')
               && !domain.StartsWith('.')
               && !domain.EndsWith('.')
            ? null
            : $"{field.Label}不是有效的邮箱地址。";
    }

    private static string? ValidateCardNumber(VaultFieldDefinition field, string text)
    {
        var digits = 0;
        foreach (var ch in text)
        {
            if (char.IsAsciiDigit(ch))
            {
                digits++;
            }
            else if (ch is not (' ' or '-'))
            {
                return $"{field.Label}只能包含数字、空格或短横线。";
            }
        }

        return digits is >= 12 and <= 19
            ? null
            : $"{field.Label}应为 12–19 位数字。";
    }

    private static string? ValidateExpiry(VaultFieldDefinition field, string text)
    {
        var parts = text.Split('/');
        if (parts.Length != 2
            || !int.TryParse(parts[0], out var month)
            || month is < 1 or > 12
            || parts[1].Length is not (2 or 4)
            || !IsDigits(parts[1]))
        {
            return $"{field.Label}格式应为 MM/YY。";
        }

        return null;
    }

    private static string? ValidateSecurityCode(VaultFieldDefinition field, string text) =>
        text.Length is >= 3 and <= 4 && IsDigits(text)
            ? null
            : $"{field.Label}应为 3–4 位数字。";

    private static string? ValidatePort(VaultFieldDefinition field, string text) =>
        int.TryParse(text, out var port) && port is >= 1 and <= 65535
            ? null
            : $"{field.Label}范围为 1–65535。";

    private static bool IsDigits(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);
}
