namespace ImagingFlow.Gateway.ApiHost;

public sealed record CreateUserRequest(
    string? UserName,
    string? Password,
    string? Role,
    bool? MustChangePassword);

public sealed record SetUserRoleRequest(string? Role);

public sealed record SetUserEnabledRequest(bool Enabled);

public sealed record ResetUserPasswordRequest(
    string? Password,
    bool? MustChangePassword);

public sealed record CreateApiTokenRequest(
    string? Name,
    string? Role,
    DateTimeOffset? ExpiresAt);

public sealed record AuthUserResponse(
    Guid Id,
    string UserName,
    string Role,
    bool Enabled,
    bool MustChangePassword,
    int FailedLoginAttempts,
    DateTimeOffset? LockedUntil,
    DateTimeOffset? LastLoginAt,
    DateTimeOffset CreatedAt);

public sealed record AuthTokenResponse(
    Guid Id,
    string Name,
    string Prefix,
    string Role,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt,
    bool IsRevoked,
    DateTimeOffset? RevokedAt);

public sealed record IssuedAuthTokenResponse(
    Guid Id,
    string Name,
    string Prefix,
    string Role,
    string Token,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt);

public static class AuthApiErrorCodes
{
    public const string ValidationFailed = "AUTH_VALIDATION_FAILED";
    public const string UserNotFound = "AUTH_USER_NOT_FOUND";
    public const string UserExists = "AUTH_USER_EXISTS";
    public const string TokenNotFound = "AUTH_TOKEN_NOT_FOUND";
}

public enum AuthUserSortField
{
    UserName,
    Role,
    CreatedAt,
}

public enum AuthTokenSortField
{
    CreatedAt,
    Name,
    ExpiresAt,
}
