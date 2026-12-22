namespace ImagingFlow.Gateway.Persistence.Entities;

public sealed class ApiToken
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public string Prefix { get; set; } = string.Empty;

    public string Salt { get; set; } = string.Empty;

    public string TokenHash { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastUsedAt { get; set; }

    public bool IsRevoked { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}
