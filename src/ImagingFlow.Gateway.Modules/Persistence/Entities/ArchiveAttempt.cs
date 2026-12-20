using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class ArchiveAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ArchiveJobId { get; set; }

    public Guid ObjectId { get; set; }

    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? EndedAt { get; set; }

    public ArchiveAttemptResult Result { get; set; } = ArchiveAttemptResult.Failure;

    public string? ErrorMessage { get; set; }
}
