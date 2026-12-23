using System.Text.Json;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Backup;

public sealed record ConfigImportValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    GatewayConfigurationSnapshot? Snapshot);

/// <summary>
/// 校验导入的配置快照结构、Schema 版本与各配置节取值范围。
/// 仅做校验与归一化，不会在运行期热更新进程配置。
/// </summary>
public sealed class ConfigImportService
{
    public static ConfigImportValidationResult Validate(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Invalid(["Config: payload must not be empty."]);
        }

        GatewayConfigurationSnapshot? snapshot;
        try
        {
            snapshot = JsonSerializer.Deserialize<GatewayConfigurationSnapshot>(json, GatewayConfigJson.Options);
        }
        catch (JsonException exception)
        {
            var path = string.IsNullOrWhiteSpace(exception.Path) ? "$" : exception.Path;
            return Invalid([$"Config: invalid JSON structure at {path}."]);
        }

        if (snapshot is null)
        {
            return Invalid(["Config: payload must be a JSON object."]);
        }

        var errors = new List<string>();
        if (snapshot.SchemaVersion != GatewayConfigurationSnapshot.CurrentSchemaVersion)
        {
            errors.Add($"Config:schemaVersion must be {GatewayConfigurationSnapshot.CurrentSchemaVersion}.");
        }

        ValidateListenUrl(snapshot.ApiListenUrl, errors);
        ValidateSections(snapshot, errors);
        ValidateEnvironmentVariables(snapshot.EnvironmentVariables, errors);

        if (errors.Count > 0)
        {
            return new ConfigImportValidationResult(false, errors, null);
        }

        var normalized = Normalize(snapshot);
        return new ConfigImportValidationResult(true, [], normalized);
    }

    private static void ValidateSections(GatewayConfigurationSnapshot snapshot, List<string> errors)
    {
        if (snapshot.Gateway is null)
        {
            errors.Add("Config:gateway must not be null.");
        }
        else
        {
            errors.AddRange(GatewayOptionsValidator.Validate(new GatewayOptions
            {
                InstanceName = snapshot.Gateway.InstanceName,
                EnvironmentName = snapshot.Gateway.EnvironmentName,
                DataRootPath = snapshot.Gateway.DataRootPath,
            }));
        }

        if (snapshot.Auth is null)
        {
            errors.Add("Config:auth must not be null.");
        }
        else
        {
            errors.AddRange(AuthOptionsValidator.Validate(snapshot.Auth.ToAuthOptions()));
        }

        AddSectionErrors(snapshot.Storage, "Config:storage", errors,
            options => StorageOptionsValidator.Validate(options));
        AddSectionErrors(snapshot.Dicom, "Config:dicom", errors,
            options => DicomOptionsValidator.Validate(options));
        AddSectionErrors(snapshot.Delivery, "Config:delivery", errors,
            options => DeliveryOptionsValidator.Validate(options));
        AddSectionErrors(snapshot.Observability, "Config:observability", errors,
            options => ObservabilityOptionsValidator.Validate(options));
        AddSectionErrors(snapshot.Backup, "Config:backup", errors,
            options => BackupOptionsValidator.Validate(options));
    }

    private static void AddSectionErrors<T>(T? section, string sectionName, List<string> errors, Func<T, IReadOnlyList<string>> validate)
        where T : class
    {
        if (section is null)
        {
            errors.Add($"{sectionName} must not be null.");
            return;
        }

        errors.AddRange(validate(section));
    }

    private static void ValidateListenUrl(string? listenUrl, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(listenUrl)
            || !Uri.TryCreate(listenUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            errors.Add("Api:ListenUrl must be an absolute http or https URL.");
        }
    }

    private static void ValidateEnvironmentVariables(IList<EnvironmentVariablePresence>? variables, List<string> errors)
    {
        if (variables is null)
        {
            errors.Add("Config:environmentVariables must not be null.");
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variable in variables)
        {
            if (variable is null || string.IsNullOrWhiteSpace(variable.Name))
            {
                errors.Add("Config:environmentVariables entries must have a name.");
                continue;
            }

            if (!names.Add(variable.Name))
            {
                errors.Add($"Config:environmentVariables contains a duplicate name '{variable.Name}'.");
            }
        }
    }

    private static GatewayConfigurationSnapshot Normalize(GatewayConfigurationSnapshot snapshot) => new()
    {
        SchemaVersion = snapshot.SchemaVersion,
        ExportedAt = snapshot.ExportedAt,
        Gateway = new GatewayConfigurationSection
        {
            InstanceName = snapshot.Gateway!.InstanceName,
            EnvironmentName = snapshot.Gateway.EnvironmentName,
            DataRootPath = snapshot.Gateway.DataRootPath,
        },
        ApiListenUrl = snapshot.ApiListenUrl,
        Auth = new AuthConfigurationSection
        {
            SessionHours = snapshot.Auth!.SessionHours,
            CookieName = snapshot.Auth.CookieName,
            KeyRingRelativePath = snapshot.Auth.KeyRingRelativePath,
            LockoutMaxAttempts = snapshot.Auth.LockoutMaxAttempts,
            LockoutMinutes = snapshot.Auth.LockoutMinutes,
        },
        Storage = snapshot.Storage,
        Dicom = snapshot.Dicom,
        Delivery = snapshot.Delivery,
        Observability = snapshot.Observability,
        Backup = snapshot.Backup,
        EnvironmentVariables = snapshot.EnvironmentVariables!
            .OrderBy(variable => variable.Name, StringComparer.Ordinal)
            .ToList(),
        RedactedSecrets = snapshot.RedactedSecrets?.ToList() ?? [],
    };

    private static ConfigImportValidationResult Invalid(IReadOnlyList<string> errors) => new(false, errors, null);
}
