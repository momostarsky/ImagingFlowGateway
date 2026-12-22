using System.Security.Cryptography;
using System.Text;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Auth;

public enum TokenValidationStatus
{
    Success,
    Invalid,
    Revoked,
    Expired,
}

public sealed record TokenValidationResult(TokenValidationStatus Status, ApiTokenRecord? Token)
{
    public bool Succeeded => Status == TokenValidationStatus.Success;
}

public enum TokenOperationStatus
{
    Success,
    ValidationFailed,
    NotFound,
}

public sealed record TokenIssueResult(
    TokenOperationStatus Status,
    ApiTokenRecord? Token,
    string? RawToken,
    string? ErrorMessage = null)
{
    public bool Succeeded => Status == TokenOperationStatus.Success;
}

public sealed record TokenOperationResult(
    TokenOperationStatus Status,
    ApiTokenRecord? Token,
    string? ErrorMessage = null)
{
    public bool Succeeded => Status == TokenOperationStatus.Success;
}

public sealed class TokenService
{
    public const int PrefixLength = 8;
    public const int SecretBytes = 32;
    public const int SaltSize = 16;
    public const string TokenMarker = "ifg";
    private const string PrefixAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private readonly IAuthStore _store;
    private readonly AuditAuthWriter _audit;
    private readonly TimeProvider _timeProvider;

    public TokenService(
        IAuthStore store,
        AuditAuthWriter audit,
        TimeProvider timeProvider)
    {
        _store = store;
        _audit = audit;
        _timeProvider = timeProvider;
    }

    public async Task<TokenIssueResult> CreateTokenAsync(
        string? actor,
        string? name,
        string? role,
        DateTimeOffset? expiresAt,
        CancellationToken cancellationToken = default)
    {
        var tokenName = name?.Trim() ?? string.Empty;
        if (tokenName.Length == 0 || tokenName.Length > 200)
        {
            return new TokenIssueResult(
                TokenOperationStatus.ValidationFailed,
                null,
                null,
                "Token name must be between 1 and 200 characters.");
        }

        var normalizedRole = role?.Trim() ?? string.Empty;
        if (!GatewayRoles.IsValid(normalizedRole))
        {
            return new TokenIssueResult(
                TokenOperationStatus.ValidationFailed,
                null,
                null,
                "Unsupported role.");
        }

        var now = _timeProvider.GetUtcNow();
        if (expiresAt is { } expiry && expiry <= now)
        {
            return new TokenIssueResult(
                TokenOperationStatus.ValidationFailed,
                null,
                null,
                "Token expiry must be in the future.");
        }

        var prefix = string.Empty;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var candidate = GeneratePrefix();
            if (await _store.FindTokenByPrefixAsync(candidate, cancellationToken) is null)
            {
                prefix = candidate;
                break;
            }
        }

        if (prefix.Length == 0)
        {
            throw new InvalidOperationException("Unable to allocate a unique API token prefix.");
        }

