namespace ImagingFlow.Gateway.Core.Contracts;

public sealed record ValidatedDicomObject(
    CStoreMetadata Metadata,
    long SizeBytes,
    string Sha256,
    bool PermissiveSyntaxUsed);

public sealed record IngestionValidationResult(
    bool Success,
    string ErrorCode,
    string ErrorMessage,
    ValidatedDicomObject? ValidatedObject)
{
    public static IngestionValidationResult Succeeded(ValidatedDicomObject validatedObject)
        => new(true, string.Empty, string.Empty, validatedObject ?? throw new ArgumentNullException(nameof(validatedObject)));

    public static IngestionValidationResult Failed(string errorCode, string errorMessage)
        => new(false, errorCode, errorMessage, null);
}

public interface IIngestionValidator
{
    Task<IngestionValidationResult> ValidateFileAsync(
        string filePath,
        string? callingAeTitle,
        CancellationToken cancellationToken);

    IngestionValidationResult ValidateRequest(CStoreIngestionRequest request);
}
