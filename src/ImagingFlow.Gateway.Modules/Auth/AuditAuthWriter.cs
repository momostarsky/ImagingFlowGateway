using System.Text;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Auth;

public static class AuthAuditActions
{
    public const string Login = "auth.login";
    public const string Logout = "auth.logout";
    public const string Bootstrap = "auth.bootstrap";
    public const string UserCreated = "auth.user.create";
    public const string UserRoleChanged = "auth.user.role_change";
    public const string UserEnabledChanged = "auth.user.enabled_change";
    public const string UserPasswordReset = "auth.user.password_reset";
    public const string TokenCreated = "auth.token.create";
    public const string TokenRevoked = "auth.token.revoke";
    public const string AuthorizationDenied = "auth.authorization.denied";
}

public sealed class AuditAuthWriter
{
    public const int MaxActorLength = 200;
    public const int MaxActionLength = 200;
    public const int MaxResourceLength = 500;

    private readonly IAuditEventWriter _writer;
    private readonly TimeProvider _timeProvider;

    public AuditAuthWriter(IAuditEventWriter writer, TimeProvider timeProvider)
    {
        _writer = writer;
        _timeProvider = timeProvider;
    }

    public Task WriteAsync(
        string? actor,
        string? action,
        string? resource,
        AuditOutcome outcome,
        CancellationToken cancellationToken = default)
    {
        var entry = new AuditEntry(
            Normalize(actor, MaxActorLength, "anonymous"),
            Normalize(action, MaxActionLength, "unknown"),
            Normalize(resource, MaxResourceLength, "unknown"),
            _timeProvider.GetUtcNow(),
            outcome);

        return _writer.WriteAsync(entry, cancellationToken);
    }

    private static string Normalize(string? value, int maxLength, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var builder = new StringBuilder(Math.Min(value.Length, maxLength));
        foreach (var character in value)
        {
            if (builder.Length >= maxLength)
            {
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        var normalized = builder.ToString().Trim();
        return normalized.Length == 0 ? fallback : normalized;
    }
}
