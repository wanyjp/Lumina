using Lumina.Domain.Enums;

namespace Lumina.Domain.Vault;

/// <summary>
/// 保险库类别字段目录：定义每个类别显示哪些字段、字段落在哪一列、如何校验。
/// 编辑窗、详情页、类别选择页与保存逻辑都从这里取唯一事实，新增类别只需在此追加定义。
/// 备注类字段不设长度上限：P3 时期的备注没有上限，收紧会让超长旧条目无法再次保存。
/// </summary>
public static class VaultCategorySchema
{
    /// <summary>常用类别：新建条目时的首屏宫格，也是分类栏的前几项。</summary>
    public static IReadOnlyList<VaultCategory> PrimaryCategories { get; } =
    [
        VaultCategory.Login,
        VaultCategory.SecureNote,
        VaultCategory.BankCard,
        VaultCategory.Identity,
        VaultCategory.ApiCredential,
        VaultCategory.Document,
    ];

    /// <summary>其余类别：新建条目的「更多类别」与分类栏后半段。</summary>
    public static IReadOnlyList<VaultCategory> SecondaryCategories { get; } =
    [
        VaultCategory.SshKey,
        VaultCategory.Membership,
        VaultCategory.CryptoWallet,
        VaultCategory.MedicalRecord,
        VaultCategory.Reward,
        VaultCategory.Password,
        VaultCategory.OutdoorLicense,
        VaultCategory.Passport,
        VaultCategory.Database,
        VaultCategory.Wifi,
        VaultCategory.Server,
        VaultCategory.Email,
        VaultCategory.SocialSecurity,
        VaultCategory.SoftwareLicense,
        VaultCategory.BankAccount,
        VaultCategory.DriverLicense,
        VaultCategory.IdDocument,
    ];

    /// <summary>可新建/编辑的条目类别，顺序决定编辑窗下拉、选择页与分类栏。</summary>
    public static IReadOnlyList<VaultCategory> EntryCategories { get; } =
        [.. PrimaryCategories, .. SecondaryCategories];

