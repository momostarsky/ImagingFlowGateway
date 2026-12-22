using System.Globalization;
using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.ApiHost.Resources;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace ImagingFlow.Gateway.ApiHost.Pages.Settings;

public enum AdminUserSortField
{
    UserName,
    Role,
    CreatedAt,
    LastLoginAt,
}

public enum AdminTokenSortField
{
    Name,
    Role,
    CreatedAt,
    ExpiresAt,
    LastUsedAt,
}

/// <summary>
/// 系统设置页面模型：仅 admin 可访问，管理本地用户与 API 令牌。
/// 响应与视图中不包含密码哈希、盐值、令牌哈希或持久化的明文令牌。
/// </summary>
[Authorize(Policy = GatewayPolicies.Admin)]
public sealed class IndexModel : AdminPageModel
{
    private readonly IAdminUiService _adminUi;

    public IndexModel(IAdminUiService adminUi, IStringLocalizer<SharedResources> localizer)
        : base(localizer)
    {
        _adminUi = adminUi;
    }

    [BindProperty(SupportsGet = true, Name = "usersPage")]
    public string? UsersPageToken { get; set; }

    [BindProperty(SupportsGet = true, Name = "usersPageSize")]
    public string? UsersPageSizeToken { get; set; }

    [BindProperty(SupportsGet = true, Name = "usersSort")]
    public string? UsersSort { get; set; }

    [BindProperty(SupportsGet = true, Name = "tokensPage")]
    public string? TokensPageToken { get; set; }

    [BindProperty(SupportsGet = true, Name = "tokensPageSize")]
    public string? TokensPageSizeToken { get; set; }

    [BindProperty(SupportsGet = true, Name = "tokensSort")]
    public string? TokensSort { get; set; }

