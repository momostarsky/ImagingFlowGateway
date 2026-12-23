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
    bool? Enabled,
    bool? UseTls = null);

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
    bool Enabled,
    bool UseTls = false);

/// <summary>
/// Sort fields supported by the node list endpoint.
/// </summary>
public enum NodeSortField
{
    Name,
    Id,
    AeTitle,
}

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
