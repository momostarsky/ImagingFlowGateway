using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

public sealed class AuthStore : IAuthStore
{
    private readonly IDbContextFactory<GatewayDbContext> _contextFactory;

    public AuthStore(IDbContextFactory<GatewayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<IReadOnlyList<AppUserRecord>> ListUsersAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var users = await context.AppUsers
            .AsNoTracking()
            .OrderBy(user => user.UserName)
            .ThenBy(user => user.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return users.Select(ToRecord).ToArray();
    }

    public async Task<AppUserRecord?> FindUserByUserNameAsync(
        string userName,
        CancellationToken cancellationToken)
    {
        var normalized = userName.Trim();

        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var user = await context.AppUsers
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate => candidate.UserName == normalized,
                cancellationToken)
            .ConfigureAwait(false);

        if (user is null)
        {
            var users = await context.AppUsers
                .AsNoTracking()
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            user = users.FirstOrDefault(
                candidate => string.Equals(
                    candidate.UserName,
                    normalized,
                    StringComparison.OrdinalIgnoreCase));
        }

        return user is null ? null : ToRecord(user);
    }

    public async Task CreateUserAsync(AppUserRecord user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);

        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        context.AppUsers.Add(new AppUser
        {
            Id = user.Id,
            UserName = user.UserName,
            PasswordHash = user.PasswordHash,
            Role = user.Role,
            Enabled = user.Enabled,
            FailedLoginAttempts = user.FailedLoginAttempts,
            LockedUntil = user.LockedUntil,
            LastLoginAt = user.LastLoginAt,
            MustChangePassword = user.MustChangePassword,
            CreatedAt = user.CreatedAt,
        });

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateUserAsync(AppUserRecord user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);

        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await context.AppUsers
            .SingleOrDefaultAsync(candidate => candidate.Id == user.Id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"User '{user.Id}' was not found.");

        entity.UserName = user.UserName;
        entity.PasswordHash = user.PasswordHash;
        entity.Role = user.Role;
        entity.Enabled = user.Enabled;
        entity.FailedLoginAttempts = user.FailedLoginAttempts;
        entity.LockedUntil = user.LockedUntil;
        entity.LastLoginAt = user.LastLoginAt;
        entity.MustChangePassword = user.MustChangePassword;
        entity.CreatedAt = user.CreatedAt;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ApiTokenRecord>> ListTokensAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var tokens = await context.ApiTokens
            .AsNoTracking()
            .OrderByDescending(token => token.CreatedAt)
            .ThenBy(token => token.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return tokens.Select(ToRecord).ToArray();
    }

    public async Task<ApiTokenRecord?> FindTokenByPrefixAsync(
        string prefix,
        CancellationToken cancellationToken)
    {
        var normalized = prefix.Trim();

        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var token = await context.ApiTokens
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Prefix == normalized, cancellationToken)
            .ConfigureAwait(false);

        return token is null ? null : ToRecord(token);
    }

    public async Task<ApiTokenRecord?> GetTokenAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var token = await context.ApiTokens
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
            .ConfigureAwait(false);

        return token is null ? null : ToRecord(token);
    }

    public async Task CreateTokenAsync(ApiTokenRecord token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);

        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        context.ApiTokens.Add(new ApiToken
        {
            Id = token.Id,
            Name = token.Name,
            Prefix = token.Prefix,
            Salt = token.Salt,
            TokenHash = token.TokenHash,
            Role = token.Role,
            ExpiresAt = token.ExpiresAt,
            CreatedAt = token.CreatedAt,
            LastUsedAt = token.LastUsedAt,
            IsRevoked = token.IsRevoked,
            RevokedAt = token.RevokedAt,
        });

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateTokenAsync(ApiTokenRecord token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);

        await using var context = await _contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await context.ApiTokens
            .SingleOrDefaultAsync(candidate => candidate.Id == token.Id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"API token '{token.Id}' was not found.");

        entity.Name = token.Name;
        entity.Prefix = token.Prefix;
        entity.Salt = token.Salt;
        entity.TokenHash = token.TokenHash;
        entity.Role = token.Role;
        entity.ExpiresAt = token.ExpiresAt;
        entity.CreatedAt = token.CreatedAt;
        entity.LastUsedAt = token.LastUsedAt;
        entity.IsRevoked = token.IsRevoked;
        entity.RevokedAt = token.RevokedAt;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static AppUserRecord ToRecord(AppUser user)
    {
        return new AppUserRecord(
            user.Id,
            user.UserName,
            user.PasswordHash,
            user.Role,
            user.Enabled,
            user.FailedLoginAttempts,
            user.LockedUntil,
            user.LastLoginAt,
            user.MustChangePassword,
            user.CreatedAt);
    }

    private static ApiTokenRecord ToRecord(ApiToken token)
    {
        return new ApiTokenRecord(
            token.Id,
            token.Name,
            token.Prefix,
            token.Salt,
            token.TokenHash,
            token.Role,
            token.ExpiresAt,
            token.CreatedAt,
            token.LastUsedAt,
            token.IsRevoked,
            token.RevokedAt);
    }
}