    /// <summary>分类栏顺序：全部 → 收藏 → 各条目类别。</summary>
    public static IReadOnlyList<VaultCategory> FilterCategories { get; } =
    [
        VaultCategory.All,
        VaultCategory.Favorite,
        .. EntryCategories,
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> LoginFields =
    [
        Field("username", "用户名", VaultFieldSlot.Username),
        Field("password", "密码", VaultFieldSlot.Password, VaultFieldInput.Secret),
        Field("url", "网址", VaultFieldSlot.Url, maxLength: 500, placeholder: "https://example.com"),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> SecureNoteFields =
    [
        Field("note", "内容", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> BankCardFields =
    [
        Field("cardholder", "持卡人", VaultFieldSlot.Username, maxLength: 60),
        Field(
            "cardNumber",
            "卡号",
            input: VaultFieldInput.Secret,
            format: VaultFieldFormat.CardNumber,
            maxLength: 23,
            placeholder: "6222 0000 0000 0000"),
        Field("expiry", "有效期", format: VaultFieldFormat.Expiry, maxLength: 7, placeholder: "MM/YY"),
        Field(
            "securityCode",
            "安全码",
            input: VaultFieldInput.Secret,
            format: VaultFieldFormat.SecurityCode,
            maxLength: 4,
            placeholder: "CVV"),
        Field("pin", "PIN 码", input: VaultFieldInput.Secret, format: VaultFieldFormat.Digits, maxLength: 12),
        Field("url", "银行网址", VaultFieldSlot.Url, maxLength: 500),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> IdentityFields =
    [
        Field("username", "姓名", VaultFieldSlot.Username, maxLength: 60),
        Field("gender", "性别", maxLength: 20, placeholder: "男 / 女 / 其他"),
        Field("birthDate", "出生日期", maxLength: 20, placeholder: "YYYY-MM-DD"),
        Field("phone", "手机", maxLength: 40),
        Field("email", "邮箱", format: VaultFieldFormat.Email, placeholder: "name@example.com"),
        Field("address", "地址", input: VaultFieldInput.Multiline, maxLength: 0),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> ApiCredentialFields =
    [
        Field("username", "Client ID / 账号", VaultFieldSlot.Username),
        Field("apiKey", "API Key", input: VaultFieldInput.Secret, maxLength: 500),
        Field("apiSecret", "API Secret", input: VaultFieldInput.Secret, maxLength: 500),
        Field("environment", "环境", maxLength: 40, placeholder: "生产 / 测试"),
        Field("url", "接口地址", VaultFieldSlot.Url, maxLength: 500),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> DocumentFields =
    [
        Field("username", "文件名", VaultFieldSlot.Username, maxLength: 200),
        Field("location", "存放位置", maxLength: 300, placeholder: "扫描件 / 网盘 / 纸质归档"),
        Field("note", "内容与说明", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> SshKeyFields =
    [
        Field("username", "用户名", VaultFieldSlot.Username),
        Field("url", "主机地址", VaultFieldSlot.Url, maxLength: 500, placeholder: "192.168.1.10"),
        Field("port", "端口", format: VaultFieldFormat.Port, maxLength: 5, placeholder: "22"),
        Field("publicKey", "公钥", input: VaultFieldInput.Multiline, maxLength: 0),
        Field("privateKey", "私钥", input: VaultFieldInput.SecretMultiline, maxLength: 0),
        Field("passphrase", "密码短语", input: VaultFieldInput.Secret),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> MembershipFields =
    [
        Field("username", "会员名称", VaultFieldSlot.Username),
        Field("memberNumber", "会员号", maxLength: 80),
        Field("url", "网站", VaultFieldSlot.Url, maxLength: 500),
        Field("phone", "电话", maxLength: 40),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> CryptoWalletFields =
    [
        Field("username", "钱包地址", VaultFieldSlot.Username, maxLength: 200),
        Field("network", "网络", maxLength: 40, placeholder: "Bitcoin / 以太坊 / Solana"),
        Field("mnemonic", "助记词", input: VaultFieldInput.SecretMultiline, maxLength: 0),
        Field("privateKey", "私钥", input: VaultFieldInput.Secret, maxLength: 500),
        Field("password", "密码", VaultFieldSlot.Password, VaultFieldInput.Secret),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> MedicalRecordFields =
    [
        Field("username", "病患", VaultFieldSlot.Username, maxLength: 60),
        Field("date", "日期", maxLength: 20, placeholder: "YYYY-MM-DD"),
        Field("provider", "医院 / 诊所", maxLength: 200),
        Field("doctor", "医生", maxLength: 60),
        Field("reason", "就诊原因", maxLength: 300, placeholder: "症状、检查、复诊"),
        Field("medications", "药物", input: VaultFieldInput.Multiline, maxLength: 0),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> RewardFields =
    [
        Field("username", "计划名称", VaultFieldSlot.Username),
        Field("memberNumber", "会员号", maxLength: 80),
        Field("points", "积分余额", maxLength: 40),
        Field("url", "网站", VaultFieldSlot.Url, maxLength: 500),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> PasswordFields =
    [
        Field("username", "用户名", VaultFieldSlot.Username),
        Field("password", "密码", VaultFieldSlot.Password, VaultFieldInput.Secret),
        Field("url", "网站", VaultFieldSlot.Url, maxLength: 500),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> OutdoorLicenseFields =
    [
        Field("username", "姓名", VaultFieldSlot.Username, maxLength: 60),
        Field("licenseType", "许可类型", maxLength: 40, placeholder: "狩猎 / 钓鱼 / 露营"),
        Field("number", "许可证号", maxLength: 40),
        Field("validUntil", "有效期至", maxLength: 20, placeholder: "YYYY-MM-DD"),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> PassportFields =
    [
        Field("username", "姓名", VaultFieldSlot.Username, maxLength: 60),
        Field("number", "护照号", input: VaultFieldInput.Secret, maxLength: 40),
        Field("country", "签发国", maxLength: 60),
        Field("birthDate", "出生日期", maxLength: 20, placeholder: "YYYY-MM-DD"),
        Field("validUntil", "有效期至", maxLength: 20, placeholder: "YYYY-MM-DD"),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> DatabaseFields =
    [
        Field("username", "用户名", VaultFieldSlot.Username),
        Field("password", "密码", VaultFieldSlot.Password, VaultFieldInput.Secret),
        Field("url", "主机地址", VaultFieldSlot.Url, maxLength: 500),
        Field("port", "端口", format: VaultFieldFormat.Port, maxLength: 5, placeholder: "3306"),
        Field("engine", "类型", maxLength: 60, placeholder: "MySQL / PostgreSQL / SQL Server"),
        Field("databaseName", "数据库名", maxLength: 120),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> WifiFields =
    [
        Field("username", "网络名称", VaultFieldSlot.Username, maxLength: 64, placeholder: "MyHome-5G"),
        Field("password", "密码", VaultFieldSlot.Password, VaultFieldInput.Secret),
        Field("security", "加密方式", maxLength: 40, placeholder: "WPA2 / WPA3 / 无密码"),
        Field("url", "管理地址", VaultFieldSlot.Url, maxLength: 500, placeholder: "192.168.1.1"),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> ServerFields =
    [
        Field("username", "用户名", VaultFieldSlot.Username),
        Field("password", "密码", VaultFieldSlot.Password, VaultFieldInput.Secret),
        Field("url", "主机地址", VaultFieldSlot.Url, maxLength: 500, placeholder: "192.168.1.10"),
        Field("port", "端口", format: VaultFieldFormat.Port, maxLength: 5, placeholder: "22"),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> EmailFields =
    [
        Field(
            "username",
            "邮箱地址",
            VaultFieldSlot.Username,
            format: VaultFieldFormat.Email,
            placeholder: "name@example.com"),
        Field("password", "密码", VaultFieldSlot.Password, VaultFieldInput.Secret),
        Field("url", "登录网址", VaultFieldSlot.Url, maxLength: 500, placeholder: "https://mail.example.com"),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> SocialSecurityFields =
    [
        Field("username", "姓名", VaultFieldSlot.Username, maxLength: 60),
        Field("number", "号码", input: VaultFieldInput.Secret, maxLength: 40),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> SoftwareLicenseFields =
    [
        Field(
            "username",
            "注册邮箱",
            VaultFieldSlot.Username,
            format: VaultFieldFormat.Email,
            placeholder: "name@example.com"),
        Field("licenseKey", "许可证密钥", input: VaultFieldInput.Secret, maxLength: 500),
        Field("version", "版本", maxLength: 40),
        Field("url", "网站", VaultFieldSlot.Url, maxLength: 500),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> BankAccountFields =
    [
        Field("username", "账户持有人", VaultFieldSlot.Username, maxLength: 80),
        Field("bankName", "银行名称", maxLength: 80),
        Field("accountNumber", "账号", input: VaultFieldInput.Secret, maxLength: 40),
        Field("routingNumber", "分行 / 路由号", maxLength: 40),
        Field("accountType", "账户类型", maxLength: 40, placeholder: "储蓄 / 支票"),
        Field("url", "网站", VaultFieldSlot.Url, maxLength: 500),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> DriverLicenseFields =
    [
        Field("username", "姓名", VaultFieldSlot.Username, maxLength: 60),
        Field("number", "驾照号", input: VaultFieldInput.Secret, maxLength: 40),
        Field("region", "签发地", maxLength: 60),
        Field("validUntil", "有效期至", maxLength: 20, placeholder: "YYYY-MM-DD"),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyList<VaultFieldDefinition> IdDocumentFields =
    [
        Field("holder", "姓名", VaultFieldSlot.Username, maxLength: 60),
        Field("documentType", "证件类型", maxLength: 40, placeholder: "身份证 / 通行证 / 其他"),
        Field("number", "证件号码", input: VaultFieldInput.Secret, maxLength: 40),
        Field("validUntil", "有效期至", maxLength: 20, placeholder: "YYYY-MM-DD"),
        Field("note", "备注", VaultFieldSlot.Note, VaultFieldInput.Multiline, maxLength: 0),
    ];

    private static readonly IReadOnlyDictionary<VaultCategory, IReadOnlyList<VaultFieldDefinition>> FieldsByCategory =
        new Dictionary<VaultCategory, IReadOnlyList<VaultFieldDefinition>>
        {
            [VaultCategory.Login] = LoginFields,
            [VaultCategory.SecureNote] = SecureNoteFields,
            [VaultCategory.BankCard] = BankCardFields,
            [VaultCategory.Identity] = IdentityFields,
            [VaultCategory.ApiCredential] = ApiCredentialFields,
            [VaultCategory.Document] = DocumentFields,
            [VaultCategory.SshKey] = SshKeyFields,
            [VaultCategory.Membership] = MembershipFields,
            [VaultCategory.CryptoWallet] = CryptoWalletFields,
            [VaultCategory.MedicalRecord] = MedicalRecordFields,
            [VaultCategory.Reward] = RewardFields,
            [VaultCategory.Password] = PasswordFields,
            [VaultCategory.OutdoorLicense] = OutdoorLicenseFields,
            [VaultCategory.Passport] = PassportFields,
            [VaultCategory.Database] = DatabaseFields,
            [VaultCategory.Wifi] = WifiFields,
            [VaultCategory.Server] = ServerFields,
            [VaultCategory.Email] = EmailFields,
            [VaultCategory.SocialSecurity] = SocialSecurityFields,
            [VaultCategory.SoftwareLicense] = SoftwareLicenseFields,
            [VaultCategory.BankAccount] = BankAccountFields,
            [VaultCategory.DriverLicense] = DriverLicenseFields,
            [VaultCategory.IdDocument] = IdDocumentFields,
        };

    /// <summary>
    /// 类别字段。筛选值（全部/收藏）不是条目类别，返回登录类字段作为兜底，
    /// 避免调用方为不存在的情况单独分支。
    /// </summary>
    public static IReadOnlyList<VaultFieldDefinition> Fields(VaultCategory category) =>
        FieldsByCategory.TryGetValue(category, out var fields) ? fields : LoginFields;

    public static string DisplayName(VaultCategory category) => category switch
    {
        VaultCategory.All => "全部",
        VaultCategory.Email => "邮箱",
        VaultCategory.BankCard => "银行卡",
        VaultCategory.Wifi => "Wi-Fi",
        VaultCategory.IdDocument => "证件",
        VaultCategory.ApiCredential => "API 凭据",
        VaultCategory.Server => "服务器",
        VaultCategory.SecureNote => "安全笔记",
        VaultCategory.Document => "文档",
        VaultCategory.SshKey => "SSH 密钥",
        VaultCategory.Membership => "会员信息",
        VaultCategory.CryptoWallet => "加密钱包",
        VaultCategory.MedicalRecord => "医疗记录",
        VaultCategory.Reward => "奖励",
        VaultCategory.Password => "密码",
        VaultCategory.OutdoorLicense => "户外许可证",
        VaultCategory.Passport => "护照",
        VaultCategory.Database => "数据库",
        VaultCategory.SocialSecurity => "社会保险号码",
        VaultCategory.SoftwareLicense => "软件许可",
        VaultCategory.BankAccount => "银行账户",
        VaultCategory.DriverLicense => "驾驶执照",
        VaultCategory.Identity => "身份标识",
        VaultCategory.Favorite => "收藏",
        _ => "网站账号",
    };

    /// <summary>核心列的通用标签，用于展示不属于当前类别 schema 的历史字段。</summary>
    public static string SlotLabel(VaultFieldSlot slot) => slot switch
    {
        VaultFieldSlot.Username => "用户名",
        VaultFieldSlot.Password => "密码",
        VaultFieldSlot.Url => "网址",
        VaultFieldSlot.Note => "备注",
        _ => "字段",
    };

    public static VaultFieldDefinition? FindField(VaultCategory category, string key) =>
        Fields(category).FirstOrDefault(field => string.Equals(field.Key, key, StringComparison.Ordinal));

    /// <summary>该类别是否使用某个核心列；用于判断历史数据是否需要额外展示。</summary>
    public static bool UsesSlot(VaultCategory category, VaultFieldSlot slot) =>
        Fields(category).Any(field => field.Slot == slot);

    private static VaultFieldDefinition Field(
        string key,
        string label,
        VaultFieldSlot slot = VaultFieldSlot.Custom,
        VaultFieldInput input = VaultFieldInput.Text,
        VaultFieldFormat format = VaultFieldFormat.None,
        int maxLength = 200,
        string? placeholder = null) => new()
        {
            Key = key,
            Label = label,
            Slot = slot,
            Input = input,
            Format = format,
            MaxLength = maxLength,
            Placeholder = placeholder,
        };
}
