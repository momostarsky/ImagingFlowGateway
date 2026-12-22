using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.UnitTests.Auth;

public sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    private DateTimeOffset _utcNow = utcNow;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
}

public sealed class RecordingAuditWriter : IAuditEventWriter
{
    public List<AuditEntry> Entries { get; } = [];

    public bool ShouldThrow { get; set; }

    public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        if (ShouldThrow)
        {
            throw new InvalidOperationException("Audit writer failure.");
        }

        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryAuthStore : IAuthStore
{
    public List<AppUserRecord> Users { get; } = [];

    public List<ApiTokenRecord> Tokens { get; } = [];

    public Task<IReadOnlyList<AppUserRecord>> ListUsersAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<AppUserRecord>>(Users.ToArray());

    public Task<AppUserRecord?> FindUserByUserNameAsync(string userName, CancellationToken cancellationToken)
    {
        var user = Users.FirstOrDefault(item => string.Equals(item.UserName, userName, StringComparison.Ordinal))
            ?? Users.FirstOrDefault(item => string.Equals(item.UserName, userName, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(user);
    }

    public Task CreateUserAsync(AppUserRecord user, CancellationToken cancellationToken)
    {
        Users.Add(user);
        return Task.CompletedTask;
    }

    public Task UpdateUserAsync(AppUserRecord user, CancellationToken cancellationToken)
    {
        var index = Users.FindIndex(item => item.Id == user.Id);
        if (index < 0)
        {
            throw new InvalidOperationException("User was not found.");
        }

        Users[index] = user;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ApiTokenRecord>> ListTokensAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ApiTokenRecord>>(Tokens.ToArray());

    public Task<ApiTokenRecord?> FindTokenByPrefixAsync(string prefix, CancellationToken cancellationToken)
    {
        var token = Tokens.FirstOrDefault(item => string.Equals(item.Prefix, prefix, StringComparison.Ordinal));
        return Task.FromResult(token);
    }

    public Task<ApiTokenRecord?> GetTokenAsync(Guid id, CancellationToken cancellationToken)
    {
        var token = Tokens.FirstOrDefault(item => item.Id == id);
        return Task.FromResult(token);
    }

    public Task CreateTokenAsync(ApiTokenRecord token, CancellationToken cancellationToken)
    {
        Tokens.Add(token);
        return Task.CompletedTask;
    }

    public Task UpdateTokenAsync(ApiTokenRecord token, CancellationToken cancellationToken)
    {
        var index = Tokens.FindIndex(item => item.Id == token.Id);
        if (index < 0)
        {
            throw new InvalidOperationException("Token was not found.");
        }

        Tokens[index] = token;
        return Task.CompletedTask;
    }
}
