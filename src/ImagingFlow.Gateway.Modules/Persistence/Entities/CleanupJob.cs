using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class CleanupJob
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public int DeletedCount { get; set; }

    public int FailedCount { get; set; }

    public CleanupJobStatus Status { get; set; } = CleanupJobStatus.Pending;

    public CleanupJobMode Mode { get; set; } = CleanupJobMode.DryRun;

    public int CandidateCount { get; set; }

    public long CandidateBytes { get; set; }

    public long TotalBytes { get; set; }
}
