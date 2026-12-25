using FellowOakDicom;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Security;

namespace ImagingFlow.Gateway.Research.Deidentification;

public sealed class DeidentificationException : Exception
{
    public DeidentificationException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

public sealed record DeidentificationPipelineRequest(
    string SourceFilePath,
    string OutputFilePath,
    Guid ExportJobId,
    ResolvedDeidentificationProfile Profile,
    byte[] JobKey);

public sealed record DeidentificationPipelineResult(
    string OutputFilePath,
    string SourceSha256,
    string OutputSha256,
    string AnonPatientKey,
    string AnonStudyUid,
    string AnonSeriesUid,
    string AnonSopInstanceUid,
    string Modality,
    string BodyPartExamined,
    string ShiftedStudyDate,
    string TransferSyntaxUid);

/// <summary>
/// 匿名化流水线：只读源文件 → 递归应用规则 → File Meta 更新 → 原子写入 → 校验源文件未变。
/// 原始标识仅用于内存中派生匿名键与日期偏移，不落盘。
/// </summary>
public sealed class DeidentificationPipeline
{
    public const string SourceApplicationEntityTitleValue = "IMAGINGFLOW";

    private static readonly DicomTag PatientIdentityRemovedTag = DicomTag.Parse("0012,0062");
    private static readonly DicomTag DeidentificationMethodTag = DicomTag.Parse("0012,0063");
    private static readonly DicomTag LongitudinalModifiedTag = DicomTag.Parse("0028,0303");
    private static readonly DicomTag PrivateInformationCreatorUid = DicomTag.Parse("0002,0100");
    private static readonly DicomTag PrivateInformation = DicomTag.Parse("0002,0102");

    private static readonly HashSet<string> StringVrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "AE", "AS", "CS", "DA", "DS", "DT", "IS", "LO", "LT", "PN", "SH", "ST", "TM", "UC", "UI", "UR", "UT",
    };

    private readonly IMappingStore _mappingStore;

    public DeidentificationPipeline(IMappingStore mappingStore)
    {
        _mappingStore = mappingStore ?? throw new ArgumentNullException(nameof(mappingStore));
    }

    public async Task<DeidentificationPipelineResult> ExecuteAsync(
        DeidentificationPipelineRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!File.Exists(request.SourceFilePath))
        {
            throw new DeidentificationException(ExportErrorCodes.SourceFileMissing, "源 DICOM 文件不存在。");
        }

