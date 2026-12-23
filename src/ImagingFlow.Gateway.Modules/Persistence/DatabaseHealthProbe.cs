using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

/// <summary>
/// Probes database reachability and whether EF migrations are fully applied.
/// </summary>
public sealed class DatabaseHealthProbe : IDatabaseHealthProbe
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public DatabaseHealthProbe(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<DatabaseHealthProbeResult> CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var context = await _contextFactory
                .CreateDbContextAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!await context.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false))
            {
                return new DatabaseHealthProbeResult(
                    false,
                    false,
                    "DATABASE_UNREACHABLE",
                    "Database is unreachable.");
            }

            var pending = (await context.Database
                .GetPendingMigrationsAsync(cancellationToken)
                .ConfigureAwait(false))
                .ToArray();
            return pending.Length == 0
                ? new DatabaseHealthProbeResult(true, true)
                : new DatabaseHealthProbeResult(
                    true,
                    false,
                    "MIGRATIONS_PENDING",
                    "Database has pending migrations.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new DatabaseHealthProbeResult(
                false,
                false,
                "DATABASE_UNREACHABLE",
                "Database health probe failed.");
        }
    }
}
