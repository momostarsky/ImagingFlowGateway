using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Api;

/// <summary>
/// 备份恢复与配置导入导出端点契约。
/// </summary>
public static class BackupApiContract
{
    /// <summary>创建备份端点路径。</summary>
    public const string BackupPath = "/api/v1/backup";

    /// <summary>从备份恢复端点路径。</summary>
    public const string RestorePath = "/api/v1/restore";

    /// <summary>脱敏配置导出端点路径。</summary>
    public const string ConfigExportPath = "/api/v1/config/export";

    /// <summary>配置导入校验端点路径。</summary>
    public const string ConfigImportPath = "/api/v1/config/import";
}

/// <summary>
/// 备份恢复与配置导入端点错误码。
/// </summary>
public static class BackupApiErrorCodes
{
    /// <summary>导入配置校验失败。</summary>
    public const string ConfigInvalid = "CONFIG_INVALID";

    /// <summary>备份请求或恢复请求参数校验失败。</summary>
    public const string ValidationFailed = "VALIDATION_FAILED";
}

/// <summary>
/// 恢复请求体。
/// </summary>
public sealed record RestoreApiRequest(string? BackupPath, bool Force);

/// <summary>
/// 备份文件条目响应。
/// </summary>
public sealed record BackupFileApiResponse(string FileName, string Sha256, long SizeBytes);

/// <summary>
/// 创建备份响应。只包含清单元数据，不返回配置或数据库内容。
/// </summary>
public sealed record BackupApiResponse(
    string BackupId,
    string BackupPath,
    DateTimeOffset CreatedAt,
    string ApplicationVersion,
    string? MigrationVersion,
    IReadOnlyList<BackupFileApiResponse> Files,
    IReadOnlyList<string> ExcludedItems);

/// <summary>
/// 恢复结果与一致性报告响应。
/// </summary>
public sealed record RestoreApiResponse(
    string BackupPath,
    string BackupId,
    string? BackupMigrationVersion,
    string? TargetMigrationBefore,
    bool Force,
    IReadOnlyList<string> MissingFiles,
    IReadOnlyList<string> ExtraFiles,
    IReadOnlyList<string> ChecksumMismatches);

/// <summary>
/// 配置导入校验响应。仅校验并归一化配置，不在运行期热更新进程配置。
/// </summary>
public sealed record ConfigImportApiResponse(
    bool Valid,
    IReadOnlyList<string> Errors,
    GatewayConfigurationSnapshot? Snapshot);