        var sourceHashBefore = ComputeFileSha256(request.SourceFilePath);
        DicomFile file;
        try
        {
            using var stream = new FileStream(
                request.SourceFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            file = DicomFile.Open(stream, FileReadOption.ReadAll);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new DeidentificationException("DEID_FILE_INVALID", "源 DICOM 文件无法解析。");
        }

        var dataset = file.Dataset;
        var patientSeed = CanaryBuilder.DerivePatientSeed(dataset);
        var dateShift = new DateShiftService(request.Profile.DateShiftDays);
        var shiftDays = dateShift.ComputeShiftDays(request.JobKey, patientSeed);
        var remapper = new UidRemapper(_mappingStore, request.ExportJobId);
        var context = new ApplyContext(request.Profile, request.JobKey, shiftDays, remapper);

        await ApplyDatasetAsync(dataset, context, "dataset", cancellationToken).ConfigureAwait(false);
        RemoveGroupLengths(dataset);

        dataset.AddOrUpdate(PatientIdentityRemovedTag, "YES");
        dataset.AddOrUpdate(DeidentificationMethodTag, request.Profile.MethodDescription);
        if (request.Profile.IsLongitudinal)
        {
            dataset.AddOrUpdate(LongitudinalModifiedTag, "MODIFIED");
        }

        if (!dataset.TryGetSingleValue<string>(DicomTag.SOPInstanceUID, out var anonSop) || string.IsNullOrWhiteSpace(anonSop))
        {
            throw new DeidentificationException("DEID_INVALID_UID", "SOPInstanceUID 缺失或未成功重映射。");
        }

        if (file.FileMetaInfo is not null)
        {
            file.FileMetaInfo.AddOrUpdate(DicomTag.MediaStorageSOPInstanceUID, anonSop.Trim());
            file.FileMetaInfo.AddOrUpdate(DicomTag.SourceApplicationEntityTitle, SourceApplicationEntityTitleValue);
            file.FileMetaInfo.Remove(PrivateInformationCreatorUid);
            file.FileMetaInfo.Remove(PrivateInformation);
        }

        try
        {
            DicomFileWriter.WriteAtomic(file, request.OutputFilePath);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new DeidentificationException(ExportErrorCodes.IoFailed, "写入匿名化输出文件失败。");
        }

        var sourceHashAfter = ComputeFileSha256(request.SourceFilePath);
        if (!string.Equals(sourceHashBefore, sourceHashAfter, StringComparison.Ordinal))
        {
            throw new DeidentificationException("DEID_SOURCE_MUTATED", "源文件在匿名化过程中被修改。");
        }

        var outputHash = ComputeFileSha256(request.OutputFilePath);
        var transferSyntax = file.FileMetaInfo?.TransferSyntax?.UID?.UID ?? string.Empty;
        return new DeidentificationPipelineResult(
            request.OutputFilePath,
            sourceHashBefore,
            outputHash,
            AnonPatientKeyDeriver.Derive(request.JobKey, patientSeed),
            dataset.GetSingleValueOrDefault(DicomTag.StudyInstanceUID, string.Empty).Trim(),
            dataset.GetSingleValueOrDefault(DicomTag.SeriesInstanceUID, string.Empty).Trim(),
            anonSop.Trim(),
            dataset.GetSingleValueOrDefault(DicomTag.Modality, string.Empty).Trim(),
            dataset.GetSingleValueOrDefault(DicomTag.BodyPartExamined, string.Empty).Trim(),
            CanaryBuilder.GetStudyDateText(dataset, request.Profile.IsLongitudinal),
            transferSyntax);
    }

