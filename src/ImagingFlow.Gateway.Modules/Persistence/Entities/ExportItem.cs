using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class ExportItem
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ExportJobId { get; set; }

    public Guid ObjectId { get; set; }

    public string OutputPath { get; set; } = string.Empty;

    public string OutputSopInstanceUid { get; set; } = string.Empty;

    public ExportItemStatus Status { get; set; } = ExportItemStatus.Pending;

    public string? ErrorCode { get; set; }

    public string? ErrorMessage { get; set; }

    public string? ValidationResult { get; set; }

    public bool BurnedInRisk { get; set; }

    public string? Checksum { get; set; }
}
