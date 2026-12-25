using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Persistence.Entities;

/// <summary>
/// 受保护清理的逐对象记录：先持久化再删除，保留结果、校验副本与错误信息。
/// </summary>
public sealed class CleanupRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CleanupJobId { get; set; }

    public Guid ObjectId { get; set; }

    public string LocalPath { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public Guid? VerifiedCopyId { get; set; }

    public string Reason { get; set; } = string.Empty;

    public CleanupRecordOutcome Outcome { get; set; } = CleanupRecordOutcome.Pending;

    public DateTimeOffset? DeletedAt { get; set; }

    public string? ErrorCode { get; set; }

    public string? ErrorMessage { get; set; }
}
