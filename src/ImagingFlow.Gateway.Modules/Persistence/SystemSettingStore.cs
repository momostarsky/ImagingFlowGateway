using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Reads and upserts key/value rows in system_setting.
/// </summary>
public sealed class SystemSettingStore : ISystemSettingStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public SystemSettingStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var setting = await context.SystemSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Key == key, cancellationToken)
            .ConfigureAwait(false);
        return setting?.Value;
    }

    public async Task SetAsync(string key, string value, DateTimeOffset updatedAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.SystemSettings
            .SingleOrDefaultAsync(item => item.Key == key, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            context.SystemSettings.Add(new SystemSetting { Key = key, Value = value, UpdatedAt = updatedAt });
        }
        else
        {
            existing.Value = value;
            existing.UpdatedAt = updatedAt;
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            await using var retryContext = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var current = await retryContext.SystemSettings
                .SingleOrDefaultAsync(item => item.Key == key, cancellationToken)
                .ConfigureAwait(false);
            if (current is null)
            {
                throw;
            }

            current.Value = value;
            current.UpdatedAt = updatedAt;
            await retryContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
