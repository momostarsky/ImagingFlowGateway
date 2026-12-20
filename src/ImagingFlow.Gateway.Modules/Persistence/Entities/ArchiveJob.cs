using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class ArchiveJob
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public ArchiveJobStatus Status { get; set; } = ArchiveJobStatus.Pending;

    public string? Window { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}
