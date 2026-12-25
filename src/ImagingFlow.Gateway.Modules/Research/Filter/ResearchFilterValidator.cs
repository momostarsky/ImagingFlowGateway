using System.Text.RegularExpressions;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Research.Filter;

/// <summary>校验并规范化科研筛选条件；非法输入直接拒绝。</summary>
public static partial class ResearchFilterValidator
{
    [GeneratedRegex("^[0-9]+(?:\\.[0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex UidPattern();

    public static IReadOnlyList<string> Validate(ResearchFilter? filter, out ResearchFilter? normalized)
    {
        normalized = null;
        var errors = new List<string>();
        if (filter is null)
        {
            errors.Add("filter is required.");
            return errors;
        }

        if (filter.StudyDateFrom is not null && filter.StudyDateTo is not null && filter.StudyDateFrom > filter.StudyDateTo)
        {
            errors.Add("studyDateFrom must not be later than studyDateTo.");
        }

        if (filter.SeriesDateFrom is not null && filter.SeriesDateTo is not null && filter.SeriesDateFrom > filter.SeriesDateTo)
        {
            errors.Add("seriesDateFrom must not be later than seriesDateTo.");
        }

        if (filter.ReceivedFrom is not null && filter.ReceivedTo is not null && filter.ReceivedFrom > filter.ReceivedTo)
        {
            errors.Add("receivedFrom must not be later than receivedTo.");
        }

        var modalities = NormalizeValues(filter.Modalities, "modalities", 16, errors, validateUid: false);
        var sopClasses = NormalizeValues(filter.SopClassUids, "sopClassUids", 64, errors, validateUid: true);
        var bodyParts = NormalizeValues(filter.BodyPartsExamined, "bodyPartsExamined", 64, errors, validateUid: false);
        var sourceAes = NormalizeValues(filter.SourceAeTitles, "sourceAeTitles", 16, errors, validateUid: false);
        var studyUids = NormalizeValues(filter.StudyUids, "studyUids", 64, errors, validateUid: true);
        var seriesUids = NormalizeValues(filter.SeriesUids, "seriesUids", 64, errors, validateUid: true);
        var sopUids = NormalizeValues(filter.SopInstanceUids, "sopInstanceUids", 64, errors, validateUid: true);

        if (errors.Count > 0)
        {
            return errors;
        }

        normalized = new ResearchFilter
        {
            StudyDateFrom = filter.StudyDateFrom,
            StudyDateTo = filter.StudyDateTo,
            SeriesDateFrom = filter.SeriesDateFrom,
            SeriesDateTo = filter.SeriesDateTo,
            Modalities = modalities,
            SopClassUids = sopClasses,
            BodyPartsExamined = bodyParts,
            SourceAeTitles = sourceAes,
            ReceivedFrom = filter.ReceivedFrom,
            ReceivedTo = filter.ReceivedTo,
            RoutingStatuses = filter.RoutingStatuses?.Distinct().ToList() ?? [],
            LocalStorageStatuses = filter.LocalStorageStatuses?.Distinct().ToList() ?? [],
            ArchiveStatuses = filter.ArchiveStatuses?.Distinct().ToList() ?? [],
            StudyUids = studyUids,
            SeriesUids = seriesUids,
            SopInstanceUids = sopUids,
        };
        return errors;
    }

    public static bool IsValidUid(string value)
        => value.Length is > 0 and <= 64 && UidPattern().IsMatch(value);

    private static List<string> NormalizeValues(
        IReadOnlyList<string>? values,
        string fieldName,
        int maxLength,
        List<string> errors,
        bool validateUid)
    {
        var result = new List<string>();
        if (values is null)
        {
            return result;
        }

        foreach (var raw in values)
        {
            var value = raw?.Trim() ?? string.Empty;
            if (value.Length == 0)
            {
                errors.Add($"{fieldName} must not contain empty values.");
                continue;
            }

            if (value.Length > maxLength)
            {
                errors.Add($"{fieldName} contains a value longer than {maxLength} characters.");
                continue;
            }

            if (validateUid && !IsValidUid(value))
            {
                errors.Add($"{fieldName} contains an invalid UID.");
                continue;
            }

            if (!result.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(value);
            }
        }

        return result;
    }
}
