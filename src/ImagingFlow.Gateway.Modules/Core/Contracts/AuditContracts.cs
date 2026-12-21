using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

public sealed record AuditEntry(
    string Actor,
    string Action,
    string Resource,
    DateTimeOffset Timestamp,
    AuditOutcome Outcome);

public interface IAuditEventWriter
{
    Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken);
}
