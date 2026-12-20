using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class ExportJob
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid QueryId { get; set; }

    public Guid ProfileId { get; set; }

    public string ProfileSnapshotHash { get; set; } = string.Empty;

    public ExportJobStatus Status { get; set; } = ExportJobStatus.Pending;

    public string DestinationPath { get; set; } = string.Empty;

    public int TotalObjects { get; set; }

    public int ExportedObjects { get; set; }

    public int FailedObjects { get; set; }

    public long ReservedBytes { get; set; }

    public string? ManifestSha256 { get; set; }

    public string? PackageSha256 { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public string CreatedBy { get; set; } = string.Empty;
}
