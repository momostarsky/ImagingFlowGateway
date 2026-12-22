using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

public sealed class StorageProtectionEventWriter : IStorageProtectionEventWriter
{
    public const int MaxReasonCodeLength = 64;
    public const int MaxReasonMessageLength = 1024;
    public const int MaxSopInstanceUidLength = 64;

    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public StorageProtectionEventWriter(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task WriteAsync(StorageProtectionEventEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.StorageProtectionEvents.Add(new StorageProtectionEvent
        {
            Id = entry.Id ?? Guid.NewGuid(),
            VolumeId = entry.VolumeId,
            EventType = entry.EventType,
            FromStatus = entry.FromStatus,
            ToStatus = entry.ToStatus,
            ReasonCode = Truncate(entry.ReasonCode, MaxReasonCodeLength),
            ReasonMessage = Truncate(entry.ReasonMessage, MaxReasonMessageLength),
            CapacityBytes = entry.CapacityBytes,
            FreeBytes = entry.FreeBytes,
            ReservedBytes = entry.ReservedBytes,
            ThresholdPercent = entry.ThresholdPercent,
            ThresholdBytes = entry.ThresholdBytes,
            SopInstanceUid = Truncate(entry.SopInstanceUid, MaxSopInstanceUidLength),
            OccurredAt = entry.OccurredAt,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }
}
