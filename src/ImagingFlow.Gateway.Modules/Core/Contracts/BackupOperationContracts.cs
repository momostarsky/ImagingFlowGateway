using System.Data.Common;

namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// 备份/恢复过程中启动外部进程（pg_dump、pg_restore）的请求。
/// 口令等敏感项只通过环境变量传递，不进入命令行参数。
/// </summary>
public sealed record BackupProcessRequest(
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string?> EnvironmentVariables);

public sealed record BackupProcessResult(int ExitCode, string StandardOutput, string StandardError);

public interface IBackupProcessRunner
{
    Task<BackupProcessResult> RunAsync(
        BackupProcessRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}

public sealed record BackupDatabaseState(bool IsEmpty, string? MigrationVersion);

public sealed record BackupObjectIndexEntry(Guid ObjectId, string RelativePath, string Checksum);

/// <summary>
/// 备份/恢复所需的数据库状态与对象索引访问契约。
/// </summary>
public interface IBackupDatabaseProbe
{
    Task<BackupDatabaseState> InspectAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<BackupObjectIndexEntry>> ListObjectIndexAsync(CancellationToken cancellationToken);
}

public static class BackupPostgresEnvironment
{
    public static IReadOnlyDictionary<string, string?> FromConnectionString(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Database connection string must not be empty.", nameof(connectionString));
        }

        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["PGCONNECT_TIMEOUT"] = "10",
        };

        CopyValue(builder, environment, "PGHOST", "Host", "Server");
        CopyValue(builder, environment, "PGPORT", "Port");
        CopyValue(builder, environment, "PGDATABASE", "Database");
        CopyValue(builder, environment, "PGUSER", "Username", "User ID", "User");
        CopyValue(builder, environment, "PGPASSWORD", "Password", "PWD");

        if (!environment.ContainsKey("PGPASSWORD"))
        {
            environment["PGPASSWORD"] = null;
        }

        return environment;
    }

    private static void CopyValue(
        DbConnectionStringBuilder builder,
        Dictionary<string, string?> environment,
        string targetKey,
        params string[] sourceKeys)
    {
        foreach (string candidate in builder.Keys.Cast<string>())
        {
            if (!sourceKeys.Any(key => string.Equals(key, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var value = builder[candidate]?.ToString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                environment[targetKey] = value;
                return;
            }
        }
    }
}
