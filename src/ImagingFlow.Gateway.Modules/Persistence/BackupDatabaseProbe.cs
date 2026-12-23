using System.Globalization;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// 提供备份/恢复所需的目标数据库状态（是否为空、迁移版本）与对象索引读取。
/// </summary>
public sealed class BackupDatabaseProbe : IBackupDatabaseProbe
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public BackupDatabaseProbe(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<BackupDatabaseState> InspectAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);
        var applied = (await context.Database
            .GetAppliedMigrationsAsync(cancellationToken)
            .ConfigureAwait(false))
            .OrderBy(migration => migration, StringComparer.Ordinal)
            .ToArray();
        var latest = applied.Length == 0 ? null : applied[^1];

        if (applied.Length == 0)
        {
            return new BackupDatabaseState(true, latest);
        }

        var tableNames = context.Model
            .GetEntityTypes()
            .Select(entity => entity.GetTableName())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        var isEmpty = true;
        if (tableNames.Length > 0)
        {
            await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var connection = context.Database.GetDbConnection();
                foreach (var tableName in tableNames)
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText =
                        $"SELECT CASE WHEN EXISTS (SELECT 1 FROM \"{tableName.Replace("\"", "\"\"", StringComparison.Ordinal)}\" LIMIT 1) THEN 1 ELSE 0 END";
                    var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    if (result is not null
                        && Convert.ToInt64(result, CultureInfo.InvariantCulture) != 0)
                    {
                        isEmpty = false;
                        break;
                    }
                }
            }
            finally
            {
                await context.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }

        return new BackupDatabaseState(isEmpty, latest);
    }

    public async Task<IReadOnlyList<BackupObjectIndexEntry>> ListObjectIndexAsync(
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);
        var rows = await context.DicomObjects
            .AsNoTracking()
            .Select(item => new { item.Id, item.FilePath, item.Checksum })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows
            .Select(item => new BackupObjectIndexEntry(item.Id, item.FilePath, item.Checksum))
            .ToList();
    }
}
