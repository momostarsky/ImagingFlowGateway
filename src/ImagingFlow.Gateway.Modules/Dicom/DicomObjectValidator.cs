using FellowOakDicom;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Result of validating a DICOM object against the gateway's supported SOP Class and Transfer Syntax matrix.
/// </summary>
public sealed record DicomObjectValidationResult(bool Success, string ErrorCode, string ErrorMessage)
{
    public static DicomObjectValidationResult Succeeded()
        => new(true, string.Empty, string.Empty);

    public static DicomObjectValidationResult Failed(string errorCode, string errorMessage)
        => new(false, errorCode, errorMessage);
}

/// <summary>
/// Validates DICOM files before sending or accepting them for C-STORE.
/// </summary>
public static class DicomObjectValidator
{
    public const string InvalidDicomFileErrorCode = "INVALID_DICOM_FILE";
    public const string UnsupportedSopClassErrorCode = "UNSUPPORTED_SOP_CLASS";
    public const string UnsupportedTransferSyntaxErrorCode = "UNSUPPORTED_TRANSFER_SYNTAX";
    public const string ObjectFileMissingErrorCode = "OBJECT_FILE_MISSING";

    public static DicomObjectValidationResult ValidateFile(
        string filePath,
        DicomCompatibilityPolicy? compatibilityPolicy = null,
        string? callingAeTitle = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            return DicomObjectValidationResult.Failed(
                ObjectFileMissingErrorCode,
                $"The object file '{filePath}' does not exist.");
        }

        DicomFile file;
        try
        {
            file = DicomFile.Open(filePath);
        }
        catch (Exception exception) when (exception is DicomFileException or DicomDataException or IOException or UnauthorizedAccessException)
        {
            return DicomObjectValidationResult.Failed(
                InvalidDicomFileErrorCode,
                $"The file '{filePath}' is not a valid DICOM file: {exception.Message}");
        }

        return ValidateFile(file, compatibilityPolicy, callingAeTitle);
    }

    public static DicomObjectValidationResult ValidateFile(
        DicomFile file,
        DicomCompatibilityPolicy? compatibilityPolicy = null,
        string? callingAeTitle = null)
    {
        ArgumentNullException.ThrowIfNull(file);

        var sopClassUid = TryGetSopClassUid(file);
        if (sopClassUid is null || !DicomSopClassSupport.IsSupportedStorageSopClass(sopClassUid))
        {
            return DicomObjectValidationResult.Failed(
                UnsupportedSopClassErrorCode,
                $"The SOP Class '{sopClassUid?.UID ?? "(missing)"}' is not supported for C-STORE.");
        }

        var transferSyntaxUid = TryGetTransferSyntaxUid(file);
        var transferSyntaxAccepted = DicomTransferSyntaxSupport.IsSupportedTransferSyntax(transferSyntaxUid)
            || (compatibilityPolicy?.IsPermissiveTransferSyntaxAllowed(transferSyntaxUid, callingAeTitle) ?? false);
        if (transferSyntaxUid is null || !transferSyntaxAccepted)
        {
            return DicomObjectValidationResult.Failed(
                UnsupportedTransferSyntaxErrorCode,
                $"The Transfer Syntax '{transferSyntaxUid ?? "(missing)"}' is not supported for C-STORE.");
        }

        return DicomObjectValidationResult.Succeeded();
    }

    private static DicomUID? TryGetSopClassUid(DicomFile file)
    {
        if (!file.Dataset.TryGetSingleValue<string>(DicomTag.SOPClassUID, out var text)
            || !DicomUidValidator.IsValid(text))
        {
            return null;
        }

        return DicomUID.Parse(text);
    }

    internal static string? TryGetTransferSyntaxUid(DicomFile file)
    {
        var fileMetaUid = TryGetFileMetaTransferSyntaxUid(file);
        if (!string.IsNullOrWhiteSpace(fileMetaUid))
        {
            return fileMetaUid;
        }

        return TryGetDatasetTransferSyntaxUid(file.Dataset);
    }

    internal static string? TryGetDatasetTransferSyntaxUid(DicomDataset dataset)
        => dataset.InternalTransferSyntax?.UID.UID;

    private static string? TryGetFileMetaTransferSyntaxUid(DicomFile file)
    {
        if (file.FileMetaInfo is null)
        {
            return null;
        }

        try
        {
            return file.FileMetaInfo.TransferSyntax.UID.UID;
        }
        catch (DicomDataException)
        {
            // Fall back to the dataset transfer syntax.
            return null;
        }
    }
}
