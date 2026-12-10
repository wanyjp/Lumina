using System.Text.Json;

namespace Lumina.Services.Vault;

/// <summary>
/// 类别专属字段的 JSON 编解码：编码后的字节在落库前整体交给 ICryptoProvider 加密，
/// 因此键与值都不会以明文出现在数据库里。
/// </summary>
internal static class VaultFieldCodec
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
    };

    public static byte[] Encode(IReadOnlyDictionary<string, string> values) =>
        JsonSerializer.SerializeToUtf8Bytes(values, Options);

    public static IReadOnlyDictionary<string, string> Decode(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        try
        {
            var decoded = JsonSerializer.Deserialize<Dictionary<string, string?>>(payload, Options);
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (decoded is null)
            {
                return result;
            }

            foreach (var (key, value) in decoded)
            {
                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(value))
                {
                    result[key] = value;
                }
            }

            return result;
        }
        catch (JsonException exception)
        {
            throw new VaultException("条目字段数据损坏，无法读取。", exception);
        }
    }
}
