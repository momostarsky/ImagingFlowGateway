using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Ingestion;

/// <summary>
/// Request-level validator used when only the Core contracts are available (for example in
/// isolated unit tests). Production hosts register <see cref="Dicom.DicomIngestionValidator"/>.
/// </summary>
internal sealed class RequestOnlyIngestionValidator : IIngestionValidator
{
    private const string RequestValidationFailedErrorCode = "VALIDATION_FAILED";

    public Task<IngestionValidationResult> ValidateFileAsync(
        string filePath,
        string? callingAeTitle,
        CancellationToken cancellationToken)
        => Task.FromResult(IngestionValidationResult.Failed(
            RequestValidationFailedErrorCode,
            "File validation is not available in the request-only validator."));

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
}
