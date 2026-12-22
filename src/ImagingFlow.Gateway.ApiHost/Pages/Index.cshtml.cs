using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ImagingFlow.Gateway.ApiHost.Pages;

[Authorize(Policy = GatewayPolicies.Reader)]
public sealed class IndexModel(IAdminUiService adminUi, IStringLocalizer<SharedResources> localizer) : AdminPageModel(localizer)
{
    public AdminDashboardView? Data { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Data = await adminUi.GetDashboardAsync(cancellationToken);
        return Page();
    }
}
