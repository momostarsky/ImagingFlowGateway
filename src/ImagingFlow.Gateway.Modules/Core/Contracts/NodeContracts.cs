using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// Request payload for registering a local or remote DICOM node.
/// </summary>
public sealed record DicomNodeRegistration
{
    public string Name { get; init; } = string.Empty;

    public string AeTitle { get; init; } = string.Empty;

    public string? Host { get; init; }

    public int Port { get; init; }

    public DicomNodeRole Role { get; init; } = DicomNodeRole.Remote;

    public bool Enabled { get; init; } = true;

    public bool UseTls { get; init; }
}

/// <summary>
/// Request payload for updating an existing DICOM node.
/// </summary>
public sealed record DicomNodeUpdate
{
    public string Name { get; init; } = string.Empty;

    public string AeTitle { get; init; } = string.Empty;

    public string? Host { get; init; }

    public int Port { get; init; }

    public DicomNodeRole Role { get; init; } = DicomNodeRole.Remote;

    public bool Enabled { get; init; } = true;

    public bool UseTls { get; init; }
}

/// <summary>
/// Persisted DICOM node representation returned by the node registry.
/// </summary>
public sealed record DicomNodeDetails(
    Guid Id,
    string Name,
    string AeTitle,
    string? Host,
    int Port,
    DicomNodeRole Role,
    bool Enabled,
    bool UseTls = false);

public enum NodeOperationStatus
{
    Success,
    ValidationFailed,
    NotFound,
    Conflict,
}

public sealed record NodeOperationResult(
    NodeOperationStatus Status,
    DicomNodeDetails? Node,
    string? ErrorCode,
    string? ErrorMessage,
    IReadOnlyList<string> Errors)
{
    public bool Success => Status == NodeOperationStatus.Success;

    public static NodeOperationResult Succeeded(DicomNodeDetails node)
        => new(NodeOperationStatus.Success, node, null, null, []);

    public static NodeOperationResult Invalid(IReadOnlyList<string> errors)
        => new(NodeOperationStatus.ValidationFailed, null, "VALIDATION_FAILED", "Node configuration is invalid.", errors);

    public static NodeOperationResult NotFound()
        => new(NodeOperationStatus.NotFound, null, "NODE_NOT_FOUND", "The DICOM node was not found.", []);

    public static NodeOperationResult Conflict(string errorCode, string errorMessage)
        => new(NodeOperationStatus.Conflict, null, errorCode, errorMessage, []);
}

/// <summary>
/// Node registry contract used by the API and other modules.
/// </summary>
public interface INodeRegistry
{
    Task<IReadOnlyList<DicomNodeDetails>> ListAsync(CancellationToken cancellationToken);

    Task<DicomNodeDetails?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<NodeOperationResult> CreateAsync(DicomNodeRegistration registration, CancellationToken cancellationToken);

    Task<NodeOperationResult> UpdateAsync(Guid id, DicomNodeUpdate update, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>
/// Persistence contract for DICOM node records.
/// </summary>
public interface INodeStore
{
    Task<IReadOnlyList<DicomNodeDetails>> ListAsync(CancellationToken cancellationToken);

    Task<DicomNodeDetails?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<DicomNodeDetails?> FindByAeTitleAsync(string aeTitle, CancellationToken cancellationToken);

    Task<DicomNodeDetails?> FindByEndpointAsync(string host, int port, CancellationToken cancellationToken);

    Task<bool> HasLocalNodeAsync(CancellationToken cancellationToken);

    Task<DicomNodeDetails> AddAsync(DicomNodeDetails node, CancellationToken cancellationToken);

    Task<DicomNodeDetails?> UpdateAsync(DicomNodeDetails node, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}
