using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Auth;

public sealed class UserServiceTests
{
    private const string Password = "Correct-Horse-1";
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task BootstrapAdminAsync_CreatesAdminOnlyOnce()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        var options = new AuthOptions
        {
            BootstrapAdminUser = "root.admin",
            BootstrapAdminPasswordHash = PasswordHasher.Hash(Password, PasswordHasher.MinIterations),
        };
        var service = CreateService(store, sink, options, out _);

        var first = await service.BootstrapAdminAsync();
        var second = await service.BootstrapAdminAsync();

        Assert.True(first);
        Assert.False(second);
        var user = Assert.Single(store.Users);
        Assert.Equal("root.admin", user.UserName);
        Assert.Equal(GatewayRoles.Admin, user.Role);
        Assert.True(user.Enabled);
        Assert.True(user.MustChangePassword);
        Assert.Equal(Now, user.CreatedAt);
        var audit = Assert.Single(sink.Entries);
        Assert.Equal("system", audit.Actor);
        Assert.Equal(AuthAuditActions.Bootstrap, audit.Action);
        Assert.Equal("user:root.admin", audit.Resource);
        Assert.Equal(AuditOutcome.Success, audit.Outcome);
    }

    [Fact]
    public async Task BootstrapAdminAsync_ReturnsFalseWhenNotConfiguredOrUsersExist()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        var unconfigured = CreateService(store, sink, new AuthOptions(), out _);

        Assert.False(await unconfigured.BootstrapAdminAsync());

        var configuredOptions = new AuthOptions
        {
            BootstrapAdminUser = "root.admin",
            BootstrapAdminPasswordHash = PasswordHasher.Hash(Password, PasswordHasher.MinIterations),
        };
        store.Users.Add(ExistingUser("existing"));
        var configured = CreateService(store, sink, configuredOptions, out _);

        Assert.False(await configured.BootstrapAdminAsync());
        Assert.Single(store.Users);
        Assert.Empty(sink.Entries);
    }

    [Fact]
    public async Task BootstrapAdminAsync_RejectsInvalidConfiguration()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();

        var invalidUser = CreateService(
            store,
            sink,
            new AuthOptions
            {
                BootstrapAdminUser = "a",
                BootstrapAdminPasswordHash = PasswordHasher.Hash(Password, PasswordHasher.MinIterations),
            },
            out _);
        await Assert.ThrowsAsync<InvalidOperationException>(() => invalidUser.BootstrapAdminAsync());

        var invalidHash = CreateService(
            store,
            sink,
            new AuthOptions
            {
                BootstrapAdminUser = "root.admin",
                BootstrapAdminPasswordHash = "not-a-hash",
            },
            out _);
        await Assert.ThrowsAsync<InvalidOperationException>(() => invalidHash.BootstrapAdminAsync());

        var partial = CreateService(
            store,
            sink,
            new AuthOptions { BootstrapAdminUser = "root.admin" },
            out _);
        await Assert.ThrowsAsync<InvalidOperationException>(() => partial.BootstrapAdminAsync());

        Assert.Empty(store.Users);
        Assert.Empty(sink.Entries);
    }

    [Fact]
    public async Task AuthenticateAsync_RejectsBlankCredentials()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        var service = CreateService(store, sink, new AuthOptions(), out _);

        var blankUser = await service.AuthenticateAsync("  ", Password);
        var blankPassword = await service.AuthenticateAsync("alice", null);

        Assert.Equal(AuthenticationStatus.InvalidCredentials, blankUser.Status);
        Assert.False(blankUser.Succeeded);
        Assert.Equal(AuthenticationStatus.InvalidCredentials, blankPassword.Status);
        Assert.Equal(2, sink.Entries.Count);
        Assert.All(sink.Entries, entry =>
        {
            Assert.Equal(AuthAuditActions.Login, entry.Action);
            Assert.Equal(AuditOutcome.Failure, entry.Outcome);
        });
        Assert.Equal("anonymous", sink.Entries[0].Actor);
        Assert.Equal("user:unknown", sink.Entries[0].Resource);
        Assert.Equal("alice", sink.Entries[1].Actor);
        Assert.Equal("user:alice", sink.Entries[1].Resource);
    }

    [Fact]
    public async Task AuthenticateAsync_RejectsUnknownUserWithFailureAudit()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        var service = CreateService(store, sink, new AuthOptions(), out _);

        var result = await service.AuthenticateAsync("ghost", Password);

        Assert.Equal(AuthenticationStatus.InvalidCredentials, result.Status);
        Assert.Null(result.User);
        var audit = Assert.Single(sink.Entries);
        Assert.Equal("ghost", audit.Actor);
        Assert.Equal("user:ghost", audit.Resource);
        Assert.Equal(AuditOutcome.Failure, audit.Outcome);
    }

    [Fact]
    public async Task AuthenticateAsync_RejectsDisabledAndLockedUsers()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        var disabled = ExistingUser("disabled") with { Enabled = false, LockedUntil = Now.AddMinutes(30) };
        var locked = ExistingUser("locked") with { LockedUntil = Now.AddMinutes(30) };
        store.Users.Add(disabled);
        store.Users.Add(locked);
        var service = CreateService(store, sink, new AuthOptions(), out _);

        var disabledResult = await service.AuthenticateAsync("disabled", Password);
        var lockedResult = await service.AuthenticateAsync("locked", Password);

        Assert.Equal(AuthenticationStatus.Disabled, disabledResult.Status);
        Assert.Equal(AuthenticationStatus.Locked, lockedResult.Status);
        Assert.Equal(2, sink.Entries.Count);
        Assert.All(sink.Entries, entry => Assert.Equal(AuditOutcome.Failure, entry.Outcome));
        Assert.Equal("disabled", sink.Entries[0].Actor);
        Assert.Equal("locked", sink.Entries[1].Actor);
    }

    [Fact]
    public async Task AuthenticateAsync_ResetsCountersOnSuccess()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        var user = ExistingUser("alice") with
        {
            FailedLoginAttempts = 2,
            LockedUntil = Now.AddMinutes(-1),
        };
        store.Users.Add(user);
        var service = CreateService(store, sink, new AuthOptions(), out _);

        var result = await service.AuthenticateAsync(" ALICE ", Password);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.User);
        Assert.Equal(0, result.User!.FailedLoginAttempts);
        Assert.Null(result.User.LockedUntil);
        Assert.Equal(Now, result.User.LastLoginAt);
        Assert.Equal(Now, store.Users[0].LastLoginAt);
        var audit = Assert.Single(sink.Entries);
        Assert.Equal("alice", audit.Actor);
        Assert.Equal(AuthAuditActions.Login, audit.Action);
        Assert.Equal($"user:{user.UserName}", audit.Resource);
        Assert.Equal(AuditOutcome.Success, audit.Outcome);
    }

    [Fact]
    public async Task AuthenticateAsync_LocksAccountAfterMaxAttemptsAndUnlocksAfterWindow()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        store.Users.Add(ExistingUser("alice"));
        var options = new AuthOptions { LockoutMaxAttempts = 2, LockoutMinutes = 15 };
        var service = CreateService(store, sink, options, out var clock);

        var first = await service.AuthenticateAsync("alice", "Wrong-Password-1");
        Assert.Equal(AuthenticationStatus.InvalidCredentials, first.Status);
        Assert.Equal(1, store.Users[0].FailedLoginAttempts);
        Assert.Null(store.Users[0].LockedUntil);

        var second = await service.AuthenticateAsync("alice", "Wrong-Password-2");
        Assert.Equal(AuthenticationStatus.InvalidCredentials, second.Status);
        Assert.Equal(0, store.Users[0].FailedLoginAttempts);
        Assert.Equal(Now.AddMinutes(15), store.Users[0].LockedUntil);

        var whileLocked = await service.AuthenticateAsync("alice", Password);
        Assert.Equal(AuthenticationStatus.Locked, whileLocked.Status);

        clock.Advance(TimeSpan.FromMinutes(16));
        var wrongAfterExpiry = await service.AuthenticateAsync("alice", "Wrong-Password-3");
        Assert.Equal(AuthenticationStatus.InvalidCredentials, wrongAfterExpiry.Status);
        Assert.Equal(1, store.Users[0].FailedLoginAttempts);
        Assert.Null(store.Users[0].LockedUntil);

        var success = await service.AuthenticateAsync("alice", Password);
        Assert.True(success.Succeeded);
        Assert.Equal(5, sink.Entries.Count);
        Assert.Equal(4, sink.Entries.Count(entry => entry.Outcome == AuditOutcome.Failure));
        Assert.Equal(1, sink.Entries.Count(entry => entry.Outcome == AuditOutcome.Success));
    }

    [Fact]
    public async Task AuthenticateAsync_TreatsExpiredLockAsFreshAttemptBudget()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        store.Users.Add(ExistingUser("alice") with
        {
            FailedLoginAttempts = 4,
            LockedUntil = Now.AddMinutes(-1),
        });
        var service = CreateService(store, sink, new AuthOptions { LockoutMaxAttempts = 5 }, out _);

        var result = await service.AuthenticateAsync("alice", "Wrong-Password-1");

        Assert.Equal(AuthenticationStatus.InvalidCredentials, result.Status);
        Assert.Equal(1, store.Users[0].FailedLoginAttempts);
        Assert.Null(store.Users[0].LockedUntil);
    }

    [Fact]
    public async Task CreateUserAsync_ValidatesInputs()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        var service = CreateService(store, sink, new AuthOptions(), out _);

        var badNames = new[] { null, "", "  ", "ab", "bad name", "bad/name", new string('a', 65) };
        foreach (var name in badNames)
        {
            var result = await service.CreateUserAsync("admin", name, Password, GatewayRoles.Operator, true);
            Assert.Equal(UserOperationStatus.ValidationFailed, result.Status);
            Assert.Contains("User name", result.ErrorMessage, StringComparison.Ordinal);
        }

        var badPasswords = new[] { null, "", "short7", new string('p', 257) };
        foreach (var password in badPasswords)
        {
            var result = await service.CreateUserAsync("admin", "alice", password, GatewayRoles.Operator, true);
            Assert.Equal(UserOperationStatus.ValidationFailed, result.Status);
            Assert.Contains("Password", result.ErrorMessage, StringComparison.Ordinal);
        }

        var badRoles = new[] { null, "", "root", "Admin" };
        foreach (var role in badRoles)
        {
            var result = await service.CreateUserAsync("admin", "alice", Password, role, true);
            Assert.Equal(UserOperationStatus.ValidationFailed, result.Status);
            Assert.Equal("Unsupported role.", result.ErrorMessage);
        }

        Assert.Empty(store.Users);
        Assert.Empty(sink.Entries);
    }

    [Fact]
    public async Task CreateUserAsync_PersistsHashedUserAndAuditsSuccess()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        var service = CreateService(store, sink, new AuthOptions(), out _);

        var result = await service.CreateUserAsync("admin", "  alice.ops ", Password, GatewayRoles.Operator, false);

        Assert.Equal(UserOperationStatus.Success, result.Status);
        var user = Assert.Single(store.Users);
        Assert.Equal("alice.ops", user.UserName);
        Assert.Equal(GatewayRoles.Operator, user.Role);
        Assert.False(user.MustChangePassword);
        Assert.NotEqual(Password, user.PasswordHash);
        Assert.True(PasswordHasher.Verify(Password, user.PasswordHash));
        var audit = Assert.Single(sink.Entries);
        Assert.Equal("admin", audit.Actor);
        Assert.Equal(AuthAuditActions.UserCreated, audit.Action);
        Assert.Equal("user:alice.ops", audit.Resource);
        Assert.Equal(AuditOutcome.Success, audit.Outcome);
    }

    [Fact]
    public async Task CreateUserAsync_DetectsCaseInsensitiveConflict()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        store.Users.Add(ExistingUser("alice"));
        var service = CreateService(store, sink, new AuthOptions(), out _);

        var result = await service.CreateUserAsync("admin", "ALICE", Password, GatewayRoles.Operator, true);

        Assert.Equal(UserOperationStatus.Conflict, result.Status);
        Assert.Single(store.Users);
        var audit = Assert.Single(sink.Entries);
        Assert.Equal(AuthAuditActions.UserCreated, audit.Action);
        Assert.Equal("user:ALICE", audit.Resource);
        Assert.Equal(AuditOutcome.Failure, audit.Outcome);
    }

    [Fact]
    public async Task SetRoleAsync_ValidatesUpdatesAndAudits()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        store.Users.Add(ExistingUser("alice"));
        var service = CreateService(store, sink, new AuthOptions(), out _);

        var invalid = await service.SetRoleAsync("admin", "alice", "root");
        Assert.Equal(UserOperationStatus.ValidationFailed, invalid.Status);

        var missing = await service.SetRoleAsync("admin", "ghost", GatewayRoles.Operator);
        Assert.Equal(UserOperationStatus.NotFound, missing.Status);
        Assert.Equal(AuditOutcome.Failure, sink.Entries[^1].Outcome);
        Assert.Equal("user:ghost", sink.Entries[^1].Resource);

        var unchanged = await service.SetRoleAsync("admin", "alice", GatewayRoles.Operator);
        Assert.Equal(UserOperationStatus.Success, unchanged.Status);
        Assert.Single(sink.Entries);

        var changed = await service.SetRoleAsync("admin", "alice", GatewayRoles.Auditor);
        Assert.Equal(UserOperationStatus.Success, changed.Status);
        Assert.Equal(GatewayRoles.Auditor, store.Users[0].Role);
        Assert.Equal(AuthAuditActions.UserRoleChanged, sink.Entries[^1].Action);
        Assert.Equal(AuditOutcome.Success, sink.Entries[^1].Outcome);
    }

    [Fact]
    public async Task SetEnabledAsync_ValidatesUpdatesAndAudits()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        store.Users.Add(ExistingUser("alice"));
        var service = CreateService(store, sink, new AuthOptions(), out _);

        var missing = await service.SetEnabledAsync("admin", "ghost", false);
        Assert.Equal(UserOperationStatus.NotFound, missing.Status);
        Assert.Single(sink.Entries);
        Assert.Equal(AuditOutcome.Failure, sink.Entries[0].Outcome);

        var unchanged = await service.SetEnabledAsync("admin", "alice", true);
        Assert.Equal(UserOperationStatus.Success, unchanged.Status);
        Assert.Single(sink.Entries);

        var changed = await service.SetEnabledAsync("admin", "alice", false);
        Assert.Equal(UserOperationStatus.Success, changed.Status);
        Assert.False(store.Users[0].Enabled);
        Assert.Equal(AuthAuditActions.UserEnabledChanged, sink.Entries[^1].Action);
        Assert.Equal(AuditOutcome.Success, sink.Entries[^1].Outcome);
    }

    [Fact]
    public async Task ResetPasswordAsync_ValidatesUpdatesAndAudits()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        store.Users.Add(ExistingUser("alice") with
        {
            FailedLoginAttempts = 4,
            LockedUntil = Now.AddMinutes(10),
        });
        var service = CreateService(store, sink, new AuthOptions(), out _);

        var invalid = await service.ResetPasswordAsync("admin", "alice", "short7", true);
        Assert.Equal(UserOperationStatus.ValidationFailed, invalid.Status);
        Assert.Empty(sink.Entries);

        var missing = await service.ResetPasswordAsync("admin", "ghost", Password, true);
        Assert.Equal(UserOperationStatus.NotFound, missing.Status);
        Assert.Single(sink.Entries);
        Assert.Equal(AuditOutcome.Failure, sink.Entries[0].Outcome);

        var reset = await service.ResetPasswordAsync("admin", "alice", "New-Password-2", true);
        Assert.Equal(UserOperationStatus.Success, reset.Status);
        Assert.Equal(0, store.Users[0].FailedLoginAttempts);
        Assert.Null(store.Users[0].LockedUntil);
        Assert.True(store.Users[0].MustChangePassword);
        Assert.True(PasswordHasher.Verify("New-Password-2", store.Users[0].PasswordHash));
        Assert.Equal(AuthAuditActions.UserPasswordReset, sink.Entries[^1].Action);
        Assert.Equal(AuditOutcome.Success, sink.Entries[^1].Outcome);
    }

    [Fact]
    public async Task ListUsersAsync_ReturnsStoreUsers()
    {
        var store = new InMemoryAuthStore();
        store.Users.Add(ExistingUser("alice"));
        var service = CreateService(store, new RecordingAuditWriter(), new AuthOptions(), out _);

        var users = await service.ListUsersAsync();

        Assert.Single(users);
        Assert.Equal("alice", users[0].UserName);
    }

    private static AppUserRecord ExistingUser(string userName)
    {
        return new AppUserRecord(
            Guid.NewGuid(),
            userName,
            PasswordHasher.Hash(Password, PasswordHasher.MinIterations),
            GatewayRoles.Operator,
            Enabled: true,
            FailedLoginAttempts: 0,
            LockedUntil: null,
            LastLoginAt: null,
            MustChangePassword: false,
            Now);
    }

    private static UserService CreateService(
        InMemoryAuthStore store,
        RecordingAuditWriter sink,
        AuthOptions options,
        out MutableTimeProvider clock)
    {
        clock = new MutableTimeProvider(Now);
        return new UserService(store, new AuditAuthWriter(sink, clock), options, clock);
    }
}
