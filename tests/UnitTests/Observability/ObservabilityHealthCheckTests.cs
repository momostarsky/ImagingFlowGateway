using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Observability.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace UnitTests.Observability;

public sealed class ObservabilityHealthCheckTests
{
    private static readonly ObservabilityOptions DefaultOptions = new();

    [Fact]
    public async Task DatabaseHealthCheck_Unreachable_IsUnhealthy()
    {
        var check = new DatabaseHealthCheck(
            new StubDatabaseProbe(new DatabaseHealthProbeResult(false, false, "DATABASE_UNREACHABLE")),
            DefaultOptions);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal("DATABASE_UNREACHABLE", result.Data["errorCode"]);
    }

    [Fact]
    public async Task DatabaseHealthCheck_PendingMigrations_IsDegraded()
    {
        var check = new DatabaseHealthCheck(
            new StubDatabaseProbe(new DatabaseHealthProbeResult(true, false, "MIGRATIONS_PENDING")),
            DefaultOptions);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal("MIGRATIONS_PENDING", result.Data["errorCode"]);
    }

    [Fact]
    public async Task DatabaseHealthCheck_ConnectedAndMigrated_IsHealthy()
    {
        var check = new DatabaseHealthCheck(
            new StubDatabaseProbe(new DatabaseHealthProbeResult(true, true)),
            DefaultOptions);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task DatabaseHealthCheck_ProbeThrows_IsUnhealthy()
    {
        var check = new DatabaseHealthCheck(new StubDatabaseProbe(throws: true), DefaultOptions);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal("DATABASE_PROBE_FAILED", result.Data["errorCode"]);
    }

    [Fact]
    public async Task SpoolHealthCheck_WritableDirectory_IsHealthyAndCleansProbeFile()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ifg-spool-{Guid.NewGuid():N}");
        try
        {
            var check = new SpoolHealthCheck(root, DefaultOptions);

            var result = await check.CheckHealthAsync(new HealthCheckContext());

            Assert.Equal(HealthStatus.Healthy, result.Status);
            Assert.True(Directory.Exists(Path.Combine(root, "temp")));
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "temp")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SpoolHealthCheck_PathIsFile_IsUnhealthy()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ifg-spool-file-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(root, "not-a-directory");
        try
        {
            var check = new SpoolHealthCheck(root, DefaultOptions);

            var result = await check.CheckHealthAsync(new HealthCheckContext());

            Assert.Equal(HealthStatus.Unhealthy, result.Status);
            Assert.Equal("SPOOL_UNWRITABLE", result.Data["errorCode"]);
        }
        finally
        {
            File.Delete(root);
        }
    }

    [Fact]
    public async Task DicomListenerHealthCheck_MissingHeartbeat_IsDegraded()
    {
        var check = new DicomListenerHealthCheck(new FakeSystemSettingStore(), DefaultOptions);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal("DICOM_LISTENER_HEARTBEAT_MISSING", result.Data["errorCode"]);
    }

    [Fact]
    public async Task DicomListenerHealthCheck_InvalidHeartbeat_IsDegraded()
    {
        var store = new FakeSystemSettingStore();
        store.Seed(DicomListenerHeartbeat.SettingKey, "not-json");
        var check = new DicomListenerHealthCheck(store, DefaultOptions);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal("DICOM_LISTENER_HEARTBEAT_INVALID", result.Data["errorCode"]);
    }

    [Fact]
    public async Task DicomListenerHealthCheck_NotListening_IsDegraded()
    {
        var store = new FakeSystemSettingStore();
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        store.Seed(
            DicomListenerHeartbeat.SettingKey,
            DicomListenerHeartbeat.Serialize(new DicomListenerHeartbeatSnapshot("stopped", "127.0.0.1", 11112, "IFGW", now)));
        var check = new DicomListenerHealthCheck(store, DefaultOptions, new FixedTimeProvider(now));

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal("DICOM_LISTENER_NOT_LISTENING", result.Data["errorCode"]);
    }

    [Fact]
    public async Task DicomListenerHealthCheck_StaleHeartbeat_IsDegraded()
    {
        var store = new FakeSystemSettingStore();
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        store.Seed(
            DicomListenerHeartbeat.SettingKey,
            DicomListenerHeartbeat.Serialize(new DicomListenerHeartbeatSnapshot("listening", "127.0.0.1", 11112, "IFGW", now.AddSeconds(-31))));
        var check = new DicomListenerHealthCheck(store, DefaultOptions, new FixedTimeProvider(now));

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal("DICOM_LISTENER_HEARTBEAT_STALE", result.Data["errorCode"]);
    }

    [Fact]
    public async Task DicomListenerHealthCheck_FreshListeningHeartbeat_IsHealthy()
    {
        var store = new FakeSystemSettingStore();
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        store.Seed(
            DicomListenerHeartbeat.SettingKey,
            DicomListenerHeartbeat.Serialize(new DicomListenerHeartbeatSnapshot("listening", "127.0.0.1", 11112, "IFGW", now.AddSeconds(-5))));
        var check = new DicomListenerHealthCheck(store, DefaultOptions, new FixedTimeProvider(now));

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal(11112, result.Data["port"]);
    }

    [Fact]
    public async Task Heartbeat_RoundTripsAndRejectsInvalidPayloads()
    {
        var snapshot = new DicomListenerHeartbeatSnapshot(
            DicomListenerHeartbeat.StatusListening,
            "0.0.0.0",
            11112,
            "IFGW",
            new DateTimeOffset(2026, 12, 22, 10, 20, 30, TimeSpan.Zero));

        var raw = DicomListenerHeartbeat.Serialize(snapshot);

        Assert.True(DicomListenerHeartbeat.TryParse(raw, out var parsed));
        Assert.Equal(snapshot, parsed);
        Assert.False(DicomListenerHeartbeat.TryParse("[]", out _));
        Assert.False(DicomListenerHeartbeat.TryParse("{\"status\":\"listening\",\"port\":70000}", out _));
        Assert.False(DicomListenerHeartbeat.TryParse("{\"status\":\"listening\",\"port\":1,\"updatedAt\":\"bad\"}", out _));
    }

    private sealed class StubDatabaseProbe : IDatabaseHealthProbe
    {
        private readonly DatabaseHealthProbeResult? _result;
        private readonly bool _throws;

        public StubDatabaseProbe(DatabaseHealthProbeResult? result = null, bool throws = false)
        {
            _result = result;
            _throws = throws;
        }

        public Task<DatabaseHealthProbeResult> CheckAsync(CancellationToken cancellationToken)
        {
            if (_throws)
            {
                throw new InvalidOperationException("probe failure");
            }

            return Task.FromResult(_result!);
        }
    }
}
