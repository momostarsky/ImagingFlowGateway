using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.Storage;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

public sealed class TlsProtocolIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new() { WriteIndented = true };

    [Fact]
    public async Task DcmtkTls_BidirectionalDelivery_RotationAndRejections_AreAudited()
    {
        DicomRuntime.EnsureInitialized();
        await MigrateAsync();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m4b-t1-tls-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var destinationDirectory = Path.Combine(workRoot, "destination");
        var gatewayPort = ProcessHelpers.GetFreePort();
        var destinationPort = ProcessHelpers.GetFreePort();
        var sourcePath = Path.Combine(workRoot, "source-tls.dcm");
        var rejectedUntrustedPath = Path.Combine(workRoot, "source-untrusted.dcm");
        var rejectedExpiredPath = Path.Combine(workRoot, "source-expired.dcm");
        var secondSourcePath = Path.Combine(workRoot, "source-rotated.dcm");
        var sourceKey = $"m4b-tls-{Guid.NewGuid():N}";
        var untrustedKey = $"m4b-tls-untrusted-{Guid.NewGuid():N}";
        var expiredKey = $"m4b-tls-expired-{Guid.NewGuid():N}";
        var secondSourceKey = $"m4b-tls-rotated-{Guid.NewGuid():N}";
        var reportPath = Path.Combine(
            ProcessHelpers.FindRepoRoot(),
            "artifacts",
            "verification",
            "m4b-t1-tls-integration.json");

        try
        {
            var layout = new SpoolLayout(dataRoot);
            layout.EnsureDirectories();
            Directory.CreateDirectory(destinationDirectory);
            using var certificates = TlsIntegrationCertificates.Create(Path.Combine(workRoot, "certificates"));
            SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = sourceKey }, sourcePath);
            SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = untrustedKey }, rejectedUntrustedPath);
            SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = expiredKey }, rejectedExpiredPath);
            SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = secondSourceKey }, secondSourcePath);
            var sourceUids = SyntheticDicomFixtureGenerator.CreateUids(sourceKey);
            var untrustedUids = SyntheticDicomFixtureGenerator.CreateUids(untrustedKey);
            var expiredUids = SyntheticDicomFixtureGenerator.CreateUids(expiredKey);
            var secondUids = SyntheticDicomFixtureGenerator.CreateUids(secondSourceKey);

            await SeedRouteAsync(destinationPort, certificates);
            await using var storescp = StartStorescp(certificates, destinationDirectory, destinationPort);
            await WaitForTlsEchoAsync(destinationPort, "DEST_TLS", certificates, TimeSpan.FromSeconds(20));

            var workerStartedAt = DateTimeOffset.UtcNow.AddSeconds(-2);
            await using var worker = StartWorker(
                dataRoot,
                gatewayPort,
                certificates,
                rotationCheckIntervalSeconds: 1);
            await WaitForTlsEchoAsync(gatewayPort, "IMAGINGFLOW", certificates, TimeSpan.FromSeconds(30));

            var accepted = await RunStorescuAsync(
                gatewayPort,
                sourcePath,
                certificates,
                certificates.ClientKeyPath,
                certificates.ClientCertPath);
            Assert.Equal(0, accepted.ExitCode);
            var deliveredJob = await WaitForDeliveredJobAsync(sourceUids.Instance, TimeSpan.FromSeconds(30));
            Assert.NotNull(deliveredJob);
            var destinationFile = await WaitForDestinationFileAsync(destinationDirectory, TimeSpan.FromSeconds(20));
            Assert.NotNull(destinationFile);

            var auditSnapshotBeforeRejections = await WaitForAuditAsync(
                "C_STORE_DELIVERED",
                workerStartedAt,
                TimeSpan.FromSeconds(10));
            Assert.True(auditSnapshotBeforeRejections);

            var untrustedResult = await RunStorescuAsync(
                gatewayPort,
                rejectedUntrustedPath,
                certificates,
                certificates.UntrustedClientKeyPath,
                certificates.UntrustedClientCertPath);
            Assert.NotEqual(0, untrustedResult.ExitCode);

            var expiredResult = await RunStorescuAsync(
                gatewayPort,
                rejectedExpiredPath,
                certificates,
                certificates.ExpiredClientKeyPath,
                certificates.ExpiredClientCertPath);
            Assert.NotEqual(0, expiredResult.ExitCode);

            await WaitForAuditAsync("TLS_CERTIFICATE_REJECTED", workerStartedAt, TimeSpan.FromSeconds(15));
            await WaitForAlertAsync(
                "tls_certificate_rejected",
                "TLS_CERTIFICATE_UNTRUSTED",
                workerStartedAt,
                TimeSpan.FromSeconds(15));
            await WaitForAlertAsync(
                "tls_certificate_rejected",
                "TLS_CERTIFICATE_EXPIRED",
                workerStartedAt,
                TimeSpan.FromSeconds(15));
            await WaitForAuditAsync("TLS_HANDSHAKE_FAILED", workerStartedAt, TimeSpan.FromSeconds(15));

            var rotationStartedAt = DateTimeOffset.MinValue;
            string oldSslRemoteSerialBeforeRotation;
            string oldSslRemoteSerialAfterRotation;
            bool oldSslAuthenticatedAfterRotation;
            string rotatedSerial;
            int acceptedAfterRotationExitCode;
            using (var oldTcp = new TcpClient())
            {
                await oldTcp.ConnectAsync(IPAddress.Loopback, gatewayPort);
                using var oldSsl = new SslStream(
                    oldTcp.GetStream(),
                    leaveInnerStreamOpen: false,
                    PinCertificate(certificates.Server));
                await oldSsl.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions
                    {
                        TargetHost = "localhost",
                        ClientCertificates = [certificates.Client],
                    });
                Assert.True(oldSsl.IsAuthenticated);
                oldSslRemoteSerialBeforeRotation = oldSsl.RemoteCertificate!.GetSerialNumberString();
                Assert.Equal(certificates.Server.SerialNumber, oldSslRemoteSerialBeforeRotation);

                var failedRotationStartedAt = DateTimeOffset.UtcNow.AddSeconds(-1);
                ReplaceAtomically(certificates.ExpiredServerPfxPath, certificates.ServerPfxPath);
                Assert.True(await WaitForAuditAsync(
                    "TLS_CERTIFICATE_ROTATION_FAILED",
                    failedRotationStartedAt,
                    TimeSpan.FromSeconds(20)));
                Assert.True(await WaitForAlertAsync(
                    "tls_certificate_rotation_failed",
                    "TLS_CERTIFICATE_EXPIRED",
                    failedRotationStartedAt,
                    TimeSpan.FromSeconds(20)));
                var serialAfterFailedRotation = await GetServerCertificateSerialAsync(
                    gatewayPort,
                    "localhost",
                    certificates,
                    certificates.Server);
                Assert.Equal(certificates.Server.SerialNumber, serialAfterFailedRotation);

                rotationStartedAt = DateTimeOffset.UtcNow.AddSeconds(-1);
                ReplaceAtomically(certificates.ServerNextPfxPath, certificates.ServerPfxPath);
                Assert.True(await WaitForAuditAsync(
                    "TLS_CERTIFICATE_ROTATED",
                    rotationStartedAt,
                    TimeSpan.FromSeconds(20)));
                rotatedSerial = await WaitForServerCertificateSerialAsync(
                    gatewayPort,
                    "localhost",
                    certificates,
                    certificates.ServerNext,
                    TimeSpan.FromSeconds(20));
                Assert.Equal(certificates.ServerNext.SerialNumber, rotatedSerial);
                Assert.NotEqual(certificates.Server.SerialNumber, rotatedSerial);
                oldSslAuthenticatedAfterRotation = oldSsl.IsAuthenticated;
                oldSslRemoteSerialAfterRotation = oldSsl.RemoteCertificate!.GetSerialNumberString();
                Assert.True(oldSslAuthenticatedAfterRotation);
                Assert.Equal(
                    certificates.Server.SerialNumber,
                    oldSslRemoteSerialAfterRotation);

                var acceptedAfterRotation = await RunStorescuAsync(
                    gatewayPort,
                    secondSourcePath,
                    certificates,
                    certificates.ClientKeyPath,
                    certificates.ClientCertPath);
                acceptedAfterRotationExitCode = acceptedAfterRotation.ExitCode;
                Assert.Equal(0, acceptedAfterRotationExitCode);
                Assert.True(oldSsl.IsAuthenticated);
                oldSslRemoteSerialAfterRotation = oldSsl.RemoteCertificate!.GetSerialNumberString();
            }

            Assert.Equal(0, acceptedAfterRotationExitCode);
            Assert.True(oldSslAuthenticatedAfterRotation);
            Assert.Equal(certificates.Server.SerialNumber, oldSslRemoteSerialAfterRotation);

            var rotatedJob = await WaitForDeliveredJobAsync(secondUids.Instance, TimeSpan.FromSeconds(30));
            Assert.NotNull(rotatedJob);
            Assert.True(await WaitForAuditAsync(
                "C_STORE_DELIVERED",
                rotationStartedAt,
                TimeSpan.FromSeconds(15)));

            await using (var context = CreateContext())
            {
                Assert.False(await context.DicomObjects.AnyAsync(item => item.SopInstanceUid == untrustedUids.Instance));
                Assert.False(await context.DicomObjects.AnyAsync(item => item.SopInstanceUid == expiredUids.Instance));
                var auditActions = await context.AuditEvents
                    .AsNoTracking()
                    .Where(item => item.Timestamp >= workerStartedAt)
                    .Select(item => item.Action)
                    .ToListAsync();
                Assert.Contains("C_STORE_RECEIVED", auditActions);
                Assert.Contains("C_STORE_DELIVERED", auditActions);
                Assert.Contains("TLS_CERTIFICATE_REJECTED", auditActions);
                Assert.Contains("TLS_HANDSHAKE_FAILED", auditActions);
                Assert.Contains("TLS_CERTIFICATE_ROTATION_FAILED", auditActions);
                Assert.Contains("TLS_CERTIFICATE_ROTATED", auditActions);

                var tlsAudit = await context.AuditEvents
                    .AsNoTracking()
                    .Where(item => item.Action.StartsWith("TLS_"))
                    .OrderBy(item => item.Timestamp)
                    .Select(item => new
                    {
                        item.Action,
                        item.Resource,
                        Outcome = item.Outcome.ToString(),
                        item.Timestamp,
                    })
                    .ToListAsync();
                var tlsAlerts = await context.AlertEvents
                    .AsNoTracking()
                    .Where(item => item.AlertType.StartsWith("tls_"))
                    .OrderBy(item => item.TriggeredAt)
                    .Select(item => new
                    {
                        item.AlertType,
                        item.Severity,
                        item.Message,
                        item.TriggeredAt,
                    })
                    .ToListAsync();

                var workerOutput = worker.Output;
                Assert.DoesNotContain("BEGIN PRIVATE KEY", workerOutput, StringComparison.Ordinal);
                Assert.DoesNotContain("BEGIN CERTIFICATE", workerOutput, StringComparison.Ordinal);
                Assert.DoesNotContain(TlsIntegrationCertificates.PfxPassword, workerOutput, StringComparison.Ordinal);

                Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
                var report = new Dictionary<string, object?>
                {
                    ["timestampUtc"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                    ["timer"] = "M4B-T1",
                    ["gatewayPort"] = gatewayPort,
                    ["destinationPort"] = destinationPort,
                    ["sourcePath"] = sourcePath,
                    ["destinationFile"] = destinationFile,
                    ["dcmtkCommands"] = new Dictionary<string, object?>
                    {
                        ["storescu"] = new[]
                        {
                            "+tls",
                            "<client.key>",
                            "<client.crt>",
                            "+cf",
                            "<ca.crt>",
                            "+rs",
                            "<seed.bin>",
                            "-aet",
                            "TEST_SCU",
                            "-aec",
                            "IMAGINGFLOW",
                            "127.0.0.1",
                            gatewayPort.ToString(CultureInfo.InvariantCulture),
                            "<source.dcm>",
                        },
                        ["storescp"] = new[]
                        {
                            "+tls",
                            "<server.key>",
                            "<server.crt>",
                            "+cf",
                            "<ca.crt>",
                            "+rs",
                            "<seed.bin>",
                            "-vc",
                            "-od",
                            destinationDirectory,
                            "-aet",
                            "DEST_TLS",
                            destinationPort.ToString(CultureInfo.InvariantCulture),
                        },
                    },
                    ["acceptedExitCode"] = accepted.ExitCode,
                    ["untrustedExitCode"] = untrustedResult.ExitCode,
                    ["expiredExitCode"] = expiredResult.ExitCode,
                    ["acceptedAfterRotationExitCode"] = acceptedAfterRotationExitCode,
                    ["dcmtkResults"] = new Dictionary<string, object?>
                    {
                        ["storescuAccepted"] = new
                        {
                            accepted.ExitCode,
                            accepted.Output,
                        },
                        ["storescuUntrusted"] = new
                        {
                            untrustedResult.ExitCode,
                            untrustedResult.Output,
                        },
                        ["storescuExpired"] = new
                        {
                            expiredResult.ExitCode,
                            expiredResult.Output,
                        },
                        ["storescuAfterRotation"] = new
                        {
                            ExitCode = acceptedAfterRotationExitCode,
                        },
                    },
                    ["deliveredSopInstanceUid"] = sourceUids.Instance,
                    ["rotatedSopInstanceUid"] = secondUids.Instance,
                    ["serverSerialBeforeRotation"] = certificates.Server.SerialNumber,
                    ["serverSerialAfterRotation"] = rotatedSerial,
                    ["oldConnectionStillAuthenticatedAfterRotation"] = oldSslAuthenticatedAfterRotation,
                    ["oldConnectionRemoteSerialBeforeRotation"] = oldSslRemoteSerialBeforeRotation,
                    ["oldConnectionRemoteSerialAfterRotation"] = oldSslRemoteSerialAfterRotation,
                    ["auditActions"] = auditActions
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(item => item, StringComparer.Ordinal)
                        .ToList(),
                    ["tlsAudit"] = tlsAudit,
                    ["tlsAlerts"] = tlsAlerts,
                    ["workerLogContainsPrivateKey"] = workerOutput.Contains("PRIVATE KEY", StringComparison.Ordinal),
                    ["workerLogContainsCertificatePem"] = workerOutput.Contains("BEGIN CERTIFICATE", StringComparison.Ordinal),
                    ["serverSerialAfterRotationViaNewConnection"] = rotatedSerial,
                    ["workerLogContainsPfxPassword"] = workerOutput.Contains(
                        TlsIntegrationCertificates.PfxPassword,
                        StringComparison.Ordinal),
                    ["workerLogTail"] = workerOutput.Length <= 4000 ? workerOutput : workerOutput[^4000..],
                };
                await File.WriteAllTextAsync(
                    reportPath,
                    JsonSerializer.Serialize(report, ReportJsonOptions));
            }
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private async Task MigrateAsync()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    private async Task SeedRouteAsync(int destinationPort, TlsIntegrationCertificates certificates)
    {
        await using var context = CreateContext();
        var node = new DicomNode
        {
            Name = "M4B TLS Destination",
            AeTitle = "DEST_TLS",
            Host = "127.0.0.1",
            Port = destinationPort,
            Role = DicomNodeRole.Remote,
            Enabled = true,
            UseTls = true,
        };
        context.DicomNodes.Add(node);
        context.RouteRules.Add(new RouteRule
        {
            Priority = 1,
            Conditions = "{\"default\":true}",
            DestinationIds = [node.Id],
            Enabled = true,
        });
        await context.SaveChangesAsync();
        Assert.True(File.Exists(certificates.ServerPfxPath));
    }

    private static BackgroundProcess StartStorescp(
        TlsIntegrationCertificates certificates,
        string destinationDirectory,
        int destinationPort)
        => BackgroundProcess.Start(
            "storescp",
            [
                "+tls",
                certificates.DestinationKeyPath,
                certificates.DestinationCertPath,
                "+cf",
                certificates.CaCertPath,
                "+rs",
                certificates.DcmtkSeedPath,
                "-vc",
                "-od",
                destinationDirectory,
                "-aet",
                "DEST_TLS",
                destinationPort.ToString(CultureInfo.InvariantCulture),
            ]);

    private BackgroundProcess StartWorker(
        string dataRoot,
        int gatewayPort,
        TlsIntegrationCertificates certificates,
        int rotationCheckIntervalSeconds)
    {
        var workerDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.WorkerHost");
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway M4B TLS",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Dicom__ListenIpAddress"] = "127.0.0.1",
            ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
            ["Dicom__AeTitle"] = "IMAGINGFLOW",
            ["Dicom__DeliveryPollIntervalSeconds"] = "1",
            ["Dicom__DeliveryMaxAttempts"] = "3",
            ["Dicom__DeliveryRequestTimeoutSeconds"] = "10",
            ["Security__Tls__Enabled"] = "true",
            ["Security__Tls__CertificatePath"] = certificates.ServerPfxPath,
            ["Security__Tls__CertificatePassword"] = TlsIntegrationCertificates.PfxPassword,
            ["Security__Tls__TrustedCaPath"] = certificates.CaCertPath,
            ["Security__Tls__RequireClientCertificate"] = "true",
            ["Security__Tls__Protocols__0"] = "Tls12",
            ["Security__Tls__Protocols__1"] = "Tls13",
            ["Security__Tls__CheckCertificateRevocation"] = "false",
            ["Security__Tls__CertificateRotationCheckIntervalSeconds"] =
                rotationCheckIntervalSeconds.ToString(CultureInfo.InvariantCulture),
            ["Security__Tls__AlertCooldownSeconds"] = "0",
        };

        return BackgroundProcess.Start(
            "dotnet",
            [workerDll],
            Path.GetDirectoryName(workerDll)!,
            environment);
    }

    private static async Task WaitForTlsEchoAsync(
        int port,
        string calledAeTitle,
        TlsIntegrationCertificates certificates,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        Exception? lastError = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var result = await ProcessHelpers.RunAsync(
                    "echoscu",
                    [
                        "+tls",
                        certificates.ClientKeyPath,
                        certificates.ClientCertPath,
                        "+cf",
                        certificates.CaCertPath,
                        "+rs",
                        certificates.DcmtkSeedPath,
                        "-aet",
                        "READY_CHECK",
                        "-aec",
                        calledAeTitle,
                        "127.0.0.1",
                        port.ToString(CultureInfo.InvariantCulture),
                    ],
                    TimeSpan.FromSeconds(5));
                if (result.ExitCode == 0)
                {
                    return;
                }

                lastError = new InvalidOperationException(
                    $"TLS echoscu exited with {result.ExitCode}: {result.Output}");
            }
            catch (TimeoutException exception)
            {
                lastError = exception;
            }

            await Task.Delay(200);
        }

        throw new TimeoutException(
            $"TLS DICOM SCP on port {port} did not respond to C-ECHO within {timeout}.",
            lastError);
    }

    private static async Task<ProcessResult> RunStorescuAsync(
        int gatewayPort,
        string sourcePath,
        TlsIntegrationCertificates certificates,
        string clientKeyPath,
        string clientCertPath)
        => await ProcessHelpers.RunAsync(
            "storescu",
            [
                "+tls",
                clientKeyPath,
                clientCertPath,
                "+cf",
                certificates.CaCertPath,
                "+rs",
                certificates.DcmtkSeedPath,
                "-aet",
                "TEST_SCU",
                "-aec",
                "IMAGINGFLOW",
                "127.0.0.1",
                gatewayPort.ToString(CultureInfo.InvariantCulture),
                sourcePath,
            ],
            TimeSpan.FromSeconds(20));

    private async Task<bool> WaitForAuditAsync(string action, DateTimeOffset since, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var context = CreateContext();
            if (await context.AuditEvents
                    .AsNoTracking()
                    .AnyAsync(item => item.Action == action && item.Timestamp >= since))
            {
                return true;
            }

            await Task.Delay(200);
        }

        return false;
    }

    private async Task<bool> WaitForAlertAsync(
        string alertType,
        string messageContains,
        DateTimeOffset since,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var context = CreateContext();
            if (await context.AlertEvents
                    .AsNoTracking()
                    .AnyAsync(item => item.AlertType == alertType
                        && item.Message.Contains(messageContains)
                        && item.TriggeredAt >= since))
            {
                return true;
            }

            await Task.Delay(200);
        }

        return false;
    }

    private static async Task<string> GetServerCertificateSerialAsync(
        int port,
        string targetHost,
        TlsIntegrationCertificates certificates,
        X509Certificate2 expectedServerCertificate)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        using var ssl = new SslStream(
            tcp.GetStream(),
            leaveInnerStreamOpen: false,
            PinCertificate(expectedServerCertificate));
        await ssl.AuthenticateAsClientAsync(
            new SslClientAuthenticationOptions
            {
                TargetHost = targetHost,
                ClientCertificates = [certificates.Client],
            });
        return ssl.RemoteCertificate!.GetSerialNumberString();
    }

    private static async Task<string> WaitForServerCertificateSerialAsync(
        int port,
        string targetHost,
        TlsIntegrationCertificates certificates,
        X509Certificate2 expectedServerCertificate,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        Exception? lastError = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var serial = await GetServerCertificateSerialAsync(
                    port,
                    targetHost,
                    certificates,
                    expectedServerCertificate);
                if (serial == expectedServerCertificate.SerialNumber)
                {
                    return serial;
                }

                lastError = new InvalidOperationException(
                    $"Gateway presented unexpected server certificate serial '{serial}'.");
            }
            catch (Exception exception) when (exception is IOException
                or AuthenticationException
                or SocketException
                or NotSupportedException)
            {
                lastError = exception;
            }

            await Task.Delay(200);
        }

        throw new TimeoutException(
            $"Gateway did not present certificate serial {expectedServerCertificate.SerialNumber} within {timeout}.",
            lastError);
    }

    private async Task<TransferJob?> WaitForDeliveredJobAsync(string sopInstanceUid, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var context = CreateContext();
            var storedObject = await context.DicomObjects
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.SopInstanceUid == sopInstanceUid);
            if (storedObject is not null)
            {
                var job = await context.TransferJobs
                    .AsNoTracking()
                    .SingleOrDefaultAsync(item => item.ObjectId == storedObject.Id);
                if (job?.Status == TransferJobStatus.Delivered)
                {
                    return job;
                }
            }

            await Task.Delay(200);
        }

        return null;
    }

    private static async Task<string?> WaitForDestinationFileAsync(string directory, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var files = Directory.GetFiles(directory);
            if (files.Length > 0)
            {
                return files.OrderBy(item => item, StringComparer.Ordinal).First();
            }

            await Task.Delay(200);
        }

        return null;
    }

    private static RemoteCertificateValidationCallback PinCertificate(X509Certificate2 expected)
    {
        var expectedHash = SHA256.HashData(expected.GetRawCertData());
        return (_, certificate, _, _) =>
        {
            if (certificate is null)
            {
                return false;
            }

            var actualHash = SHA256.HashData(certificate.GetRawCertData());
            return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
        };
    }

    private static void ReplaceAtomically(string sourcePath, string destinationPath)
    {
        var tempPath = destinationPath + ".tmp";
        File.Copy(sourcePath, tempPath, overwrite: true);
        File.Move(tempPath, destinationPath, overwrite: true);
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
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
            // Best-effort cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }
}
