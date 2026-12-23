using ImagingFlow.Gateway.Core.Hosting;
using ImagingFlow.Gateway.Infrastructure.Hosting;
using ImagingFlow.Gateway.Security.Https;
using ImagingFlow.Gateway.UnitTests.Security.Tls;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ImagingFlow.Gateway.UnitTests.Security.Https;

public sealed class HttpsConfigurationTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        $"imagingflow-https-tests-{Guid.NewGuid():N}");

    public HttpsConfigurationTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Resolve_DefaultHttpListenUrl_ReturnsLoopbackWithoutHttps()
    {
        var configuration = new ConfigurationBuilder().Build();
        var listenUrl = new Uri("http://127.0.0.1:5080");

        var runtime = HttpsConfiguration.Resolve(configuration, listenUrl);

        Assert.False(runtime.IsHttps);
        Assert.False(runtime.RequireHttps);
        Assert.False(runtime.HstsEnabled);
        Assert.Equal(5080, runtime.ListenPort);
        Assert.Null(runtime.HttpRedirectPort);
        Assert.Null(runtime.Certificate);
    }

    [Fact]
    public void DefaultApiHostDescriptor_ResolvesToLoopbackHttpOnly()
    {
        var configuration = new ConfigurationBuilder().Build();
        var descriptor = GatewayHostConfiguration.CreateHostDescriptor(GatewayHostRole.Api, configuration);

        Assert.Equal("http://127.0.0.1:5080/", descriptor.ListenUrl?.ToString());
        Assert.Equal("127.0.0.1", descriptor.ListenUrl?.Host);
        var runtime = HttpsConfiguration.Resolve(configuration, descriptor.ListenUrl);

        Assert.False(runtime.IsHttps);
        Assert.Null(runtime.Certificate);
        Assert.False(runtime.HstsEnabled);
    }

    [Fact]
    public void Resolve_HttpsWithoutCertificatePath_ThrowsReadableError()
    {
        var configuration = CreateConfiguration();
        var listenUrl = new Uri("https://127.0.0.1:5443");

        var exception = Assert.Throws<InvalidOperationException>(
            () => HttpsConfiguration.Resolve(configuration, listenUrl));

        Assert.Contains("Invalid Security HTTPS configuration", exception.Message);
        Assert.Contains("Security:Https:CertificatePath is required", exception.Message);
    }

    [Fact]
    public void Resolve_MissingCertificateFile_ThrowsReadableError()
    {
        var configuration = CreateConfiguration(
            ("Security:Https:CertificatePath", Path.Combine(_directory, "missing.pfx")),
            ("Security:Https:CertificatePassword", "super-secret-password"));
        var listenUrl = new Uri("https://127.0.0.1:5443");

        var exception = Assert.Throws<InvalidOperationException>(
            () => HttpsConfiguration.Resolve(configuration, listenUrl));

        Assert.Contains("certificate validation failed", exception.Message);
        Assert.DoesNotContain("super-secret-password", exception.Message);
    }

    [Fact]
    public void Resolve_InvalidCertificatePassword_ThrowsReadableErrorWithoutSecret()
    {
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using var rootCertificate = root;
        var certificatePath = Path.Combine(_directory, "server.pfx");
        TlsTestCertificates.WritePfx(certificate, certificatePath);
        const string wrongPassword = "wrong-secret-password";
        var configuration = CreateConfiguration(
            ("Security:Https:CertificatePath", certificatePath),
            ("Security:Https:CertificatePassword", wrongPassword));

        var exception = Assert.Throws<InvalidOperationException>(
            () => HttpsConfiguration.Resolve(configuration, new Uri("https://127.0.0.1:5443")));

        Assert.Contains("certificate validation failed", exception.Message);
        Assert.DoesNotContain(wrongPassword, exception.Message);
    }

    [Fact]
    public void Resolve_ExpiredCertificate_ThrowsReadableError()
    {
        using var root = TlsTestCertificates.CreateRoot();
        using var expired = TlsTestCertificates.CreateLeaf(
            root,
            notBefore: root.NotBefore.ToUniversalTime(),
            notAfter: DateTimeOffset.UtcNow.AddHours(-1));
        var certificatePath = Path.Combine(_directory, "expired.pfx");
        TlsTestCertificates.WritePfx(expired, certificatePath);
        var configuration = CreateConfiguration(
            ("Security:Https:CertificatePath", certificatePath),
            ("Security:Https:CertificatePassword", TlsTestCertificates.Password));

        var exception = Assert.Throws<InvalidOperationException>(
            () => HttpsConfiguration.Resolve(configuration, new Uri("https://127.0.0.1:5443")));

        Assert.Contains("TLS_CERTIFICATE_EXPIRED", exception.Message);
        Assert.DoesNotContain(TlsTestCertificates.Password, exception.Message);
    }

    [Fact]
    public void Resolve_RequireHttpsWithHttpListenUrl_ThrowsValidationError()
    {
        var configuration = CreateConfiguration(("Security:Https:RequireHttps", "true"));

        var exception = Assert.Throws<InvalidOperationException>(
            () => HttpsConfiguration.Resolve(configuration, new Uri("http://127.0.0.1:5080")));

        Assert.Contains("RequireHttps requires Api:ListenUrl to use the https scheme", exception.Message);
    }

    [Fact]
    public void Resolve_CertificateOnHttpListenUrl_ThrowsValidationError()
    {
        var configuration = CreateConfiguration(
            ("Security:Https:CertificatePath", Path.Combine(_directory, "server.pfx")));

        var exception = Assert.Throws<InvalidOperationException>(
            () => HttpsConfiguration.Resolve(configuration, new Uri("http://127.0.0.1:5080")));

        Assert.Contains("CertificatePath requires Api:ListenUrl to use the https scheme", exception.Message);
    }

    [Fact]
    public void Resolve_RedirectPortConflictOrOutOfRange_ThrowsValidationError()
    {
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using var rootCertificate = root;
        var certificatePath = Path.Combine(_directory, "server.pfx");
        TlsTestCertificates.WritePfx(certificate, certificatePath);

        var conflictConfiguration = CreateConfiguration(
            ("Security:Https:RequireHttps", "true"),
            ("Security:Https:HttpRedirectPort", "5443"),
            ("Security:Https:CertificatePath", certificatePath),
            ("Security:Https:CertificatePassword", TlsTestCertificates.Password));
        var conflict = Assert.Throws<InvalidOperationException>(
            () => HttpsConfiguration.Resolve(conflictConfiguration, new Uri("https://127.0.0.1:5443")));
        Assert.Contains("HttpRedirectPort must differ", conflict.Message);

        var invalidPortConfiguration = CreateConfiguration(
            ("Security:Https:RequireHttps", "true"),
            ("Security:Https:HttpRedirectPort", "70000"),
            ("Security:Https:CertificatePath", certificatePath),
            ("Security:Https:CertificatePassword", TlsTestCertificates.Password));
        var invalidPort = Assert.Throws<InvalidOperationException>(
            () => HttpsConfiguration.Resolve(invalidPortConfiguration, new Uri("https://127.0.0.1:5443")));
        Assert.Contains("HttpRedirectPort must be between 1 and 65535", invalidPort.Message);
    }

    [Fact]
    public void Resolve_ValidHttpsConfiguration_LoadsCertificateAndRedirectDefaults()
    {
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using var rootCertificate = root;
        var certificatePath = Path.Combine(_directory, "server.pfx");
        TlsTestCertificates.WritePfx(certificate, certificatePath);
        var configuration = CreateConfiguration(
            ("Security:Https:RequireHttps", "true"),
            ("Security:Https:CertificatePath", certificatePath),
            ("Security:Https:CertificatePassword", TlsTestCertificates.Password));

        var runtime = HttpsConfiguration.Resolve(configuration, new Uri("https://127.0.0.1:5443"));

        Assert.True(runtime.IsHttps);
        Assert.True(runtime.RequireHttps);
        Assert.True(runtime.HstsEnabled);
        Assert.Equal(5443, runtime.ListenPort);
        Assert.Equal(HttpsConfiguration.DefaultHttpRedirectPort, runtime.HttpRedirectPort);
        Assert.NotNull(runtime.Certificate);
        Assert.True(runtime.Certificate.HasPrivateKey);
        runtime.Certificate.Dispose();
    }

    [Fact]
    public void Resolve_UnsupportedListenHost_ThrowsReadableError()
    {
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using var rootCertificate = root;
        var certificatePath = Path.Combine(_directory, "server.pfx");
        TlsTestCertificates.WritePfx(certificate, certificatePath);
        var configuration = CreateConfiguration(
            ("Security:Https:CertificatePath", certificatePath),
            ("Security:Https:CertificatePassword", TlsTestCertificates.Password));

        var exception = Assert.Throws<InvalidOperationException>(
            () => HttpsConfiguration.Resolve(configuration, new Uri("https://example.test:5443")));

        Assert.Contains("must be localhost, *, +, or an IP address", exception.Message);
    }

    [Fact]
    public void Validate_RedirectPortWithoutRequireHttps_ReturnsError()
    {
        var errors = HttpsConfiguration.Validate(
            new HttpsOptions { HttpRedirectPort = 5080 },
            new Uri("http://127.0.0.1:5080"));

        Assert.Contains(
            errors,
            error => error.Contains("HttpRedirectPort requires RequireHttps", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Middleware_HttpRequestWithRequireHttps_RedirectsWith307AndHsts()
    {
        var nextCalled = false;
        var middleware = new HttpsEnforcementMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new HttpsRuntimeConfiguration(
                IsHttps: true,
                RequireHttps: true,
                HstsEnabled: true,
                ListenPort: 5443,
                HttpRedirectPort: 5080,
                Certificate: null));
        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("127.0.0.1", 5080);
        context.Request.Path = "/api/v1/nodes";
        context.Request.QueryString = new QueryString("?page=1");

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status307TemporaryRedirect, context.Response.StatusCode);
        Assert.Equal(
            "https://127.0.0.1:5443/api/v1/nodes?page=1",
            context.Response.Headers.Location.ToString());
        Assert.Equal(
            HttpsConfiguration.HstsHeaderValue,
            context.Response.Headers["Strict-Transport-Security"].ToString());
    }

    [Fact]
    public async Task Middleware_HttpsRequest_InvokesNextAndAddsHsts()
    {
        var nextCalled = false;
        var middleware = new HttpsEnforcementMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new HttpsRuntimeConfiguration(
                IsHttps: true,
                RequireHttps: true,
                HstsEnabled: true,
                ListenPort: 5443,
                HttpRedirectPort: 5080,
                Certificate: null));
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(
            HttpsConfiguration.HstsHeaderValue,
            context.Response.Headers["Strict-Transport-Security"].ToString());
    }

    [Fact]
    public void ConfigureKestrel_ValidRuntime_ConfiguresHttpsAndOptionalRedirectListener()
    {
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using var rootCertificate = root;
        var httpsRuntime = CreateRuntime(certificate, requireHttps: true, hstsEnabled: true, 5443, 5081);
        var httpsOnlyRuntime = CreateRuntime(certificate, requireHttps: false, hstsEnabled: true, 5443, null);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(options =>
        {
            HttpsConfiguration.ConfigureKestrel(
                options,
                new Uri("https://127.0.0.1:5443"),
                httpsRuntime);
            HttpsConfiguration.ConfigureKestrel(
                options,
                new Uri("https://127.0.0.1:5443"),
                httpsOnlyRuntime);
        });
        using var app = builder.Build();
        var runtimeOptions = app.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        var invalidRuntime = new HttpsRuntimeConfiguration(false, false, false, 5443, null, null);
        var invalid = Assert.Throws<InvalidOperationException>(
            () => HttpsConfiguration.ConfigureKestrel(
                runtimeOptions,
                new Uri("https://127.0.0.1:5443"),
                invalidRuntime));
        Assert.Contains("HTTPS runtime configuration is required", invalid.Message);

        var unsupportedHost = Assert.Throws<InvalidOperationException>(
            () => HttpsConfiguration.ConfigureKestrel(
                runtimeOptions,
                new Uri("https://example.test:5443"),
                httpsRuntime));
        Assert.Contains("must be localhost", unsupportedHost.Message);
    }

    [Fact]
    public void Resolve_LocalhostHttps_UsesLoopbackRuntime()
    {
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using var rootCertificate = root;
        var certificatePath = Path.Combine(_directory, "localhost.pfx");
        TlsTestCertificates.WritePfx(certificate, certificatePath);
        var configuration = CreateConfiguration(
            ("Security:Https:CertificatePath", certificatePath),
            ("Security:Https:CertificatePassword", TlsTestCertificates.Password));

        var runtime = HttpsConfiguration.Resolve(configuration, new Uri("https://localhost:5443"));

        Assert.True(runtime.IsHttps);
        Assert.NotNull(runtime.Certificate);
        runtime.Certificate.Dispose();
    }

    [Fact]
    public void Resolve_WildcardHttps_UsesAnyRuntime()
    {
        using var certificate = TlsTestCertificates.CreateServerCertificate(out var root);
        using var rootCertificate = root;
        var certificatePath = Path.Combine(_directory, "wildcard.pfx");
        TlsTestCertificates.WritePfx(certificate, certificatePath);
        var configuration = CreateConfiguration(
            ("Security:Https:CertificatePath", certificatePath),
            ("Security:Https:CertificatePassword", TlsTestCertificates.Password));

        var runtime = HttpsConfiguration.Resolve(configuration, new Uri("https://0.0.0.0:5443"));

        Assert.True(runtime.IsHttps);
        Assert.NotNull(runtime.Certificate);
        runtime.Certificate.Dispose();
    }

    [Fact]
    public async Task Middleware_HstsDisabled_DoesNotEmitHstsHeader()
    {
        var middleware = new HttpsEnforcementMiddleware(
            _ => Task.CompletedTask,
            new HttpsRuntimeConfiguration(
                IsHttps: true,
                RequireHttps: true,
                HstsEnabled: false,
                ListenPort: 5443,
                HttpRedirectPort: 5080,
                Certificate: null));
        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("127.0.0.1", 5080);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status307TemporaryRedirect, context.Response.StatusCode);
        Assert.False(context.Response.Headers.ContainsKey("Strict-Transport-Security"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // 测试清理失败不影响断言结果。
        }
    }

    private static HttpsRuntimeConfiguration CreateRuntime(
        System.Security.Cryptography.X509Certificates.X509Certificate2 certificate,
        bool requireHttps,
        bool hstsEnabled,
        int listenPort,
        int? httpRedirectPort)
        => new(
            IsHttps: true,
            RequireHttps: requireHttps,
            HstsEnabled: hstsEnabled,
            ListenPort: listenPort,
            HttpRedirectPort: httpRedirectPort,
            Certificate: certificate);

    private static IConfiguration CreateConfiguration(params (string Key, string Value)[] values)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(pair => pair.Key, pair => (string?)pair.Value))
            .Build();
}
