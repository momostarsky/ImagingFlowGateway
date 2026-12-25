using FellowOakDicom;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Research.OverridePolicy;

namespace ImagingFlow.Gateway.Research.Deidentification;

public static class DeidentificationValidationErrorCodes
{
    public const string MissingDeclaration = "DEID_MISSING_DECLARATION";
    public const string ResidualTag = "DEID_RESIDUAL_TAG";
    public const string CanaryHit = "DEID_CANARY_HIT";
    public const string InvalidUid = "DEID_INVALID_UID";
    public const string BurnedInBlocked = "DEID_BURNED_IN_BLOCKED";
    public const string FileInvalid = "DEID_FILE_INVALID";
}

public sealed record DeidentificationValidationRequest(
    Guid ExportJobId,
    ResolvedDeidentificationProfile Profile,
    DeidentificationCanary Canary,
    BurnedInOverrideGrant? BurnedInOverride = null);

public sealed record DeidentificationValidationResult(
    bool Passed,
    bool Blocked,
    bool BurnedInRisk,
    string? ErrorCode,
    string? ErrorMessage,
    IReadOnlyList<string> Findings,
    string Sha256,
    string? AnonStudyUid,
    string? AnonSeriesUid,
    string? AnonSopUid,
    string? Modality,
    string? BodyPartExamined,
    string? ShiftedStudyDate)
{
    public static DeidentificationValidationResult FileInvalid(string sha, string message)
        => new(
            false,
            true,
            false,
            DeidentificationValidationErrorCodes.FileInvalid,
            message,
            [DeidentificationValidationErrorCodes.FileInvalid],
            sha,
            null,
            null,
            null,
            null,
            null,
            null);
}

/// <summary>
/// Fail-Closed 6 项校验器：声明、残留、Canary、UID 拓扑、烧录、完整性。
/// 独立于导出编排，输入导出文件路径 + Profile + 原始 Canary 值。
/// </summary>
public sealed class DeidentificationValidator
{
    public const string SourceApplicationEntityTitleValue = "IMAGINGFLOW";

    private static readonly DicomTag PatientIdentityRemovedTag = DicomTag.Parse("0012,0062");
    private static readonly DicomTag DeidentificationMethodTag = DicomTag.Parse("0012,0063");
    private static readonly DicomTag LongitudinalModifiedTag = DicomTag.Parse("0028,0303");
    private static readonly DicomTag PrivateInformationCreatorUid = DicomTag.Parse("0002,0100");
    private static readonly DicomTag PrivateInformation = DicomTag.Parse("0002,0102");
    private static readonly DicomTag SourceApplicationEntityTitleTag = DicomTag.Parse("0002,0016");

    private static readonly HashSet<DicomTag> DeclarationTags =
    [
        PatientIdentityRemovedTag,
        DeidentificationMethodTag,
        LongitudinalModifiedTag,
    ];

