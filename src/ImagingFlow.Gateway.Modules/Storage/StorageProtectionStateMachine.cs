using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Pure state machine for storage capacity protection with hysteresis.
/// </summary>
public static class StorageProtectionStateMachine
{
    public static double ComputeFreePercent(long capacityBytes, long freeBytes)
    {
        if (capacityBytes <= 0)
        {
            return 0;
        }

        var percent = freeBytes / (double)capacityBytes * 100d;
        return Math.Clamp(percent, 0d, 100d);
    }

    public static StorageVolumeStatus Evaluate(
        StorageVolumeStatus currentStatus,
        long capacityBytes,
        long freeBytes,
        StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (capacityBytes <= 0)
        {
            return StorageVolumeStatus.Offline;
        }

        var freePercent = ComputeFreePercent(capacityBytes, freeBytes);
        var baseline = currentStatus == StorageVolumeStatus.Offline
            ? StorageVolumeStatus.Critical
            : currentStatus;

        if (IsCritical(freeBytes, freePercent, options))
        {
            return StorageVolumeStatus.Critical;
        }

        if (baseline == StorageVolumeStatus.Critical)
        {
            return StorageVolumeStatus.Recovery;
        }

        if (baseline == StorageVolumeStatus.Recovery)
        {
            return IsRecoveryAchieved(freeBytes, freePercent, options)
                ? StorageVolumeStatus.Normal
                : StorageVolumeStatus.Recovery;
        }

        if (freePercent <= options.WarningFreePercent)
        {
            return StorageVolumeStatus.Warning;
        }

        return StorageVolumeStatus.Normal;
    }

    public static bool IsCritical(long freeBytes, double freePercent, StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return freePercent <= options.CriticalFreePercent
            || freeBytes <= CriticalFreeThresholdBytes(options);
    }

    public static bool IsRecoveryAchieved(long freeBytes, double freePercent, StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var requiredPercent = options.CriticalFreePercent + options.RecoveryHysteresisPercent;
        var requiredBytes = RecoveryFreeThresholdBytes(options);
        return freePercent >= requiredPercent && freeBytes >= requiredBytes;
    }

    public static long CriticalFreeThresholdBytes(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SaturatingAdd(options.MinimumFreeSpaceBytes, options.EmergencyReserveBytes);
    }

    public static long RecoveryFreeThresholdBytes(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SaturatingAdd(CriticalFreeThresholdBytes(options), options.RecoveryBufferBytes);
    }

    private static long SaturatingAdd(long left, long right)
    {
        if (left < 0 || right < 0)
        {
            return left + right;
        }

        return long.MaxValue - left < right ? long.MaxValue : left + right;
    }
}
