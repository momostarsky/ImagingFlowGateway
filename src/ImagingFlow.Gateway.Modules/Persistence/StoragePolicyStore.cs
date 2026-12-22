using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Validates storage policy writes independently of persistence so the rules are unit-testable.
/// </summary>
public static class StoragePolicyValidation
{
    public const string ValidationFailedErrorCode = "STORAGE_POLICY_VALIDATION_FAILED";
    public const string HighRiskConfirmationErrorCode = "HIGH_RISK_CONFIRMATION_REQUIRED";

    public static StoragePolicySnapshot CreateDefault(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new StoragePolicySnapshot(
            options.RetentionDays,
            SyncWindowStart: null,
            SyncWindowEnd: null,
            options.CleanupEnabled,
            options.AllowCleanupWithoutArchive);
    }

    public static StoragePolicyUpdateResult? Validate(StoragePolicySnapshot policy, bool confirmHighRisk)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (policy.RetentionDays < 1)
        {
            return StoragePolicyUpdateResult.Failed(
                StoragePolicyUpdateStatus.ValidationFailed,
                ValidationFailedErrorCode,
                "RetentionDays must be greater than or equal to 1.");
        }

        if (policy.SyncWindowStart.HasValue != policy.SyncWindowEnd.HasValue)
        {
            return StoragePolicyUpdateResult.Failed(
                StoragePolicyUpdateStatus.ValidationFailed,
                ValidationFailedErrorCode,
                "SyncWindowStart and SyncWindowEnd must both be provided or both be omitted.");
        }

        if (policy.SyncWindowStart.HasValue
            && policy.SyncWindowEnd.HasValue
            && policy.SyncWindowStart.Value >= policy.SyncWindowEnd.Value)
        {
            return StoragePolicyUpdateResult.Failed(
                StoragePolicyUpdateStatus.ValidationFailed,
                ValidationFailedErrorCode,
                "SyncWindowStart must be earlier than SyncWindowEnd.");
        }

        if (policy.AllowCleanupWithoutArchive && !confirmHighRisk)
        {
            return StoragePolicyUpdateResult.Failed(
                StoragePolicyUpdateStatus.HighRiskConfirmationRequired,
                HighRiskConfirmationErrorCode,
                "AllowCleanupWithoutArchive=true requires confirmHighRisk=true.");
        }

        return null;
    }
}

/// <summary>
/// Persists the singleton storage_policy row, seeding defaults from Storage options and auditing changes.
/// </summary>
public sealed class StoragePolicyStore : IStoragePolicyStore
{
    public const string AuditAction = "STORAGE_POLICY_CHANGED";
    public const string AuditActor = "API";
    public const string AuditResource = "storage_policy";

    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;
    private readonly StorageOptions _options;
    private readonly IAuditEventWriter _auditEventWriter;

    public StoragePolicyStore(
        IDbContextFactory<GatewayDbContext> contextFactory,
        StorageOptions options,
        IAuditEventWriter auditEventWriter)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _auditEventWriter = auditEventWriter ?? throw new ArgumentNullException(nameof(auditEventWriter));
    }

    public async Task<StoragePolicySnapshot> GetOrCreateAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.StoragePolicies
            .AsNoTracking()
            .OrderBy(policy => policy.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return ToSnapshot(existing);
        }

        var defaults = StoragePolicyValidation.CreateDefault(_options);
        var created = new StoragePolicy
        {
            Id = Guid.NewGuid(),
            RetentionDays = defaults.RetentionDays,
            SyncWindowStart = defaults.SyncWindowStart,
            SyncWindowEnd = defaults.SyncWindowEnd,
            CleanupEnabled = defaults.CleanupEnabled,
            AllowCleanupWithoutArchive = defaults.AllowCleanupWithoutArchive,
        };
        context.StoragePolicies.Add(created);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return ToSnapshot(created);
        }
        catch (DbUpdateException)
        {
            await using var verifyContext = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var winner = await verifyContext.StoragePolicies
                .AsNoTracking()
                .OrderBy(policy => policy.Id)
                .FirstAsync(cancellationToken)
                .ConfigureAwait(false);
            return ToSnapshot(winner);
        }
    }

    public async Task<StoragePolicyUpdateResult> UpdateAsync(
        StoragePolicySnapshot policy,
        bool confirmHighRisk,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var validation = StoragePolicyValidation.Validate(policy, confirmHighRisk);
        if (validation is not null)
        {
            return validation;
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.StoragePolicies
            .OrderBy(item => item.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            entity = new StoragePolicy
            {
                Id = Guid.NewGuid(),
                RetentionDays = policy.RetentionDays,
                SyncWindowStart = policy.SyncWindowStart,
                SyncWindowEnd = policy.SyncWindowEnd,
                CleanupEnabled = policy.CleanupEnabled,
                AllowCleanupWithoutArchive = policy.AllowCleanupWithoutArchive,
            };
            context.StoragePolicies.Add(entity);
        }
        else
        {
            entity.RetentionDays = policy.RetentionDays;
            entity.SyncWindowStart = policy.SyncWindowStart;
            entity.SyncWindowEnd = policy.SyncWindowEnd;
            entity.CleanupEnabled = policy.CleanupEnabled;
            entity.AllowCleanupWithoutArchive = policy.AllowCleanupWithoutArchive;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = ToSnapshot(entity);
        await _auditEventWriter.WriteAsync(
            new AuditEntry(
                AuditActor,
                AuditAction,
                $"{AuditResource}:{entity.Id}",
                DateTimeOffset.UtcNow,
                AuditOutcome.Success),
            cancellationToken).ConfigureAwait(false);
        return StoragePolicyUpdateResult.Succeeded(snapshot);
    }

    private static StoragePolicySnapshot ToSnapshot(StoragePolicy policy)
        => new(
            policy.RetentionDays,
            policy.SyncWindowStart,
            policy.SyncWindowEnd,
            policy.CleanupEnabled,
            policy.AllowCleanupWithoutArchive);
}
