using System.Text.Json;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>科研查询快照的持久化实现。</summary>
public sealed class ResearchQueryStore : IResearchQueryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public ResearchQueryStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task SaveAsync(ResearchQuerySnapshot snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.ResearchQueries.Add(new ResearchQuery
        {
            Id = snapshot.Id,
            Name = snapshot.Name,
            FilterExpression = snapshot.FilterExpression,
            FilterSnapshot = snapshot.FilterSnapshot,
            MatchedObjectIds = JsonSerializer.Serialize(snapshot.MatchedObjectIds, JsonOptions),
            ExcludedReasons = snapshot.ExcludedReasons,
            MatchedStudyCount = snapshot.MatchedStudyCount,
            MatchedObjectCount = snapshot.MatchedObjectCount,
            EstimatedBytes = snapshot.EstimatedBytes,
            CreatedBy = snapshot.CreatedBy,
            CreatedAt = snapshot.CreatedAt,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ResearchQuerySnapshot?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.ResearchQueries
            .AsNoTracking()
            .SingleOrDefaultAsync(query => query.Id == id, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToSnapshot(entity);
    }

    public async Task<IReadOnlyList<ResearchQuerySnapshot>> ListAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.ResearchQueries
            .AsNoTracking()
            .OrderByDescending(query => query.CreatedAt)
            .ThenBy(query => query.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToSnapshot).ToArray();
    }

    private static ResearchQuerySnapshot ToSnapshot(ResearchQuery entity)
    {
        Guid[] ids;
        try
        {
            ids = JsonSerializer.Deserialize<Guid[]>(entity.MatchedObjectIds, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            ids = [];
        }

        return new ResearchQuerySnapshot(
            entity.Id,
            entity.Name,
            entity.FilterExpression,
            entity.FilterSnapshot,
            ids,
            entity.ExcludedReasons,
            entity.MatchedStudyCount,
            0,
            entity.MatchedObjectCount,
            entity.EstimatedBytes,
            entity.CreatedBy,
            entity.CreatedAt);
    }
}
