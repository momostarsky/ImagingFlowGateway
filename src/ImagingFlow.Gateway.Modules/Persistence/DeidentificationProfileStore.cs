using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>匿名化 Profile 的版本化持久化（同名递增版本）。</summary>
public sealed class DeidentificationProfileStore : IDeidentificationProfileStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public DeidentificationProfileStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<DeidentificationProfileDefinition>> ListAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.DeidentificationProfiles
            .AsNoTracking()
            .OrderBy(profile => profile.Name)
            .ThenByDescending(profile => profile.Version)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToDefinition).ToArray();
    }

    public async Task<DeidentificationProfileDefinition?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.DeidentificationProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(profile => profile.Id == id, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToDefinition(entity);
    }

    public async Task<DeidentificationProfileDefinition?> GetLatestByNameAsync(
        string name,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.DeidentificationProfiles
            .AsNoTracking()
            .Where(profile => profile.Name == name)
            .OrderByDescending(profile => profile.Version)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToDefinition(entity);
    }

    public async Task<DeidentificationProfileDefinition> CreateVersionAsync(
        DeidentificationProfileDraft draft,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var versions = await context.DeidentificationProfiles
            .AsNoTracking()
            .Where(profile => profile.Name == draft.Name)
            .Select(profile => profile.Version)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var nextVersion = versions.Count == 0 ? 1 : versions.Max() + 1;

        var entity = new DeidentificationProfile
        {
            Id = Guid.NewGuid(),
            Name = draft.Name,
            ProfileType = draft.ProfileType,
            BasicProfile = draft.BasicProfile,
            OptionFlags = draft.OptionFlags,
            DateShiftDays = draft.DateShiftDays,
            RuleTableVersion = draft.RuleTableVersion,
            RuleSnapshotHash = draft.RuleSnapshotHash,
            Version = nextVersion,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        context.DeidentificationProfiles.Add(entity);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ToDefinition(entity);
    }

    private static DeidentificationProfileDefinition ToDefinition(DeidentificationProfile entity) => new(
        entity.Id,
        entity.Name,
        entity.ProfileType,
        entity.BasicProfile,
        entity.OptionFlags,
        entity.DateShiftDays,
        entity.RuleTableVersion,
        entity.RuleSnapshotHash,
        entity.Version,
        entity.CreatedAt);
}
