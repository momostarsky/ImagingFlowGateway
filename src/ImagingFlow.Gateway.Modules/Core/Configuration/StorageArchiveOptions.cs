using System.Globalization;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Configuration;

/// <summary>
/// 存储远程归档同步与恢复作业配置（绑定自 Storage:Archive 配置段）。
/// </summary>
public sealed class StorageArchiveOptions
{
    public const string SectionName = "Storage:Archive";

    public bool Enabled { get; set; }

    /// <summary>
    /// 挂载点根路径；启用同步时必须为绝对路径。
    /// </summary>
    public string RemoteRootPath { get; set; } = string.Empty;

    /// <summary>
    /// 同步窗口开始时间（HH:mm，Gateway 本地时区）。
    /// </summary>
    public string WindowStart { get; set; } = "03:00";

    /// <summary>
    /// 同步窗口结束时间（HH:mm，Gateway 本地时区，左闭右开）。
    /// </summary>
    public string WindowEnd { get; set; } = "06:00";

    public long ChunkSizeBytes { get; set; } = 8 * 1024 * 1024;

    public int OperationTimeoutSeconds { get; set; } = 30;

    public int MaxAttemptsPerObject { get; set; } = 3;

    public int RetryBaseDelaySeconds { get; set; } = 30;

    public int RetryMaxDelaySeconds { get; set; } = 3600;

    public int PollIntervalSeconds { get; set; } = 5;

    public int MinObjectAgeDays { get; set; }

    public int MaxObjectsPerBatch { get; set; } = 1000;

    public long MaxBytesPerBatch { get; set; } = 10L * 1024 * 1024 * 1024;

    /// <summary>
    /// 恢复后重建转发任务的策略。
    /// </summary>
    public ArchiveRestoreJobRoutingMode RestoreJobRoutingMode { get; set; } = ArchiveRestoreJobRoutingMode.CurrentRules;

    public bool TryGetWindow(out TimeOnly start, out TimeOnly end)
    {
        if (TryParseWindowTime(WindowStart, out start) && TryParseWindowTime(WindowEnd, out end))
        {
            return true;
        }

        start = default;
        end = default;
        return false;
    }

    public static bool TryParseWindowTime(string? value, out TimeOnly time)
    {
        if (TimeOnly.TryParseExact(
                value?.Trim(),
                ["HH:mm", "H:mm"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out time))
        {
            return true;
        }

        time = default;
        return false;
    }
}

public static class StorageArchiveOptionsValidator
{
    public static IReadOnlyList<string> Validate(StorageArchiveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        var prefix = StorageArchiveOptions.SectionName;

        if (!StorageArchiveOptions.TryParseWindowTime(options.WindowStart, out var start))
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.WindowStart)} must be a valid HH:mm time.");
        }

        if (!StorageArchiveOptions.TryParseWindowTime(options.WindowEnd, out var end))
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.WindowEnd)} must be a valid HH:mm time.");
        }

        if (StorageArchiveOptions.TryParseWindowTime(options.WindowStart, out start)
            && StorageArchiveOptions.TryParseWindowTime(options.WindowEnd, out end)
            && start == end)
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.WindowStart)} and {nameof(StorageArchiveOptions.WindowEnd)} must not be equal.");
        }

        if (options.Enabled)
        {
            if (string.IsNullOrWhiteSpace(options.RemoteRootPath))
            {
                errors.Add($"{prefix}:{nameof(StorageArchiveOptions.RemoteRootPath)} is required when archive sync is enabled.");
            }
            else if (!Path.IsPathRooted(options.RemoteRootPath))
            {
                errors.Add($"{prefix}:{nameof(StorageArchiveOptions.RemoteRootPath)} must be an absolute path.");
            }
        }

        if (options.ChunkSizeBytes <= 0)
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.ChunkSizeBytes)} must be greater than zero.");
        }

        if (options.OperationTimeoutSeconds <= 0)
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.OperationTimeoutSeconds)} must be greater than zero.");
        }

        if (options.MaxAttemptsPerObject < 1)
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.MaxAttemptsPerObject)} must be at least 1.");
        }

        if (options.RetryBaseDelaySeconds < 0)
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.RetryBaseDelaySeconds)} must not be negative.");
        }

        if (options.RetryMaxDelaySeconds < 0)
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.RetryMaxDelaySeconds)} must not be negative.");
        }

        if (options.RetryMaxDelaySeconds < options.RetryBaseDelaySeconds)
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.RetryMaxDelaySeconds)} must not be less than {nameof(StorageArchiveOptions.RetryBaseDelaySeconds)}.");
        }

        if (options.PollIntervalSeconds <= 0)
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.PollIntervalSeconds)} must be greater than zero.");
        }

        if (options.MinObjectAgeDays < 0)
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.MinObjectAgeDays)} must not be negative.");
        }

        if (options.MaxObjectsPerBatch <= 0)
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.MaxObjectsPerBatch)} must be greater than zero.");
        }

        if (options.MaxBytesPerBatch <= 0)
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.MaxBytesPerBatch)} must be greater than zero.");
        }

        if (!Enum.IsDefined(options.RestoreJobRoutingMode))
        {
            errors.Add($"{prefix}:{nameof(StorageArchiveOptions.RestoreJobRoutingMode)} is not a valid routing mode.");
        }

        return errors;
    }
}
