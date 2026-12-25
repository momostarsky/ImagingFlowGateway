using System.Globalization;
using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ImagingFlow.Gateway.ApiHost.Pages.Research;

/// <summary>科研筛选与匿名化导出页面模型：筛选预览、创建导出任务与清单/报告/导出包下载。</summary>
[Authorize(Policy = GatewayPolicies.ResearchExporter)]
public sealed class IndexModel : AdminPageModel
{
    private readonly IResearchQueryService _queryService;
    private readonly IExportJobService _exportService;
    private readonly IDeidentificationProfileService _profileService;

    public IndexModel(
        IResearchQueryService queryService,
        IExportJobService exportService,
        IDeidentificationProfileService profileService,
        IStringLocalizer<SharedResources> localizer)
        : base(localizer)
    {
        _queryService = queryService ?? throw new ArgumentNullException(nameof(queryService));
        _exportService = exportService ?? throw new ArgumentNullException(nameof(exportService));
        _profileService = profileService ?? throw new ArgumentNullException(nameof(profileService));
    }

    [BindProperty]
    public string? StudyDateFrom { get; set; }

    [BindProperty]
    public string? StudyDateTo { get; set; }

    [BindProperty]
    public string? Modality { get; set; }

    [BindProperty]
    public string? BodyPartExamined { get; set; }

    [BindProperty]
    public string? SourceAeTitle { get; set; }

    [BindProperty]
    public Guid? ProfileId { get; set; }

    public ResearchPreviewResult? Preview { get; private set; }

    public IReadOnlyList<ExportJobSummary> Jobs { get; private set; } = [];

    public IReadOnlyList<DeidentificationProfileDefinition> Profiles { get; private set; } = [];

    public bool CanManageExports => CanAdmin || User.IsInRole(GatewayRoles.ResearchExporter);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostPreviewAsync(CancellationToken cancellationToken)
    {
        if (!TryBuildFilter(out var filter))
        {
            await LoadAsync(cancellationToken);
            return Page();
        }

        Preview = await _queryService.PreviewAsync(filter, cancellationToken);
        if (!Preview.Success)
        {
            SetOperationError(
                "Page.Research.PreviewFailed",
                [Preview.ErrorCode ?? ResearchErrorCodes.FilterInvalid, .. Preview.Warnings]);
        }

        await LoadAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostExportAsync(CancellationToken cancellationToken)
    {
        if (!TryBuildFilter(out var filter))
        {
            await LoadAsync(cancellationToken);
            return Page();
        }

        var profile = ProfileId is null
            ? await _profileService.EnsureDefaultProfileAsync(cancellationToken)
            : await _profileService.GetAsync(ProfileId.Value, cancellationToken);
        if (profile is null)
        {
            SetError("Page.Research.ExportFailed", [ProfileErrorCodes.NotFound]);
            await LoadAsync(cancellationToken);
            return Page();
        }

        var result = await _exportService.CreateAsync(
            new ExportCreateRequest(filter, profile.Id, null, null),
            Actor,
            cancellationToken);
        if (result.Success)
        {
            SetSuccess("Page.Research.ExportCreated");
            ProfileId = profile.Id;
        }
        else
        {
            SetError("Page.Research.ExportFailed", [result.ErrorCode ?? string.Empty, result.ErrorMessage ?? string.Empty]);
        }

        await LoadAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var result = await _exportService.CancelAsync(jobId, Actor, cancellationToken);
        if (result.Outcome == ExportOperationOutcome.Success)
        {
            SetSuccess("Page.Research.ExportCancelled");
        }
        else
        {
            SetOperationError("Error.OperationFailed", [result.ErrorCode ?? string.Empty, result.ErrorMessage ?? string.Empty]);
        }

        await LoadAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostRetryAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var result = await _exportService.RetryAsync(jobId, Actor, includeFailed: true, cancellationToken);
        if (result.Outcome == ExportOperationOutcome.Success)
        {
            SetSuccess("Page.Research.ExportRetried");
        }
        else
        {
            SetOperationError("Error.OperationFailed", [result.ErrorCode ?? string.Empty, result.ErrorMessage ?? string.Empty]);
        }

        await LoadAsync(cancellationToken);
        return Page();
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var defaultProfile = await _profileService.EnsureDefaultProfileAsync(cancellationToken);
        Profiles = await _profileService.ListAsync(cancellationToken);
        Jobs = await _exportService.ListAsync(cancellationToken);
        ProfileId ??= defaultProfile.Id;
    }

    private bool TryBuildFilter(out ResearchFilter filter)
    {
        filter = new ResearchFilter();
        var errors = new List<string>();
        if (TryParseDate(StudyDateFrom, out var from))
        {
            filter.StudyDateFrom = from;
        }
        else
        {
            errors.Add("studyDateFrom");
        }

        if (TryParseDate(StudyDateTo, out var to))
        {
            filter.StudyDateTo = to;
        }
        else
        {
            errors.Add("studyDateTo");
        }

        if (!string.IsNullOrWhiteSpace(Modality))
        {
            filter.Modalities = [Modality.Trim()];
        }

        if (!string.IsNullOrWhiteSpace(BodyPartExamined))
        {
            filter.BodyPartsExamined = [BodyPartExamined.Trim()];
        }

        if (!string.IsNullOrWhiteSpace(SourceAeTitle))
        {
            filter.SourceAeTitles = [SourceAeTitle.Trim()];
        }

        if (errors.Count > 0)
        {
            SetOperationError("Page.Research.PreviewFailed", errors);
            return false;
        }

        return true;
    }

    private static bool TryParseDate(string? value, out DateOnly? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        if (DateOnly.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            parsed = date;
            return true;
        }

        return false;
    }
}
