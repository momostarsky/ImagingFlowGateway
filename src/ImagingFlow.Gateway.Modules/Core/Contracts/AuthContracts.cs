namespace ImagingFlow.Gateway.Core.Contracts;

public sealed record AppUserRecord(
    Guid Id,
    string UserName,
    string PasswordHash,
    string Role,
    bool Enabled,
    int FailedLoginAttempts,
    DateTimeOffset? LockedUntil,
    DateTimeOffset? LastLoginAt,
    bool MustChangePassword,
    DateTimeOffset CreatedAt);

public sealed record ApiTokenRecord(
    Guid Id,
    string Name,
    string Prefix,
    string Salt,
    string TokenHash,
    string Role,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt,
    bool IsRevoked,
    DateTimeOffset? RevokedAt);

public interface IAuthStore
{
    Task<IReadOnlyList<AppUserRecord>> ListUsersAsync(CancellationToken cancellationToken);

    Task<AppUserRecord?> FindUserByUserNameAsync(string userName, CancellationToken cancellationToken);

    Task CreateUserAsync(AppUserRecord user, CancellationToken cancellationToken);

    Task UpdateUserAsync(AppUserRecord user, CancellationToken cancellationToken);

    Task<IReadOnlyList<ApiTokenRecord>> ListTokensAsync(CancellationToken cancellationToken);

    Task<ApiTokenRecord?> FindTokenByPrefixAsync(string prefix, CancellationToken cancellationToken);

    Task<ApiTokenRecord?> GetTokenAsync(Guid id, CancellationToken cancellationToken);

    Task CreateTokenAsync(ApiTokenRecord token, CancellationToken cancellationToken);

    Task UpdateTokenAsync(ApiTokenRecord token, CancellationToken cancellationToken);
}
