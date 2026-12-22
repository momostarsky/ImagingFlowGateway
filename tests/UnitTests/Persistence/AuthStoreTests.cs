using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Persistence;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class AuthStoreTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new AuthStore(null!));
    }

    [Fact]
    public async Task Users_CreateListFindTrimAndUpdate_Work()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new AuthStore(database);
        var adminId = Guid.NewGuid();
        var readerId = Guid.NewGuid();
        var admin = CreateUser(adminId, "admin", "admin", enabled: true);
        var reader = CreateUser(readerId, "Reader", "readonly", enabled: false);

        await store.CreateUserAsync(reader, CancellationToken.None);
        await store.CreateUserAsync(admin, CancellationToken.None);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.CreateUserAsync(null!, CancellationToken.None));

        var users = await store.ListUsersAsync(CancellationToken.None);
        Assert.Equal(2, users.Count);
        Assert.Contains(admin, users);
        Assert.Contains(reader, users);
        Assert.Equal(admin, await store.FindUserByUserNameAsync(" admin ", CancellationToken.None));
        Assert.Equal(admin, await store.FindUserByUserNameAsync("ADMIN", CancellationToken.None));
        Assert.Equal(reader, await store.FindUserByUserNameAsync("reader", CancellationToken.None));
        Assert.Null(await store.FindUserByUserNameAsync("missing", CancellationToken.None));

        var lockedUntil = CreatedAt.AddMinutes(15);
        var updated = reader with
        {
            Role = "operator",
            Enabled = true,
            FailedLoginAttempts = 0,
            LockedUntil = lockedUntil,
            LastLoginAt = CreatedAt,
            MustChangePassword = true,
        };
        await store.UpdateUserAsync(updated, CancellationToken.None);

        Assert.Equal(updated, await store.FindUserByUserNameAsync("Reader", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.UpdateUserAsync(updated with { Id = Guid.NewGuid() }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.UpdateUserAsync(null!, CancellationToken.None));
    }

    [Fact]
    public async Task Tokens_CreateListFindAndUpdate_Work()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new AuthStore(database);
        var olderId = Guid.NewGuid();
        var newerId = Guid.NewGuid();
        var older = CreateToken(olderId, "older", "ABCD2345", CreatedAt);
        var newer = CreateToken(newerId, "newer", "EFGH6789", CreatedAt.AddMinutes(5));

        await store.CreateTokenAsync(newer, CancellationToken.None);
        await store.CreateTokenAsync(older, CancellationToken.None);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.CreateTokenAsync(null!, CancellationToken.None));

        var tokens = await store.ListTokensAsync(CancellationToken.None);
        Assert.Equal([newerId, olderId], tokens.Select(token => token.Id));
        Assert.Equal(older, await store.FindTokenByPrefixAsync(" ABCD2345 ", CancellationToken.None));
        Assert.Null(await store.FindTokenByPrefixAsync("MISSING1", CancellationToken.None));
        Assert.Equal(newer, await store.GetTokenAsync(newerId, CancellationToken.None));
        Assert.Null(await store.GetTokenAsync(Guid.NewGuid(), CancellationToken.None));

        var usedAt = CreatedAt.AddHours(1);
        var revoked = older with
        {
            LastUsedAt = usedAt,
            IsRevoked = true,
            RevokedAt = usedAt,
        };
        await store.UpdateTokenAsync(revoked, CancellationToken.None);

        Assert.Equal(revoked, await store.GetTokenAsync(olderId, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.UpdateTokenAsync(revoked with { Id = Guid.NewGuid() }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.UpdateTokenAsync(null!, CancellationToken.None));
    }

    private static AppUserRecord CreateUser(Guid id, string userName, string role, bool enabled)
    {
        return new AppUserRecord(
            id,
            userName,
            "PBKDF2$SHA256$10000$c2FsdA==$aGFzaA==",
            role,
            enabled,
            FailedLoginAttempts: 0,
            LockedUntil: null,
            LastLoginAt: null,
            MustChangePassword: false,
            CreatedAt);
    }

    private static ApiTokenRecord CreateToken(Guid id, string name, string prefix, DateTimeOffset createdAt)
    {
        return new ApiTokenRecord(
            id,
            name,
            prefix,
            "salt",
            "hash",
            "readonly",
            ExpiresAt: createdAt.AddDays(30),
            createdAt,
            LastUsedAt: null,
            IsRevoked: false,
            RevokedAt: null);
    }
}
