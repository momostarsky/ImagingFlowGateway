using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Persists storage volume snapshots keyed by volume path.
/// </summary>
public sealed class StorageVolumeStore : IStorageVolumeStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public StorageVolumeStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<StorageVolume> EnsureLocalVolumeAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalizedPath = path.Trim();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.StorageVolumes
            .SingleOrDefaultAsync(volume => volume.Path == normalizedPath, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        var created = new StorageVolume
        {
            Id = Guid.NewGuid(),
            Path = normalizedPath,
            Kind = StorageVolumeKind.Local,
            Status = StorageVolumeStatus.Normal,
        };
        context.StorageVolumes.Add(created);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return created;
        }
        catch (DbUpdateException)
        {
            await using var verifyContext = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            return await verifyContext.StorageVolumes
                .SingleAsync(volume => volume.Path == normalizedPath, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public async Task<StorageVolumeRef> EnsureVolumeAsync(string path, CancellationToken cancellationToken)
    {
        var volume = await EnsureLocalVolumeAsync(path, cancellationToken).ConfigureAwait(false);
        return new StorageVolumeRef(volume.Id, volume.Path);
    }

    public async Task<StorageVolumeSnapshot?> GetSnapshotByPathAsync(string path, CancellationToken cancellationToken)
    {
        var volume = await GetByPathAsync(path, cancellationToken).ConfigureAwait(false);
        if (volume is null)
        {
            return null;
        }

        return new StorageVolumeSnapshot(
            volume.Id,
            volume.Path,
            volume.Status,
            volume.Capacity,
            volume.FreeBytes,
            volume.SpoolUsedBytes,
            volume.ReservedBytes,
            volume.LastCheckedAt,
            volume.StateChangedAt);
    }

    public async Task<StorageVolume?> GetByPathAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.StorageVolumes
            .AsNoTracking()
            .SingleOrDefaultAsync(volume => volume.Path == path, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task UpdateSnapshotAsync(
        Guid volumeId,
        long capacityBytes,
        long freeBytes,
        long spoolUsedBytes,
        long reservedBytes,
        StorageVolumeStatus status,
        DateTimeOffset checkedAt,
        DateTimeOffset? stateChangedAt,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var volume = await context.StorageVolumes
            .SingleOrDefaultAsync(item => item.Id == volumeId, cancellationToken)
            .ConfigureAwait(false);
        if (volume is null)
        {
            return;
        }

        volume.Capacity = capacityBytes;
        volume.FreeBytes = freeBytes;
        volume.SpoolUsedBytes = spoolUsedBytes;
        volume.ReservedBytes = reservedBytes;
        volume.Status = status;
        volume.LastCheckedAt = checkedAt;
        volume.StateChangedAt = stateChangedAt;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
