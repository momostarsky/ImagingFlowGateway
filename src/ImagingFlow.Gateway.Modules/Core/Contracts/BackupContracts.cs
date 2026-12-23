namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>
/// 脱敏后的网关配置快照，用于管理 API 配置导出与导入校验。
/// 不包含数据库连接字符串、管理员引导口令或哈希，也不包含环境变量值。
/// </summary>
public sealed class GatewayConfigurationSnapshot
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public DateTimeOffset? ExportedAt { get; set; }

    public GatewayConfigurationSection? Gateway { get; set; } = new();

    public string? ApiListenUrl { get; set; } = "http://127.0.0.1:5080";

    public AuthConfigurationSection? Auth { get; set; } = new();

    public Configuration.StorageOptions? Storage { get; set; } = new();

    public Configuration.DicomOptions? Dicom { get; set; } = new();

    public Configuration.DeliveryOptions? Delivery { get; set; } = new();

    public Configuration.ObservabilityOptions? Observability { get; set; } = new();

    public Configuration.BackupOptions? Backup { get; set; } = new();

    public IList<EnvironmentVariablePresence>? EnvironmentVariables { get; set; } = new List<EnvironmentVariablePresence>();

    public IList<string>? RedactedSecrets { get; set; } = new List<string>();
}

public sealed class GatewayConfigurationSection
{
    public string InstanceName { get; set; } = "ImagingFlow Gateway";

    public string EnvironmentName { get; set; } = "Production";

    public string DataRootPath { get; set; } = "./data";
}

public sealed class AuthConfigurationSection
{
    public int SessionHours { get; set; } = 8;

    public string CookieName { get; set; } = "imagingflow.session";

    public string KeyRingRelativePath { get; set; } = "keys";

    public int LockoutMaxAttempts { get; set; } = 5;

    public int LockoutMinutes { get; set; } = 15;

    public Configuration.AuthOptions ToAuthOptions() => new()
    {
        SessionHours = SessionHours,
        CookieName = CookieName,
        KeyRingRelativePath = KeyRingRelativePath,
        LockoutMaxAttempts = LockoutMaxAttempts,
        LockoutMinutes = LockoutMinutes,
    };
}

/// <summary>
/// 仅记录环境变量名称与是否已设置，不携带变量值。
/// </summary>
public sealed record EnvironmentVariablePresence(string Name, bool IsSet);
