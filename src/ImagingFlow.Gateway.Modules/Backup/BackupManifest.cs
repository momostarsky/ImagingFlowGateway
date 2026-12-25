using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ImagingFlow.Gateway.Backup;

public static class BackupLayout
{
    public const string ManifestFileName = "manifest.json";
    public const string DatabaseFileName = "database.dump";
    public const string ConfigFileName = "config.json";
    public const string ExcludedDataProtectionKeyRing = "dataprotection_key_ring";
    public const string ExcludedDeidentMappingData = "deident_mapping_data";
    public const string ExcludedResearchMappingKey = "research_mapping_key";

    public static readonly IReadOnlyList<string> ExcludedItems =
    [
        ExcludedDataProtectionKeyRing,
        ExcludedDeidentMappingData,
        ExcludedResearchMappingKey,
    ];
}

/// <summary>
/// 备份清单。记录格式/版本、迁移版本以及每个文件的 SHA-256 与字节数。
/// 清单自身不包含配置或数据库内容，也不包含任何秘密。
/// </summary>
public sealed class BackupManifest
{
    public const int CurrentManifestVersion = 1;
    public const int CurrentSchemaVersion = 1;
    public const string CurrentFormat = "imagingflow.backup.v1";

    public int ManifestVersion { get; set; } = CurrentManifestVersion;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string Format { get; set; } = CurrentFormat;

    public DateTimeOffset CreatedAt { get; set; }

    public string ApplicationVersion { get; set; } = string.Empty;

    public string? MigrationVersion { get; set; }

    public string DatabaseFileName { get; set; } = BackupLayout.DatabaseFileName;

    public string ConfigFileName { get; set; } = BackupLayout.ConfigFileName;

    public IList<BackupFileEntry> Files { get; set; } = new List<BackupFileEntry>();

    public IList<string> ExcludedItems { get; set; } = new List<string>();
}

public sealed class BackupFileEntry
{
    public string FileName { get; set; } = string.Empty;

    public string Sha256 { get; set; } = string.Empty;

    public long SizeBytes { get; set; }
}

public static class BackupManifestJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        NumberHandling = JsonNumberHandling.Strict,
    };

    public static string Serialize(BackupManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return JsonSerializer.Serialize(manifest, Options);
    }

    public static BackupManifest? Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<BackupManifest>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// 备份文件哈希计算与校验。
/// </summary>
public static class BackupFileHasher
{
    public static string ComputeSha256(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static bool IsValidSha256(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != 64)
        {
            return false;
        }

        return value.All(Uri.IsHexDigit);
    }
}
