using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Auth;

public sealed class TokenServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 4, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CreateTokenAsync_ValidatesInputs()
    {
        var (service, store, sink, _) = CreateService();

        var invalidNames = new[] { null, "", "   ", new string('n', 201) };
        foreach (var name in invalidNames)
        {
            var result = await service.CreateTokenAsync("admin", name, GatewayRoles.Operator, null);
            Assert.Equal(TokenOperationStatus.ValidationFailed, result.Status);
            Assert.Contains("Token name", result.ErrorMessage, StringComparison.Ordinal);
        }

        var invalidRoles = new[] { null, "", "root", "Operator" };
        foreach (var role in invalidRoles)
        {
            var result = await service.CreateTokenAsync("admin", "ci", role, null);
            Assert.Equal(TokenOperationStatus.ValidationFailed, result.Status);
            Assert.Equal("Unsupported role.", result.ErrorMessage);
        }

        var past = await service.CreateTokenAsync("admin", "ci", GatewayRoles.Operator, Now);
        Assert.Equal(TokenOperationStatus.ValidationFailed, past.Status);
        Assert.Contains("future", past.ErrorMessage, StringComparison.Ordinal);

        Assert.Empty(store.Tokens);
        Assert.Empty(sink.Entries);
    }

    [Fact]
    public async Task CreateTokenAsync_ReturnsRawTokenOnceAndPersistsDigest()
    {
        var (service, store, sink, _) = CreateService();
        var expiry = Now.AddDays(30);

        var result = await service.CreateTokenAsync("admin", "  ci-token ", GatewayRoles.Operator, expiry);

        Assert.Equal(TokenOperationStatus.Success, result.Status);
        Assert.True(result.Succeeded);
        var rawToken = result.RawToken!;
        var record = Assert.Single(store.Tokens);
        Assert.Equal("ci-token", record.Name);
        Assert.Equal(GatewayRoles.Operator, record.Role);
        Assert.Equal(expiry, record.ExpiresAt);
        Assert.Equal(Now, record.CreatedAt);
        Assert.False(record.IsRevoked);
        Assert.Null(record.RevokedAt);
        Assert.Null(record.LastUsedAt);

        Assert.True(TokenService.TryParseRawToken(rawToken, out var prefix, out var secret));
        Assert.Equal(record.Prefix, prefix);
        Assert.Equal(64, secret.Length);
        Assert.StartsWith($"ifg_{prefix}_", rawToken, StringComparison.Ordinal);
        Assert.Equal(TokenService.ComputeTokenHash(record.Salt, secret), record.TokenHash);
        Assert.DoesNotContain(secret, record.TokenHash, StringComparison.Ordinal);
        Assert.DoesNotContain(record.TokenHash, rawToken, StringComparison.Ordinal);
        Assert.NotEqual(rawToken, record.TokenHash);

        var audit = Assert.Single(sink.Entries);
        Assert.Equal("admin", audit.Actor);
        Assert.Equal(AuthAuditActions.TokenCreated, audit.Action);
        Assert.Equal($"api_token:{record.Id:D}", audit.Resource);
        Assert.Equal(AuditOutcome.Success, audit.Outcome);
    }

    [Fact]
    public async Task ValidateTokenAsync_UpdatesLastUsedAtForValidToken()
    {
        var (service, store, _, clock) = CreateService();
        var issued = await service.CreateTokenAsync("admin", "ci", GatewayRoles.Auditor, null);
        clock.Advance(TimeSpan.FromMinutes(5));

        var validation = await service.ValidateTokenAsync(issued.RawToken);

        Assert.Equal(TokenValidationStatus.Success, validation.Status);
        Assert.NotNull(validation.Token);
        Assert.Equal(Now.AddMinutes(5), validation.Token!.LastUsedAt);
        Assert.Equal(Now.AddMinutes(5), store.Tokens[0].LastUsedAt);
    }

    [Fact]
    public async Task ValidateTokenAsync_RejectsMalformedUnknownOrTamperedTokens()
    {
        var (service, store, _, _) = CreateService();
        var issued = await service.CreateTokenAsync("admin", "ci", GatewayRoles.Operator, null);
        var malformed = new[]
        {
            null,
            "",
            "plain-token",
            "ifg_SHORT_" + new string('a', 64),
            "ifg_ABCDEFGH_" + new string('A', 64),
            "ifg_ABCDEFGH_" + new string('z', 64),
            "other_ABCDEFGH_" + new string('a', 64),
            "ifg_ABCDEFG0_" + new string('a', 64),
            "ifg_ABCDEFGH_" + new string('a', 63),
        };

        foreach (var candidate in malformed)
        {
            var validation = await service.ValidateTokenAsync(candidate);
            Assert.Equal(TokenValidationStatus.Invalid, validation.Status);
            Assert.Null(validation.Token);
        }

        var unknownPrefix = await service.ValidateTokenAsync("ifg_ZZZZZZZZ_" + new string('a', 64));
        Assert.Equal(TokenValidationStatus.Invalid, unknownPrefix.Status);

        var tampered = issued.RawToken!.EndsWith('a') ? issued.RawToken[..^1] + "b" : issued.RawToken[..^1] + "a";
        var tamperedValidation = await service.ValidateTokenAsync(tampered);
        Assert.Equal(TokenValidationStatus.Invalid, tamperedValidation.Status);
        Assert.Null(store.Tokens[0].LastUsedAt);
    }

    [Fact]
    public async Task ValidateTokenAsync_ReportsRevokedTokenAfterDigestMatch()
    {
        var (service, store, _, _) = CreateService();
        var issued = await service.CreateTokenAsync("admin", "ci", GatewayRoles.Operator, null);
        store.Tokens[0] = store.Tokens[0] with { IsRevoked = true, RevokedAt = Now };

        var validation = await service.ValidateTokenAsync(issued.RawToken);

        Assert.Equal(TokenValidationStatus.Revoked, validation.Status);
        Assert.NotNull(validation.Token);
        Assert.Null(store.Tokens[0].LastUsedAt);
    }

    [Fact]
    public async Task ValidateTokenAsync_ReportsExpiredToken()
    {
        var (service, store, _, clock) = CreateService();
        var issued = await service.CreateTokenAsync("admin", "ci", GatewayRoles.Operator, Now.AddMinutes(1));
        clock.Advance(TimeSpan.FromMinutes(1));

        var validation = await service.ValidateTokenAsync(issued.RawToken);

        Assert.Equal(TokenValidationStatus.Expired, validation.Status);
        Assert.NotNull(validation.Token);
        Assert.Null(store.Tokens[0].LastUsedAt);
    }

    [Fact]
    public async Task ValidateTokenAsync_ReturnsInvalidWhenStoredHashIsCorrupt()
    {
        var (service, store, _, _) = CreateService();
        var issued = await service.CreateTokenAsync("admin", "ci", GatewayRoles.Operator, null);
        store.Tokens[0] = store.Tokens[0] with { TokenHash = "!!!" };

        var validation = await service.ValidateTokenAsync(issued.RawToken);

        Assert.Equal(TokenValidationStatus.Invalid, validation.Status);
    }

    [Fact]
    public async Task RevokeTokenAsync_HandlesMissingExistingAndAlreadyRevokedTokens()
    {
        var (service, store, sink, clock) = CreateService();
        var missingId = Guid.NewGuid();

        var missing = await service.RevokeTokenAsync("admin", missingId);
        Assert.Equal(TokenOperationStatus.NotFound, missing.Status);
        var missingAudit = Assert.Single(sink.Entries);
        Assert.Equal(AuthAuditActions.TokenRevoked, missingAudit.Action);
        Assert.Equal($"api_token:{missingId:D}", missingAudit.Resource);
        Assert.Equal(AuditOutcome.Failure, missingAudit.Outcome);

        var issued = await service.CreateTokenAsync("admin", "ci", GatewayRoles.Operator, null);
        var tokenId = store.Tokens[0].Id;
        clock.Advance(TimeSpan.FromMinutes(3));

        var revoked = await service.RevokeTokenAsync("admin", tokenId);
        Assert.Equal(TokenOperationStatus.Success, revoked.Status);
        Assert.True(store.Tokens[0].IsRevoked);
        Assert.Equal(Now.AddMinutes(3), store.Tokens[0].RevokedAt);
        var revokeAudit = sink.Entries[^1];
        Assert.Equal(AuthAuditActions.TokenRevoked, revokeAudit.Action);
        Assert.Equal(AuditOutcome.Success, revokeAudit.Outcome);

        var auditCountBeforeRepeat = sink.Entries.Count;
        var repeated = await service.RevokeTokenAsync("admin", tokenId);
        Assert.Equal(TokenOperationStatus.Success, repeated.Status);
        Assert.Equal(auditCountBeforeRepeat, sink.Entries.Count);
        Assert.Equal(issued.Token!.Id, tokenId);
    }

    [Fact]
    public async Task ListTokensAsync_ReturnsStoreTokens()
    {
        var (service, store, _, _) = CreateService();
        await service.CreateTokenAsync("admin", "first", GatewayRoles.ReadOnly, null);
        store.Tokens.Add(new ApiTokenRecord(
            Guid.NewGuid(),
            "external",
            "ABCDEFGH",
            Convert.ToBase64String(new byte[16]),
            Convert.ToBase64String(new byte[32]),
            GatewayRoles.ReadOnly,
            null,
            Now,
            null,
            false,
            null));

        var tokens = await service.ListTokensAsync();

        Assert.Equal(2, tokens.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ComputeTokenHash_RejectsBlankSaltOrSecret(string? value)
    {
        Assert.ThrowsAny<ArgumentException>(() => TokenService.ComputeTokenHash(value!, "secret"));
        Assert.ThrowsAny<ArgumentException>(() => TokenService.ComputeTokenHash(Convert.ToBase64String(new byte[16]), value!));
    }

    [Fact]
    public void TryParseRawToken_AcceptsGeneratedShape()
    {
        var token = $"ifg_ABCDEFGH_{new string('0', 64)}";

        Assert.True(TokenService.TryParseRawToken($"  {token}  ", out var prefix, out var secret));
        Assert.Equal("ABCDEFGH", prefix);
        Assert.Equal(new string('0', 64), secret);
    }

    private static (TokenService Service, InMemoryAuthStore Store, RecordingAuditWriter Sink, MutableTimeProvider Clock) CreateService()
    {
        var store = new InMemoryAuthStore();
        var sink = new RecordingAuditWriter();
        var clock = new MutableTimeProvider(Now);
        var service = new TokenService(store, new AuditAuthWriter(sink, clock), clock);
        return (service, store, sink, clock);
    }
}
