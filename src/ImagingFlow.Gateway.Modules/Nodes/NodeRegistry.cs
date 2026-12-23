using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Nodes;

/// <summary>
/// Validates and persists local and remote DICOM node registrations.
/// </summary>
public sealed class NodeRegistry : INodeRegistry
{
    private readonly INodeStore _store;

    public NodeRegistry(INodeStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public Task<IReadOnlyList<DicomNodeDetails>> ListAsync(CancellationToken cancellationToken)
        => _store.ListAsync(cancellationToken);

    public Task<DicomNodeDetails?> GetAsync(Guid id, CancellationToken cancellationToken)
        => _store.GetAsync(id, cancellationToken);

    public async Task<NodeOperationResult> CreateAsync(
        DicomNodeRegistration registration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);

        var errors = NodeValidationRules.Validate(registration);
        if (errors.Count > 0)
        {
            return NodeOperationResult.Invalid(errors);
        }

        var normalized = Normalize(
            Guid.NewGuid(),
            registration.Name,
            registration.AeTitle,
            registration.Host,
            registration.Port,
            registration.Role,
            registration.Enabled,
            registration.UseTls);

        var conflict = await CheckConflictsAsync(normalized, existingId: null, cancellationToken).ConfigureAwait(false);
        if (conflict is not null)
        {
            return conflict;
        }

        var created = await _store.AddAsync(normalized, cancellationToken).ConfigureAwait(false);
        return NodeOperationResult.Succeeded(created);
    }

    public async Task<NodeOperationResult> UpdateAsync(
        Guid id,
        DicomNodeUpdate update,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        var errors = NodeValidationRules.Validate(update);
        if (errors.Count > 0)
        {
            return NodeOperationResult.Invalid(errors);
        }

        var existing = await _store.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return NodeOperationResult.NotFound();
        }

        var normalized = Normalize(
            id,
            update.Name,
            update.AeTitle,
            update.Host,
            update.Port,
            update.Role,
            update.Enabled,
            update.UseTls);

        var conflict = await CheckConflictsAsync(normalized, existingId: id, cancellationToken).ConfigureAwait(false);
        if (conflict is not null)
        {
            return conflict;
        }

        var updated = await _store.UpdateAsync(normalized, cancellationToken).ConfigureAwait(false);
        return updated is null
            ? NodeOperationResult.NotFound()
            : NodeOperationResult.Succeeded(updated);
    }

    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
        => _store.DeleteAsync(id, cancellationToken);

    private async Task<NodeOperationResult?> CheckConflictsAsync(
        DicomNodeDetails candidate,
        Guid? existingId,
        CancellationToken cancellationToken)
    {
        var sameAeTitle = await _store.FindByAeTitleAsync(candidate.AeTitle, cancellationToken).ConfigureAwait(false);
        if (sameAeTitle is not null && sameAeTitle.Id != existingId)
        {
            return NodeOperationResult.Conflict(
                "DUPLICATE_AE_TITLE",
                $"A DICOM node with AE Title '{candidate.AeTitle}' already exists.");
        }

        if (candidate.Role == DicomNodeRole.Local)
        {
            var hasLocal = await _store.HasLocalNodeAsync(cancellationToken).ConfigureAwait(false);
            if (hasLocal && existingId is null)
            {
                return NodeOperationResult.Conflict(
                    "LOCAL_NODE_EXISTS",
                    "A local DICOM node is already registered.");
            }

            if (hasLocal && existingId is not null)
            {
                var existing = await _store.GetAsync(existingId.Value, cancellationToken).ConfigureAwait(false);
                if (existing is not null && existing.Role != DicomNodeRole.Local)
                {
                    return NodeOperationResult.Conflict(
                        "LOCAL_NODE_EXISTS",
                        "A local DICOM node is already registered.");
                }
            }
        }

        if (candidate.Role == DicomNodeRole.Remote && !string.IsNullOrWhiteSpace(candidate.Host))
        {
            var sameEndpoint = await _store
                .FindByEndpointAsync(candidate.Host, candidate.Port, cancellationToken)
                .ConfigureAwait(false);
            if (sameEndpoint is not null && sameEndpoint.Id != existingId)
            {
                return NodeOperationResult.Conflict(
                    "DUPLICATE_ENDPOINT",
                    $"A DICOM node with endpoint '{candidate.Host}:{candidate.Port}' already exists.");
            }
        }

        return null;
    }

    private static DicomNodeDetails Normalize(
        Guid id,
        string name,
        string aeTitle,
        string? host,
        int port,
        DicomNodeRole role,
        bool enabled,
        bool useTls)
        => new(
            id,
            name.Trim(),
            aeTitle.Trim(),
            string.IsNullOrWhiteSpace(host) ? null : host.Trim(),
            port,
            role,
            enabled,
            useTls);
}