    public static string ComputeFileSha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = System.Security.Cryptography.SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task ApplyDatasetAsync(
        DicomDataset dataset,
        ApplyContext context,
        string scope,
        CancellationToken cancellationToken)
    {
        var elements = dataset.ToArray();
        foreach (var element in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tag = element.Tag;
            if (tag.Element == 0x0000)
            {
                dataset.Remove(tag);
                continue;
            }

            if (element is DicomSequence sequence)
            {
                var sequenceRule = RuleTableMatcher.Resolve(
                    context.Profile.Table,
                    tag,
                    "SQ",
                    context.Profile.Options,
                    scope);
                if (sequenceRule.ParsedAction == TagAction.Remove)
                {
                    dataset.Remove(tag);
                    continue;
                }

                if (sequenceRule.ParsedAction == TagAction.Dummy)
                {
                    dataset.Remove(tag);
                    continue;
                }

                foreach (var item in sequence.Items)
                {
                    await ApplyDatasetAsync(item, context, "nested", cancellationToken).ConfigureAwait(false);
                }

                continue;
            }

            var vr = element.ValueRepresentation.Code;
            var rule = RuleTableMatcher.Resolve(
                context.Profile.Table,
                tag,
                vr,
                context.Profile.Options,
                scope);
            switch (rule.ParsedAction)
            {
                case TagAction.Remove:
                    dataset.Remove(tag);
                    break;

                case TagAction.Keep:
                    break;

                case TagAction.Dummy:
                    ApplyDummy(dataset, tag, vr);
                    break;

                case TagAction.CleanText:
                    if (StringVrs.Contains(vr))
                    {
                        dataset.AddOrUpdate(tag, string.Empty);
                    }
                    else
                    {
                        dataset.Remove(tag);
                    }

                    break;

                case TagAction.DateZero:
                    ApplyDateZero(dataset, tag, vr);
                    break;

                case TagAction.DateShift:
                    ApplyDateShift(dataset, tag, vr, context);
                    break;

                case TagAction.AgeGeneralize:
                    ApplyAgeGeneralize(dataset, tag);
                    break;

                case TagAction.UidRemap:
                    await ApplyUidRemapAsync(dataset, tag, vr, context, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    private static void ApplyDummy(DicomDataset dataset, DicomTag tag, string vr)
    {
        if (StringVrs.Contains(vr))
        {
            dataset.AddOrUpdate(tag, string.Empty);
        }
        else
        {
            dataset.Remove(tag);
        }
    }

    private static void ApplyDateZero(DicomDataset dataset, DicomTag tag, string vr)
    {
        switch (vr.ToUpperInvariant())
        {
            case "DA":
                dataset.AddOrUpdate(tag, "19000101");
                break;
            case "DT":
                dataset.AddOrUpdate(tag, "19000101000000");
                break;
            case "TM":
                dataset.AddOrUpdate(tag, "000000");
                break;
            case "AS":
                dataset.AddOrUpdate(tag, "000Y");
                break;
            default:
                dataset.Remove(tag);
                break;
        }
    }

    private static void ApplyDateShift(DicomDataset dataset, DicomTag tag, string vr, ApplyContext context)
    {
        if (!dataset.TryGetSingleValue<string>(tag, out var raw))
        {
            return;
        }

        string shifted;
        switch (vr.ToUpperInvariant())
        {
            case "DA":
                shifted = context.Profile.IsLongitudinal
                    ? DateShiftService.ShiftDa(raw, context.ShiftDays)
                    : DateShiftService.ZeroDa(raw);
                break;
            case "DT":
                shifted = context.Profile.IsLongitudinal
                    ? DateShiftService.ShiftDt(raw, context.ShiftDays)
                    : DateShiftService.ZeroDt(raw);
                break;
            case "TM":
                shifted = DateShiftService.ZeroTm(raw);
                break;
            default:
                return;
        }

        if (string.IsNullOrEmpty(shifted))
        {
            dataset.Remove(tag);
        }
        else
        {
            dataset.AddOrUpdate(tag, shifted);
        }
    }

    private static void ApplyAgeGeneralize(DicomDataset dataset, DicomTag tag)
    {
        if (!dataset.TryGetSingleValue<string>(tag, out var raw))
        {
            return;
        }

        var generalized = AgeGeneralizer.Generalize(raw);
        if (string.IsNullOrEmpty(generalized))
        {
            dataset.Remove(tag);
        }
        else
        {
            dataset.AddOrUpdate(tag, generalized);
        }
    }

    private static async Task ApplyUidRemapAsync(
        DicomDataset dataset,
        DicomTag tag,
        string vr,
        ApplyContext context,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(vr, "UI", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!dataset.TryGetSingleValue<string>(tag, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        var entityType = UidRemapper.DetermineEntityType(tag);
        var mapped = await context.Remapper
            .RemapAsync(raw.Trim(), entityType, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(mapped, raw, StringComparison.Ordinal))
        {
            dataset.AddOrUpdate(tag, mapped);
        }
    }

    private static void RemoveGroupLengths(DicomDataset dataset)
    {
        foreach (var element in dataset.ToArray())
        {
            if (element.Tag.Element == 0x0000)
            {
                dataset.Remove(element.Tag);
                continue;
            }

            if (element is DicomSequence sequence)
            {
                foreach (var item in sequence.Items)
                {
                    RemoveGroupLengths(item);
                }
            }
        }
    }

    private sealed record ApplyContext(
        ResolvedDeidentificationProfile Profile,
        byte[] JobKey,
        int ShiftDays,
        UidRemapper Remapper);
}