        var salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(SaltSize));
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(SecretBytes)).ToLowerInvariant();
        var tokenId = Guid.NewGuid();
        var record = new ApiTokenRecord(
            tokenId,
            tokenName,
            prefix,
            salt,
            ComputeTokenHash(salt, secret),
            normalizedRole,
            expiresAt,
            now,
            LastUsedAt: null,
            IsRevoked: false,
            RevokedAt: null);

        await _store.CreateTokenAsync(record, cancellationToken);
        await _audit.WriteAsync(
            actor,
            AuthAuditActions.TokenCreated,
            $"api_token:{tokenId:D}",
            AuditOutcome.Success,
            cancellationToken);

        var rawToken = $"{TokenMarker}_{prefix}_{secret}";
        return new TokenIssueResult(TokenOperationStatus.Success, record, rawToken);
    }

    public async Task<TokenValidationResult> ValidateTokenAsync(
        string? rawToken,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseRawToken(rawToken, out var prefix, out var secret))
        {
            return new TokenValidationResult(TokenValidationStatus.Invalid, null);
        }

        var token = await _store.FindTokenByPrefixAsync(prefix, cancellationToken);
        if (token is null || !VerifyToken(token, secret))
        {
            return new TokenValidationResult(TokenValidationStatus.Invalid, null);
        }

        var now = _timeProvider.GetUtcNow();
        if (token.IsRevoked)
        {
            return new TokenValidationResult(TokenValidationStatus.Revoked, token);
        }

        if (token.ExpiresAt is { } expiresAt && expiresAt <= now)
        {
            return new TokenValidationResult(TokenValidationStatus.Expired, token);
        }

        var updated = token with { LastUsedAt = now };
        await _store.UpdateTokenAsync(updated, cancellationToken);
        return new TokenValidationResult(TokenValidationStatus.Success, updated);
    }

    public async Task<TokenOperationResult> RevokeTokenAsync(
        string? actor,
        Guid tokenId,
        CancellationToken cancellationToken = default)
    {
        var token = await _store.GetTokenAsync(tokenId, cancellationToken);
        if (token is null)
        {
            await _audit.WriteAsync(
                actor,
                AuthAuditActions.TokenRevoked,
                $"api_token:{tokenId:D}",
                AuditOutcome.Failure,
                cancellationToken);

            return new TokenOperationResult(TokenOperationStatus.NotFound, null, "Token was not found.");
        }

        if (token.IsRevoked)
        {
            return new TokenOperationResult(TokenOperationStatus.Success, token);
        }

        var updated = token with
        {
            IsRevoked = true,
            RevokedAt = _timeProvider.GetUtcNow(),
        };

        await _store.UpdateTokenAsync(updated, cancellationToken);
        await _audit.WriteAsync(
            actor,
            AuthAuditActions.TokenRevoked,
            $"api_token:{tokenId:D}",
            AuditOutcome.Success,
            cancellationToken);

        return new TokenOperationResult(TokenOperationStatus.Success, updated);
    }

    public Task<IReadOnlyList<ApiTokenRecord>> ListTokensAsync(CancellationToken cancellationToken = default)
    {
        return _store.ListTokensAsync(cancellationToken);
    }

    public static bool TryParseRawToken(string? rawToken, out string prefix, out string secret)
    {
        prefix = string.Empty;
        secret = string.Empty;

        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return false;
        }

        var parts = rawToken.Trim().Split('_');
        if (parts.Length != 3
            || !string.Equals(parts[0], TokenMarker, StringComparison.Ordinal)
            || parts[1].Length != PrefixLength
            || !parts[1].All(character => PrefixAlphabet.Contains(character, StringComparison.Ordinal))
            || parts[2].Length != SecretBytes * 2
            || !parts[2].All(IsLowerHexCharacter))
        {
            return false;
        }

        prefix = parts[1];
        secret = parts[2];
        return true;
    }

    public static string ComputeTokenHash(string saltBase64, string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(saltBase64);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);

        var salt = Convert.FromBase64String(saltBase64);
        var secretBytes = Encoding.UTF8.GetBytes(secret);
        var buffer = new byte[salt.Length + secretBytes.Length];
        Buffer.BlockCopy(salt, 0, buffer, 0, salt.Length);
        Buffer.BlockCopy(secretBytes, 0, buffer, salt.Length, secretBytes.Length);
        var hash = SHA256.HashData(buffer);
        CryptographicOperations.ZeroMemory(buffer);
        return Convert.ToBase64String(hash);
    }

    private static bool VerifyToken(ApiTokenRecord token, string secret)
    {
        try
        {
            var expected = Convert.FromBase64String(token.TokenHash);
            var computed = Convert.FromBase64String(ComputeTokenHash(token.Salt, secret));
            return CryptographicOperations.FixedTimeEquals(expected, computed);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string GeneratePrefix()
    {
        var bytes = RandomNumberGenerator.GetBytes(PrefixLength);
        var chars = new char[PrefixLength];
        for (var index = 0; index < PrefixLength; index++)
        {
            chars[index] = PrefixAlphabet[bytes[index] % PrefixAlphabet.Length];
        }

        return new string(chars);
    }

    private static bool IsLowerHexCharacter(char character)
    {
        return (character >= '0' && character <= '9')
            || (character >= 'a' && character <= 'f');
    }
}
