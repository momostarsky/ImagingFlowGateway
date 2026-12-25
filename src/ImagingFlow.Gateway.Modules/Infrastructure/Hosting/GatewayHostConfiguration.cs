using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Hosting;
using Microsoft.Extensions.Configuration;

namespace ImagingFlow.Gateway.Infrastructure.Hosting;

public static class GatewayHostConfiguration
{
    public const string DefaultApiListenUrl = "http://127.0.0.1:5080";
    public const string ApiListenUrlKey = "Api:ListenUrl";

    public static GatewayOptions BindGatewayOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new GatewayOptions();
        configuration.GetSection(GatewayOptions.SectionName).Bind(options);

        var errors = GatewayOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Gateway configuration: {string.Join(" ", errors)}");
        }

        return options;
    }

    public static DatabaseOptions BindDatabaseOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new DatabaseOptions();
        configuration.GetSection(DatabaseOptions.SectionName).Bind(options);

        var errors = DatabaseOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Database configuration: {string.Join(" ", errors)}");
        }

        return options;
    }

    public static DicomOptions BindDicomOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new DicomOptions();
        configuration.GetSection(DicomOptions.SectionName).Bind(options);

        var errors = DicomOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Dicom configuration: {string.Join(" ", errors)}");
        }

        return options;
    }

    public static AuthOptions BindAuthOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new AuthOptions();
        configuration.GetSection(AuthOptions.SectionName).Bind(options);

        var errors = AuthOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Auth configuration: {string.Join(" ", errors)}");
        }

        return options;
    }

    public static StorageOptions BindStorageOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new StorageOptions();
        configuration.GetSection(StorageOptions.SectionName).Bind(options);

        var errors = StorageOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Storage configuration: {string.Join(" ", errors)}");
        }

        return options;
    }

    public static ObservabilityOptions BindObservabilityOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new ObservabilityOptions();
        configuration.GetSection(ObservabilityOptions.SectionName).Bind(options);

        var errors = ObservabilityOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Observability configuration: {string.Join(" ", errors)}");
        }

        return options;
    }

    public static BackupOptions BindBackupOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new BackupOptions();
        configuration.GetSection(BackupOptions.SectionName).Bind(options);

        var errors = BackupOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Backup configuration: {string.Join(" ", errors)}");
        }

        return options;
    }

    public static ResearchOptions BindResearchOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new ResearchOptions();
        configuration.GetSection(ResearchOptions.SectionName).Bind(options);

        var errors = ResearchOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Research configuration: {string.Join(" ", errors)}");
        }

        return options;
    }

    public static DeliveryOptions BindDeliveryOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new DeliveryOptions();
        configuration.GetSection(DeliveryOptions.SectionName).Bind(options);

        var errors = DeliveryOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Delivery configuration: {string.Join(" ", errors)}");
        }

        return options;
    }

    public static LicensingOptions BindLicensingOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new LicensingOptions();
        configuration.GetSection(LicensingOptions.SectionName).Bind(options);

        var errors = LicensingOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Licensing configuration: {string.Join(" ", errors)}");
        }

        return options;
    }

    public static GatewayHostDescriptor CreateHostDescriptor(
        GatewayHostRole role,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = BindGatewayOptions(configuration);

        return role switch
        {
            GatewayHostRole.Api => new GatewayHostDescriptor(
                role,
                "ImagingFlow Gateway API",
                options,
                ResolveApiListenUrl(configuration)),
            GatewayHostRole.Worker => new GatewayHostDescriptor(
                role,
                "ImagingFlow Gateway Worker",
                options,
                null),
            _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unsupported gateway host role."),
        };
    }

    private static Uri ResolveApiListenUrl(IConfiguration configuration)
    {
        var configured = configuration[ApiListenUrlKey];
        var value = string.IsNullOrWhiteSpace(configured)
            ? DefaultApiListenUrl
            : configured.Trim();

        if (!Uri.TryCreate(value, UriKind.Absolute, out var listenUrl)
            || (listenUrl.Scheme != Uri.UriSchemeHttp && listenUrl.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"Invalid configuration '{ApiListenUrlKey}': expected an absolute http or https URL.");
        }

        return listenUrl;
    }
}
