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

    public static DicomStatus MapFailureKind(CStoreFailureKind failureKind)
        => failureKind switch
        {
            CStoreFailureKind.Capacity => DicomStatus.StorageStorageOutOfResources,
            CStoreFailureKind.Storage => DicomStatus.StorageStorageOutOfResources,
            CStoreFailureKind.Validation => DicomStatus.StorageCannotUnderstand,
            _ => DicomStatus.ProcessingFailure,
        };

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
