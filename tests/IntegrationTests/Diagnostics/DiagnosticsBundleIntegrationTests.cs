using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ImagingFlow.Gateway.Diagnostics;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Storage;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Diagnostics;

/// <summary>
/// 验证 SEC-004：脱敏诊断包在干净环境可逐文件扫描通过导出，含 PHI/秘密的配置或日志会阻断导出并写审计。
/// </summary>
public sealed class DiagnosticsBundleIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly string[] ExpectedZipEntries =
    [
        "configuration.json",
        "database.json",
        "health.json",
        "license.json",
        "log-summary.json",
        "manifest.json",
        "metrics.json",
        "version.json",
    ];

    [Fact]
    public async Task BundleEndpoint_CleanEnvironment_ReturnsZipWithManifestScanAndAudit()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("diag-clean");
        try
        {
            var layout = new SpoolLayout(dataRoot);
            layout.EnsureDirectories();
            await MigrateAndTruncateAsync();
            var logsDirectory = Directory.CreateDirectory(Path.Combine(dataRoot, "logs")).FullName;
            await File.WriteAllTextAsync(
                Path.Combine(logsDirectory, "gateway.log"),
                "2026-12-23 [error] delivery failed errorCode=GW_DELIVERY_FAILED\n");

            var api = await StartApiAsync(dataRoot, "diag-clean");
            await using var process = api.Process;
            using var client = api.Client;

            using var anonymous = new HttpClient { BaseAddress = new Uri(api.ListenUrl) };
            var unauthorized = await anonymous.GetAsync("/api/v1/diagnostics/bundle");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

            var response = await client.GetAsync("/api/v1/diagnostics/bundle");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
            var contentDisposition = response.Content.Headers.ContentDisposition;
            Assert.NotNull(contentDisposition);
            var archiveFileName = contentDisposition!.FileName?.Trim('"') ?? string.Empty;
            Assert.Contains("diagnostics-", archiveFileName, StringComparison.Ordinal);
            Assert.EndsWith(".zip", archiveFileName, StringComparison.Ordinal);

            var zipBytes = await response.Content.ReadAsByteArrayAsync();
            Assert.NotEmpty(zipBytes);
            using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
            Assert.Equal(
                ExpectedZipEntries,
                zip.Entries.Select(entry => entry.FullName).OrderBy(name => name, StringComparer.Ordinal));

            foreach (var entry in zip.Entries)
            {
                var bytes = ReadEntry(entry);
                Assert.Empty(SensitiveDataScanner.ScanFileBytes(entry.FullName, bytes));
                var text = Encoding.UTF8.GetString(bytes);
                Assert.DoesNotContain("DOE^JOHN", text, StringComparison.Ordinal);
                Assert.DoesNotContain(AuthIntegrationHelper.AdminPassword, text, StringComparison.Ordinal);
                Assert.DoesNotContain(fixture.ConnectionString, text, StringComparison.Ordinal);
            }

            using var manifest = JsonDocument.Parse(ReadZipText(zip, "manifest.json"));
            var manifestFiles = manifest.RootElement.GetProperty("files").EnumerateArray().ToArray();
            Assert.Equal(7, manifestFiles.Length);
            foreach (var file in manifestFiles)
            {
                var path = file.GetProperty("path").GetString()!;
                var entry = zip.GetEntry(path);
                Assert.NotNull(entry);
                var bytes = ReadEntry(entry!);
                Assert.Equal(bytes.LongLength, file.GetProperty("sizeBytes").GetInt64());
                Assert.Equal(
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                    file.GetProperty("sha256").GetString());
            }

            using var logSummary = JsonDocument.Parse(ReadZipText(zip, "log-summary.json"));
            Assert.True(logSummary.RootElement.GetProperty("sourceFileCount").GetInt32() >= 1);
            Assert.True(logSummary.RootElement.GetProperty("totalEntries").GetInt32() >= 1);
            Assert.Equal(
                1,
                logSummary.RootElement
                    .GetProperty("errorCodes")
                    .GetProperty("GW_DELIVERY_FAILED")
                    .GetInt32());

            var configurationText = ReadZipText(zip, "configuration.json");
            Assert.Contains("Database:ConnectionString", configurationText, StringComparison.Ordinal);
            Assert.DoesNotContain(fixture.ConnectionString, configurationText, StringComparison.Ordinal);
            using var configuration = JsonDocument.Parse(configurationText);
            var connectionEntry = configuration.RootElement
                .GetProperty("entries")
                .EnumerateArray()
                .Single(entry => entry.GetProperty("key").GetString() == "Database:ConnectionString");
            Assert.True(connectionEntry.GetProperty("isSet").GetBoolean());
            Assert.Equal(JsonValueKind.Null, connectionEntry.GetProperty("value").ValueKind);

            var auditResponse = await client.GetAsync(
                "/api/v1/audit-events?action=DIAGNOSTICS_BUNDLE_EXPORTED&resource=diagnostics%3Abundle&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
            var auditBody = await auditResponse.Content.ReadAsStringAsync();
            Assert.Contains("DIAGNOSTICS_BUNDLE_EXPORTED", auditBody, StringComparison.Ordinal);
            Assert.Contains("diagnostics:bundle", auditBody, StringComparison.Ordinal);
            Assert.Contains("\"outcome\":\"Success\"", auditBody, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task BundleEndpoint_ConfigurationPhi_BlocksWith409AndAuditsDenied()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("diag-config-phi");
        try
        {
            var layout = new SpoolLayout(dataRoot);
            layout.EnsureDirectories();
            await MigrateAndTruncateAsync();

            var api = await StartApiAsync(
                dataRoot,
                "diag-config-phi",
                new Dictionary<string, string?> { ["Gateway__EnvironmentName"] = "DOE^JOHN" });
            await using var process = api.Process;
            using var client = api.Client;

            var response = await client.GetAsync("/api/v1/diagnostics/bundle");
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("DOE^JOHN", body, StringComparison.Ordinal);

            using var blocked = JsonDocument.Parse(body);
            Assert.Equal("DIAGNOSTICS_BUNDLE_BLOCKED", blocked.RootElement.GetProperty("code").GetString());
            var findings = blocked.RootElement.GetProperty("findings").EnumerateArray().ToArray();
            Assert.Contains(
                findings,
                finding => finding.GetProperty("file").GetString() == "configuration.json"
                    && finding.GetProperty("category").GetString() == SensitiveCategories.Phi);

            var auditResponse = await client.GetAsync(
                "/api/v1/audit-events?action=DIAGNOSTICS_BUNDLE_BLOCKED&resource=diagnostics%3Abundle&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
            var auditBody = await auditResponse.Content.ReadAsStringAsync();
            Assert.Contains("DIAGNOSTICS_BUNDLE_BLOCKED", auditBody, StringComparison.Ordinal);
            Assert.Contains("\"outcome\":\"Denied\"", auditBody, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task BundleEndpoint_SyntheticPhiAndSecretLogs_BlocksWith409AndAuditsDenied()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("diag-log-phi");
        try
        {
            var layout = new SpoolLayout(dataRoot);
            layout.EnsureDirectories();
            await MigrateAndTruncateAsync();
            var logsDirectory = Directory.CreateDirectory(Path.Combine(dataRoot, "logs")).FullName;
            await File.WriteAllTextAsync(
                Path.Combine(logsDirectory, "synthetic-patient.log"),
                "2026-12-23 [error] patientName=DOE^JOHN lookup failed\n" +
                "2026-12-23 [warn] password=SuperSecret\n");

            var api = await StartApiAsync(dataRoot, "diag-log-phi");
            await using var process = api.Process;
            using var client = api.Client;

            var response = await client.GetAsync("/api/v1/diagnostics/bundle");
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("DOE^JOHN", body, StringComparison.Ordinal);
            Assert.DoesNotContain("SuperSecret", body, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-patient.log", body, StringComparison.Ordinal);

            using var blocked = JsonDocument.Parse(body);
            Assert.Equal("DIAGNOSTICS_BUNDLE_BLOCKED", blocked.RootElement.GetProperty("code").GetString());
            var findings = blocked.RootElement.GetProperty("findings").EnumerateArray().ToArray();
            Assert.Contains(
                findings,
                finding => finding.GetProperty("file").GetString() == "logs/log-001.log"
                    && finding.GetProperty("category").GetString() == SensitiveCategories.Phi);
            Assert.Contains(
                findings,
                finding => finding.GetProperty("file").GetString() == "logs/log-001.log"
                    && finding.GetProperty("category").GetString() == SensitiveCategories.TokenOrSecret);

            var auditResponse = await client.GetAsync(
                "/api/v1/audit-events?action=DIAGNOSTICS_BUNDLE_BLOCKED&resource=diagnostics%3Abundle&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
            var auditBody = await auditResponse.Content.ReadAsStringAsync();
            Assert.Contains("DIAGNOSTICS_BUNDLE_BLOCKED", auditBody, StringComparison.Ordinal);
            Assert.Contains("\"outcome\":\"Denied\"", auditBody, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    private async Task MigrateAndTruncateAsync()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
        await context.Database.ExecuteSqlRawAsync(
            "TRUNCATE TABLE alert_event, audit_event, cleanup_job, system_setting, storage_protection_event, archive_copy, transfer_attempt, transfer_job, storage_object, dicom_object, storage_volume, storage_policy, dicom_node RESTART IDENTITY CASCADE;");
    }

    private async Task<(BackgroundProcess Process, HttpClient Client, string ListenUrl)> StartApiAsync(
        string dataRoot,
        string name,
        IReadOnlyDictionary<string, string?>? extraEnvironment = null)
    {
        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var apiPort = ProcessHelpers.GetFreePort();
        var listenUrl = $"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}";
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = $"ImagingFlow Gateway Diagnostics {name}",
            ["Gateway__EnvironmentName"] = "Test",
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);
        if (extraEnvironment is not null)
        {
            foreach (var pair in extraEnvironment)
            {
                environment[pair.Key] = pair.Value;
            }
        }

        var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);
        await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
        var client = await AuthIntegrationHelper.LoginAsync(listenUrl);
        return (process, client, listenUrl);
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static string ReadZipText(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        Assert.NotNull(entry);
        return Encoding.UTF8.GetString(ReadEntry(entry!));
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
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
