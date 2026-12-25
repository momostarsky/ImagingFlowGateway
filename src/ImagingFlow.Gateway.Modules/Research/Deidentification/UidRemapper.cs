using System.Numerics;
using System.Text.RegularExpressions;
using FellowOakDicom;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Research.Deidentification;

/// <summary>任务内一致的 UID 重映射（2.25.&lt;整数&gt;），安全 UID 保持不变。</summary>
public sealed partial class UidRemapper
{
    private readonly IMappingStore _mappingStore;
    private readonly Guid _exportJobId;
    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);

    public UidRemapper(IMappingStore mappingStore, Guid exportJobId)
    {
        _mappingStore = mappingStore ?? throw new ArgumentNullException(nameof(mappingStore));
        _exportJobId = exportJobId;
    }

    [GeneratedRegex("^[0-9]+(?:\\.[0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex UidPattern();

    public static bool IsSafeUid(string uid)
    {
        if (string.IsNullOrWhiteSpace(uid))
        {
            return true;
        }

        return uid.StartsWith("1.2.840.10008.", StringComparison.Ordinal);
    }

    public static bool IsValidUid(string uid)
        => !string.IsNullOrWhiteSpace(uid) && uid.Length <= 64 && UidPattern().IsMatch(uid);

    public async Task<string> RemapAsync(
        string originalUid,
        DeidentEntityType entityType,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(originalUid))
        {
            return originalUid;
        }

        if (IsSafeUid(originalUid))
        {
            return originalUid;
        }

        if (_cache.TryGetValue(originalUid, out var cached))
        {
            return cached;
        }

        var existing = await _mappingStore
            .GetTargetAsync(_exportJobId, entityType, originalUid, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            _cache[originalUid] = existing;
            return existing;
        }

        var generated = $"2.25.{new BigInteger(Guid.NewGuid().ToByteArray(), isUnsigned: true)}";
        var saved = await _mappingStore
            .SaveAsync(_exportJobId, entityType, originalUid, generated, cancellationToken)
            .ConfigureAwait(false);
        _cache[originalUid] = saved;
        return saved;
    }

    public static DeidentEntityType DetermineEntityType(DicomTag tag)
    {
        if (tag == DicomTag.SOPInstanceUID || tag == DicomTag.ReferencedSOPInstanceUID)
        {
            return DeidentEntityType.Sop;
        }

        if (tag == DicomTag.StudyInstanceUID)
        {
            return DeidentEntityType.Study;
        }

        if (tag == DicomTag.SeriesInstanceUID)
        {
            return DeidentEntityType.Series;
        }

        return DeidentEntityType.OtherUid;
    }
}
