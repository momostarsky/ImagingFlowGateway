using System.Text.Json;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Research.Filter;

/// <summary>科研筛选预览与快照冻结：预览只返回计数与容量，不返回患者直接标识。</summary>
public sealed class ResearchQueryService : IResearchQueryService
{
    private readonly IResearchObjectCatalog _catalog;
    private readonly IResearchQueryStore _store;
    private readonly ResearchOptions _options;
    private readonly TimeProvider _timeProvider;

    public ResearchQueryService(
        IResearchObjectCatalog catalog,
        IResearchQueryStore store,
        ResearchOptions options,
        TimeProvider? timeProvider = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ResearchPreviewResult> PreviewAsync(ResearchFilter filter, CancellationToken cancellationToken)
    {
        var validationErrors = ResearchFilterValidator.Validate(filter, out var normalized);
        if (validationErrors.Count > 0)
        {
            return ResearchPreviewResult.Failed(
                ResearchErrorCodes.FilterInvalid,
                string.Join(" ", validationErrors));
        }

        var facts = await _catalog.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        var evaluation = Evaluate(normalized!, facts);
        if (evaluation.Objects.Count > _options.MaxQueryObjects)
        {
            return ResearchPreviewResult.Failed(
                ResearchErrorCodes.LimitObjectsExceeded,
                $"筛选命中 {evaluation.Objects.Count} 个对象，超过上限 {_options.MaxQueryObjects}，请缩小范围。");
        }

        if (evaluation.EstimatedBytes > _options.MaxQueryBytes)
        {
            return ResearchPreviewResult.Failed(
                ResearchErrorCodes.LimitBytesExceeded,
                $"筛选预估容量 {evaluation.EstimatedBytes} 字节超过上限 {_options.MaxQueryBytes}，请缩小范围。");
        }

        var warnings = new List<string>();
        if (evaluation.ExclusionDetails.Count > 0)
        {
            warnings.Add($"有 {evaluation.ExclusionDetails.Count} 个对象被排除（隔离/缺失/非持久化/文件缺失）。");
        }

        return ResearchPreviewResult.Succeeded(
            evaluation.StudyCount,
            evaluation.SeriesCount,
            evaluation.Objects.Count,
            evaluation.EstimatedBytes,
            evaluation.ExclusionCounts,
            warnings);
    }

    public async Task<ResearchFreezeResult> FreezeAsync(
        ResearchFilter filter,
        string name,
        string actor,
        CancellationToken cancellationToken)
    {
        var validationErrors = ResearchFilterValidator.Validate(filter, out var normalized);
        if (validationErrors.Count > 0)
        {
            return ResearchFreezeResult.Failed(
                ResearchErrorCodes.FilterInvalid,
                string.Join(" ", validationErrors));
        }

        if (string.IsNullOrWhiteSpace(actor))
        {
            actor = "unknown";
        }

        var facts = await _catalog.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        var evaluation = Evaluate(normalized!, facts);
        if (evaluation.Objects.Count == 0)
        {
            return ResearchFreezeResult.Failed(
                ResearchErrorCodes.QueryEmpty,
                "筛选未命中任何可导出对象。");
        }

        if (evaluation.Objects.Count > _options.MaxQueryObjects)
        {
            return ResearchFreezeResult.Failed(
                ResearchErrorCodes.LimitObjectsExceeded,
                $"筛选命中 {evaluation.Objects.Count} 个对象，超过上限 {_options.MaxQueryObjects}，请缩小范围。");
        }

        if (evaluation.EstimatedBytes > _options.MaxQueryBytes)
        {
            return ResearchFreezeResult.Failed(
                ResearchErrorCodes.LimitBytesExceeded,
                $"筛选预估容量 {evaluation.EstimatedBytes} 字节超过上限 {_options.MaxQueryBytes}，请缩小范围。");
        }

        var now = _timeProvider.GetUtcNow();
        var filterJson = ResearchFilterJson.Serialize(normalized!);
        var excludedReasons = JsonSerializer.Serialize(new
        {
            summary = new
            {
                quarantined = evaluation.ExclusionCounts.Quarantined,
                missing = evaluation.ExclusionCounts.Missing,
                nonPersisted = evaluation.ExclusionCounts.NonPersisted,
                fileMissing = evaluation.ExclusionCounts.FileMissing,
            },
            items = evaluation.ExclusionDetails.Select(item => new
            {
                objectId = item.ObjectId,
                reason = item.Reason.ToString(),
            }),
        }, ResearchFilterJson.SerializerOptions);

        var snapshot = new ResearchQuerySnapshot(
            Guid.NewGuid(),
            string.IsNullOrWhiteSpace(name) ? $"research-query-{now:yyyyMMddHHmmss}" : name.Trim(),
            filterJson,
            filterJson,
            evaluation.Objects.Select(item => item.ObjectId).ToArray(),
            excludedReasons,
            evaluation.StudyCount,
            evaluation.SeriesCount,
            evaluation.Objects.Count,
            evaluation.EstimatedBytes,
            actor,
            now);
        await _store.SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
        return new ResearchFreezeResult(true, null, null, snapshot);
    }

    private static EvaluationResult Evaluate(ResearchFilter filter, IReadOnlyList<ResearchObjectFact> facts)
    {
        var matched = new List<ResearchObjectFact>();
        var exclusions = new List<(Guid ObjectId, ResearchExclusionReason Reason)>();
        foreach (var fact in facts)
        {
            if (!Matches(filter, fact))
            {
                continue;
            }

            var exclusion = GetExclusionReason(fact);
            if (exclusion is null)
            {
                matched.Add(fact);
            }
            else
            {
                exclusions.Add((fact.ObjectId, exclusion.Value));
            }
        }

        var studies = matched.Select(item => item.StudyUid).Distinct(StringComparer.Ordinal).Count();
        var series = matched.Select(item => $"{item.StudyUid}|{item.SeriesUid}").Distinct(StringComparer.Ordinal).Count();
        var bytes = matched.Sum(item => item.SizeBytes);
        var counts = new ResearchExclusionCounts(
            exclusions.Count(item => item.Reason == ResearchExclusionReason.Quarantined),
            exclusions.Count(item => item.Reason == ResearchExclusionReason.Missing),
            exclusions.Count(item => item.Reason == ResearchExclusionReason.NonPersisted),
            exclusions.Count(item => item.Reason == ResearchExclusionReason.FileMissing));
        return new EvaluationResult(matched, exclusions, studies, series, bytes, counts);
    }

    private static bool Matches(ResearchFilter filter, ResearchObjectFact fact)
    {
        if (filter.StudyDateFrom is not null || filter.StudyDateTo is not null)
        {
            if (fact.StudyDate is null)
            {
                return false;
            }

            if (filter.StudyDateFrom is not null && fact.StudyDate < filter.StudyDateFrom)
            {
                return false;
            }

            if (filter.StudyDateTo is not null && fact.StudyDate > filter.StudyDateTo)
            {
                return false;
            }
        }

        if (filter.SeriesDateFrom is not null || filter.SeriesDateTo is not null)
        {
            if (fact.SeriesDate is null)
            {
                return false;
            }

            if (filter.SeriesDateFrom is not null && fact.SeriesDate < filter.SeriesDateFrom)
            {
                return false;
            }

            if (filter.SeriesDateTo is not null && fact.SeriesDate > filter.SeriesDateTo)
            {
                return false;
            }
        }

        if (!MatchesAny(filter.Modalities, fact.Modality))
        {
            return false;
        }

        if (!MatchesAny(filter.SopClassUids, fact.SopClassUid))
        {
            return false;
        }

        if (!MatchesAny(filter.BodyPartsExamined, fact.BodyPartExamined))
        {
            return false;
        }

        if (!MatchesAny(filter.SourceAeTitles, fact.SourceAeTitle))
        {
            return false;
        }

        if (filter.ReceivedFrom is not null && fact.ReceivedAt < filter.ReceivedFrom)
        {
            return false;
        }

        if (filter.ReceivedTo is not null && fact.ReceivedAt > filter.ReceivedTo)
        {
            return false;
        }

        if (filter.RoutingStatuses.Count > 0 && !filter.RoutingStatuses.Contains(fact.RoutingStatus))
        {
            return false;
        }

        if (filter.LocalStorageStatuses.Count > 0
            && (fact.LocalStorageStatus is null || !filter.LocalStorageStatuses.Contains(fact.LocalStorageStatus.Value)))
        {
            return false;
        }

        if (filter.ArchiveStatuses.Count > 0
            && (fact.ArchiveStatus is null || !filter.ArchiveStatuses.Contains(fact.ArchiveStatus.Value)))
        {
            return false;
        }

        if (filter.StudyUids.Count > 0 && !ContainsIgnoreCase(filter.StudyUids, fact.StudyUid))
        {
            return false;
        }

        if (filter.SeriesUids.Count > 0 && !ContainsIgnoreCase(filter.SeriesUids, fact.SeriesUid))
        {
            return false;
        }

        if (filter.SopInstanceUids.Count > 0 && !ContainsIgnoreCase(filter.SopInstanceUids, fact.SopInstanceUid))
        {
            return false;
        }

        return true;
    }

    private static bool MatchesAny(List<string> filterValues, string? value)
    {
        if (filterValues.Count == 0)
        {
            return true;
        }

        return value is not null && ContainsIgnoreCase(filterValues, value);
    }

    private static bool ContainsIgnoreCase(IReadOnlyList<string> values, string candidate)
    {
        foreach (var value in values)
        {
            if (string.Equals(value, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static ResearchExclusionReason? GetExclusionReason(ResearchObjectFact fact)
    {
        if (fact.LocalStorageStatus == LocalStorageStatus.Quarantined)
        {
            return ResearchExclusionReason.Quarantined;
        }

        if (fact.LocalStorageStatus == LocalStorageStatus.Missing)
        {
            return ResearchExclusionReason.Missing;
        }

        if (fact.LocalStorageStatus != LocalStorageStatus.Persisted)
        {
            return ResearchExclusionReason.NonPersisted;
        }

        return fact.FileExists ? null : ResearchExclusionReason.FileMissing;
    }

    private sealed record EvaluationResult(
        IReadOnlyList<ResearchObjectFact> Objects,
        IReadOnlyList<(Guid ObjectId, ResearchExclusionReason Reason)> ExclusionDetails,
        int StudyCount,
        int SeriesCount,
        long EstimatedBytes,
        ResearchExclusionCounts ExclusionCounts);
}
