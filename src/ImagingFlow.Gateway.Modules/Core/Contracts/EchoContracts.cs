namespace ImagingFlow.Gateway.Core.Contracts;

public sealed record DicomEchoRequest(
    string Host,
    int Port,
    string CallingAe,
    string CalledAe);

public sealed record DicomEchoResult(
    bool Success,
    bool Retryable,
    string? ErrorCode,
    string? ErrorMessage,
    ushort? StatusCode)
{
    public static DicomEchoResult Succeeded(ushort statusCode)
        => new(true, false, null, null, statusCode);

    public static DicomEchoResult Failed(bool retryable, string errorCode, string errorMessage, ushort? statusCode = null)
        => new(false, retryable, errorCode, errorMessage, statusCode);
}

public interface IDicomEchoScu
{
    Task<DicomEchoResult> SendAsync(DicomEchoRequest request, CancellationToken cancellationToken);
}
