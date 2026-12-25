namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class ResearchQuery
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public string FilterExpression { get; set; } = "{}";

    public string FilterSnapshot { get; set; } = "{}";

    public string MatchedObjectIds { get; set; } = "[]";

    public string ExcludedReasons { get; set; } = "{}";

    public int MatchedStudyCount { get; set; }

    public int MatchedObjectCount { get; set; }

    public long EstimatedBytes { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
