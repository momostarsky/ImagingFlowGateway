using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

public sealed record DeidentMappingView(
    Guid Id,
    Guid ExportJobId,
    DeidentEntityType EntityType,
    string SourceKey,
    string TargetValue,
    DateTimeOffset CreatedAt);

public interface IMappingStore
{
    Task<string?> GetTargetAsync(
        Guid exportJobId,
        DeidentEntityType entityType,
        string sourceKey,
        CancellationToken cancellationToken);

    Task<string> SaveAsync(
        Guid exportJobId,
        DeidentEntityType entityType,
        string sourceKey,
        string targetValue,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<DeidentMappingView>> ListAsync(
        Guid exportJobId,
        DeidentEntityType? entityType,
        CancellationToken cancellationToken);

    Task<DeidentMappingView?> FindByTargetAsync(
        Guid exportJobId,
        DeidentEntityType entityType,
        string targetValue,
        CancellationToken cancellationToken);

    Task<bool> ContainsTargetAsync(
        Guid exportJobId,
        DeidentEntityType entityType,
        string targetValue,
        CancellationToken cancellationToken);
}

public interface IMappingKeyProvider
{
    byte[] GetMappingKey();
}

public static class MappingErrorCodes
{
    public const string KeyUnavailable = "MAPPING_KEY_UNAVAILABLE";
    public const string KeyPermissionInsecure = "MAPPING_KEY_PERMISSION_INSECURE";
    public const string MappingAccessDenied = "MAPPING_ACCESS_DENIED";
    public const string ReidentifyDisabled = "REIDENTIFY_DISABLED";
    public const string ReidentifyNotFound = "REIDENTIFY_NOT_FOUND";
}
