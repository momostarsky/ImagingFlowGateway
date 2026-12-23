using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Persists and queries DICOM node registrations in PostgreSQL.
/// </summary>
public sealed class DicomNodeStore : INodeStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public DicomNodeStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<DicomNodeDetails>> ListAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await context.DicomNodes
            .AsNoTracking()
            .OrderBy(node => node.Name)
            .ThenBy(node => node.Id)
            .Select(node => ToDetails(node))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<DicomNodeDetails?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var node = await context.DicomNodes
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
            .ConfigureAwait(false);

        return node is null ? null : ToDetails(node);
    }

    public async Task<DicomNodeDetails?> FindByAeTitleAsync(string aeTitle, CancellationToken cancellationToken)
    {
        var normalized = aeTitle.Trim();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var nodes = await context.DicomNodes
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var node = nodes.FirstOrDefault(
            candidate => string.Equals(candidate.AeTitle.Trim(), normalized, StringComparison.OrdinalIgnoreCase));

        return node is null ? null : ToDetails(node);
    }

    public async Task<DicomNodeDetails?> FindByEndpointAsync(string host, int port, CancellationToken cancellationToken)
    {
        var normalizedHost = host.Trim();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var nodes = await context.DicomNodes
            .AsNoTracking()
            .Where(candidate => candidate.Port == port && candidate.Host != null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var node = nodes.FirstOrDefault(
            candidate => string.Equals(candidate.Host!.Trim(), normalizedHost, StringComparison.OrdinalIgnoreCase));

        return node is null ? null : ToDetails(node);
    }

    public async Task<bool> HasLocalNodeAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await context.DicomNodes
            .AsNoTracking()
            .AnyAsync(node => node.Role == DicomNodeRole.Local, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<DicomNodeDetails> AddAsync(DicomNodeDetails node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = new DicomNode
        {
            Id = node.Id,
            Name = node.Name,
            AeTitle = node.AeTitle,
            Host = node.Host,
            Port = node.Port,
            Role = node.Role,
            Enabled = node.Enabled,
            UseTls = node.UseTls,
        };

        context.DicomNodes.Add(entity);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return ToDetails(entity);
    }

    public async Task<DicomNodeDetails?> UpdateAsync(DicomNodeDetails node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.DicomNodes
            .SingleOrDefaultAsync(candidate => candidate.Id == node.Id, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        entity.Name = node.Name;
        entity.AeTitle = node.AeTitle;
        entity.Host = node.Host;
        entity.Port = node.Port;
        entity.Role = node.Role;
        entity.Enabled = node.Enabled;
        entity.UseTls = node.UseTls;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return ToDetails(entity);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.DicomNodes
            .SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return false;
        }

        context.DicomNodes.Remove(entity);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static DicomNodeDetails ToDetails(DicomNode node)
        => new(node.Id, node.Name, node.AeTitle, node.Host, node.Port, node.Role, node.Enabled, node.UseTls);
}
