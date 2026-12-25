using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Configuration;

namespace ImagingFlow.Gateway.Backup;

/// <summary>
/// 配置快照的 JSON 序列化约定。导入时拒绝未知字段、注释与尾随逗号。
/// </summary>
public static class GatewayConfigJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        NumberHandling = JsonNumberHandling.Strict,
    };

    public static string Serialize(GatewayConfigurationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(snapshot, Options);
    }
}

/// <summary>
/// 导出脱敏后的网关配置快照：只包含非敏感配置节与环境变量名称/是否设置清单。
/// </summary>
public sealed class ConfigExportService
{
    public const string DefaultApiListenUrl = "http://127.0.0.1:5080";

    private static readonly string[] EnvironmentVariablePrefixes =
    [
        "Gateway__",
        "Api__",
        "Database__",
        "Auth__",
        "Storage__",
        "Dicom__",
        "Delivery__",
        "Observability__",
        "Backup__",
        "Research__",
    ];

    // 仅记录名称与是否设置，从不读取或导出这些变量的值。
    private static readonly string[] KnownEnvironmentVariables =
    [
        "Api__ListenUrl",
        "Auth__BootstrapAdminPasswordHash",
        "Auth__BootstrapAdminUser",
        "Backup__BackupRootPath",
        "Database__ConnectionString",
        "Gateway__DataRootPath",
        "Observability__MetricsEndpointEnabled",
    ];

    private static readonly string[] RedactedSecrets =
    [
        "Database:ConnectionString",
        "Auth:BootstrapAdminUser",
        "Auth:BootstrapAdminPasswordHash",
        "Deidentification key material (excluded from ordinary backup)",
        "Research mapping key file path (excluded from ordinary backup)",
        "DataProtection key ring files (excluded from ordinary backup)",
    ];

    private readonly IConfiguration _configuration;
    private readonly TimeProvider _timeProvider;

    public ConfigExportService(IConfiguration configuration, TimeProvider? timeProvider = null)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public GatewayConfigurationSnapshot Export()
    {
        var gateway = _configuration.GetSection(GatewayOptions.SectionName).Get<GatewayOptions>() ?? new GatewayOptions();
        var auth = _configuration.GetSection(AuthOptions.SectionName).Get<AuthConfigurationSection>() ?? new AuthConfigurationSection();
        var storage = _configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>() ?? new StorageOptions();
        var dicom = _configuration.GetSection(DicomOptions.SectionName).Get<DicomOptions>() ?? new DicomOptions();
        var delivery = _configuration.GetSection(DeliveryOptions.SectionName).Get<DeliveryOptions>() ?? new DeliveryOptions();
        var observability = _configuration.GetSection(ObservabilityOptions.SectionName).Get<ObservabilityOptions>() ?? new ObservabilityOptions();
        var backup = _configuration.GetSection(BackupOptions.SectionName).Get<BackupOptions>() ?? new BackupOptions();

        return new GatewayConfigurationSnapshot
        {
            SchemaVersion = GatewayConfigurationSnapshot.CurrentSchemaVersion,
            ExportedAt = _timeProvider.GetUtcNow(),
            Gateway = new GatewayConfigurationSection
            {
                InstanceName = gateway.InstanceName,
                EnvironmentName = gateway.EnvironmentName,
                DataRootPath = gateway.DataRootPath,
            },
            ApiListenUrl = _configuration["Api:ListenUrl"] ?? DefaultApiListenUrl,
            Auth = auth,
            Storage = storage,
            Dicom = dicom,
            Delivery = delivery,
            Observability = observability,
            Backup = backup,
            EnvironmentVariables = BuildEnvironmentVariablePresence(),
            RedactedSecrets = RedactedSecrets.ToList(),
        };
    }

    private static List<EnvironmentVariablePresence> BuildEnvironmentVariablePresence()
    {
        var names = new HashSet<string>(KnownEnvironmentVariables, StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && EnvironmentVariablePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
            {
                names.Add(name);
            }
        }

        return names
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => new EnvironmentVariablePresence(name, Environment.GetEnvironmentVariable(name) is not null))
            .ToList();
    }
}
