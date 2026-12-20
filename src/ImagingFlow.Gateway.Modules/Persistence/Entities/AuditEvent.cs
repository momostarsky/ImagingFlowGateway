using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class AuditEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Actor { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    public string Resource { get; set; } = string.Empty;

    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;

    public AuditOutcome Outcome { get; set; } = AuditOutcome.Success;
}
