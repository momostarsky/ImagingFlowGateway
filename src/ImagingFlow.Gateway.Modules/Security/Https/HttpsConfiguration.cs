using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using ImagingFlow.Gateway.Security.Tls;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;

namespace ImagingFlow.Gateway.Security.Https;

/// <summary>
/// 管理 API HTTPS 运行时配置：已校验证书、监听端口与 HTTP 重定向端口。
/// </summary>
public sealed record HttpsRuntimeConfiguration(
    bool IsHttps,
    bool RequireHttps,
    bool HstsEnabled,
    int ListenPort,
    int? HttpRedirectPort,
    X509Certificate2? Certificate);

/// <summary>
/// 绑定、校验管理 API HTTPS 配置并提供 Kestrel 绑定与 HTTP 到 HTTPS 强制跳转中间件。
/// </summary>
public static class HttpsConfiguration
{
    public const int DefaultHttpRedirectPort = 5080;
    public const string HstsHeaderValue = "max-age=31536000";
    private const string HttpsScheme = "https";
    internal const string StrictTransportSecurityHeader = "Strict-Transport-Security";
    private static readonly SslProtocols HttpsProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;

    public static HttpsRuntimeConfiguration Resolve(IConfiguration configuration, Uri? listenUrl)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new HttpsOptions();
        configuration.GetSection(HttpsOptions.SectionName).Bind(options);
        var errors = Validate(options, listenUrl);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Invalid Security HTTPS configuration: {string.Join(" ", errors)}");
        }

        if (listenUrl?.Scheme != HttpsScheme)
        {
            return new HttpsRuntimeConfiguration(
                IsHttps: false,
                RequireHttps: false,
                HstsEnabled: false,
                ListenPort: listenUrl?.Port ?? 0,
                HttpRedirectPort: null,
                Certificate: null);
        }

        _ = ResolveListenAddress(listenUrl.Host);
        var tlsOptions = new TlsOptions
        {
            Enabled = true,
            CertificatePath = options.CertificatePath,
            CertificatePassword = options.CertificatePassword,
        };
        var loadResult = new TlsCertificateLoader().Load(tlsOptions, HttpsProtocols);
        if (!loadResult.Success || loadResult.Certificate is null)
        {
            throw new InvalidOperationException(
                $"Invalid Security HTTPS configuration: certificate validation failed " +
                $"({loadResult.FailureCode}): {loadResult.FailureMessage}");
        }

        int? redirectPort = options.RequireHttps
            ? options.HttpRedirectPort ?? DefaultHttpRedirectPort
            : null;
        return new HttpsRuntimeConfiguration(
            IsHttps: true,
            RequireHttps: options.RequireHttps,
            HstsEnabled: options.HstsEnabled,
            ListenPort: listenUrl.Port,
            HttpRedirectPort: redirectPort,
            Certificate: loadResult.Certificate);
    }

    public static IReadOnlyList<string> Validate(HttpsOptions options, Uri? listenUrl)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        if (options.HttpRedirectPort is < 1 or > 65535)
        {
            errors.Add("Security:Https:HttpRedirectPort must be between 1 and 65535.");
        }

        var isHttps = listenUrl?.Scheme == HttpsScheme;
        if (options.RequireHttps && !isHttps)
        {
            errors.Add("Security:Https:RequireHttps requires Api:ListenUrl to use the https scheme.");
        }

        if (isHttps)
        {
            if (string.IsNullOrWhiteSpace(options.CertificatePath))
            {
                errors.Add("Security:Https:CertificatePath is required when Api:ListenUrl uses https.");
            }

            if (options.RequireHttps && listenUrl is not null)
            {
                var redirectPort = options.HttpRedirectPort ?? DefaultHttpRedirectPort;
                if (redirectPort == listenUrl.Port)
                {
                    errors.Add(
                        "Security:Https:HttpRedirectPort must differ from the Api:ListenUrl https port.");
                }
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(options.CertificatePath))
            {
                errors.Add("Security:Https:CertificatePath requires Api:ListenUrl to use the https scheme.");
            }

            if (options.HttpRedirectPort is not null)
            {
                errors.Add("Security:Https:HttpRedirectPort requires RequireHttps with an https Api:ListenUrl.");
            }
        }

        return errors;
    }

    public static void ConfigureKestrel(
        KestrelServerOptions serverOptions,
        Uri listenUrl,
        HttpsRuntimeConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(serverOptions);
        ArgumentNullException.ThrowIfNull(listenUrl);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!configuration.IsHttps || configuration.Certificate is null)
        {
            throw new InvalidOperationException(
                "Invalid Security HTTPS configuration: HTTPS runtime configuration is required.");
        }

        var address = ResolveListenAddress(listenUrl.Host);
        serverOptions.Listen(
            address,
            listenUrl.Port,
            listenOptions => listenOptions.UseHttps(configuration.Certificate));
        if (configuration.RequireHttps && configuration.HttpRedirectPort is not null)
        {
            serverOptions.Listen(address, configuration.HttpRedirectPort.Value);
        }
    }

    internal static string BuildRedirectLocation(HttpRequest request, int httpsPort)
    {
        ArgumentNullException.ThrowIfNull(request);
        return UriHelper.BuildAbsolute(
            Uri.UriSchemeHttps,
            new HostString(request.Host.Host, httpsPort),
            request.PathBase,
            request.Path,
            request.QueryString);
    }

    private static IPAddress ResolveListenAddress(string host)
    {
        var normalized = host.Trim('[', ']');
        if (string.Equals(normalized, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return IPAddress.Loopback;
        }

        if (normalized is "*" or "+")
        {
            return IPAddress.Any;
        }

        if (IPAddress.TryParse(normalized, out var address))
        {
            return address;
        }

        throw new InvalidOperationException(
            $"Invalid Security HTTPS configuration: Api:ListenUrl host '{host}' must be localhost, *, +, or an IP address.");
    }
}

/// <summary>
/// 强制 HTTPS 跳转与 HSTS 响应头中间件。
/// </summary>
public sealed class HttpsEnforcementMiddleware
{
    private readonly RequestDelegate _next;
    private readonly HttpsRuntimeConfiguration _configuration;

    public HttpsEnforcementMiddleware(
        RequestDelegate next,
        HttpsRuntimeConfiguration configuration)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
    }

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_configuration.IsHttps
            && _configuration.RequireHttps
            && !context.Request.IsHttps
            && _configuration.HttpRedirectPort is not null)
        {
            if (_configuration.HstsEnabled)
            {
                context.Response.Headers[HttpsConfiguration.StrictTransportSecurityHeader] =
                    HttpsConfiguration.HstsHeaderValue;
            }

            context.Response.StatusCode = StatusCodes.Status307TemporaryRedirect;
            context.Response.Headers.Location = HttpsConfiguration.BuildRedirectLocation(
                context.Request,
                _configuration.ListenPort);
            return Task.CompletedTask;
        }

        if (_configuration.IsHttps && _configuration.HstsEnabled && context.Request.IsHttps)
        {
            context.Response.Headers[HttpsConfiguration.StrictTransportSecurityHeader] =
                HttpsConfiguration.HstsHeaderValue;
        }

        return _next(context);
    }
}
