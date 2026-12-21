using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Reads the known spool object paths from the storage_object table for startup orphan detection.
/// </summary>
public sealed class SpoolObjectIndex : ISpoolObjectIndex
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public SpoolObjectIndex(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<string>> GetKnownObjectPathsAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.StorageObjects
            .AsNoTracking()
            .Where(item => item.LocalStorageStatus != LocalStorageStatus.Deleted)
            .Select(item => item.LocalPath)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