    private static readonly HashSet<string> StringVrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "AE", "AS", "CS", "DA", "DS", "DT", "IS", "LO", "LT", "PN", "SH", "ST", "TM", "UC", "UI", "UR", "UT",
    };

    private readonly RuleTableRegistry _ruleTables;
    private readonly IMappingStore _mappingStore;
    private readonly ILicenseService? _licenseService;

    public DeidentificationValidator(
        RuleTableRegistry ruleTables,
        IMappingStore mappingStore,
        ILicenseService? licenseService = null)
    {
        _ruleTables = ruleTables ?? throw new ArgumentNullException(nameof(ruleTables));
        _mappingStore = mappingStore ?? throw new ArgumentNullException(nameof(mappingStore));
        _licenseService = licenseService;
    }

    public LicenseSnapshot? LicenseSnapshot => _licenseService?.GetSnapshot();

    public async Task<DeidentificationValidationResult> ValidateAsync(
        string filePath,
        DeidentificationValidationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(request);

        if (!File.Exists(filePath))
        {
            return DeidentificationValidationResult.FileInvalid(string.Empty, "导出文件不存在。");
        }

        var sha = DeidentificationPipeline.ComputeFileSha256(filePath);
        DicomFile file;
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            file = DicomFile.Open(stream, FileReadOption.ReadAll);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return DeidentificationValidationResult.FileInvalid(sha, "导出文件无法被 fo-dicom 解析。");
        }

        var dataset = file.Dataset;
        var findings = new List<string>();
        string? errorCode = null;
        string? errorMessage = null;

        void Fail(string code, string message)
        {
            errorCode ??= code;
            errorMessage ??= message;
            if (!findings.Contains(code, StringComparer.Ordinal))
            {
                findings.Add(code);
            }
        }

        // 1. 声明检查
        var identityRemoved = dataset.GetSingleValueOrDefault(PatientIdentityRemovedTag, string.Empty).Trim();
        var method = dataset.GetSingleValueOrDefault(DeidentificationMethodTag, string.Empty).Trim();
        if (!string.Equals(identityRemoved, "YES", StringComparison.OrdinalIgnoreCase))
        {
            Fail(DeidentificationValidationErrorCodes.MissingDeclaration, "PatientIdentityRemoved 必须为 YES。");
        }
        else if (method.Length == 0
            || !method.Contains(request.Profile.Name, StringComparison.OrdinalIgnoreCase)
            || !method.Contains($"v{request.Profile.Version}", StringComparison.OrdinalIgnoreCase))
        {
            Fail(DeidentificationValidationErrorCodes.MissingDeclaration, "DeidentificationMethod 缺失或与 Profile 不匹配。");
        }

        // 6a. 完整性：SOP Class / Transfer Syntax 合法
        var sopClassUid = dataset.GetSingleValueOrDefault(DicomTag.SOPClassUID, string.Empty).Trim();
        var transferSyntaxUid = file.FileMetaInfo?.TransferSyntax?.UID?.UID ?? string.Empty;
        if (!UidRemapper.IsValidUid(sopClassUid) || !UidRemapper.IsValidUid(transferSyntaxUid))
        {
            Fail(DeidentificationValidationErrorCodes.FileInvalid, "SOP Class 或 Transfer Syntax 无效。");
        }

        // 2. 残留检查
        CheckFileMetaResidual(file, Fail);
        CheckResidual(dataset, request, "dataset", Fail);

        // 4. UID 拓扑检查
        await CheckUidsAsync(dataset, file, request, Fail, cancellationToken).ConfigureAwait(false);

        // 3. Canary 检查
        CheckCanary(dataset, request.Canary, Fail);

        // 5. 烧录风险与放行
        var burnedDecision = BurnedInAnnotationPolicy.Evaluate(dataset);
        var burnedInRisk = burnedDecision.IsHighRisk;
        if (burnedDecision.IsHighRisk)
        {
            var grant = request.BurnedInOverride;
            var approved = grant is not null
                && grant.ExportJobId == request.ExportJobId
                && !string.IsNullOrWhiteSpace(grant.Actor);
            if (!approved)
            {
                Fail(
                    DeidentificationValidationErrorCodes.BurnedInBlocked,
                    $"烧录高风险（{burnedDecision.RiskCode}）未获得显式放行。");
            }
        }

        var passed = errorCode is null;
        return new DeidentificationValidationResult(
            passed,
            !passed,
            burnedInRisk,
            errorCode,
            errorMessage,
            findings,
            sha,
            dataset.GetSingleValueOrDefault(DicomTag.StudyInstanceUID, string.Empty).Trim(),
            dataset.GetSingleValueOrDefault(DicomTag.SeriesInstanceUID, string.Empty).Trim(),
            dataset.GetSingleValueOrDefault(DicomTag.SOPInstanceUID, string.Empty).Trim(),
            dataset.GetSingleValueOrDefault(DicomTag.Modality, string.Empty).Trim(),
            dataset.GetSingleValueOrDefault(DicomTag.BodyPartExamined, string.Empty).Trim(),
            CanaryBuilder.GetStudyDateText(dataset, request.Profile.IsLongitudinal));
    }

    private static void CheckFileMetaResidual(DicomFile file, Action<string, string> fail)
    {
        if (file.FileMetaInfo is null)
        {
            return;
        }

        var meta = file.FileMetaInfo;
        if (meta.Contains(PrivateInformationCreatorUid) || meta.Contains(PrivateInformation))
        {
            fail(DeidentificationValidationErrorCodes.ResidualTag, "File Meta 仍包含私有信息。");
        }

        var sourceAe = meta.GetSingleValueOrDefault(SourceApplicationEntityTitleTag, string.Empty).Trim();
        if (!string.Equals(sourceAe, SourceApplicationEntityTitleValue, StringComparison.Ordinal))
        {
            fail(DeidentificationValidationErrorCodes.ResidualTag, "File Meta 来源 AE 未被替换。");
        }
    }

    private static void CheckResidual(
        DicomDataset dataset,
        DeidentificationValidationRequest request,
        string scope,
        Action<string, string> fail)
    {
        foreach (var element in dataset.ToArray())
        {
            var tag = element.Tag;
            if (DeclarationTags.Contains(tag))
            {
                continue;
            }

            if (element is DicomSequence sequence)
            {
                var rule = RuleTableMatcher.Resolve(
                    request.Profile.Table,
                    tag,
                    "SQ",
                    request.Profile.Options,
                    scope);
                if (rule.ParsedAction is TagAction.Remove or TagAction.Dummy)
                {
                    fail(DeidentificationValidationErrorCodes.ResidualTag, $"必须移除的序列标签仍存在：{RuleTableMatcher.FormatTag(tag)}");
                    continue;
                }

                foreach (var item in sequence.Items)
                {
                    CheckResidual(item, request, "nested", fail);
                }

                continue;
            }

            var vr = element.ValueRepresentation.Code;
            var resolved = RuleTableMatcher.Resolve(
                request.Profile.Table,
                tag,
                vr,
                request.Profile.Options,
                scope);
            if (resolved.ParsedAction != TagAction.Remove)
            {
                continue;
            }

            if (IsSystemDummy(dataset, tag, vr))
            {
                continue;
            }

            fail(DeidentificationValidationErrorCodes.ResidualTag, $"必须移除的标签仍存在：{RuleTableMatcher.FormatTag(tag)}");
        }
    }

    private static bool IsSystemDummy(DicomDataset dataset, DicomTag tag, string vr)
    {
        if (!StringVrs.Contains(vr))
        {
            return false;
        }

        if (!dataset.TryGetSingleValue<string>(tag, out var value))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(value);
    }

    private async Task CheckUidsAsync(
        DicomDataset dataset,
        DicomFile file,
        DeidentificationValidationRequest request,
        Action<string, string> fail,
        CancellationToken cancellationToken)
    {
        var originalUids = new HashSet<string>(request.Canary.OriginalUids, StringComparer.Ordinal);
        var uidElements = new List<(DicomTag Tag, string Value)>();
        CollectUids(dataset, uidElements);

        foreach (var (tag, value) in uidElements)
        {
            if (string.IsNullOrWhiteSpace(value) || UidRemapper.IsSafeUid(value))
            {
                continue;
            }

            if (!UidRemapper.IsValidUid(value))
            {
                fail(DeidentificationValidationErrorCodes.InvalidUid, $"UID 格式非法：{RuleTableMatcher.FormatTag(tag)}");
                continue;
            }

            if (originalUids.Contains(value))
            {
                fail(DeidentificationValidationErrorCodes.InvalidUid, $"存在未重映射的原始 UID：{RuleTableMatcher.FormatTag(tag)}");
                continue;
            }

            var entityType = UidRemapper.DetermineEntityType(tag);
            var exists = await _mappingStore
                .ContainsTargetAsync(request.ExportJobId, entityType, value, cancellationToken)
                .ConfigureAwait(false);
            if (!exists)
            {
                fail(DeidentificationValidationErrorCodes.InvalidUid, $"UID 未在任务映射表中：{RuleTableMatcher.FormatTag(tag)}");
            }
        }

        var sopInstanceUid = dataset.GetSingleValueOrDefault(DicomTag.SOPInstanceUID, string.Empty).Trim();
        var studyUid = dataset.GetSingleValueOrDefault(DicomTag.StudyInstanceUID, string.Empty).Trim();
        var seriesUid = dataset.GetSingleValueOrDefault(DicomTag.SeriesInstanceUID, string.Empty).Trim();
        if (sopInstanceUid.Length == 0 || studyUid.Length == 0 || seriesUid.Length == 0)
        {
            fail(DeidentificationValidationErrorCodes.InvalidUid, "核心 UID 缺失。");
        }

        var mediaStorageSopInstanceUid = file.FileMetaInfo is null
            ? string.Empty
            : file.FileMetaInfo.GetSingleValueOrDefault(DicomTag.MediaStorageSOPInstanceUID, string.Empty).Trim();
        if (file.FileMetaInfo is not null
            && !string.Equals(mediaStorageSopInstanceUid, sopInstanceUid, StringComparison.Ordinal))
        {
            fail(DeidentificationValidationErrorCodes.InvalidUid, "File Meta 的 MediaStorageSOPInstanceUID 与数据集不一致。");
        }
    }

    private static void CollectUids(DicomDataset dataset, List<(DicomTag Tag, string Value)> uids)
    {
        foreach (var element in dataset.ToArray())
        {
            if (element is DicomSequence sequence)
            {
                foreach (var item in sequence.Items)
                {
                    CollectUids(item, uids);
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
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        uids.Add((element.Tag, value.Trim()));
                    }
                }
            }
        }
    }

    private static void CheckCanary(
        DicomDataset dataset,
        DeidentificationCanary canary,
        Action<string, string> fail)
    {
        var fragments = canary.AllTextValues
            .Where(value => !string.IsNullOrWhiteSpace(value) && value.Trim().Length >= 2)
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (fragments.Length == 0)
        {
            return;
        }

        CheckCanaryDataset(dataset, fragments, fail);
    }

    private static void CheckCanaryDataset(
        DicomDataset dataset,
        IReadOnlyList<string> fragments,
        Action<string, string> fail)
    {
        foreach (var element in dataset.ToArray())
        {
            if (element is DicomSequence sequence)
            {
                foreach (var item in sequence.Items)
                {
                    CheckCanaryDataset(item, fragments, fail);
                }

                continue;
            }

            var vr = element.ValueRepresentation.Code;
            if (!StringVrs.Contains(vr))
            {
                continue;
            }

            if (!dataset.TryGetValues(element.Tag, out string[] values))
            {
                continue;
            }

            foreach (var raw in values)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                foreach (var fragment in fragments)
                {
                    if (raw.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                    {
                        fail(
                            DeidentificationValidationErrorCodes.CanaryHit,
                            $"Canary 残留命中：{RuleTableMatcher.FormatTag(element.Tag)}");
                        return;
                    }
                }
            }
        }
    }
}
