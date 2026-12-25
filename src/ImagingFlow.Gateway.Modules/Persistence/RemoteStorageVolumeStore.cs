using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// 确保远端存储路径对应 Kind=Remote 的 storage_volume 记录。
/// </summary>
public sealed class RemoteStorageVolumeStore : IRemoteStorageVolumeStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public RemoteStorageVolumeStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<Guid> EnsureRemoteVolumeAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalized = path.Trim();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.StorageVolumes
            .SingleOrDefaultAsync(volume => volume.Path == normalized, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.Kind != StorageVolumeKind.Remote)
            {
                existing.Kind = StorageVolumeKind.Remote;
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            return existing.Id;
        }

        var created = new StorageVolume
        {
            Id = Guid.NewGuid(),
            Path = normalized,
            Kind = StorageVolumeKind.Remote,
            Status = StorageVolumeStatus.Normal,
        };
        context.StorageVolumes.Add(created);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return created.Id;
        }
        catch (DbUpdateException)
        {
            await using var verifyContext = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            return await verifyContext.StorageVolumes
                .Where(volume => volume.Path == normalized)
                .Select(volume => volume.Id)
                .SingleAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
