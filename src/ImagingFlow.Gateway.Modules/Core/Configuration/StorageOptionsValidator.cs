namespace ImagingFlow.Gateway.Core.Configuration;

public static class StorageOptionsValidator
{
    public static IReadOnlyList<string> Validate(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();

        if (options.MonitorIntervalSeconds <= 0)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.MonitorIntervalSeconds)} must be greater than zero.");
        }

        ValidatePercent(options.WarningFreePercent, nameof(StorageOptions.WarningFreePercent), errors);
        ValidatePercent(options.CriticalFreePercent, nameof(StorageOptions.CriticalFreePercent), errors);

        if (options.WarningFreePercent <= options.CriticalFreePercent)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.WarningFreePercent)} must be greater than {nameof(StorageOptions.CriticalFreePercent)}.");
        }

        if (options.RecoveryHysteresisPercent < 0)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.RecoveryHysteresisPercent)} must not be negative.");
        }

        if (options.CriticalFreePercent + options.RecoveryHysteresisPercent >= 100)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.CriticalFreePercent)} plus {nameof(StorageOptions.RecoveryHysteresisPercent)} must be less than 100.");
        }

        if (options.MinimumFreeSpaceBytes < 0)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.MinimumFreeSpaceBytes)} must not be negative.");
        }

        if (options.EmergencyReserveBytes < 0)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.EmergencyReserveBytes)} must not be negative.");
        }

        if (options.RecoveryBufferBytes < 0)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.RecoveryBufferBytes)} must not be negative.");
        }

        if (options.InitialReservationBytes <= 0)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.InitialReservationBytes)} must be greater than zero.");
        }

        if (options.ReservationIncrementBytes <= 0)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.ReservationIncrementBytes)} must be greater than zero.");
        }

        if (options.ReceiveGuardChunkBytes <= 0)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.ReceiveGuardChunkBytes)} must be greater than zero.");
        }

        if (options.RetentionDays < 1)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.RetentionDays)} must be at least 1.");
        }

        if (options.CleanupPollIntervalSeconds <= 0)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.CleanupPollIntervalSeconds)} must be greater than zero.");
        }

        if (options.CleanupMaxObjectsPerBatch <= 0)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.CleanupMaxObjectsPerBatch)} must be greater than zero.");
        }

        if (options.CleanupMaxBytesPerBatch <= 0)
        {
            errors.Add($"{StorageOptions.SectionName}:{nameof(StorageOptions.CleanupMaxBytesPerBatch)} must be greater than zero.");
        }

        errors.AddRange(StorageArchiveOptionsValidator.Validate(options.Archive ?? new StorageArchiveOptions()));
        return errors;
    }

    public static bool IsHighRiskCleanupEnabled(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.CleanupEnabled && options.AllowCleanupWithoutArchive;
    }

    private static void ValidatePercent(double value, string name, List<string> errors)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0 || value > 100)
        {
            errors.Add($"{StorageOptions.SectionName}:{name} must be greater than 0 and less than or equal to 100.");
        }
    }
}
