using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

public sealed class AuditEventWriter : IAuditEventWriter
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public AuditEventWriter(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            Actor = entry.Actor,
            Action = entry.Action,
            Resource = entry.Resource,
            Timestamp = entry.Timestamp,
            Outcome = entry.Outcome,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
