using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ImagingFlow.Gateway.Research.Deidentification;

/// <summary>对规则表 JSON 做字段排序规范化后计算 SHA-256，保证可复算。</summary>
public static class RuleSnapshotHasher
{
    public static string ComputeCanonicalHash(string rawJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawJson);
        using var document = JsonDocument.Parse(rawJson);
        var builder = new StringBuilder();
        WriteCanonical(document.RootElement, builder);
        var bytes = Encoding.UTF8.GetBytes(builder.ToString());
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public static string ComputeCanonicalHash(RuleTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var json = JsonSerializer.Serialize(table, RuleTableLoader.SerializerOptions);
        return ComputeCanonicalHash(json);
    }

    public static string Canonicalize(string rawJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawJson);
        using var document = JsonDocument.Parse(rawJson);
        var builder = new StringBuilder();
        WriteCanonical(document.RootElement, builder);
        return builder.ToString();
    }

    private static void WriteCanonical(JsonElement element, StringBuilder builder)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                builder.Append('{');
                var properties = element.EnumerateObject()
                    .OrderBy(property => property.Name, StringComparer.Ordinal)
                    .ToArray();
                for (var index = 0; index < properties.Length; index++)
                {
                    if (index > 0)
                    {
                        builder.Append(',');
                    }

                    builder.Append(JsonSerializer.Serialize(properties[index].Name));
                    builder.Append(':');
                    WriteCanonical(properties[index].Value, builder);
                }

                builder.Append('}');
                break;
            case JsonValueKind.Array:
                builder.Append('[');
                var itemIndex = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (itemIndex++ > 0)
                    {
                        builder.Append(',');
                    }

                    WriteCanonical(item, builder);
                }

                builder.Append(']');
                break;
            case JsonValueKind.String:
                builder.Append(JsonSerializer.Serialize(element.GetString()));
                break;
            case JsonValueKind.Number:
                builder.Append(element.GetRawText());
                break;
            case JsonValueKind.True:
                builder.Append("true");
                break;
            case JsonValueKind.False:
                builder.Append("false");
                break;
            default:
                builder.Append("null");
                break;
        }
    }
}
