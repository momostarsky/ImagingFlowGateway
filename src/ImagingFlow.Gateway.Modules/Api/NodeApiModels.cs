namespace ImagingFlow.Gateway.Api;

/// <summary>
/// Error codes returned by the node management API.
/// </summary>
public static class NodeApiErrorCodes
{
    public const string NodeNotFound = "NODE_NOT_FOUND";
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string EchoFailed = "ECHO_FAILED";
}

/// <summary>
/// JSON payload accepted by the node create and update endpoints.
/// </summary>
public sealed record NodeWriteRequest(
    string? Name,
    string? AeTitle,
    string? Host,
    int Port,
    string? Role,
    bool? Enabled);

/// <summary>
/// JSON representation of a DICOM node returned by the API.
/// </summary>
public sealed record NodeResponse(
    Guid Id,
    string Name,
    string AeTitle,
    string? Host,
    int Port,
    string Role,
    bool Enabled);

/// <summary>
/// Standard error payload returned by the API.
/// </summary>
public sealed record ApiErrorResponse(
    string ErrorCode,
    string ErrorMessage,
    IReadOnlyList<string> Errors);

/// <summary>
/// Result of a C-ECHO verification executed against a remote DICOM node.
/// </summary>
public sealed record NodeEchoResponse(
    Guid NodeId,
    string AeTitle,
    string Host,
    int Port,
    bool Success,
    ushort? StatusCode,
    string? ErrorCode,
    string? ErrorMessage);
