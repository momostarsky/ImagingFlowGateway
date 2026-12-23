using ImagingFlow.Gateway.Core.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ImagingFlow.Gateway.Security.Tls;

/// <summary>
/// Security:Tls 配置绑定与依赖注入注册。
/// </summary>
public static class TlsConfiguration
{
    public static TlsOptions BindTlsOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new TlsOptions
        {
            Protocols = [],
            AllowedThumbprints = [],
        };
        configuration.GetSection(TlsOptions.SectionName).Bind(options);
        if (options.Protocols.Length == 0)
        {
            options.Protocols = ["Tls12", "Tls13"];
        }

        var errors = TlsOptionsValidator.Validate(options);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Security TLS configuration: {string.Join(" ", errors)}");
        }

        return options;
    }

    public static IServiceCollection AddSecurityTls(
        this IServiceCollection services,
        IConfiguration configuration,
        bool includeRotationService = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = BindTlsOptions(configuration);

        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<TlsCertificateLoader>();
        services.TryAddSingleton<TlsEventReporter>();
        services.TryAddSingleton<ITlsEventReporter>(
            static provider => provider.GetRequiredService<TlsEventReporter>());
        services.TryAddSingleton<TlsCertificateProvider>();
        services.TryAddSingleton<ITlsCertificateProvider>(
            static provider => provider.GetRequiredService<TlsCertificateProvider>());
        services.TryAddSingleton<ITlsCertificateValidator, TlsCertificateValidator>();
        if (includeRotationService)
        {
            services.AddHostedService<TlsCertificateRotationService>();
        }

        return services;
    }
}
