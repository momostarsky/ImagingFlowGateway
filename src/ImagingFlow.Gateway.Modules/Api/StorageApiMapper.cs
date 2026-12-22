using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Api;

public static class StorageApiMapper
{
    public static StorageStatusResponse ToStatusResponse(
        StorageVolumeSnapshot snapshot,
        StorageOptions options,
        StorageProtectionEventEntry? latestRejection = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(options);

        var freePercent = snapshot.CapacityBytes > 0
            ? Math.Clamp(snapshot.FreeBytes / (double)snapshot.CapacityBytes * 100d, 0d, 100d)
            : 0d;
        var receptionAllowed = snapshot.LastCheckedAt.HasValue
            && snapshot.Status is StorageVolumeStatus.Normal or StorageVolumeStatus.Warning;
        var rejection = latestRejection is null
            ? null
            : new StorageRejectionSummaryResponse(
                latestRejection.EventType.ToString(),
                latestRejection.ReasonCode,
                latestRejection.ReasonMessage,
                latestRejection.OccurredAt,
                latestRejection.SopInstanceUid);

        return new StorageStatusResponse(
            snapshot.VolumeId,
            snapshot.Path,
            snapshot.Status.ToString(),
            receptionAllowed,
            snapshot.CapacityBytes,
            snapshot.FreeBytes,
            freePercent,
            snapshot.SpoolUsedBytes,
            snapshot.ReservedBytes,
            snapshot.LastCheckedAt,
            snapshot.StateChangedAt,
            new StorageThresholdsResponse(
                options.WarningFreePercent,
                options.CriticalFreePercent,
                options.MinimumFreeSpaceBytes,
                options.EmergencyReserveBytes,
                options.RecoveryHysteresisPercent,
                options.RecoveryBufferBytes,
                options.InitialReservationBytes,
                options.ReservationIncrementBytes,
                options.ReceiveGuardChunkBytes),
            rejection);
    }

    public static StorageProtectionEventResponse ToEventResponse(StorageProtectionEventEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new StorageProtectionEventResponse(
            entry.Id,
            entry.VolumeId,
            entry.EventType.ToString(),
            entry.FromStatus?.ToString(),
            entry.ToStatus?.ToString(),
            entry.ReasonCode,
            entry.ReasonMessage,
            entry.CapacityBytes,
            entry.FreeBytes,
            entry.ReservedBytes,
            entry.ThresholdPercent,
            entry.ThresholdBytes,
            entry.SopInstanceUid,
            entry.OccurredAt);
    }

    public static bool TryParseEventQuery(
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? eventType,
        int? limit,
        out StorageProtectionEventQuery query,
        out List<string> errors)
    {
        errors = [];
        var requestedLimit = limit ?? StorageEventQueryLimits.DefaultLimit;
        if (requestedLimit <= 0)
        {
            errors.Add("limit must be greater than 0.");
        }

        if (from.HasValue && to.HasValue && from.Value > to.Value)
        {
            errors.Add("from must not be later than to.");
        }

        StorageProtectionEventType? parsedType = null;
        if (!string.IsNullOrWhiteSpace(eventType))
        {
            if (Enum.TryParse<StorageProtectionEventType>(eventType.Trim(), ignoreCase: true, out var type))
            {
                parsedType = type;
            }
            else
            {
                errors.Add($"eventType '{eventType}' is not a valid storage protection event type.");
            }
        }

        var clampedLimit = requestedLimit <= 0
            ? StorageEventQueryLimits.DefaultLimit
            : Math.Min(requestedLimit, StorageEventQueryLimits.MaxLimit);
        query = new StorageProtectionEventQuery(from, to, parsedType, clampedLimit);
        return errors.Count == 0;
    }

    public static StoragePolicySnapshot ToPolicySnapshot(StoragePolicyWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new StoragePolicySnapshot(
            request.RetentionDays,
            request.SyncWindowStart,
            request.SyncWindowEnd,
            request.CleanupEnabled,
            request.AllowCleanupWithoutArchive);
    }

    public static StoragePolicyResponse ToPolicyResponse(StoragePolicySnapshot policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return new StoragePolicyResponse(
            policy.RetentionDays,
            policy.SyncWindowStart,
            policy.SyncWindowEnd,
            policy.CleanupEnabled,
            policy.AllowCleanupWithoutArchive);
    }
}
