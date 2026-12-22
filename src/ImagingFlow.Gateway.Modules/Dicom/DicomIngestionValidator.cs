using System.Security.Cryptography;
using FellowOakDicom;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Dicom;

namespace ImagingFlow.Gateway.Ingestion;

/// <summary>
/// Unified validation entry point for received DICOM objects: file checks, UID rules, SOP Class /
/// Transfer Syntax support, metadata extraction, and a single-pass SHA-256 calculation.
/// </summary>
public sealed class DicomIngestionValidator : IIngestionValidator
{
    public const string EmptyFileErrorCode = "EMPTY_FILE";
    public const string MaxObjectSizeExceededErrorCode = "MAX_OBJECT_SIZE_EXCEEDED";
    public const string InvalidUidErrorCode = "INVALID_UID";
    public const string SopInstanceUidMismatchErrorCode = "SOP_INSTANCE_UID_MISMATCH";
    public const string ObjectFileReadFailedErrorCode = "OBJECT_FILE_READ_FAILED";
    public const string RequestValidationFailedErrorCode = "VALIDATION_FAILED";

    private readonly long _maxObjectSizeBytes;
    private readonly DicomCompatibilityPolicy _compatibilityPolicy;

    public DicomIngestionValidator(DicomOptions options)
        : this(
            (options ?? throw new ArgumentNullException(nameof(options))).MaxObjectSizeBytes,
            new DicomCompatibilityPolicy(options.Compatibility))
    {
    }

