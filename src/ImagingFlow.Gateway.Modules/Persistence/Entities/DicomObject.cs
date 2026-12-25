using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class DicomObject
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string SopInstanceUid { get; set; } = string.Empty;

    public string SopClassUid { get; set; } = string.Empty;

    public string StudyUid { get; set; } = string.Empty;

    public string SeriesUid { get; set; } = string.Empty;

    public string? Modality { get; set; }

    public DateOnly? StudyDate { get; set; }

    public DateOnly? SeriesDate { get; set; }

    public string? BodyPartExamined { get; set; }

    public string FilePath { get; set; } = string.Empty;

    public long Size { get; set; }

    public string Checksum { get; set; } = string.Empty;

    public string? SourceAeTitle { get; set; }

    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;

    public RoutingStatus RoutingStatus { get; set; } = RoutingStatus.Pending;

    public Guid? RouteRuleId { get; set; }
}
