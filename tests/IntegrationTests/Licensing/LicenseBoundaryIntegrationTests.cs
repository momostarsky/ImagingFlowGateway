using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.Storage;
using ImagingFlow.Gateway.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Licensing;

/// <summary>
/// M4B-T3 授权边界集成测试：过期/无效 License 下核心能力（C-ECHO、C-STORE 持久化、
/// 容量保护拒绝、保留 dry-run）仍按既有安全语义运行，商业功能关闭且状态接口不泄露敏感字段。
/// </summary>
public sealed class LicenseBoundaryIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private const long ForcedCriticalMinimumFreeSpaceBytes = 4_611_686_018_427_387_904;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ApiHost_ExpiredLicenseBeyondGrace_ReportsExpiredDisabledStatusAndKeepsRetentionDryRun()
    {
        await MigrateAndTruncateAsync();
        var workRoot = CreateWorkRoot("license-api-expired");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        var key = Ed25519TestSigner.CreateKey(11);
        var now = DateTimeOffset.UtcNow;
        var license = Ed25519TestSigner.CreateLicense(
            key,
            "lic-expired-boundary",
            "ACME EXPIRED CUSTOMER",
            now.AddDays(-70),
            now.AddDays(-40));
        var expiresAt = now.AddDays(-40);
        var licensePath = await WriteLicenseAsync(workRoot, "expired-license.json", license.Json);

        try
        {
            var seeded = await SeedRetentionCandidateAsync(layout);

            await using var api = await StartApiAsync(
                dataRoot,
                "license-api-expired",
                licensePath,
                license.PublicKeyBase64,
                new Dictionary<string, string?>
                {
                    ["Observability__AlertEvaluationIntervalSeconds"] = "1",
                    ["Observability__AlertCooldownSeconds"] = "300",
                });

            using var anonymous = new HttpClient { BaseAddress = new Uri(api.ListenUrl) };
            var unauthorized = await anonymous.GetAsync("/api/v1/license");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

            var licenseResponse = await api.Client.GetAsync("/api/v1/license");
            Assert.Equal(HttpStatusCode.OK, licenseResponse.StatusCode);
            var body = await licenseResponse.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            Assert.Equal("expired", root.GetProperty("status").GetString());
            Assert.False(root.GetProperty("inGracePeriod").GetBoolean());
            Assert.Equal("LICENSE_EXPIRED", root.GetProperty("reasonCode").GetString());
            Assert.Equal(expiresAt, root.GetProperty("expiresAt").GetDateTimeOffset());
            Assert.Equal(3, root.GetProperty("features").GetArrayLength());
            foreach (var feature in root.GetProperty("features").EnumerateArray())
            {
                Assert.False(feature.GetProperty("enabled").GetBoolean());
                Assert.Equal("disabled", feature.GetProperty("accessMode").GetString());
                Assert.Equal("LICENSE_EXPIRED", feature.GetProperty("reasonCode").GetString());
            }

            Assert.DoesNotContain("ACME EXPIRED CUSTOMER", body, StringComparison.Ordinal);
            Assert.DoesNotContain("lic-expired-boundary", body, StringComparison.Ordinal);
            Assert.DoesNotContain("\"payload\"", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"signature\"", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(license.SignatureBase64, body, StringComparison.Ordinal);

            await AssertRetentionDryRunWorksAsync(api.Client, seeded);

            var alert = await WaitForAlertAsync(api.Client, "license_expired", TimeSpan.FromSeconds(15));
            Assert.Equal("license_expired_disabled", alert.GetProperty("dedupKey").GetString());
            Assert.Equal("critical", alert.GetProperty("severity").GetString());
            Assert.Equal("open", alert.GetProperty("status").GetString());

            await WaitForAuditResourceAsync(api.Client, "alert:license_expired", TimeSpan.FromSeconds(10));
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task ApiHost_InvalidLicense_ReportsInvalidSafeStatusAndKeepsRetentionDryRun()
    {
        await MigrateAndTruncateAsync();
        var workRoot = CreateWorkRoot("license-api-invalid");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        var key = Ed25519TestSigner.CreateKey(13);
        var now = DateTimeOffset.UtcNow;
        var license = Ed25519TestSigner.CreateLicense(
            key,
            "lic-invalid-boundary",
            "ACME INVALID CUSTOMER",
            now.AddDays(-1),
            now.AddDays(365),
            corruptSignature: true);
        var licensePath = await WriteLicenseAsync(workRoot, "invalid-license.json", license.Json);

        try
        {
            var seeded = await SeedRetentionCandidateAsync(layout);

            await using var api = await StartApiAsync(
                dataRoot,
                "license-api-invalid",
                licensePath,
                license.PublicKeyBase64,
                new Dictionary<string, string?>
                {
                    ["Observability__AlertEvaluationIntervalSeconds"] = "1",
                    ["Observability__AlertCooldownSeconds"] = "300",
                });

            var licenseResponse = await api.Client.GetAsync("/api/v1/license");
            Assert.Equal(HttpStatusCode.OK, licenseResponse.StatusCode);
            var body = await licenseResponse.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            Assert.Equal("invalid", root.GetProperty("status").GetString());
            Assert.False(root.GetProperty("inGracePeriod").GetBoolean());
            Assert.Equal("LICENSE_SIGNATURE_INVALID", root.GetProperty("reasonCode").GetString());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("issuedAt").ValueKind);
            Assert.Equal(JsonValueKind.Null, root.GetProperty("expiresAt").ValueKind);
            Assert.Equal(3, root.GetProperty("features").GetArrayLength());
            foreach (var feature in root.GetProperty("features").EnumerateArray())
            {
                Assert.False(feature.GetProperty("enabled").GetBoolean());
                Assert.Equal("disabled", feature.GetProperty("accessMode").GetString());
                Assert.Equal("LICENSE_SIGNATURE_INVALID", feature.GetProperty("reasonCode").GetString());
            }

            Assert.DoesNotContain("ACME INVALID CUSTOMER", body, StringComparison.Ordinal);
            Assert.DoesNotContain("lic-invalid-boundary", body, StringComparison.Ordinal);
            Assert.DoesNotContain("\"payload\"", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"signature\"", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(license.SignatureBase64, body, StringComparison.Ordinal);

            await AssertRetentionDryRunWorksAsync(api.Client, seeded);

            var alert = await WaitForAlertAsync(api.Client, "license_invalid", TimeSpan.FromSeconds(15));
            Assert.Equal("license_invalid", alert.GetProperty("dedupKey").GetString());
            Assert.Equal("critical", alert.GetProperty("severity").GetString());
            Assert.Contains("LICENSE_SIGNATURE_INVALID", alert.GetProperty("message").GetString(), StringComparison.Ordinal);

            await WaitForAuditResourceAsync(api.Client, "alert:license_invalid", TimeSpan.FromSeconds(10));
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task WorkerHost_ExpiredLicense_AllowsCEchoAndCStorePersistence()
    {
        DicomRuntime.EnsureInitialized();
        await MigrateAndTruncateAsync();

        var workRoot = CreateWorkRoot("license-worker-store");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        var gatewayPort = ProcessHelpers.GetFreePort();
        var sourcePath = Path.Combine(workRoot, "expired-license-source.dcm");
        var fixtureKey = $"m4b-t3-expired-{Guid.NewGuid():N}";
        SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = fixtureKey }, sourcePath);
        var sourceUids = SyntheticDicomFixtureGenerator.CreateUids(fixtureKey);
        var key = Ed25519TestSigner.CreateKey(17);
        var now = DateTimeOffset.UtcNow;
        var license = Ed25519TestSigner.CreateLicense(
            key,
            "lic-expired-worker",
            "ACME WORKER",
            now.AddDays(-70),
            now.AddDays(-40));
        var licensePath = await WriteLicenseAsync(workRoot, "expired-worker-license.json", license.Json);

        try
        {
            await SeedRouteAsync();
            var freePercent = ComputeFreePercent(dataRoot);
            var criticalPercent = Math.Max(0.0001, freePercent / 2d);
            var storageEnvironment = new Dictionary<string, string?>
            {
                ["Storage__MonitorIntervalSeconds"] = "1",
                ["Storage__WarningFreePercent"] = "100",
                ["Storage__CriticalFreePercent"] = criticalPercent.ToString("R", CultureInfo.InvariantCulture),
                ["Storage__RecoveryHysteresisPercent"] = "0.0001",
                ["Storage__MinimumFreeSpaceBytes"] = "0",
                ["Storage__EmergencyReserveBytes"] = "0",
                ["Storage__InitialReservationBytes"] = "1048576",
                ["Storage__ReservationIncrementBytes"] = "1048576",
                ["Storage__ReceiveGuardChunkBytes"] = "1048576",
            };

            await using var worker = StartWorker(
                dataRoot,
                gatewayPort,
                "license-worker-store",
                licensePath,
                license.PublicKeyBase64,
                storageEnvironment);
            await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));

            var echo = await ProcessHelpers.RunAsync(
                "echoscu",
                [
                    "-aet", "TEST_SCU",
                    "-aec", "IMAGINGFLOW",
                    "127.0.0.1",
                    gatewayPort.ToString(CultureInfo.InvariantCulture),
                ],
                TimeSpan.FromSeconds(30));
            Assert.True(echo.ExitCode == 0, $"echoscu failed with exit code {echo.ExitCode}. Output: {echo.Output}");

            await using (var verification = CreateContext())
            {
                var volume = await verification.StorageVolumes.SingleAsync(item => item.Path == layout.SpoolPath);
                Assert.Equal(StorageVolumeStatus.Warning, volume.Status);
            }

            var storescu = await ProcessHelpers.RunAsync(
                "storescu",
                [
                    "-aet", "TEST_SCU",
                    "-aec", "IMAGINGFLOW",
                    "127.0.0.1",
                    gatewayPort.ToString(CultureInfo.InvariantCulture),
                    sourcePath,
                ],
                TimeSpan.FromSeconds(30));
            Assert.True(
                storescu.ExitCode == 0,
                $"storescu failed with exit code {storescu.ExitCode}. Output: {storescu.Output}");

            var persisted = await WaitForObjectAsync(sourceUids.Instance, TimeSpan.FromSeconds(15));
            Assert.NotNull(persisted);
            Assert.Equal(LocalStorageStatus.Persisted, persisted!.LocalStorageStatus);
            var spoolPath = layout.ResolvePath(persisted.LocalPath);
            Assert.True(File.Exists(spoolPath), $"Spool file not found at '{spoolPath}'.");
            Assert.Equal(persisted.ChecksumValue, ProcessHelpers.ComputeSha256(spoolPath));
            Assert.Equal(persisted.LocalSize, new FileInfo(spoolPath).Length);

            await using var jobVerification = CreateContext();
            Assert.True(
                await jobVerification.TransferJobs.AsNoTracking().AnyAsync(item => item.ObjectId == persisted.ObjectId),
                "Expected a transfer job for the persisted object under an expired license.");
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task WorkerHost_InvalidLicense_StillRejectsCStoreWhenCapacityIsCritical()
    {
        DicomRuntime.EnsureInitialized();
        await MigrateAndTruncateAsync();

        var workRoot = CreateWorkRoot("license-worker-critical");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        var gatewayPort = ProcessHelpers.GetFreePort();
        var sourcePath = Path.Combine(workRoot, "invalid-license-source.dcm");
        var fixtureKey = $"m4b-t3-invalid-{Guid.NewGuid():N}";
        SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = fixtureKey }, sourcePath);
        var sourceUids = SyntheticDicomFixtureGenerator.CreateUids(fixtureKey);
        var key = Ed25519TestSigner.CreateKey(19);
        var now = DateTimeOffset.UtcNow;
        var license = Ed25519TestSigner.CreateLicense(
            key,
            "lic-invalid-worker",
            "ACME WORKER",
            now.AddDays(-1),
            now.AddDays(365),
            corruptSignature: true);
        var licensePath = await WriteLicenseAsync(workRoot, "invalid-worker-license.json", license.Json);
        var storageEnvironment = new Dictionary<string, string?>
        {
            ["Storage__MonitorIntervalSeconds"] = "1",
            ["Storage__MinimumFreeSpaceBytes"] = ForcedCriticalMinimumFreeSpaceBytes.ToString(CultureInfo.InvariantCulture),
        };

        try
        {
            var countsBefore = await CountRecordsAsync();

            await using var worker = StartWorker(
                dataRoot,
                gatewayPort,
                "license-worker-critical",
                licensePath,
                license.PublicKeyBase64,
                storageEnvironment);
            await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));

            var echo = await ProcessHelpers.RunAsync(
                "echoscu",
                [
                    "-aet", "TEST_SCU",
                    "-aec", "IMAGINGFLOW",
                    "127.0.0.1",
                    gatewayPort.ToString(CultureInfo.InvariantCulture),
                ],
                TimeSpan.FromSeconds(30));
            Assert.True(echo.ExitCode == 0, $"echoscu failed with exit code {echo.ExitCode}. Output: {echo.Output}");

            await WaitForVolumeCriticalAsync(layout.SpoolPath, TimeSpan.FromSeconds(10));

            var storescu = await ProcessHelpers.RunAsync(
                "storescu",
                [
                    "-aet", "TEST_SCU",
                    "-aec", "IMAGINGFLOW",
                    "-v",
                    "127.0.0.1",
                    gatewayPort.ToString(CultureInfo.InvariantCulture),
                    sourcePath,
                ],
                TimeSpan.FromSeconds(30));
            Assert.NotEqual(0, storescu.ExitCode);
            Assert.True(
                Regex.IsMatch(storescu.Output, "(0x)?A700|Out\\s*of\\s*Resources", RegexOptions.IgnoreCase),
                $"storescu output did not report 0xA700: {storescu.Output}");
            Assert.DoesNotMatch(new Regex("Status: (Success|0x0000)"), storescu.Output);

            var rejectionEvent = await WaitForRejectionEventAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(rejectionEvent);
            Assert.Equal(StorageProtectionEventType.CapacityRejected, rejectionEvent!.EventType);
            Assert.Equal("STORAGE_PROTECTION_CRITICAL", rejectionEvent.ReasonCode);

            var countsAfter = await CountRecordsAsync();
            Assert.Equal(countsBefore, countsAfter);
            Assert.False(Directory.EnumerateFiles(layout.TempPath).Any());
            Assert.False(Directory.EnumerateFiles(layout.IncomingPath).Any());
            await using var verification = CreateContext();
            Assert.False(await verification.DicomObjects.AnyAsync(item => item.SopInstanceUid == sourceUids.Instance));
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private async Task<RetentionSeed> SeedRetentionCandidateAsync(SpoolLayout layout)
    {
        var nodeId = Guid.NewGuid();
        var archiveVolumeId = Guid.NewGuid();
        var objectId = Guid.NewGuid();
        const long size = 1024;
        var now = DateTimeOffset.UtcNow;
        var old = now.AddDays(-200);
        var relativePath = SpoolLayout.GetObjectRelativePath(objectId);
        var fullPath = layout.ResolvePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await File.WriteAllBytesAsync(fullPath, new byte[size]);

        await using var context = CreateContext();
        context.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = "License Retention Destination",
            AeTitle = $"LR{Guid.NewGuid():N}"[..16],
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        context.StorageVolumes.Add(new StorageVolume
        {
            Id = archiveVolumeId,
            Path = $"archive://license-{archiveVolumeId:N}",
            Kind = StorageVolumeKind.Remote,
            Capacity = 100_000_000,
            FreeBytes = 90_000_000,
            Status = StorageVolumeStatus.Normal,
            LastCheckedAt = now,
        });
        context.DicomObjects.Add(new DicomObject
        {
            Id = objectId,
            SopInstanceUid = $"2.25.{objectId:N}",
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = "2.25.1",
            SeriesUid = "2.25.2",
            Modality = "OT",
            FilePath = relativePath,
            Size = size,
            Checksum = new string('A', 64),
            SourceAeTitle = "TEST_SCU",
            ReceivedAt = old,
        });
        context.StorageObjects.Add(new StorageObject
        {
            ObjectId = objectId,
            LocalPath = relativePath,
            LocalSize = size,
            ChecksumAlgorithm = "SHA-256",
            ChecksumValue = new string('A', 64),
            LocalStorageStatus = LocalStorageStatus.Persisted,
            ArchiveStatus = ArchiveStatus.NotArchived,
            LocalCreatedAt = old,
        });
        context.TransferJobs.Add(new TransferJob
        {
            ObjectId = objectId,
            DestinationId = nodeId,
            Status = TransferJobStatus.Delivered,
            Attempts = 1,
            StatusChangedAt = old,
            CreatedAt = old,
        });
        context.ArchiveCopies.Add(new ArchiveCopy
        {
            ObjectId = objectId,
            VolumeId = archiveVolumeId,
            RemotePath = "remote/eligible.dcm",
            Size = size,
            Checksum = "A",
            Status = ArchiveCopyStatus.Verified,
            VerifiedAt = now,
        });
        await context.SaveChangesAsync();
        return new RetentionSeed(objectId, fullPath, size);
    }

    private async Task AssertRetentionDryRunWorksAsync(HttpClient client, RetentionSeed seeded)
    {
        var policyResponse = await client.PutAsJsonAsync(
            "/api/v1/storage/policies",
            new
            {
                retentionDays = 30,
                syncWindowStart = (string?)null,
                syncWindowEnd = (string?)null,
                cleanupEnabled = true,
                allowCleanupWithoutArchive = false,
                confirmHighRisk = false,
            });
        Assert.Equal(HttpStatusCode.OK, policyResponse.StatusCode);

        var dryRunResponse = await client.PostAsync("/api/v1/cleanup/dry-run", content: null);
        Assert.Equal(HttpStatusCode.OK, dryRunResponse.StatusCode);
        using var document = JsonDocument.Parse(await dryRunResponse.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal("DryRun", root.GetProperty("mode").GetString());
        Assert.Equal("Completed", root.GetProperty("status").GetString());
        Assert.Equal(1, root.GetProperty("candidateCount").GetInt32());
        Assert.Equal(seeded.Size, root.GetProperty("candidateBytes").GetInt64());
        Assert.Equal(0, root.GetProperty("deletedCount").GetInt32());

        Assert.True(File.Exists(seeded.Path), $"Retention dry-run must not delete '{seeded.Path}'.");
        Assert.Equal(seeded.Size, new FileInfo(seeded.Path).Length);
        await using var verification = CreateContext();
        var storageObject = await verification.StorageObjects
            .AsNoTracking()
            .SingleAsync(item => item.ObjectId == seeded.ObjectId);
        Assert.Equal(LocalStorageStatus.Persisted, storageObject.LocalStorageStatus);
        Assert.Null(storageObject.LocalDeletedAt);
    }

    private async Task MigrateAndTruncateAsync()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
        await context.Database.ExecuteSqlRawAsync(
            "TRUNCATE TABLE alert_event, audit_event, cleanup_job, system_setting, storage_protection_event, archive_copy, transfer_attempt, transfer_job, storage_object, dicom_object, storage_volume, storage_policy, dicom_node RESTART IDENTITY CASCADE;");
    }

    private async Task SeedRouteAsync()
    {
        await using var context = CreateContext();
        var node = new DicomNode
        {
            Name = "License Test Destination",
            AeTitle = $"LT{Guid.NewGuid():N}"[..16],
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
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
    }

    private async Task<ApiSession> StartApiAsync(
        string dataRoot,
        string name,
        string licensePath,
        string publicKey,
        IReadOnlyDictionary<string, string?>? extraEnvironment = null)
    {
        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        var apiPort = ProcessHelpers.GetFreePort();
        var listenUrl = $"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}";
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = $"ImagingFlow Gateway Licensing {name}",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Licensing__LicenseFilePath"] = licensePath,
            ["Licensing__PublicKey"] = publicKey,
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);
        if (extraEnvironment is not null)
        {
            foreach (var pair in extraEnvironment)
            {
                environment[pair.Key] = pair.Value;
            }
        }

        var process = BackgroundProcess.Start("dotnet", [apiDll], Path.GetDirectoryName(apiDll), environment);
        try
        {
            await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
            var client = await AuthIntegrationHelper.LoginAsync(listenUrl);
            return new ApiSession(process, client, listenUrl);
        }
        catch
        {
            await process.DisposeAsync();
            throw;
        }
    }

    private BackgroundProcess StartWorker(
        string dataRoot,
        int gatewayPort,
        string name,
        string licensePath,
        string publicKey,
        IReadOnlyDictionary<string, string?> storageEnvironment)
    {
        var workerDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.WorkerHost");
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Gateway__InstanceName"] = $"ImagingFlow Gateway Licensing {name}",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Dicom__ListenIpAddress"] = "127.0.0.1",
            ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
            ["Dicom__AeTitle"] = "IMAGINGFLOW",
            ["Dicom__DeliveryPollIntervalSeconds"] = "30",
            ["Dicom__DeliveryMaxAttempts"] = "3",
            ["Dicom__DeliveryRequestTimeoutSeconds"] = "10",
            ["Licensing__LicenseFilePath"] = licensePath,
            ["Licensing__PublicKey"] = publicKey,
        };
        foreach (var pair in storageEnvironment)
        {
            environment[pair.Key] = pair.Value;
        }

        return BackgroundProcess.Start("dotnet", [workerDll], Path.GetDirectoryName(workerDll), environment);
    }

    private static async Task<string> WriteLicenseAsync(string directory, string fileName, string json)
    {
        var path = Path.Combine(directory, fileName);
        await File.WriteAllTextAsync(path, json);
        return path;
    }

    private async Task<StorageObject?> WaitForObjectAsync(string sopInstanceUid, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var context = CreateContext();
            var dicomObject = await context.DicomObjects
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.SopInstanceUid == sopInstanceUid);
            if (dicomObject is not null)
            {
                var storageObject = await context.StorageObjects
                    .AsNoTracking()
                    .SingleOrDefaultAsync(item => item.ObjectId == dicomObject.Id);
                if (storageObject is not null)
                {
                    return storageObject;
                }
            }

            await Task.Delay(200);
        }

        return null;
    }

    private async Task WaitForVolumeCriticalAsync(string spoolPath, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var context = CreateContext();
            var volume = await context.StorageVolumes
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.Path == spoolPath);
            if (volume?.Status == StorageVolumeStatus.Critical)
            {
                return;
            }

            await Task.Delay(200);
        }

        throw new TimeoutException($"Storage volume '{spoolPath}' did not reach Critical within {timeout}.");
    }

    private async Task<StorageProtectionEvent?> WaitForRejectionEventAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var context = CreateContext();
            var existed = await context.StorageProtectionEvents
                .AsNoTracking()
                .Where(item => item.EventType == StorageProtectionEventType.CapacityRejected
                    && item.ReasonCode == "STORAGE_PROTECTION_CRITICAL")
                .OrderByDescending(item => item.OccurredAt)
                .FirstOrDefaultAsync();
            if (existed is not null)
            {
                return existed;
            }

            await Task.Delay(200);
        }

        return null;
    }

    private static async Task<JsonElement> WaitForAlertAsync(HttpClient client, string alertType, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var response = await client.GetAsync("/api/v1/alerts?pageSize=50");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
            {
                if (string.Equals(item.GetProperty("alertType").GetString(), alertType, StringComparison.Ordinal))
                {
                    return item.Clone();
                }
            }

            await Task.Delay(200);
        }

        throw new TimeoutException($"Alert '{alertType}' was not written within {timeout}.");
    }

    private static async Task WaitForAuditResourceAsync(HttpClient client, string resource, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var response = await client.GetAsync("/api/v1/audit-events?action=ALERT_TRIGGERED&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            if (body.Contains(resource, StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(200);
        }

        throw new TimeoutException($"Audit resource '{resource}' was not written within {timeout}.");
    }

    private async Task<(int DicomObjects, int StorageObjects, int TransferJobs)> CountRecordsAsync()
    {
        await using var context = CreateContext();
        return (
            await context.DicomObjects.CountAsync(),
            await context.StorageObjects.CountAsync(),
            await context.TransferJobs.CountAsync());
    }

    private static double ComputeFreePercent(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(root))
        {
            return 50d;
        }

        var drive = new DriveInfo(root);
        if (!drive.IsReady || drive.TotalSize <= 0)
        {
            return 50d;
        }

        return Math.Clamp(drive.AvailableFreeSpace / (double)drive.TotalSize * 100d, 0d, 100d);
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static string CreateWorkRoot(string prefix)
    {
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workRoot);
        return workRoot;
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
    }

    private sealed record RetentionSeed(Guid ObjectId, string Path, long Size);

    private sealed class ApiSession(BackgroundProcess process, HttpClient client, string listenUrl) : IAsyncDisposable
    {
        public BackgroundProcess Process { get; } = process;

        public HttpClient Client { get; } = client;

        public string ListenUrl { get; } = listenUrl;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Process.DisposeAsync();
        }
    }
}
