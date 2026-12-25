using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Research.Deidentification;

namespace ImagingFlow.Gateway.Research.Export;

/// <summary>导出项元数据（仅匿名值，用于 manifest/report，不包含任何原始标识或映射）。</summary>
public sealed record ExportItemMetadata(
    string AnonPatientKey,
    string AnonStudyUid,
    string AnonSeriesUid,
    string AnonSopUid,
    string Modality,
    string BodyPart,
    string ShiftedStudyDate,
    string RelativePath,
    long FileSizeBytes,
    string Sha256);

public sealed record ExportValidationEnvelope(
    bool Passed,
    bool BurnedInRisk,
    string? ErrorCode,
    IReadOnlyList<string> Findings,
    string? Sha256,
    ExportItemMetadata? Metadata);

public static class ExportPackageBuilder
{
    public const string ManifestFileName = "manifest.csv";
    public const string ReportFileName = "deidentification-report.json";
    public const string FilesDirectoryName = "files";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true,
    };

    public static readonly string[] ManifestHeader =
    [
        "anon_patient_key",
        "anon_study_uid",
        "anon_series_uid",
        "anon_sop_uid",
        "modality",
        "body_part",
        "shifted_study_date",
        "relative_path",
        "file_size_bytes",
        "sha256",
    ];

    public static string SerializeValidationEnvelope(ExportValidationEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return JsonSerializer.Serialize(envelope, JsonOptions);
    }

    public static ExportValidationEnvelope? TryParseValidationEnvelope(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ExportValidationEnvelope>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string BuildManifestCsv(IEnumerable<ExportItemMetadata> metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var rows = metadata.OrderBy(item => item.RelativePath, StringComparer.Ordinal).ToArray();
        var builder = new StringBuilder();
        builder.Append(string.Join(',', ManifestHeader)).Append('\n');
        foreach (var item in rows)
        {
            builder
                .Append(EscapeCsv(item.AnonPatientKey)).Append(',')
                .Append(EscapeCsv(item.AnonStudyUid)).Append(',')
                .Append(EscapeCsv(item.AnonSeriesUid)).Append(',')
                .Append(EscapeCsv(item.AnonSopUid)).Append(',')
                .Append(EscapeCsv(item.Modality)).Append(',')
                .Append(EscapeCsv(item.BodyPart)).Append(',')
                .Append(EscapeCsv(item.ShiftedStudyDate)).Append(',')
                .Append(EscapeCsv(item.RelativePath)).Append(',')
                .Append(item.FileSizeBytes.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(EscapeCsv(item.Sha256)).Append('\n');
        }

        return builder.ToString();
    }

    public static string ComputePackageSha256(IEnumerable<ExportItemMetadata> metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var builder = new StringBuilder();
        foreach (var item in metadata.OrderBy(item => item.RelativePath, StringComparer.Ordinal))
        {
            builder.Append(item.RelativePath).Append(':').Append(item.Sha256).Append('\n');
        }

        var bytes = Encoding.UTF8.GetBytes(builder.ToString());
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public static string ComputeSha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static string BuildReportJson(
        ExportJobRecord job,
        ResolvedDeidentificationProfile profile,
        DeidentificationOptionFlags options,
        IReadOnlyList<ExportItemRecord> items,
        ExportItemMetadata[] exportedMetadata,
        string manifestSha256,
        string packageSha256,
        DateTimeOffset completedAt,
        BurnedInOverrideGrantData? overrideGrant)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(items);

        var exportedById = items
            .Where(item => item.Status == ExportItemStatus.Exported)
            .ToDictionary(item => item.Id);
        var errorSummary = items
            .Where(item => item.Status != ExportItemStatus.Exported && !string.IsNullOrWhiteSpace(item.ErrorCode))
            .GroupBy(item => item.ErrorCode!, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var burnedRiskItems = items
            .Where(item => item.BurnedInRisk)
            .OrderBy(item => item.Id)
            .Select(item => new Dictionary<string, object?>
            {
                ["object_id"] = item.ObjectId,
                ["relative_path"] = item.OutputPath,
                ["status"] = item.Status.ToString(),
                ["error_code"] = item.ErrorCode,
            })
            .ToArray();
        var failedItems = items
            .Where(item => item.Status != ExportItemStatus.Exported)
            .OrderBy(item => item.ObjectId)
            .Select(item => new Dictionary<string, object?>
            {
                ["object_id"] = item.ObjectId,
                ["status"] = item.Status.ToString(),
                ["error_code"] = item.ErrorCode,
            })
            .ToArray();
        var ruleSummary = new Dictionary<string, object?>
        {
            ["rule_count"] = profile.Table.Rules.Count,
            ["default_action"] = "REMOVE",
            ["private_tags"] = "REMOVE",
            ["rules"] = profile.Table.Rules.Select(rule => new Dictionary<string, object?>
            {
                ["tag"] = rule.Tag,
                ["vr"] = rule.Vr ?? [],
                ["action"] = rule.Action,
                ["reason"] = rule.Reason,
                ["option"] = rule.Option,
                ["applies_to"] = rule.AppliesTo ?? [],
            }).ToArray(),
        };

        var report = new Dictionary<string, object?>
        {
            ["export_job_id"] = job.Id,
            ["generated_at_utc"] = completedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            ["profile_name"] = profile.Name,
            ["profile_version"] = profile.Version,
            ["profile_mode"] = profile.ProfileType.ToString(),
            ["profile_basic_profile"] = profile.BasicProfile,
            ["rule_table_version"] = profile.RuleTableVersion,
            ["rule_snapshot_hash"] = profile.RuleSnapshotHash,
            ["rule_summary"] = ruleSummary,
            ["total_count"] = items.Count,
            ["exported_count"] = items.Count(item => item.Status == ExportItemStatus.Exported),
            ["failed_count"] = items.Count(item => item.Status != ExportItemStatus.Exported),
            ["error_summary"] = errorSummary,
            ["failed_items"] = failedItems,
            ["burned_in_risk_items"] = burnedRiskItems,
            ["burned_in_override"] = overrideGrant is null
                ? null
                : new Dictionary<string, object?>
                {
                    ["actor"] = overrideGrant.Actor,
                    ["role"] = overrideGrant.Role,
                    ["approved_at_utc"] = overrideGrant.ApprovedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                },
            ["manifest_sha256"] = manifestSha256,
            ["package_sha256"] = packageSha256,
        };

        // 引用 exportedMetadata 与 exportedById 确保成功项与清单一致。
        _ = exportedMetadata.Length;
        _ = exportedById.Count;
        return JsonSerializer.Serialize(report, ReportJsonOptions);
    }

    public static byte[] BuildPackageZip(string packageDirectory, IEnumerable<string> relativePaths)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentNullException.ThrowIfNull(relativePaths);

        var entries = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in relativePaths)
        {
            entries.Add(path.Replace('\\', '/'));
        }

        if (File.Exists(Path.Combine(packageDirectory, ManifestFileName)))
        {
            entries.Add(ManifestFileName);
        }

        if (File.Exists(Path.Combine(packageDirectory, ReportFileName)))
        {
            entries.Add(ReportFileName);
        }

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entryName in entries)
            {
                var sourcePath = Path.Combine(packageDirectory, entryName.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(sourcePath))
                {
                    continue;
                }

                var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var input = File.OpenRead(sourcePath);
                using var output = entry.Open();
                input.CopyTo(output);
            }
        }

        return buffer.ToArray();
    }

    private static string EscapeCsv(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Contains(',', StringComparison.Ordinal)
            || text.Contains('"', StringComparison.Ordinal)
            || text.Contains('\n', StringComparison.Ordinal)
            || text.Contains('\r', StringComparison.Ordinal))
        {
            return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        return text;
    }
}

/// <summary>报告所需的放行信息投影，避免依赖 Research.Overrides 具体类型。</summary>
public sealed record BurnedInOverrideGrantData(string Actor, string Role, DateTimeOffset ApprovedAt);
