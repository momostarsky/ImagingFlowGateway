namespace ImagingFlow.Gateway.Core.Configuration;

/// <summary>
/// 科研筛选与匿名化导出配置（Research 配置节）。
/// </summary>
public sealed class ResearchOptions
{
    public const string SectionName = "Research";

    /// <summary>单次筛选允许的最大对象数。</summary>
    public int MaxQueryObjects { get; set; } = 50000;

    /// <summary>单次筛选允许的最大预估字节数（默认 2 TiB）。</summary>
    public long MaxQueryBytes { get; set; } = 2L * 1024 * 1024 * 1024 * 1024;

    /// <summary>映射表 AES-GCM 主密钥文件路径；相对路径基于数据根目录解析。</summary>
    public string MappingKeyPath { get; set; } = string.Empty;

    /// <summary>导出区相对目录（位于数据根目录下）。</summary>
    public string ExportRelativePath { get; set; } = "export";

    /// <summary>导出区清理保留天数。</summary>
    public int ExportCleanupRetentionDays { get; set; } = 30;

    /// <summary>导出区清理是否启用（默认关闭）。</summary>
    public bool ExportCleanupEnabled { get; set; }

    /// <summary>指定允许访问映射表与执行重标识的角色；默认仅 admin。</summary>
    public List<string> MappingAccessRoles { get; set; } = ["admin"];

    /// <summary>重标识 API 是否启用（默认禁用）。</summary>
    public bool ReidentificationEnabled { get; set; }

    /// <summary>烧录风险显式放行是否启用（默认允许，但需要 admin/operator 与确认）。</summary>
    public bool BurnedInOverrideEnabled { get; set; } = true;
}

public static class ResearchOptionsValidator
{
    public static IReadOnlyList<string> Validate(ResearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();
        if (options.MaxQueryObjects <= 0)
        {
            errors.Add("Research:MaxQueryObjects must be greater than zero.");
        }

        if (options.MaxQueryBytes <= 0)
        {
            errors.Add("Research:MaxQueryBytes must be greater than zero.");
        }

        if (options.ExportCleanupRetentionDays <= 0)
        {
            errors.Add("Research:ExportCleanupRetentionDays must be greater than zero.");
        }

        if (string.IsNullOrWhiteSpace(options.ExportRelativePath)
            || Path.IsPathRooted(options.ExportRelativePath)
            || options.ExportRelativePath.Contains("..", StringComparison.Ordinal))
        {
            errors.Add("Research:ExportRelativePath must be a relative path without parent traversal.");
        }

        if (options.MappingAccessRoles.Count == 0)
        {
            errors.Add("Research:MappingAccessRoles must contain at least one role.");
        }

        return errors;
    }
}
