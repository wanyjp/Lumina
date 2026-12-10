using System.Security.Cryptography;
using System.Text;
using Lumina.Data.Migrations;
using Lumina.Data.Vault;
using Lumina.Domain.Enums;
using Lumina.Domain.Models;
using Lumina.Domain.Vault;
using Lumina.Services.Vault;

namespace Lumina.Tests;

/// <summary>
/// 保险库类别功能验收：schema 完整性、类别专属字段加密往返、主密码轮换、
/// 格式校验与升级前的旧条目兼容。
/// </summary>
public class VaultCategoryTests
{
    private const string Password = "Lumina#2026";
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 10, 0, 0, TimeSpan.FromHours(8));

    private static VaultService CreateService(TemporaryDataRoot temp) =>
        new(
            new VaultRepository(temp.Database),
            new Pbkdf2CryptoProvider(iterations: 1_000),
            new PassThroughProtector(),
            () => Now);

    private static Dictionary<string, string> CardFields() => new(StringComparer.Ordinal)
    {
        ["cardNumber"] = "6222 0000 1111 2222",
        ["expiry"] = "08/29",
        ["securityCode"] = "123",
        ["pin"] = "6688",
    };

    [Fact]
    public void Schema_defines_fields_for_every_entry_category()
    {
        Assert.Contains(VaultCategory.All, VaultCategorySchema.FilterCategories);
        Assert.Contains(VaultCategory.Favorite, VaultCategorySchema.FilterCategories);
        Assert.Equal(
            VaultCategorySchema.EntryCategories.Count + 2,
            VaultCategorySchema.FilterCategories.Count);
        Assert.Equal(
            VaultCategorySchema.EntryCategories.Count,
            VaultCategorySchema.PrimaryCategories
                .Concat(VaultCategorySchema.SecondaryCategories)
                .Distinct()
                .Count());

        foreach (var category in VaultCategorySchema.EntryCategories)
        {
            var fields = VaultCategorySchema.Fields(category);
            Assert.NotEmpty(fields);
            Assert.Equal(
                fields.Count,
                fields.Select(field => field.Key).Distinct(StringComparer.Ordinal).Count());
            Assert.All(fields, field => Assert.False(string.IsNullOrWhiteSpace(field.Label)));
            Assert.NotEqual(category.ToString(), VaultCategorySchema.DisplayName(category));
        }
    }

    [Fact]
    public async Task Every_category_roundtrips_through_storage()
    {
        using var temp = new TemporaryDataRoot();
        temp.Initialize();
        using var service = CreateService(temp);
        await service.SetupAsync(Password, TestContext.Current.CancellationToken);
        var token = TestContext.Current.CancellationToken;

        foreach (var category in VaultCategorySchema.EntryCategories)
        {
            await service.SaveDraftAsync(
                new VaultEntryDraft
                {
                    Category = category,
                    Title = VaultCategorySchema.DisplayName(category),
                },
                cancellationToken: token);
        }

        var all = await service.ListAsync(VaultCategory.All, null, token);
        Assert.Equal(VaultCategorySchema.EntryCategories.Count, all.Count);

        foreach (var category in VaultCategorySchema.EntryCategories)
        {
            var entry = Assert.Single(all, item => item.Category == category);
            Assert.Equal(VaultCategorySchema.DisplayName(category), entry.Title);
        }

        // 落库字符串必须两两不同，否则读回时类别会被合并。
        var storageKeys = temp.Database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT DISTINCT category FROM vault_entry;";
            using var reader = command.ExecuteReader();
            var keys = new List<string>();
            while (reader.Read())
            {
                keys.Add(reader.GetString(0));
            }

            return keys;
        });

        Assert.Equal(VaultCategorySchema.EntryCategories.Count, storageKeys.Count);
    }

    [Fact]
    public void Schema_matches_requested_category_fields()
    {
        var login = VaultCategorySchema.Fields(VaultCategory.Login);
        Assert.Contains(login, field => field.Slot == VaultFieldSlot.Username);
        Assert.Contains(login, field => field.Slot == VaultFieldSlot.Password);
        Assert.Contains(login, field => field.Slot == VaultFieldSlot.Url);

        var bank = VaultCategorySchema.Fields(VaultCategory.BankCard);
        Assert.Contains(bank, field => field.Key == "cardNumber" && field.IsSensitive);
        Assert.Contains(bank, field => field.Key == "expiry");
        Assert.Contains(bank, field => field.Key == "securityCode" && field.IsSensitive);

        var wifi = VaultCategorySchema.Fields(VaultCategory.Wifi);
        Assert.Contains(wifi, field => field.Slot == VaultFieldSlot.Username && field.Label == "网络名称");
        Assert.Contains(wifi, field => field.Slot == VaultFieldSlot.Password);

        var wallet = VaultCategorySchema.Fields(VaultCategory.CryptoWallet);
        Assert.Contains(wallet, field =>
            field.Key == "mnemonic"
            && field.IsSensitive
            && field.Input == VaultFieldInput.SecretMultiline);

        var ssh = VaultCategorySchema.Fields(VaultCategory.SshKey);
        Assert.Contains(ssh, field =>
            field.Key == "privateKey"
            && field.IsSensitive
            && field.Input == VaultFieldInput.SecretMultiline);
    }

    [Fact]
    public async Task SaveDraft_roundtrips_category_fields_and_encrypts_them()
    {
        using var temp = new TemporaryDataRoot();
        temp.Initialize();
        using var service = CreateService(temp);
        await service.SetupAsync(Password, TestContext.Current.CancellationToken);

        var saved = await service.SaveDraftAsync(
            new VaultEntryDraft
            {
                Category = VaultCategory.BankCard,
                Title = "招商银行",
                Username = "张三",
                Url = "https://bank.example.com",
                Note = "开户行：示例支行",
                Fields = new Dictionary<string, string>(CardFields(), StringComparer.Ordinal)
                {
                    ["ignored"] = "不属于该类别，不应保存",
                },
            },
            cancellationToken: TestContext.Current.CancellationToken);

        var draft = await service.ReadDraftAsync(saved.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(draft);
        Assert.Equal(VaultCategory.BankCard, draft!.Category);
        Assert.Equal("张三", draft.Username);
        Assert.Equal("6222 0000 1111 2222", draft.Fields["cardNumber"]);
        Assert.Equal("08/29", draft.Fields["expiry"]);
        Assert.Equal("123", draft.Fields["securityCode"]);
        Assert.Equal("6688", draft.Fields["pin"]);
        Assert.False(draft.Fields.ContainsKey("ignored"));

        var stored = Assert.Single(await service.ListAsync(
            VaultCategory.All,
            null,
            TestContext.Current.CancellationToken));
        Assert.NotNull(stored.EncryptedFields);

        var blob = Encoding.UTF8.GetString(stored.EncryptedFields!);
        Assert.DoesNotContain("cardNumber", blob);
        Assert.DoesNotContain("6222 0000 1111 2222", blob);

        // 主库与 WAL 都不得出现类别字段明文。
        foreach (var file in new[] { temp.DatabasePath, $"{temp.DatabasePath}-wal" })
        {
            if (!File.Exists(file))
            {
                continue;
            }

            var content = Encoding.UTF8.GetString(await ReadSharedAsync(file));
            Assert.DoesNotContain("6222 0000 1111 2222", content);
        }
    }

    [Fact]
    public async Task ReadFieldsForDisplay_returns_values_and_presence_without_secrets()
    {
        using var temp = new TemporaryDataRoot();
        temp.Initialize();
        using var service = CreateService(temp);
        await service.SetupAsync(Password, TestContext.Current.CancellationToken);
        var saved = await SaveCardAsync(service);

        var snapshot = await service.ReadFieldsForDisplayAsync(
            saved.Id,
            TestContext.Current.CancellationToken);

        Assert.Equal("08/29", snapshot.Values["expiry"]);
        Assert.False(snapshot.Values.ContainsKey("cardNumber"));
        Assert.False(snapshot.Values.ContainsKey("securityCode"));
        Assert.True(snapshot.PresentKeys.Contains("cardNumber"));
        Assert.True(snapshot.PresentKeys.Contains("securityCode"));
        Assert.True(snapshot.PresentKeys.Contains("pin"));
        Assert.True(snapshot.PresentKeys.Contains("expiry"));
    }

    [Fact]
    public async Task Multiline_secrets_stay_hidden_until_revealed()
    {
        using var temp = new TemporaryDataRoot();
        temp.Initialize();
        using var service = CreateService(temp);
        await service.SetupAsync(Password, TestContext.Current.CancellationToken);

        const string mnemonic =
            "abandon ability able about above absent absorb abstract absurd abuse access accident";
        var saved = await service.SaveDraftAsync(
            new VaultEntryDraft
            {
                Category = VaultCategory.CryptoWallet,
                Title = "冷钱包",
                Username = "bc1qexample",
                Fields = new Dictionary<string, string> { ["mnemonic"] = mnemonic },
            },
            cancellationToken: TestContext.Current.CancellationToken);

        var snapshot = await service.ReadFieldsForDisplayAsync(
            saved.Id,
            TestContext.Current.CancellationToken);
        Assert.False(snapshot.Values.ContainsKey("mnemonic"));
        Assert.True(snapshot.PresentKeys.Contains("mnemonic"));

        Assert.Equal(
            mnemonic,
            await service.RevealFieldAsync(
                saved.Id,
                "mnemonic",
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RevealField_decrypts_secret_and_marks_entry_used()
    {
        using var temp = new TemporaryDataRoot();
        temp.Initialize();
        using var service = CreateService(temp);
        await service.SetupAsync(Password, TestContext.Current.CancellationToken);
        var saved = await SaveCardAsync(service);

        var before = Assert.Single(await service.ListAsync(
            VaultCategory.All,
            null,
            TestContext.Current.CancellationToken));
        Assert.Null(before.UsedAt);

        Assert.Equal(
            "6222 0000 1111 2222",
            await service.RevealFieldAsync(
                saved.Id,
                "cardNumber",
                TestContext.Current.CancellationToken));

        var after = Assert.Single(await service.ListAsync(
            VaultCategory.All,
            null,
            TestContext.Current.CancellationToken));
        Assert.Equal(Now, after.UsedAt);
        Assert.Equal(
            string.Empty,
            await service.RevealFieldAsync(
                saved.Id,
                "not-a-field",
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Change_password_reencrypts_category_fields()
    {
        using var temp = new TemporaryDataRoot();
        temp.Initialize();
        using var service = CreateService(temp);
        await service.SetupAsync(Password, TestContext.Current.CancellationToken);
        var saved = await SaveCardAsync(service);

        await service.ChangePasswordAsync(
            Password,
            "NewPassword#2027",
            TestContext.Current.CancellationToken);
        service.Lock();
        Assert.True(await service.UnlockAsync(
            "NewPassword#2027",
            TestContext.Current.CancellationToken));

        Assert.Equal(
            "6222 0000 1111 2222",
            await service.RevealFieldAsync(
                saved.Id,
                "cardNumber",
                TestContext.Current.CancellationToken));
        Assert.Equal("08/29", (await service.ReadDraftAsync(
            saved.Id,
            TestContext.Current.CancellationToken))!.Fields["expiry"]);
    }

    [Fact]
    public async Task Legacy_entry_without_category_fields_still_reads_and_saves()
    {
        using var temp = new TemporaryDataRoot();
        temp.Initialize();
        using var service = CreateService(temp);
        await service.SetupAsync(Password, TestContext.Current.CancellationToken);

        await service.AddEntryAsync(
            new VaultEntry
            {
                Title = "旧银行卡",
                Category = VaultCategory.BankCard,
                Username = "尾号 6688",
                EncryptedPassword = Encoding.UTF8.GetBytes("old-pass"),
                EncryptedNote = Encoding.UTF8.GetBytes("旧备注"),
                CreatedAt = Now,
                UpdatedAt = Now,
            },
            TestContext.Current.CancellationToken);

        var draft = await service.ReadDraftAsync(1, TestContext.Current.CancellationToken);
        Assert.NotNull(draft);
        Assert.Empty(draft!.Fields);
        Assert.Equal("尾号 6688", draft.Username);
        Assert.Equal("old-pass", draft.Password);
        Assert.Equal("旧备注", draft.Note);

        var legacySnapshot = await service.ReadFieldsForDisplayAsync(
            1,
            TestContext.Current.CancellationToken);
        Assert.Empty(legacySnapshot.Values);
        Assert.Empty(legacySnapshot.PresentKeys);

        // 不改动任何内容直接保存，历史核心字段必须原样保留。
        await service.SaveDraftAsync(draft, 1, TestContext.Current.CancellationToken);
        var reloaded = await service.ReadDraftAsync(1, TestContext.Current.CancellationToken);
        Assert.Equal("old-pass", reloaded!.Password);
        Assert.Equal("尾号 6688", reloaded.Username);
        Assert.Equal("旧备注", reloaded.Note);
    }

    [Fact]
    public async Task SaveDraft_rejects_invalid_category_field_formats()
    {
        using var temp = new TemporaryDataRoot();
        temp.Initialize();
        using var service = CreateService(temp);
        await service.SetupAsync(Password, TestContext.Current.CancellationToken);
        var token = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<VaultValidationException>(() => service.SaveDraftAsync(
            new VaultEntryDraft
            {
                Category = VaultCategory.BankCard,
                Title = "卡号太短",
                Fields = new Dictionary<string, string> { ["cardNumber"] = "1234" },
            },
            cancellationToken: token));

        await Assert.ThrowsAsync<VaultValidationException>(() => service.SaveDraftAsync(
            new VaultEntryDraft
            {
                Category = VaultCategory.BankCard,
                Title = "有效期错误",
                Fields = new Dictionary<string, string> { ["expiry"] = "13/29" },
            },
            cancellationToken: token));

        await Assert.ThrowsAsync<VaultValidationException>(() => service.SaveDraftAsync(
            new VaultEntryDraft
            {
                Category = VaultCategory.BankCard,
                Title = "安全码错误",
                Fields = new Dictionary<string, string> { ["securityCode"] = "12" },
            },
            cancellationToken: token));

        await Assert.ThrowsAsync<VaultValidationException>(() => service.SaveDraftAsync(
            new VaultEntryDraft
            {
                Category = VaultCategory.Server,
                Title = "端口越界",
                Fields = new Dictionary<string, string> { ["port"] = "70000" },
            },
            cancellationToken: token));

        await Assert.ThrowsAsync<VaultValidationException>(() => service.SaveDraftAsync(
            new VaultEntryDraft
            {
                Category = VaultCategory.Email,
                Title = "邮箱格式错误",
                Username = "not-an-email",
            },
            cancellationToken: token));
    }

    [Fact]
    public async Task SaveDraft_accepts_valid_formats_and_empty_legacy_fields()
    {
        using var temp = new TemporaryDataRoot();
        temp.Initialize();
        using var service = CreateService(temp);
        await service.SetupAsync(Password, TestContext.Current.CancellationToken);
        var token = TestContext.Current.CancellationToken;

        var saved = await service.SaveDraftAsync(
            new VaultEntryDraft
            {
                Category = VaultCategory.Wifi,
                Title = "公司 Wi-Fi",
                Username = "Lumina-Office",
                Password = "wifi-pass-2026",
                Fields = new Dictionary<string, string>
                {
                    ["security"] = "WPA3",
                    ["port"] = string.Empty,
                },
            },
            cancellationToken: token);

        var draft = await service.ReadDraftAsync(saved.Id, token);
        Assert.Equal("Lumina-Office", draft!.Username);
        Assert.Equal("wifi-pass-2026", draft.Password);
        Assert.Equal("WPA3", draft.Fields["security"]);
    }

    [Theory]
    [InlineData(VaultCategory.Email, "email")]
    [InlineData(VaultCategory.Wifi, "wifi")]
    [InlineData(VaultCategory.ApiCredential, "api")]
    [InlineData(VaultCategory.Server, "server")]
    public async Task New_categories_persist_stable_storage_keys(
        VaultCategory category,
        string storageKey)
    {
        using var temp = new TemporaryDataRoot();
        temp.Initialize();
        using var service = CreateService(temp);
        await service.SetupAsync(Password, TestContext.Current.CancellationToken);
        var token = TestContext.Current.CancellationToken;

        var saved = await service.SaveDraftAsync(
            new VaultEntryDraft
            {
                Category = category,
                Title = "类别存储检查",
            },
            cancellationToken: token);

        var stored = temp.Database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT category FROM vault_entry WHERE id = $id;";
            command.Parameters.AddWithValue("$id", saved.Id);
            return (string?)command.ExecuteScalar();
        });

        Assert.Equal(storageKey, stored);
        Assert.Single(await service.ListAsync(category, null, token));
        Assert.Empty(await service.ListAsync(VaultCategory.SecureNote, null, token));
    }

    [Fact]
    public void Migration_adds_encrypted_fields_column()
    {
        using var temp = new TemporaryDataRoot();
        temp.Initialize();

        var columns = temp.Database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA table_info(vault_entry);";
            using var reader = command.ExecuteReader();
            var names = new List<string>();
            while (reader.Read())
            {
                names.Add(reader.GetString(1));
            }

            return names;
        });

        Assert.Contains("enc_fields", columns);
        Assert.Equal(MigrationCatalog.LatestVersion, temp.ReadSchemaVersion());
    }

    [Fact]
    public void Upgrade_from_v11_keeps_existing_entries_readable()
    {
        using var temp = new TemporaryDataRoot();
        temp.CreateInitializer(MigrationCatalog.All.Where(migration => migration.Version <= 11).ToArray())
            .Initialize(TestContext.Current.CancellationToken);
        Assert.Equal(11, temp.ReadSchemaVersion());

        // v11 的表没有 enc_fields 列，按当时的结构写入一条银行卡条目。
        temp.Database.ExecuteInTransaction((connection, transaction) =>
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO vault_entry
                  (category, title, username, favorite, created_at, updated_at)
                VALUES
                  ('bank', '旧银行卡', '尾号 6688', 1,
                   '2026-11-01T10:00:00.0000000+08:00',
                   '2026-11-01T10:00:00.0000000+08:00');
                """;
            command.ExecuteNonQuery();
        });

        var result = temp.CreateInitializer().Initialize(TestContext.Current.CancellationToken);
        Assert.Equal(MigrationCatalog.LatestVersion, result.CurrentVersion);

        var entry = Assert.Single(new VaultRepository(temp.Database).QueryAll());
        Assert.Equal(VaultCategory.BankCard, entry.Category);
        Assert.Equal("旧银行卡", entry.Title);
        Assert.Equal("尾号 6688", entry.Username);
        Assert.True(entry.Favorite);
        Assert.Null(entry.EncryptedFields);
    }

    private static async Task<VaultEntry> SaveCardAsync(VaultService service) =>
        await service.SaveDraftAsync(
            new VaultEntryDraft
            {
                Category = VaultCategory.BankCard,
                Title = "招商银行",
                Username = "张三",
                Fields = CardFields(),
            },
            cancellationToken: TestContext.Current.CancellationToken);

    /// <summary>SQLite 连接池仍持有文件句柄，用共享读打开再扫描。</summary>
    private static async Task<byte[]> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, TestContext.Current.CancellationToken);
        return memory.ToArray();
    }

    private sealed class PassThroughProtector : IVaultSecretProtector
    {
        public bool IsAvailable => true;

        public byte[] Protect(byte[] data) => (byte[])data.Clone();

        public byte[] Unprotect(byte[] data) => (byte[])data.Clone();
    }
}
