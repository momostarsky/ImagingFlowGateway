using System.Globalization;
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

    public static PagedResponse<StorageProtectionEventResponse> ToPagedResponse(
        StorageProtectionEventQueryResult result,
        StorageProtectionEventQuery query)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(query);

        return ApiResults.PagedFromOffset(
            result.Items.Select(ToEventResponse).ToArray(),
            query.Limit,
            query.Offset,
            result.Total);
    }

    public static bool TryParseEventQuery(
        string? from,
        string? to,
        string? eventType,
        string? page,
        string? pageSize,
        string? sort,
        out StorageProtectionEventQuery? query,
        out List<string> errors)
    {
        errors = [];
        var parsedFrom = ParseDate(from, "from", errors);
        var parsedTo = ParseDate(to, "to", errors);

        if (parsedFrom.HasValue && parsedTo.HasValue && parsedFrom.Value > parsedTo.Value)
        {
            errors.Add("from must not be later than to.");
        }

        StorageProtectionEventType? parsedType = null;
        if (!string.IsNullOrWhiteSpace(eventType))
        {
            var trimmed = eventType.Trim();
            if (Enum.GetValues<StorageProtectionEventType>()
                .Any(type => string.Equals(type.ToString(), trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                parsedType = Enum.Parse<StorageProtectionEventType>(trimmed, ignoreCase: true);
            }
            else
            {
                errors.Add($"eventType '{eventType}' is not a valid storage protection event type.");
            }
        }

        var valid = Pagination.TryParse(page, pageSize, errors, out var parsedPage, out var parsedPageSize);
        if (!Pagination.TryParseSort(
            sort,
            StorageProtectionEventSortField.OccurredAt,
            defaultDescending: true,
            out var sortField,
            out var sortDescending,
            out var sortError))
        {
            errors.Add(sortError!);
        }

        if (errors.Count > 0)
        {
            valid = false;
        }

        query = valid
            ? new StorageProtectionEventQuery(
                parsedFrom,
                parsedTo,
                parsedType,
                parsedPageSize,
                (parsedPage - 1) * parsedPageSize,
                sortField,
                sortDescending)
            : null;
        return valid;
    }

    private static DateTimeOffset? ParseDate(string? value, string name, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(
            value.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed))
        {
            return parsed;
        }

        errors.Add($"{name} must be an ISO-8601 date-time.");
        return null;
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
