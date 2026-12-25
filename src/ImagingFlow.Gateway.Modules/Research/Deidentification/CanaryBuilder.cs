using System.Globalization;
using FellowOakDicom;

namespace ImagingFlow.Gateway.Research.Deidentification;

/// <summary>从原始数据集提取 Canary 值（直接标识片段与原始 UID），仅在内存中用于校验。</summary>
public sealed record DeidentificationCanary(
    IReadOnlyList<string> PatientNames,
    IReadOnlyList<string> PatientIds,
    IReadOnlyList<string> AccessionNumbers,
    IReadOnlyList<string> OriginalUids)
{
    public IEnumerable<string> AllTextValues
    {
        get
        {
            foreach (var value in PatientNames)
            {
                yield return value;
            }

            foreach (var value in PatientIds)
            {
                yield return value;
            }

            foreach (var value in AccessionNumbers)
            {
                yield return value;
            }

            foreach (var value in OriginalUids)
            {
                yield return value;
            }
        }
    }
}

public static class CanaryBuilder
{
    private static readonly DicomTag OtherPatientIds = DicomTag.Parse("0010,1000");
    private static readonly DicomTag OtherPatientNames = DicomTag.Parse("0010,1001");
    private static readonly DicomTag PatientBirthDate = DicomTag.Parse("0010,0030");

    public static DeidentificationCanary FromDataset(DicomDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var names = new List<string>();
        var ids = new List<string>();
        var accessions = new List<string>();

        AddValues(dataset, DicomTag.PatientName, names);
        AddValues(dataset, OtherPatientNames, names);
        AddValues(dataset, DicomTag.PatientID, ids);
        AddValues(dataset, OtherPatientIds, ids);
        AddValues(dataset, DicomTag.AccessionNumber, accessions);

        // 姓名的逗号分隔组件也可作为片段查找。
        foreach (var name in names.ToArray())
        {
            foreach (var part in name.Split('^', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Length >= 2 && !names.Contains(part, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(part);
                }
            }
        }

        var uids = new HashSet<string>(StringComparer.Ordinal);
        CollectOriginalUids(dataset, uids);
        var canary = new DeidentificationCanary(names, ids, accessions, uids.ToArray());
        return canary;
    }

    public static string DerivePatientSeed(DicomDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var patientId = dataset.GetSingleValueOrDefault(DicomTag.PatientID, string.Empty).Trim();
        var patientName = dataset.GetSingleValueOrDefault(DicomTag.PatientName, string.Empty).Trim();
        var birthDate = dataset.GetSingleValueOrDefault(PatientBirthDate, string.Empty).Trim();
        var parts = new[] { patientId, patientName, birthDate }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();
        return parts.Length == 0 ? "anonymous" : string.Join("|", parts);
    }

    public static string GetStudyDateText(DicomDataset dataset, bool longitudinal)
    {
        if (!longitudinal)
        {
            return string.Empty;
        }

        var raw = dataset.GetSingleValueOrDefault(DicomTag.StudyDate, string.Empty).Trim();
        if (raw.Length != 8)
        {
            return string.Empty;
        }

        return DateTime.TryParseExact(raw, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : string.Empty;
    }

    private static void AddValues(DicomDataset dataset, DicomTag tag, List<string> target)
    {
        if (!dataset.TryGetValues(tag, out string[] values))
        {
            return;
        }

        foreach (var value in values)
        {
            var trimmed = value?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) && trimmed.Length >= 2)
            {
                target.Add(trimmed);
            }
        }
    }

    private static void CollectOriginalUids(DicomDataset dataset, HashSet<string> uids)
    {
        foreach (var element in dataset.ToArray())
        {
            if (element is DicomSequence sequence)
            {
                foreach (var item in sequence.Items)
                {
                    CollectOriginalUids(item, uids);
                }

                continue;
            }

            if (!string.Equals(element.ValueRepresentation.Code, "UI", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (dataset.TryGetValues(element.Tag, out string[] values))
            {
                foreach (var value in values)
                {
                    var trimmed = value?.Trim();
                    if (!string.IsNullOrWhiteSpace(trimmed)
                        && trimmed.Length >= 2
                        && !UidRemapper.IsSafeUid(trimmed))
                    {
                        uids.Add(trimmed);
                    }
                }
            }
        }
    }
}
