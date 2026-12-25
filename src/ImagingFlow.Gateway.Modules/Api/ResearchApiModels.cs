using System.Security.Claims;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Api;

public sealed record ResearchFilterRequest(
    DateOnly? StudyDateFrom = null,
    DateOnly? StudyDateTo = null,
    DateOnly? SeriesDateFrom = null,
    DateOnly? SeriesDateTo = null,
    IReadOnlyList<string>? Modalities = null,
    IReadOnlyList<string>? SopClassUids = null,
    IReadOnlyList<string>? BodyPartsExamined = null,
    IReadOnlyList<string>? SourceAeTitles = null,
    DateTimeOffset? ReceivedFrom = null,
    DateTimeOffset? ReceivedTo = null,
    IReadOnlyList<string>? RoutingStatuses = null,
    IReadOnlyList<string>? LocalStorageStatuses = null,
    IReadOnlyList<string>? ArchiveStatuses = null,
    IReadOnlyList<string>? StudyUids = null,
    IReadOnlyList<string>? SeriesUids = null,
    IReadOnlyList<string>? SopInstanceUids = null);

public sealed record ResearchPreviewRequest(ResearchFilterRequest? Filter = null);

public sealed record ResearchExclusionsResponse(
    int Quarantined,
    int Missing,
    int NonPersisted,
    int FileMissing,
    int Total);

public sealed record ResearchPreviewResponse(
    bool Success,
    string? ErrorCode,
    string? ErrorMessage,
    int StudyCount,
    int SeriesCount,
    int ObjectCount,
    long EstimatedBytes,
    ResearchExclusionsResponse Exclusions,
    IReadOnlyList<string> Warnings);

public sealed record ProfileOptionsResponse(
    bool RetainSafePrivate,
    bool RetainUiDs,
    bool RetainDeviceIdentity,
    bool RetainInstitutionIdentity,
    bool RetainPatientCharacteristics,
    bool RetainLongitudinalTemporalInformation,
    bool CleanDescriptors,
    bool CleanStructuredContent,
    bool AnyEnabled);

public sealed record ProfileOptionsRequest(
    bool RetainSafePrivate = false,
    bool RetainUiDs = false,
    bool RetainDeviceIdentity = false,
    bool RetainInstitutionIdentity = false,
    bool RetainPatientCharacteristics = false,
    bool RetainLongitudinalTemporalInformation = false,
    bool CleanDescriptors = false,
    bool CleanStructuredContent = false);

public sealed record DeidentificationProfileResponse(
    Guid Id,
    string Name,
    string ProfileType,
    string BasicProfile,
    ProfileOptionsResponse Options,
    int? DateShiftDays,
    string RuleTableVersion,
    string RuleSnapshotHash,
    int Version,
    DateTimeOffset CreatedAt);

public sealed record CreateProfileRequest(
    string? Name = null,
    string? ProfileType = null,
    ProfileOptionsRequest? Options = null,
    int? DateShiftDays = null,
    string? RuleTableVersion = null,
    string? BasicProfile = null);

public sealed record ProfileListResponse(IReadOnlyList<DeidentificationProfileResponse> Items);

public sealed record CreateExportRequest(
    ResearchFilterRequest? Filter = null,
    Guid? ProfileId = null,
    string? ProfileName = null,
    string? QueryName = null);

public sealed record ExportJobResponse(
    Guid Id,
    Guid QueryId,
    Guid ProfileId,
    string ProfileSnapshotHash,
    string Status,
    string DestinationPath,
    int TotalObjects,
    int ExportedObjects,
    int FailedObjects,
    long ReservedBytes,
    string? ManifestSha256,
    string? PackageSha256,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? PausedAt,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    string? ErrorCode,
    string? ErrorMessage,
    bool BurnedInOverrideApproved);

public sealed record ExportItemResponse(
    Guid Id,
    Guid ExportJobId,
    Guid ObjectId,
    string OutputPath,
    string OutputSopInstanceUid,
    string Status,
    string? ErrorCode,
    string? ErrorMessage,
    bool BurnedInRisk,
    string? Checksum);

public sealed record ExportJobDetailsResponse(
    ExportJobResponse Job,
    IReadOnlyList<ExportItemResponse> Items);

public sealed record ExportJobListResponse(IReadOnlyList<ExportJobResponse> Items);

public sealed record ExportRetryRequest(bool IncludeFailed = true);

public sealed record BurnedInOverrideRequest(bool Confirm = false);

public sealed record MappingEntryResponse(
    Guid Id,
    Guid ExportJobId,
    string EntityType,
    string SourceKey,
    string TargetValue,
    DateTimeOffset CreatedAt);

public sealed record MappingListResponse(Guid ExportJobId, IReadOnlyList<MappingEntryResponse> Items);

public sealed record ReidentifyRequest(
    Guid ExportJobId,
    string? EntityType = null,
    string? TargetValue = null);

public sealed record ReidentifyResponse(string SourceKey);

