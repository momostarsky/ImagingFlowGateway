using FellowOakDicom;
using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Maps gateway failure classifications and DICOM status codes to C-STORE/C-ECHO responses and error codes.
/// </summary>
public static class DicomStatusMapper
{
    public const int MaxErrorCommentLength = 64;

    public const string StorageProtectionCriticalErrorCode = "STORAGE_PROTECTION_CRITICAL";
    public const string CapacityReservationFailedErrorCode = "CAPACITY_RESERVATION_FAILED";
    public const string CapacityExhaustedErrorCode = "CAPACITY_EXHAUSTED";
    public const string MaxObjectSizeExceededErrorCode = "MAX_OBJECT_SIZE_EXCEEDED";
    public const string SpoolWriteFailedErrorCode = "SPOOL_WRITE_FAILED";
    public const string PersistenceFailedErrorCode = "PERSISTENCE_FAILED";
    public const string ReceiveGuardAbortedErrorCode = "RECEIVE_GUARD_ABORTED";

    public static DicomStatus MapFailureKind(CStoreFailureKind failureKind)
        => failureKind switch
        {
            CStoreFailureKind.Capacity => DicomStatus.StorageStorageOutOfResources,
            CStoreFailureKind.Storage => DicomStatus.ProcessingFailure,
            CStoreFailureKind.Validation => DicomStatus.StorageCannotUnderstand,
            _ => DicomStatus.ProcessingFailure,
        };

    /// <summary>
    /// Maps a capacity/protection/limit/abort rejection reason to the C-STORE status defined in the M2 plan.
    /// Receive guard aborts are surfaced as an association abort; this mapping is for classification only.
    /// </summary>
    public static DicomStatus MapRejectionReason(string? errorCode)
        => errorCode switch
        {
            StorageProtectionCriticalErrorCode => DicomStatus.StorageStorageOutOfResources,
            CapacityReservationFailedErrorCode => DicomStatus.StorageStorageOutOfResources,
            CapacityExhaustedErrorCode => DicomStatus.StorageStorageOutOfResources,
            MaxObjectSizeExceededErrorCode => DicomStatus.StorageStorageOutOfResources,
            ReceiveGuardAbortedErrorCode => DicomStatus.StorageStorageOutOfResources,
            SpoolWriteFailedErrorCode => DicomStatus.ProcessingFailure,
            PersistenceFailedErrorCode => DicomStatus.ProcessingFailure,
            _ => DicomStatus.ProcessingFailure,
        };

    public static bool RequiresAssociationAbort(string? errorCode)
        => string.Equals(errorCode, ReceiveGuardAbortedErrorCode, StringComparison.Ordinal);

    public static bool IsSuccessStatus(DicomStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.State is DicomState.Success or DicomState.Warning;
    }

    public static bool IsRetryableStatus(DicomStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.Code == DicomStatus.StorageStorageOutOfResources.Code
            || status.Code == DicomStatus.ProcessingFailure.Code
            || status.Code == DicomStatus.ResourceLimitation.Code;
    }

    public static string FormatCStoreErrorCode(ushort statusCode)
        => $"C_STORE_{statusCode:X4}";

    public static string FormatCEchoErrorCode(ushort statusCode)
        => $"C_ECHO_{statusCode:X4}";

    public static string ResolveErrorMessage(DicomStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return string.IsNullOrWhiteSpace(status.Description)
            ? status.ToString()
            : status.Description;
    }

    public static string TruncateErrorComment(string? errorComment, int maxLength = MaxErrorCommentLength)
    {
        if (maxLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxLength), "Max length must be greater than zero.");
        }

        if (string.IsNullOrEmpty(errorComment) || errorComment.Length <= maxLength)
        {
            return errorComment ?? string.Empty;
        }

        return errorComment[..maxLength];
    }
}