    public DicomIngestionValidator(long maxObjectSizeBytes, DicomCompatibilityPolicy? compatibilityPolicy = null)
    {
        if (maxObjectSizeBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxObjectSizeBytes), "Max object size must be greater than zero.");
        }

        _maxObjectSizeBytes = maxObjectSizeBytes;
        _compatibilityPolicy = compatibilityPolicy ?? new DicomCompatibilityPolicy(new DicomCompatibilityOptions());
    }

    public async Task<IngestionValidationResult> ValidateFileAsync(
        string filePath,
        string? callingAeTitle,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return IngestionValidationResult.Failed(
                DicomObjectValidator.ObjectFileMissingErrorCode,
                "Temp file path is required.");
        }

        if (!File.Exists(filePath))
        {
            return IngestionValidationResult.Failed(
                DicomObjectValidator.ObjectFileMissingErrorCode,
                "Received DICOM file is not available on disk.");
        }

        long sizeBytes;
        try
        {
            sizeBytes = new FileInfo(filePath).Length;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return IngestionValidationResult.Failed(
                ObjectFileReadFailedErrorCode,
                $"Failed to inspect the received DICOM file: {exception.Message}");
        }

        if (sizeBytes <= 0)
        {
            return IngestionValidationResult.Failed(EmptyFileErrorCode, "Received DICOM file is empty.");
        }

        if (sizeBytes > _maxObjectSizeBytes)
        {
            return IngestionValidationResult.Failed(
                MaxObjectSizeExceededErrorCode,
                $"Received object size {sizeBytes} exceeds the configured maximum of {_maxObjectSizeBytes} bytes.");
        }

        DicomFile file;
        try
        {
            file = DicomFile.Open(filePath);
        }
        catch (Exception exception) when (exception is DicomFileException or DicomDataException or IOException or UnauthorizedAccessException)
        {
            return IngestionValidationResult.Failed(
                DicomObjectValidator.InvalidDicomFileErrorCode,
                $"The file is not a valid DICOM file: {exception.Message}");
        }

        var objectValidation = DicomObjectValidator.ValidateFile(file, _compatibilityPolicy, callingAeTitle);
        if (!objectValidation.Success)
        {
            return IngestionValidationResult.Failed(objectValidation.ErrorCode, objectValidation.ErrorMessage);
        }

        CStoreMetadata metadata;
        try
        {
            metadata = DicomMetadataExtractor.Extract(file);
        }
        catch (InvalidOperationException exception)
        {
            return IngestionValidationResult.Failed(InvalidUidErrorCode, exception.Message);
        }

        var sourceAeTitle = string.IsNullOrWhiteSpace(callingAeTitle)
            ? metadata.SourceAeTitle
            : callingAeTitle.Trim();
        metadata = metadata with { SourceAeTitle = sourceAeTitle };

        var uidError = ValidateMetadataUids(metadata);
        if (uidError is not null)
        {
            return IngestionValidationResult.Failed(InvalidUidErrorCode, uidError);
        }

        var mediaStorageSopInstanceUid = TryGetMediaStorageSopInstanceUid(file);
        if (!string.IsNullOrWhiteSpace(mediaStorageSopInstanceUid)
            && !string.Equals(mediaStorageSopInstanceUid, metadata.SopInstanceUid, StringComparison.Ordinal))
        {
            return IngestionValidationResult.Failed(
                SopInstanceUidMismatchErrorCode,
                $"MediaStorageSOPInstanceUID '{mediaStorageSopInstanceUid}' does not match dataset SOPInstanceUID '{metadata.SopInstanceUid}'.");
        }

        string sha256;
        try
        {
            await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            sha256 = Convert.ToHexString(hash);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return IngestionValidationResult.Failed(
                ObjectFileReadFailedErrorCode,
                $"Failed to read the received DICOM file: {exception.Message}");
        }

        var permissiveSyntaxUsed = !DicomTransferSyntaxSupport.IsSupportedTransferSyntax(metadata.TransferSyntaxUid)
            && _compatibilityPolicy.IsPermissiveTransferSyntaxAllowed(metadata.TransferSyntaxUid, callingAeTitle);

        return IngestionValidationResult.Succeeded(
            new ValidatedDicomObject(metadata, sizeBytes, sha256, permissiveSyntaxUsed));
    }

    public IngestionValidationResult ValidateRequest(CStoreIngestionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.TempFilePath))
        {
            return IngestionValidationResult.Failed(RequestValidationFailedErrorCode, "Temp file path is required.");
        }

        if (request.SizeBytes <= 0)
        {
            return IngestionValidationResult.Failed(RequestValidationFailedErrorCode, "Object size must be greater than zero.");
        }

        if (string.IsNullOrWhiteSpace(request.Sha256))
        {
            return IngestionValidationResult.Failed(RequestValidationFailedErrorCode, "SHA-256 checksum is required.");
        }

        var uidError = ValidateMetadataUids(request.Metadata);
        if (uidError is not null)
        {
            return IngestionValidationResult.Failed(RequestValidationFailedErrorCode, uidError);
        }

        return IngestionValidationResult.Succeeded(
            new ValidatedDicomObject(request.Metadata, request.SizeBytes, request.Sha256, false));
    }

    private static string? ValidateMetadataUids(CStoreMetadata metadata)
    {
        if (!DicomUidRules.IsValid(metadata.SopInstanceUid))
        {
            return $"Invalid SOP Instance UID: '{metadata.SopInstanceUid}'.";
        }

        if (!DicomUidRules.IsValid(metadata.SopClassUid))
        {
            return $"Invalid SOP Class UID: '{metadata.SopClassUid}'.";
        }

        if (!DicomUidRules.IsValid(metadata.StudyInstanceUid))
        {
            return $"Invalid Study Instance UID: '{metadata.StudyInstanceUid}'.";
        }

        if (!DicomUidRules.IsValid(metadata.SeriesInstanceUid))
        {
            return $"Invalid Series Instance UID: '{metadata.SeriesInstanceUid}'.";
        }

        if (!DicomUidRules.IsValid(metadata.TransferSyntaxUid))
        {
            return $"Invalid Transfer Syntax UID: '{metadata.TransferSyntaxUid}'.";
        }

        return null;
    }

    private static string? TryGetMediaStorageSopInstanceUid(DicomFile file)
    {
        if (file.FileMetaInfo is null)
        {
            return null;
        }

        try
        {
            var uid = file.FileMetaInfo.MediaStorageSOPInstanceUID?.UID;
            return string.IsNullOrWhiteSpace(uid) ? null : uid;
        }
        catch (DicomDataException)
        {
            return null;
        }
    }
}