public static class ResearchApiMapper
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    public static bool TryToFilter(
        ResearchFilterRequest? request,
        out ResearchFilter filter,
        List<string> errors)
    {
        filter = new ResearchFilter();
        if (request is null)
        {
            return true;
        }

        filter.StudyDateFrom = request.StudyDateFrom;
        filter.StudyDateTo = request.StudyDateTo;
        filter.SeriesDateFrom = request.SeriesDateFrom;
        filter.SeriesDateTo = request.SeriesDateTo;
        filter.ReceivedFrom = request.ReceivedFrom;
        filter.ReceivedTo = request.ReceivedTo;
        filter.Modalities = CopyList(request.Modalities);
        filter.SopClassUids = CopyList(request.SopClassUids);
        filter.BodyPartsExamined = CopyList(request.BodyPartsExamined);
        filter.SourceAeTitles = CopyList(request.SourceAeTitles);
        filter.StudyUids = CopyList(request.StudyUids);
        filter.SeriesUids = CopyList(request.SeriesUids);
        filter.SopInstanceUids = CopyList(request.SopInstanceUids);
        filter.RoutingStatuses = ParseEnumList<RoutingStatus>(request.RoutingStatuses, "routingStatuses", errors);
        filter.LocalStorageStatuses = ParseEnumList<LocalStorageStatus>(request.LocalStorageStatuses, "localStorageStatuses", errors);
        filter.ArchiveStatuses = ParseEnumList<ArchiveStatus>(request.ArchiveStatuses, "archiveStatuses", errors);
        return errors.Count == 0;
    }

    public static ResearchPreviewResponse ToPreviewResponse(ResearchPreviewResult result)
        => new(
            result.Success,
            result.ErrorCode,
            result.ErrorMessage,
            result.StudyCount,
            result.SeriesCount,
            result.ObjectCount,
            result.EstimatedBytes,
            new ResearchExclusionsResponse(
                result.Exclusions.Quarantined,
                result.Exclusions.Missing,
                result.Exclusions.NonPersisted,
                result.Exclusions.FileMissing,
                result.Exclusions.Total),
            result.Warnings);

    public static ProfileOptionsResponse ToOptionsResponse(DeidentificationOptionFlags options)
        => new(
            options.RetainSafePrivate,
            options.RetainUiDs,
            options.RetainDeviceIdentity,
            options.RetainInstitutionIdentity,
            options.RetainPatientCharacteristics,
            options.RetainLongitudinalTemporalInformation,
            options.CleanDescriptors,
            options.CleanStructuredContent,
            options.AnyEnabled());

    public static DeidentificationProfileResponse ToProfileResponse(DeidentificationProfileDefinition profile)
        => new(
            profile.Id,
            profile.Name,
            profile.ProfileType.ToString(),
            profile.BasicProfile,
            ToOptionsResponse(DeserializeOptions(profile.OptionFlags)),
            profile.DateShiftDays,
            profile.RuleTableVersion,
            profile.RuleSnapshotHash,
            profile.Version,
            profile.CreatedAt);

    public static ExportJobResponse ToJobResponse(ExportJobSummary job)
        => new(
            job.Id,
            job.QueryId,
            job.ProfileId,
            job.ProfileSnapshotHash,
            job.Status.ToString(),
            job.DestinationPath,
            job.TotalObjects,
            job.ExportedObjects,
            job.FailedObjects,
            job.ReservedBytes,
            job.ManifestSha256,
            job.PackageSha256,
            job.StartedAt,
            job.FinishedAt,
            job.PausedAt,
            job.CreatedBy,
            job.CreatedAt,
            job.ErrorCode,
            job.ErrorMessage,
            job.BurnedInOverrideApproved);

    public static ExportItemResponse ToItemResponse(ExportItemSummary item)
        => new(
            item.Id,
            item.ExportJobId,
            item.ObjectId,
            item.OutputPath,
            item.OutputSopInstanceUid,
            item.Status.ToString(),
            item.ErrorCode,
            item.ErrorMessage,
            item.BurnedInRisk,
            item.Checksum);

    public static MappingEntryResponse ToMappingResponse(DeidentMappingView mapping)
        => new(mapping.Id, mapping.ExportJobId, mapping.EntityType.ToString(), mapping.SourceKey, mapping.TargetValue, mapping.CreatedAt);

    public static string ResolveActor(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.Identity?.Name ?? "anonymous";
    }

    public static IReadOnlyList<string> ResolveRoles(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.FindAll(ClaimTypes.Role)
            .Select(claim => claim.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static string ResolvePrimaryRole(ClaimsPrincipal principal)
    {
        var roles = ResolveRoles(principal);
        return roles.Count == 0 ? string.Empty : roles[0];
    }

    private static DeidentificationOptionFlags DeserializeOptions(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new DeidentificationOptionFlags();
        }

        try
        {
            return JsonSerializer.Deserialize<DeidentificationOptionFlags>(json, WebJsonOptions)
                   ?? new DeidentificationOptionFlags();
        }
        catch (JsonException)
        {
            return new DeidentificationOptionFlags();
        }
    }

    private static List<string> CopyList(IReadOnlyList<string>? values)
        => values is null ? [] : values.Where(value => value is not null).Select(value => value.Trim()).ToList();

    private static List<TEnum> ParseEnumList<TEnum>(IReadOnlyList<string>? values, string fieldName, List<string> errors)
        where TEnum : struct, Enum
    {
        var result = new List<TEnum>();
        if (values is null)
        {
            return result;
        }

        foreach (var raw in values)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (Enum.TryParse<TEnum>(raw.Trim(), ignoreCase: true, out var parsed))
            {
                result.Add(parsed);
            }
            else
            {
                errors.Add($"{fieldName} contains an invalid value.");
            }
        }

        return result;
    }
}
