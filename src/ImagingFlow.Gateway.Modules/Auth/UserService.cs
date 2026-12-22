using System.Text.RegularExpressions;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Auth;

public enum AuthenticationStatus
{
    Success,
    InvalidCredentials,
    Locked,
    Disabled,
}

public sealed record AuthenticationResult(AuthenticationStatus Status, AppUserRecord? User)
{
    public bool Succeeded => Status == AuthenticationStatus.Success;
}

public enum UserOperationStatus
{
    Success,
    ValidationFailed,
    Conflict,
    NotFound,
}

public sealed record UserOperationResult(
    UserOperationStatus Status,
    AppUserRecord? User,
    string? ErrorMessage = null)
{
    public bool Succeeded => Status == UserOperationStatus.Success;
}

public sealed class UserService
{
    private static readonly Regex UserNamePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9._-]{2,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IAuthStore _store;
    private readonly AuditAuthWriter _audit;
    private readonly AuthOptions _options;
    private readonly TimeProvider _timeProvider;

    public UserService(
        IAuthStore store,
        AuditAuthWriter audit,
        AuthOptions options,
        TimeProvider timeProvider)
    {
        _store = store;
        _audit = audit;
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task<AuthenticationResult> AuthenticateAsync(
        string? userName,
        string? password,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = userName?.Trim() ?? string.Empty;
        var auditActor = normalizedName.Length == 0 ? "anonymous" : normalizedName;

        if (normalizedName.Length == 0 || string.IsNullOrEmpty(password))
        {
            await WriteLoginAuditAsync(auditActor, normalizedName, AuditOutcome.Failure, cancellationToken);
            return new AuthenticationResult(AuthenticationStatus.InvalidCredentials, null);
        }

        var user = await _store.FindUserByUserNameAsync(normalizedName, cancellationToken);
        if (user is null)
        {
            await WriteLoginAuditAsync(auditActor, normalizedName, AuditOutcome.Failure, cancellationToken);
            return new AuthenticationResult(AuthenticationStatus.InvalidCredentials, null);
        }

        var now = _timeProvider.GetUtcNow();
        if (!user.Enabled)
        {
            await WriteLoginAuditAsync(user.UserName, normalizedName, AuditOutcome.Failure, cancellationToken);
            return new AuthenticationResult(AuthenticationStatus.Disabled, user);
        }

        if (user.LockedUntil is { } lockedUntil && lockedUntil > now)
        {
            await WriteLoginAuditAsync(user.UserName, normalizedName, AuditOutcome.Failure, cancellationToken);
            return new AuthenticationResult(AuthenticationStatus.Locked, user);
        }

        var priorAttempts = user.LockedUntil is not null && user.LockedUntil <= now
            ? 0
            : user.FailedLoginAttempts;

        if (!PasswordHasher.Verify(password, user.PasswordHash))
        {
            var nextAttempts = priorAttempts + 1;
            var shouldLock = nextAttempts >= _options.LockoutMaxAttempts;
            var updated = user with
            {
                FailedLoginAttempts = shouldLock ? 0 : nextAttempts,
                LockedUntil = shouldLock
                    ? now.AddMinutes(_options.LockoutMinutes)
                    : null,
            };

            await _store.UpdateUserAsync(updated, cancellationToken);
            await WriteLoginAuditAsync(user.UserName, normalizedName, AuditOutcome.Failure, cancellationToken);
            return new AuthenticationResult(AuthenticationStatus.InvalidCredentials, updated);
        }

        var authenticated = user with
        {
            FailedLoginAttempts = 0,
            LockedUntil = null,
            LastLoginAt = now,
        };

        await _store.UpdateUserAsync(authenticated, cancellationToken);
        await _audit.WriteAsync(
            authenticated.UserName,
            AuthAuditActions.Login,
            $"user:{authenticated.UserName}",
            AuditOutcome.Success,
            cancellationToken);

        return new AuthenticationResult(AuthenticationStatus.Success, authenticated);
    }

    public async Task<bool> BootstrapAdminAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.BootstrapAdminUser)
            && string.IsNullOrWhiteSpace(_options.BootstrapAdminPasswordHash))
        {
            return false;
        }

        var existingUsers = await _store.ListUsersAsync(cancellationToken);
        if (existingUsers.Count > 0)
        {
            return false;
        }

        var userName = _options.BootstrapAdminUser?.Trim() ?? string.Empty;
        var passwordHash = _options.BootstrapAdminPasswordHash?.Trim() ?? string.Empty;

        if (!IsValidUserName(userName))
        {
            throw new InvalidOperationException("Auth bootstrap admin user name is invalid.");
        }

        if (!PasswordHasher.IsValidHashFormat(passwordHash))
        {
            throw new InvalidOperationException("Auth bootstrap admin password hash is invalid.");
        }

        var user = new AppUserRecord(
            Guid.NewGuid(),
            userName,
            passwordHash,
            GatewayRoles.Admin,
            Enabled: true,
            FailedLoginAttempts: 0,
            LockedUntil: null,
            LastLoginAt: null,
            MustChangePassword: true,
            CreatedAt: _timeProvider.GetUtcNow());

        await _store.CreateUserAsync(user, cancellationToken);
        await _audit.WriteAsync(
            "system",
            AuthAuditActions.Bootstrap,
            $"user:{user.UserName}",
            AuditOutcome.Success,
            cancellationToken);

        return true;
    }

    public Task<IReadOnlyList<AppUserRecord>> ListUsersAsync(CancellationToken cancellationToken = default)
    {
        return _store.ListUsersAsync(cancellationToken);
    }

    public async Task<UserOperationResult> CreateUserAsync(
        string? actor,
        string? userName,
        string? password,
        string? role,
        bool mustChangePassword,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = userName?.Trim() ?? string.Empty;
        var normalizedRole = role?.Trim() ?? string.Empty;

        if (!IsValidUserName(normalizedName))
        {
            return new UserOperationResult(
                UserOperationStatus.ValidationFailed,
                null,
                "User name must be 3-64 characters using letters, digits, '.', '_' or '-'.");
        }

        var passwordError = ValidatePassword(password);
        if (passwordError is not null)
        {
            return new UserOperationResult(UserOperationStatus.ValidationFailed, null, passwordError);
        }

        if (!GatewayRoles.IsValid(normalizedRole))
        {
            return new UserOperationResult(UserOperationStatus.ValidationFailed, null, "Unsupported role.");
        }

        var existing = await _store.FindUserByUserNameAsync(normalizedName, cancellationToken);
        if (existing is not null)
        {
            await _audit.WriteAsync(
                actor,
                AuthAuditActions.UserCreated,
                $"user:{normalizedName}",
                AuditOutcome.Failure,
                cancellationToken);

            return new UserOperationResult(
                UserOperationStatus.Conflict,
                existing,
                "User already exists.");
        }

        var user = new AppUserRecord(
            Guid.NewGuid(),
            normalizedName,
            PasswordHasher.Hash(password!),
            normalizedRole,
            Enabled: true,
            FailedLoginAttempts: 0,
            LockedUntil: null,
            LastLoginAt: null,
            mustChangePassword,
            _timeProvider.GetUtcNow());

        await _store.CreateUserAsync(user, cancellationToken);
        await _audit.WriteAsync(
            actor,
            AuthAuditActions.UserCreated,
            $"user:{user.UserName}",
            AuditOutcome.Success,
            cancellationToken);

        return new UserOperationResult(UserOperationStatus.Success, user);
    }

    public async Task<UserOperationResult> SetRoleAsync(
        string? actor,
        string? userName,
        string? role,
        CancellationToken cancellationToken = default)
    {
        var normalizedRole = role?.Trim() ?? string.Empty;
        if (!GatewayRoles.IsValid(normalizedRole))
        {
            return new UserOperationResult(UserOperationStatus.ValidationFailed, null, "Unsupported role.");
        }

        var user = await FindUserAsync(userName, cancellationToken);
        if (user is null)
        {
            await WriteUserAuditAsync(actor, AuthAuditActions.UserRoleChanged, userName, AuditOutcome.Failure, cancellationToken);
            return new UserOperationResult(UserOperationStatus.NotFound, null, "User was not found.");
        }

        if (string.Equals(user.Role, normalizedRole, StringComparison.Ordinal))
        {
            return new UserOperationResult(UserOperationStatus.Success, user);
        }

        var updated = user with { Role = normalizedRole };
        await _store.UpdateUserAsync(updated, cancellationToken);
        await WriteUserAuditAsync(actor, AuthAuditActions.UserRoleChanged, user.UserName, AuditOutcome.Success, cancellationToken);
        return new UserOperationResult(UserOperationStatus.Success, updated);
    }

    public async Task<UserOperationResult> SetEnabledAsync(
        string? actor,
        string? userName,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var user = await FindUserAsync(userName, cancellationToken);
        if (user is null)
        {
            await WriteUserAuditAsync(actor, AuthAuditActions.UserEnabledChanged, userName, AuditOutcome.Failure, cancellationToken);
            return new UserOperationResult(UserOperationStatus.NotFound, null, "User was not found.");
        }

        if (user.Enabled == enabled)
        {
            return new UserOperationResult(UserOperationStatus.Success, user);
        }

        var updated = user with { Enabled = enabled };
        await _store.UpdateUserAsync(updated, cancellationToken);
        await WriteUserAuditAsync(actor, AuthAuditActions.UserEnabledChanged, user.UserName, AuditOutcome.Success, cancellationToken);
        return new UserOperationResult(UserOperationStatus.Success, updated);
    }

    public async Task<UserOperationResult> ResetPasswordAsync(
        string? actor,
        string? userName,
        string? newPassword,
        bool mustChangePassword,
        CancellationToken cancellationToken = default)
    {
        var passwordError = ValidatePassword(newPassword);
        if (passwordError is not null)
        {
            return new UserOperationResult(UserOperationStatus.ValidationFailed, null, passwordError);
        }

        var user = await FindUserAsync(userName, cancellationToken);
        if (user is null)
        {
            await WriteUserAuditAsync(actor, AuthAuditActions.UserPasswordReset, userName, AuditOutcome.Failure, cancellationToken);
            return new UserOperationResult(UserOperationStatus.NotFound, null, "User was not found.");
        }

        var updated = user with
        {
            PasswordHash = PasswordHasher.Hash(newPassword!),
            FailedLoginAttempts = 0,
            LockedUntil = null,
            MustChangePassword = mustChangePassword,
        };

        await _store.UpdateUserAsync(updated, cancellationToken);
        await WriteUserAuditAsync(actor, AuthAuditActions.UserPasswordReset, user.UserName, AuditOutcome.Success, cancellationToken);
        return new UserOperationResult(UserOperationStatus.Success, updated);
    }

    private async Task<AppUserRecord?> FindUserAsync(
        string? userName,
        CancellationToken cancellationToken)
    {
        var normalizedName = userName?.Trim() ?? string.Empty;
        if (normalizedName.Length == 0)
        {
            return null;
        }

        return await _store.FindUserByUserNameAsync(normalizedName, cancellationToken);
    }

    private Task WriteLoginAuditAsync(
        string actor,
        string? attemptedUserName,
        AuditOutcome outcome,
        CancellationToken cancellationToken)
    {
        var resourceName = string.IsNullOrWhiteSpace(attemptedUserName)
            ? "unknown"
            : attemptedUserName.Trim();

        return _audit.WriteAsync(
            actor,
            AuthAuditActions.Login,
            $"user:{resourceName}",
            outcome,
            cancellationToken);
    }

    private Task WriteUserAuditAsync(
        string? actor,
        string action,
        string? userName,
        AuditOutcome outcome,
        CancellationToken cancellationToken)
    {
        var resourceName = string.IsNullOrWhiteSpace(userName)
            ? "unknown"
            : userName.Trim();

        return _audit.WriteAsync(
            actor,
            action,
            $"user:{resourceName}",
            outcome,
            cancellationToken);
    }

    private static bool IsValidUserName(string userName)
    {
        return UserNamePattern.IsMatch(userName);
    }

    private static string? ValidatePassword(string? password)
    {
        if (string.IsNullOrEmpty(password)
            || password.Length < PasswordHasher.MinPasswordLength
            || password.Length > PasswordHasher.MaxPasswordLength)
        {
            return $"Password must be between {PasswordHasher.MinPasswordLength} and {PasswordHasher.MaxPasswordLength} characters.";
        }

        return null;
    }
}
