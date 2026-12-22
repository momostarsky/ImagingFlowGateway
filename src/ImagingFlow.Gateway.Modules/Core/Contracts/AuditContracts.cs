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

public static class AuditEventQueryLimits
{
    public const int DefaultListLimit = 50;
    public const int MaxListLimit = 200;
}

public enum AuditEventSortField
{
    Timestamp,
    Id,
    Actor,
    Action,
}

public sealed record AuditEventRecord(
    Guid Id,
    string Actor,
    string Action,
    string Resource,
    DateTimeOffset Timestamp,
    AuditOutcome Outcome);

public sealed record AuditEventQuery(
    DateTimeOffset? From,
    DateTimeOffset? To,
    string? Actor,
    string? Action,
    string? Resource,
    AuditOutcome? Outcome,
    int Limit,
    int Offset,
    AuditEventSortField SortField = AuditEventSortField.Timestamp,
    bool SortDescending = true);

public sealed record AuditEventQueryResult(
    IReadOnlyList<AuditEventRecord> Items,
    int Total);

public interface IAuditEventQueryStore
{
    Task<AuditEventQueryResult> QueryAsync(AuditEventQuery query, CancellationToken cancellationToken);
}
