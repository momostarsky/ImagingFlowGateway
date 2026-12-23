namespace ImagingFlow.Gateway.Core.Configuration;

/// <summary>
/// 备份与恢复配置：备份输出目录、PostgreSQL 客户端工具与子进程超时。
/// </summary>
public sealed class BackupOptions
{
    public const string SectionName = "Backup";

    public string BackupRootPath { get; set; } = "./backups";

    public string PgDumpExecutablePath { get; set; } = "pg_dump";

    public string PgRestoreExecutablePath { get; set; } = "pg_restore";

    public int ProcessTimeoutSeconds { get; set; } = 600;
}
