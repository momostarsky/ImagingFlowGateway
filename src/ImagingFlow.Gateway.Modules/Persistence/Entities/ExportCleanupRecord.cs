using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class ExportCleanupRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ExportJobId { get; set; }

    public string Path { get; set; } = string.Empty;

    public long DeletedBytes { get; set; }

    public string Reason { get; set; } = string.Empty;

    public CleanupRecordOutcome Outcome { get; set; } = CleanupRecordOutcome.Pending;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? DeletedAt { get; set; }
}