    public PagedResponse<AdminUserView> Users { get; private set; } =
        new([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);

    public PagedResponse<AdminTokenView> Tokens { get; private set; } =
        new([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);

    public string? IssuedToken { get; private set; }

    public string? IssuedTokenName { get; private set; }

    public string UserSortFieldName { get; private set; } = AdminUserSortField.UserName.ToString();

    public bool UserSortDescending { get; private set; }

    public string TokenSortFieldName { get; private set; } = AdminTokenSortField.CreatedAt.ToString();

    public bool TokenSortDescending { get; private set; } = true;

    public IReadOnlyList<string> Roles { get; } =
        [GatewayRoles.Admin, GatewayRoles.Operator, GatewayRoles.ReadOnly, GatewayRoles.Auditor];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostCreateUserAsync(
        string? newUserName,
        string? newPassword,
        string? newRole,
        bool? newMustChangePassword,
        CancellationToken cancellationToken)
    {
        var result = await _adminUi.CreateUserAsync(
            Actor,
            newUserName ?? string.Empty,
            newPassword ?? string.Empty,
            newRole ?? string.Empty,
            newMustChangePassword ?? false,
            cancellationToken);
        if (!result.Succeeded)
        {
            await LoadAsync(cancellationToken);
            SetOperationError(ResolveUserErrorKey(result.Status), DescribeErrors(result.ErrorMessage));
            Response.StatusCode = ResolveUserStatusCode(result.Status);
            return Page();
        }

        await LoadAsync(cancellationToken);
        SetSuccess("Message.UserCreated");
        return RedirectToCurrentPage();
    }

    public async Task<IActionResult> OnPostSetUserRoleAsync(
        string? userName,
        string? role,
        CancellationToken cancellationToken)
    {
        var result = await _adminUi.SetUserRoleAsync(
            Actor,
            userName ?? string.Empty,
            role ?? string.Empty,
            cancellationToken);
        if (!result.Succeeded)
        {
            await LoadAsync(cancellationToken);
            SetOperationError(ResolveUserErrorKey(result.Status), DescribeErrors(result.ErrorMessage));
            Response.StatusCode = ResolveUserStatusCode(result.Status);
            return Page();
        }

        await LoadAsync(cancellationToken);
        SetSuccess("Message.UserUpdated");
        return RedirectToCurrentPage();
    }

    public async Task<IActionResult> OnPostSetUserEnabledAsync(
        string? userName,
        bool enabled,
        CancellationToken cancellationToken)
    {
        var result = await _adminUi.SetUserEnabledAsync(
            Actor,
            userName ?? string.Empty,
            enabled,
            cancellationToken);
        if (!result.Succeeded)
        {
            await LoadAsync(cancellationToken);
            SetOperationError(ResolveUserErrorKey(result.Status), DescribeErrors(result.ErrorMessage));
            Response.StatusCode = ResolveUserStatusCode(result.Status);
            return Page();
        }

        await LoadAsync(cancellationToken);
        SetSuccess("Message.UserUpdated");
        return RedirectToCurrentPage();
    }

    public async Task<IActionResult> OnPostResetPasswordAsync(
        string? resetUserName,
        string? resetPassword,
        bool? resetMustChangePassword,
        CancellationToken cancellationToken)
    {
        var result = await _adminUi.ResetUserPasswordAsync(
            Actor,
            resetUserName ?? string.Empty,
            resetPassword ?? string.Empty,
            resetMustChangePassword ?? false,
            cancellationToken);
        if (!result.Succeeded)
        {
            await LoadAsync(cancellationToken);
            SetOperationError(ResolveUserErrorKey(result.Status), DescribeErrors(result.ErrorMessage));
            Response.StatusCode = ResolveUserStatusCode(result.Status);
            return Page();
        }

        await LoadAsync(cancellationToken);
        SetSuccess("Message.UserPasswordReset");
        return RedirectToCurrentPage();
    }

    public async Task<IActionResult> OnPostCreateTokenAsync(
        string? tokenName,
        string? tokenRole,
        string? tokenExpiresAt,
        CancellationToken cancellationToken)
    {
        DateTimeOffset? expiresAt = null;
        if (!string.IsNullOrWhiteSpace(tokenExpiresAt))
        {
            if (!DateTimeOffset.TryParse(
                tokenExpiresAt.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
            {
                await LoadAsync(cancellationToken);
                SetOperationError("Error.Validation", ["expiresAt must be an ISO-8601 date-time."]);
                Response.StatusCode = StatusCodes.Status400BadRequest;
                return Page();
            }

            expiresAt = parsed;
        }

        var result = await _adminUi.CreateTokenAsync(
            Actor,
            tokenName ?? string.Empty,
            tokenRole ?? string.Empty,
            expiresAt,
            cancellationToken);
        if (!result.Succeeded)
        {
            await LoadAsync(cancellationToken);
            SetOperationError(ResolveTokenErrorKey(result.Status), DescribeErrors(result.ErrorMessage));
            Response.StatusCode = ResolveTokenStatusCode(result.Status);
            return Page();
        }

        await LoadAsync(cancellationToken);
        IssuedToken = result.RawToken;
        IssuedTokenName = result.Token?.Name ?? tokenName;
        SetSuccess("Message.TokenCreated");
        return Page();
    }

    public async Task<IActionResult> OnPostRevokeTokenAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await _adminUi.RevokeTokenAsync(Actor, id, cancellationToken);
        if (!result.Succeeded)
        {
            await LoadAsync(cancellationToken);
            SetOperationError(ResolveTokenErrorKey(result.Status), DescribeErrors(result.ErrorMessage));
            Response.StatusCode = ResolveTokenStatusCode(result.Status);
            return Page();
        }

        await LoadAsync(cancellationToken);
        SetSuccess("Message.TokenRevoked");
        return RedirectToCurrentPage();
    }

    public string UserSortIndicator(string field)
    {
        if (!UserSortFieldName.Equals(field, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return UserSortDescending ? "▼" : "▲";
    }

    public string TokenSortIndicator(string field)
    {
        if (!TokenSortFieldName.Equals(field, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return TokenSortDescending ? "▼" : "▲";
    }

    public string UserSortLink(string field)
    {
        var nextDesc = UserSortFieldName.Equals(field, StringComparison.OrdinalIgnoreCase)
            && !UserSortDescending;
        var values = BuildRouteValues();
        values["usersSort"] = nextDesc ? $"{field}:desc" : $"{field}:asc";
        values["usersPage"] = "1";
        return Url.Page("/Settings/Index", values) ?? "/Settings";
    }

    public string TokenSortLink(string field)
    {
        var nextDesc = TokenSortFieldName.Equals(field, StringComparison.OrdinalIgnoreCase)
            && !TokenSortDescending;
        var values = BuildRouteValues();
        values["tokensSort"] = nextDesc ? $"{field}:desc" : $"{field}:asc";
        values["tokensPage"] = "1";
        return Url.Page("/Settings/Index", values) ?? "/Settings";
    }

    public Dictionary<string, string> UserRouteValues(int page)
    {
        var values = BuildRouteValues();
        values["usersPage"] = page.ToString(CultureInfo.InvariantCulture);
        return values;
    }

    public Dictionary<string, string> TokenRouteValues(int page)
    {
        var values = BuildRouteValues();
        values["tokensPage"] = page.ToString(CultureInfo.InvariantCulture);
        return values;
    }

    public IReadOnlyDictionary<string, string> FormRouteValues => BuildRouteValues();

    public string FormatTimestamp(DateTimeOffset? timestamp)
        => timestamp?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "-";

    private RedirectToPageResult RedirectToCurrentPage()
        => RedirectToPage(BuildRouteValues());

    private Dictionary<string, string> BuildRouteValues()
    {
        return new Dictionary<string, string>
        {
            ["usersPage"] = Users.Page.ToString(CultureInfo.InvariantCulture),
            ["usersPageSize"] = Users.PageSize.ToString(CultureInfo.InvariantCulture),
            ["usersSort"] = UserSortFieldName.Equals(AdminUserSortField.UserName.ToString(), StringComparison.Ordinal) && !UserSortDescending
                ? string.Empty
                : UserSortDescending ? $"{UserSortFieldName}:desc" : $"{UserSortFieldName}:asc",
            ["tokensPage"] = Tokens.Page.ToString(CultureInfo.InvariantCulture),
            ["tokensPageSize"] = Tokens.PageSize.ToString(CultureInfo.InvariantCulture),
            ["tokensSort"] = TokenSortFieldName.Equals(AdminTokenSortField.CreatedAt.ToString(), StringComparison.Ordinal) && TokenSortDescending
                ? string.Empty
                : TokenSortDescending ? $"{TokenSortFieldName}:desc" : $"{TokenSortFieldName}:asc",
        }
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var usersValid = Pagination.TryParse(
            UsersPageToken,
            UsersPageSizeToken,
            errors,
            out var usersPage,
            out var usersPageSize);
        var usersSortValid = Pagination.TryParseSort(
            UsersSort,
            AdminUserSortField.UserName,
            defaultDescending: false,
            out var usersSortField,
            out var usersSortDescending,
            out var usersSortError);
        if (!usersSortValid)
        {
            errors.Add(usersSortError!);
        }

        var tokensValid = Pagination.TryParse(
            TokensPageToken,
            TokensPageSizeToken,
            errors,
            out var tokensPage,
            out var tokensPageSize);
        var tokensSortValid = Pagination.TryParseSort(
            TokensSort,
            AdminTokenSortField.CreatedAt,
            defaultDescending: true,
            out var tokensSortField,
            out var tokensSortDescending,
            out var tokensSortError);
        if (!tokensSortValid)
        {
            errors.Add(tokensSortError!);
        }

        UserSortFieldName = usersSortField.ToString();
        UserSortDescending = usersSortDescending;
        TokenSortFieldName = tokensSortField.ToString();
        TokenSortDescending = tokensSortDescending;

        if (!usersValid || !tokensValid || errors.Count > 0)
        {
            Users = new PagedResponse<AdminUserView>([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);
            Tokens = new PagedResponse<AdminTokenView>([], Pagination.DefaultPage, Pagination.DefaultPageSize, 0);
            SetOperationError("Error.InvalidQuery", errors);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var users = await _adminUi.ListUsersAsync(cancellationToken);
        IEnumerable<AdminUserView> orderedUsers = usersSortField switch
        {
            AdminUserSortField.Role => OrderBy(users, user => user.Role, usersSortDescending),
            AdminUserSortField.CreatedAt => OrderBy(users, user => user.CreatedAt, usersSortDescending),
            AdminUserSortField.LastLoginAt => OrderBy(users, user => user.LastLoginAt ?? DateTimeOffset.MinValue, usersSortDescending),
            _ => OrderBy(users, user => user.UserName, usersSortDescending),
        };
        Users = Pagination.Slice(
            orderedUsers.ToArray(),
            usersPage,
            usersPageSize,
            user => user);

        var tokens = await _adminUi.ListTokensAsync(cancellationToken);
        IEnumerable<AdminTokenView> orderedTokens = tokensSortField switch
        {
            AdminTokenSortField.Role => OrderBy(tokens, token => token.Role, tokensSortDescending),
            AdminTokenSortField.CreatedAt => OrderBy(tokens, token => token.CreatedAt, tokensSortDescending),
            AdminTokenSortField.ExpiresAt => OrderBy(tokens, token => token.ExpiresAt ?? DateTimeOffset.MaxValue, tokensSortDescending),
            AdminTokenSortField.LastUsedAt => OrderBy(tokens, token => token.LastUsedAt ?? DateTimeOffset.MinValue, tokensSortDescending),
            _ => OrderBy(tokens, token => token.Name, tokensSortDescending),
        };
        Tokens = Pagination.Slice(
            orderedTokens.ToArray(),
            tokensPage,
            tokensPageSize,
            token => token);
    }

    private static IEnumerable<T> OrderBy<T, TKey>(
        IEnumerable<T> source,
        Func<T, TKey> keySelector,
        bool descending)
    {
        var comparer = Comparer<TKey>.Default;
        if (typeof(TKey) == typeof(string))
        {
            comparer = (Comparer<TKey>)(object)Comparer<string>.Create(
                (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left, right));
        }

        return descending
            ? source.OrderByDescending(keySelector, comparer)
            : source.OrderBy(keySelector, comparer);
    }

    private static string ResolveUserErrorKey(UserOperationStatus status)
        => status switch
        {
            UserOperationStatus.ValidationFailed => "Error.Validation",
            UserOperationStatus.NotFound => "Error.NotFound",
            _ => "Error.OperationFailed",
        };

    private static int ResolveUserStatusCode(UserOperationStatus status)
        => status switch
        {
            UserOperationStatus.ValidationFailed => StatusCodes.Status400BadRequest,
            UserOperationStatus.NotFound => StatusCodes.Status404NotFound,
            UserOperationStatus.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError,
        };

    private static string ResolveTokenErrorKey(TokenOperationStatus status)
        => status switch
        {
            TokenOperationStatus.ValidationFailed => "Error.Validation",
            TokenOperationStatus.NotFound => "Error.NotFound",
            _ => "Error.OperationFailed",
        };

    private static int ResolveTokenStatusCode(TokenOperationStatus status)
        => status switch
        {
            TokenOperationStatus.ValidationFailed => StatusCodes.Status400BadRequest,
            TokenOperationStatus.NotFound => StatusCodes.Status404NotFound,
            _ => StatusCodes.Status500InternalServerError,
        };

    private static List<string> DescribeErrors(string? message)
        => string.IsNullOrWhiteSpace(message) ? [] : [message];
}
