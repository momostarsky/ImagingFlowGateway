using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.Storage;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

public sealed class StorageProtocolIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private const long ForcedCriticalMinimumFreeSpaceBytes = 4_611_686_018_427_387_904;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task WorkerHost_WarningStatus_AcceptsStoreAndPersistsObject()
    {
        DicomRuntime.EnsureInitialized();
        await MigrateAsync();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m2-warning-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        var gatewayPort = ProcessHelpers.GetFreePort();
        var sourcePath = Path.Combine(workRoot, "warning-source.dcm");
        var fixtureKey = $"m2-warning-{Guid.NewGuid():N}";
        SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = fixtureKey }, sourcePath);
        var sourceUids = SyntheticDicomFixtureGenerator.CreateUids(fixtureKey);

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
                storageEnvironment,
                deliveryPollIntervalSeconds: 30);
            await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));

            await using (var verification = CreateContext())
            {
                var volume = await verification.StorageVolumes.SingleAsync(
                    item => item.Path == layout.SpoolPath);
                Assert.Equal(StorageVolumeStatus.Warning, volume.Status);
                Assert.NotNull(volume.LastCheckedAt);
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
            var job = await jobVerification.TransferJobs
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.ObjectId == persisted.ObjectId);
            Assert.NotNull(job);
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task WorkerHost_CriticalStatus_RejectsCStoreWithA700_AndRecordsRejection()
    {
        DicomRuntime.EnsureInitialized();
        await MigrateAsync();

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m2-critical-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        var gatewayPort = ProcessHelpers.GetFreePort();
        var apiPort = ProcessHelpers.GetFreePort();
        var listenUrl = $"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}";
        var sourcePath = Path.Combine(workRoot, "critical-source.dcm");
        var fixtureKey = $"m2-critical-{Guid.NewGuid():N}";
        SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = fixtureKey }, sourcePath);
        var sourceUids = SyntheticDicomFixtureGenerator.CreateUids(fixtureKey);
        var storageEnvironment = new Dictionary<string, string?>
        {
            ["Storage__MonitorIntervalSeconds"] = "1",
            ["Storage__MinimumFreeSpaceBytes"] = ForcedCriticalMinimumFreeSpaceBytes.ToString(CultureInfo.InvariantCulture),
        };

        try
        {
            var countsBefore = await CountRecordsAsync();

            await using var worker = StartWorker(dataRoot, gatewayPort, storageEnvironment, deliveryPollIntervalSeconds: 30);
            await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));
            await using var api = StartApi(dataRoot, listenUrl, storageEnvironment);
            await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
            using var client = await AuthIntegrationHelper.LoginAsync(listenUrl);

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
            await using (var verification = CreateContext())
            {
                Assert.False(await verification.DicomObjects.AnyAsync(item => item.SopInstanceUid == sourceUids.Instance));
            }

            var status = await client.GetFromJsonAsync<StorageStatusDto>("/api/v1/storage/status", JsonOptions);
            Assert.NotNull(status);
            Assert.Equal("Critical", status!.Status);
            Assert.False(status.ReceptionAllowed);
            Assert.NotNull(status.LastCheckedAt);
            Assert.Equal(ForcedCriticalMinimumFreeSpaceBytes, status.Thresholds.MinimumFreeSpaceBytes);
            Assert.NotNull(status.LastRejection);
            Assert.Equal("CapacityRejected", status.LastRejection!.EventType);
            Assert.Equal("STORAGE_PROTECTION_CRITICAL", status.LastRejection.ReasonCode);

            var initialCheckedAt = status.LastCheckedAt;
            var advanced = await WaitForCheckedAtAdvanceAsync(client, initialCheckedAt, TimeSpan.FromSeconds(10));
            Assert.True(advanced, "Storage status lastCheckedAt did not advance across monitor intervals.");

            var rejectedEvents = await client.GetFromJsonAsync<JsonElement>(
                "/api/v1/storage/events?eventType=CapacityRejected",
                JsonOptions);
            Assert.True(rejectedEvents.TryGetProperty("items", out var rejectedItems));
            Assert.Contains(
                rejectedItems.EnumerateArray(),
                item => item.GetProperty("reasonCode").GetString() == "STORAGE_PROTECTION_CRITICAL");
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

    private async Task SeedRouteAsync()
    {
        await using var context = CreateContext();
        var node = new DicomNode
        {
            Name = "M2 Destination",
            AeTitle = $"M2D{Guid.NewGuid():N}"[..16],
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

    private BackgroundProcess StartWorker(
        string dataRoot,
        int gatewayPort,
        IReadOnlyDictionary<string, string?> storageEnvironment,
        int deliveryPollIntervalSeconds)
    {
        var workerDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.WorkerHost");
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway M2 Protocol",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Dicom__ListenIpAddress"] = "127.0.0.1",
            ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
            ["Dicom__AeTitle"] = "IMAGINGFLOW",
            ["Dicom__DeliveryPollIntervalSeconds"] = deliveryPollIntervalSeconds.ToString(CultureInfo.InvariantCulture),
            ["Dicom__DeliveryMaxAttempts"] = "3",
            ["Dicom__DeliveryRequestTimeoutSeconds"] = "10",
        };
        foreach (var pair in storageEnvironment)
        {
            environment[pair.Key] = pair.Value;
        }

        return BackgroundProcess.Start("dotnet", [workerDll], Path.GetDirectoryName(workerDll), environment);
    }

    private BackgroundProcess StartApi(
        string dataRoot,
        string listenUrl,
        IReadOnlyDictionary<string, string?> storageEnvironment)
    {
        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway M2 API",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);
        foreach (var pair in storageEnvironment)
        {
            environment[pair.Key] = pair.Value;
        }

        return BackgroundProcess.Start("dotnet", [apiDll], Path.GetDirectoryName(apiDll), environment);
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

    private async Task<(int DicomObjects, int StorageObjects, int TransferJobs)> CountRecordsAsync()
    {
        await using var context = CreateContext();
        return (
            await context.DicomObjects.CountAsync(),
            await context.StorageObjects.CountAsync(),
            await context.TransferJobs.CountAsync());
    }

    private static async Task<bool> WaitForCheckedAtAdvanceAsync(
        HttpClient client,
        DateTimeOffset? initialCheckedAt,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var status = await client.GetFromJsonAsync<StorageStatusDto>("/api/v1/storage/status", JsonOptions);
            if (status?.LastCheckedAt is not null
                && initialCheckedAt is not null
                && status.LastCheckedAt > initialCheckedAt)
            {
                return true;
            }

            await Task.Delay(200);
        }

        return false;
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

    private sealed record StorageStatusDto(
        Guid VolumeId,
        string Path,
        string Status,
        bool ReceptionAllowed,
        long CapacityBytes,
        long FreeBytes,
        double FreePercent,
        long SpoolUsedBytes,
        long ReservedBytes,
        DateTimeOffset? LastCheckedAt,
        DateTimeOffset? StateChangedAt,
        StorageThresholdsDto Thresholds,
        StorageRejectionDto? LastRejection);

    private sealed record StorageThresholdsDto(
        double WarningFreePercent,
        double CriticalFreePercent,
        long MinimumFreeSpaceBytes,
        long EmergencyReserveBytes,
        double RecoveryHysteresisPercent,
        long RecoveryBufferBytes,
        long InitialReservationBytes,
        long ReservationIncrementBytes,
        long ReceiveGuardChunkBytes);

    private sealed record StorageRejectionDto(
        string EventType,
        string? ReasonCode,
        string? ReasonMessage,
        DateTimeOffset OccurredAt,
        string? SopInstanceUid);

    private sealed record StorageEventDto(
        Guid? Id,
        Guid? VolumeId,
        string EventType,
        string? FromStatus,
        string? ToStatus,
        string? ReasonCode,
        string? ReasonMessage,
        long CapacityBytes,
        long FreeBytes,
        long ReservedBytes,
        double? ThresholdPercent,
        long? ThresholdBytes,
        string? SopInstanceUid,
        DateTimeOffset OccurredAt);
}
