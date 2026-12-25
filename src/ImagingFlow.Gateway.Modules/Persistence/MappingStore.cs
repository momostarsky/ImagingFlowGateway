using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Security;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// deident_mapping 的加密存储：source/target 以 AES-GCM 密文保存，HMAC 索引用于查找。
/// </summary>
public sealed class MappingStore : IMappingStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;
    private readonly IMappingKeyProvider _keyProvider;

    public MappingStore(
        IDbContextFactory<GatewayDbContext> contextFactory,
        IMappingKeyProvider keyProvider)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _keyProvider = keyProvider ?? throw new ArgumentNullException(nameof(keyProvider));
    }

    public async Task<string?> GetTargetAsync(
        Guid exportJobId,
        DeidentEntityType entityType,
        string sourceKey,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey);

        var key = _keyProvider.GetMappingKey();
        var hash = ComputeIndex(key, exportJobId, entityType, sourceKey);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.DeidentMappings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                mapping => mapping.ExportJobId == exportJobId
                    && mapping.EntityType == entityType
                    && mapping.SourceKeyHash == hash,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : MappingEncryption.Decrypt(key, entity.TargetValue, BuildAad(exportJobId, entityType, "target"));
    }

    public async Task<string> SaveAsync(
        Guid exportJobId,
        DeidentEntityType entityType,
        string sourceKey,
        string targetValue,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetValue);

        var key = _keyProvider.GetMappingKey();
        var hash = ComputeIndex(key, exportJobId, entityType, sourceKey);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.DeidentMappings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                mapping => mapping.ExportJobId == exportJobId
                    && mapping.EntityType == entityType
                    && mapping.SourceKeyHash == hash,
                cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return MappingEncryption.Decrypt(key, existing.TargetValue, BuildAad(exportJobId, entityType, "target"));
        }

        var entity = new DeidentMapping
        {
            Id = Guid.NewGuid(),
            ExportJobId = exportJobId,
            EntityType = entityType,
            SourceKeyHash = hash,
            SourceKey = MappingEncryption.Encrypt(key, sourceKey, BuildAad(exportJobId, entityType, "source")),
            TargetValue = MappingEncryption.Encrypt(key, targetValue, BuildAad(exportJobId, entityType, "target")),
            CreatedAt = DateTimeOffset.UtcNow,
        };
        context.DeidentMappings.Add(entity);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return targetValue;
        }
        catch (DbUpdateException)
        {
            context.Entry(entity).State = EntityState.Detached;
            var winner = await context.DeidentMappings
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    mapping => mapping.ExportJobId == exportJobId
                        && mapping.EntityType == entityType
                        && mapping.SourceKeyHash == hash,
                    cancellationToken)
                .ConfigureAwait(false);
            if (winner is null)
            {
                throw;
            }

            return MappingEncryption.Decrypt(key, winner.TargetValue, BuildAad(exportJobId, entityType, "target"));
        }
    }

    public async Task<IReadOnlyList<DeidentMappingView>> ListAsync(
        Guid exportJobId,
        DeidentEntityType? entityType,
        CancellationToken cancellationToken)
    {
        var key = _keyProvider.GetMappingKey();
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = context.DeidentMappings.AsNoTracking().Where(mapping => mapping.ExportJobId == exportJobId);
        if (entityType is not null)
        {
            query = query.Where(mapping => mapping.EntityType == entityType.Value);
        }

        var rows = await query
            .OrderBy(mapping => mapping.CreatedAt)
            .ThenBy(mapping => mapping.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(row => ToView(key, row)).ToArray();
    }

    public async Task<DeidentMappingView?> FindByTargetAsync(
        Guid exportJobId,
        DeidentEntityType entityType,
        string targetValue,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetValue);
        var rows = await ListAsync(exportJobId, entityType, cancellationToken).ConfigureAwait(false);
        return rows.FirstOrDefault(row => string.Equals(row.TargetValue, targetValue, StringComparison.Ordinal));
    }

    public async Task<bool> ContainsTargetAsync(
        Guid exportJobId,
        DeidentEntityType entityType,
        string targetValue,
        CancellationToken cancellationToken)
    {
        var found = await FindByTargetAsync(exportJobId, entityType, targetValue, cancellationToken).ConfigureAwait(false);
        return found is not null;
    }

    private static DeidentMappingView ToView(byte[] key, DeidentMapping entity)
    {
        var source = MappingEncryption.Decrypt(key, entity.SourceKey, BuildAad(entity.ExportJobId, entity.EntityType, "source"));
        var target = MappingEncryption.Decrypt(key, entity.TargetValue, BuildAad(entity.ExportJobId, entity.EntityType, "target"));
        return new DeidentMappingView(entity.Id, entity.ExportJobId, entity.EntityType, source, target, entity.CreatedAt);
    }

    private static string ComputeIndex(byte[] key, Guid exportJobId, DeidentEntityType entityType, string sourceKey)
    {
        var indexKey = MappingEncryption.DeriveSubkey(key, $"index:{exportJobId:D}:{entityType}");
        return MappingEncryption.ComputeIndex(indexKey, sourceKey);
    }

    private static string BuildAad(Guid exportJobId, DeidentEntityType entityType, string field)
        => $"deident_mapping:{exportJobId:D}:{entityType}:{field}";
}
