using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

/// <summary>
/// 验证 M4B-T2 管理 API HTTPS 端点、HTTP 到 HTTPS 强制跳转、HSTS 与证书错误 fail-fast。
/// </summary>
public sealed class HttpsApiIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private const string HstsHeaderName = "Strict-Transport-Security";
    private const string HstsHeaderValue = "max-age=31536000";
    private const string StartupErrorMessage = "Invalid Security HTTPS configuration";
    private static readonly JsonSerializerOptions ReportJsonOptions = new() { WriteIndented = true };

    [Fact]
    public async Task HttpsEndpoint_WithValidCertificate_ServesHttpsAndRedirectsHttpWithHsts()
    {
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m4b-t2-https-{Guid.NewGuid():N}");
        var certificateDirectory = Path.Combine(workRoot, "certs");
        var dataRoot = Path.Combine(workRoot, "data");
        Directory.CreateDirectory(workRoot);

        using var certificates = TlsIntegrationCertificates.Create(certificateDirectory);
        await MigrateAsync();

        var httpsPort = ProcessHelpers.GetFreePort();
        var httpPort = AllocateDistinctFreePort(httpsPort);
        var listenUrl = $"https://127.0.0.1:{httpsPort}";
        var httpUrl = $"http://127.0.0.1:{httpPort}";
        var environment = CreateBaseEnvironment(dataRoot, listenUrl);
        environment["Security__Https__CertificatePath"] = certificates.ServerPfxPath;
        environment["Security__Https__CertificatePassword"] = TlsIntegrationCertificates.PfxPassword;
        environment["Security__Https__RequireHttps"] = "true";
        environment["Security__Https__HstsEnabled"] = "true";
        environment["Security__Https__HttpRedirectPort"] = httpPort.ToString(CultureInfo.InvariantCulture);

        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);
        try
        {
            var observedProtocols = new ConcurrentBag<SslProtocols>();
            using var httpsClient = CreatePinnedClient(
                new Uri(listenUrl),
                certificates,
                observedProtocols);
            await WaitForHttpsHealthAsync(httpsClient, TimeSpan.FromSeconds(30));

            using var healthResponse = await httpsClient.GetAsync("/health/live");
            Assert.Equal(HttpStatusCode.OK, healthResponse.StatusCode);
            var healthHsts = Assert.Single(
                healthResponse.Headers.GetValues(HstsHeaderName));
            Assert.Equal(HstsHeaderValue, healthHsts);

            using var httpHandler = new HttpClientHandler { AllowAutoRedirect = false };
            using var httpClient = new HttpClient(httpHandler) { BaseAddress = new Uri(httpUrl) };
            using var redirectResponse = await httpClient.GetAsync("/api/v1/nodes?probe=1");
            Assert.Equal(HttpStatusCode.TemporaryRedirect, redirectResponse.StatusCode);
            var location = redirectResponse.Headers.Location;
            Assert.NotNull(location);
            Assert.Equal(
                $"https://127.0.0.1:{httpsPort}/api/v1/nodes?probe=1",
                location!.ToString());
            var redirectHsts = Assert.Single(
                redirectResponse.Headers.GetValues(HstsHeaderName));
            Assert.Equal(HstsHeaderValue, redirectHsts);

            var protocols = observedProtocols
                .Select(protocol => protocol.ToString())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(protocol => protocol, StringComparer.Ordinal)
                .ToArray();
            Assert.NotEmpty(protocols);
            Assert.All(
                observedProtocols,
                protocol => Assert.True(
                    protocol is SslProtocols.Tls12 or SslProtocols.Tls13,
                    $"HTTPS 握手使用了非 TLS1.2/1.3 协议：{protocol}"));

            var output = process.Output;
            Assert.DoesNotContain(TlsIntegrationCertificates.PfxPassword, output, StringComparison.Ordinal);

            var reportPath = Path.Combine(
                ProcessHelpers.FindRepoRoot(),
                "artifacts",
                "verification",
                "m4b-t2-https-integration.json");
            Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
            var report = new
            {
                task = "M4B-T2",
                recordedAt = DateTimeOffset.UtcNow,
                certificate = new
                {
                    subject = certificates.Server.Subject,
                    sha256 = Convert.ToHexString(
                        certificates.Server.GetCertHash(HashAlgorithmName.SHA256)),
                },
                https = new
                {
                    url = listenUrl,
                    healthStatus = (int)healthResponse.StatusCode,
                    hstsHeader = healthHsts,
                    protocols,
                },
                httpRedirect = new
                {
                    url = httpUrl,
                    requestPath = "/api/v1/nodes?probe=1",
                    statusCode = (int)redirectResponse.StatusCode,
                    location = location.ToString(),
                    hstsHeader = redirectHsts,
                },
                secretLeakCheck = new
                {
                    passwordInOutput = output.Contains(
                        TlsIntegrationCertificates.PfxPassword,
                        StringComparison.Ordinal),
                },
            };
            await File.WriteAllTextAsync(
                reportPath,
                JsonSerializer.Serialize(report, ReportJsonOptions));
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"HTTPS API host verification failed: {exception.Message}{Environment.NewLine}{process.Output}",
                exception);
        }
        finally
        {
            await process.DisposeAsync();
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task HttpsStartup_WithInvalidCertificateConfigurations_FailsFastWithReadableError()
    {
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m4b-t2-https-fail-{Guid.NewGuid():N}");
        var certificateDirectory = Path.Combine(workRoot, "certs");
        Directory.CreateDirectory(workRoot);

        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        var httpsPort = ProcessHelpers.GetFreePort();
        var listenUrl = $"https://127.0.0.1:{httpsPort}";
        using var certificates = TlsIntegrationCertificates.Create(certificateDirectory);
        var missingPath = Path.Combine(certificateDirectory, "missing.pfx");
        const string wrongPassword = "wrong-integration-password";
        var cases = new[]
        {
            (
                Name: "expired",
                CertificatePath: (string?)certificates.ExpiredServerPfxPath,
                Password: TlsIntegrationCertificates.PfxPassword,
                ExpectedReason: "TLS_CERTIFICATE_EXPIRED",
                ForbiddenSecret: TlsIntegrationCertificates.PfxPassword),
            (
                Name: "wrong-password",
                CertificatePath: (string?)certificates.ServerPfxPath,
                Password: wrongPassword,
                ExpectedReason: "TLS_CERTIFICATE_LOAD_FAILED",
                ForbiddenSecret: wrongPassword),
            (
                Name: "missing",
                CertificatePath: (string?)missingPath,
                Password: TlsIntegrationCertificates.PfxPassword,
                ExpectedReason: "TLS_CERTIFICATE_MISSING",
                ForbiddenSecret: TlsIntegrationCertificates.PfxPassword),
        };
        var results = new List<object>();
        try
        {
            foreach (var scenario in cases)
            {
                var dataRoot = Path.Combine(workRoot, $"data-{scenario.Name}");
                var environment = CreateBaseEnvironment(dataRoot, listenUrl);
                environment["Security__Https__CertificatePath"] = scenario.CertificatePath;
                environment["Security__Https__CertificatePassword"] = scenario.Password;
                environment["Security__Https__RequireHttps"] = "true";
                environment["Security__Https__HstsEnabled"] = "true";

                var result = await ProcessHelpers.RunAsync(
                    "dotnet",
                    [apiDll],
                    TimeSpan.FromSeconds(30),
                    Path.GetDirectoryName(apiDll),
                    environment);

                Assert.NotEqual(0, result.ExitCode);
                Assert.Contains(StartupErrorMessage, result.Output, StringComparison.Ordinal);
                Assert.Contains(scenario.ExpectedReason, result.Output, StringComparison.Ordinal);
                Assert.DoesNotContain(scenario.ForbiddenSecret, result.Output, StringComparison.Ordinal);
                results.Add(new
                {
                    scenario = scenario.Name,
                    exitCode = result.ExitCode,
                    expectedReason = scenario.ExpectedReason,
                    readableErrorPresent = result.Output.Contains(
                        StartupErrorMessage,
                        StringComparison.Ordinal),
                    passwordLeaked = result.Output.Contains(
                        scenario.ForbiddenSecret,
                        StringComparison.Ordinal),
                });
            }

            var reportPath = Path.Combine(
                ProcessHelpers.FindRepoRoot(),
                "artifacts",
                "verification",
                "m4b-t2-https-startup-failures.json");
            Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
            await File.WriteAllTextAsync(
                reportPath,
                JsonSerializer.Serialize(
                    new
                    {
                        task = "M4B-T2",
                        recordedAt = DateTimeOffset.UtcNow,
                        listenUrl,
                        scenarios = results,
                    },
                    ReportJsonOptions));
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private Dictionary<string, string?> CreateBaseEnvironment(string dataRoot, string listenUrl)
    {
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway m4b-t2-https",
            ["Gateway__EnvironmentName"] = "Test",
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);
        return environment;
    }

    private async Task MigrateAsync()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        await using var context = new GatewayDbContext(options);
        await context.Database.MigrateAsync();
    }

    private static int AllocateDistinctFreePort(int excludedPort)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var port = ProcessHelpers.GetFreePort();
            if (port != excludedPort)
            {
                return port;
            }
        }

        throw new InvalidOperationException("无法分配与 HTTPS 端口不同的 HTTP 重定向端口。");
    }

    private static HttpClient CreatePinnedClient(
        Uri baseAddress,
        TlsIntegrationCertificates certificates,
        ConcurrentBag<SslProtocols> observedProtocols)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (sender, certificate, _, errors) =>
                {
                    if (certificate is null)
                    {
                        return false;
                    }

                    if (sender is SslStream sslStream)
                    {
                        observedProtocols.Add(sslStream.SslProtocol);
                    }

                    using var presented = new X509Certificate2(certificate);
                    var expectedHash = certificates.Server.GetCertHash(HashAlgorithmName.SHA256);
                    var actualHash = presented.GetCertHash(HashAlgorithmName.SHA256);
                    if (!CryptographicOperations.FixedTimeEquals(expectedHash, actualHash))
                    {
                        return false;
                    }

                    if ((errors & SslPolicyErrors.RemoteCertificateNotAvailable) != 0
                        || (errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
                    {
                        return false;
                    }

                    using var chain = new X509Chain();
                    chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    chain.ChainPolicy.CustomTrustStore.Add(certificates.Root);
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
                    chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
                    return chain.Build(presented);
                },
            },
        };
        return new HttpClient(handler) { BaseAddress = baseAddress };
    }

    private static async Task WaitForHttpsHealthAsync(HttpClient client, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        Exception? lastError = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var response = await client.GetAsync("/health/live");
                if (response.IsSuccessStatusCode)
                {
                    return;
                }

                lastError = new InvalidOperationException(
                    $"Health endpoint returned {(int)response.StatusCode}.");
            }
            catch (Exception exception) when (
                exception is HttpRequestException or TaskCanceledException)
            {
                lastError = exception;
            }

            await Task.Delay(200);
        }

        throw new TimeoutException($"HTTPS API host did not become healthy within {timeout}.", lastError);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // 进程刚退出时临时目录可能仍被短暂占用，忽略清理失败。
        }
        catch (UnauthorizedAccessException)
        {
            // 忽略临时目录清理失败。
        }
    }
}
