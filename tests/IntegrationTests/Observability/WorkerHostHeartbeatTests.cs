using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.WorkerHost;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.IntegrationTests.Observability;

/// <summary>
/// 验证 WorkerHost 将 DICOM 监听状态写入 worker.dicom_listener 并周期刷新心跳。
/// </summary>
public sealed class WorkerHostHeartbeatTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ReportListeningAndStopped_WritesHeartbeatPayload()
    {
        var clock = new FixedTimeProvider(Start);
        var store = new FakeSettingStore();
        var service = CreateService(store, clock);

        await service.ReportListeningAsync(CancellationToken.None);

        var listeningPayload = Assert.Single(store.Writes).Value;
        Assert.True(DicomListenerHeartbeat.TryParse(listeningPayload, out var listening));
        Assert.Equal(DicomListenerHeartbeat.StatusListening, listening.Status);
        Assert.Equal("127.0.0.1", listening.ListenIpAddress);
        Assert.Equal(11112, listening.Port);
        Assert.Equal("GWTEST", listening.AeTitle);
        Assert.Equal(Start, listening.UpdatedAt);
        Assert.Equal(Start, store.LastUpdatedAt);

        var stoppedAt = Start.AddSeconds(12);
        clock.Set(stoppedAt);
        await service.ReportStoppedAsync(CancellationToken.None);

        Assert.Equal(2, store.Writes.Count);
        Assert.All(store.Writes, write => Assert.Equal(DicomListenerHeartbeat.SettingKey, write.Key));
        Assert.True(DicomListenerHeartbeat.TryParse(store.Writes[1].Value, out var stopped));
        Assert.Equal(DicomListenerHeartbeat.StatusStopped, stopped.Status);
        Assert.Equal(stoppedAt, stopped.UpdatedAt);
        Assert.Equal(stoppedAt, store.LastUpdatedAt);
    }

    [Fact]
    public async Task RunningService_PeriodicallyRefreshesHeartbeat()
    {
        var clock = new FixedTimeProvider(Start);
        var store = new FakeSettingStore();
        var service = CreateService(store, clock, intervalSeconds: 1);

        await service.ReportListeningAsync(CancellationToken.None);
        await service.StartAsync(CancellationToken.None);
        try
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(8);
            while (store.Writes.Count < 2 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }

            Assert.True(
                store.Writes.Count >= 2,
                $"Expected periodic heartbeat writes, got {store.Writes.Count}.");
            foreach (var write in store.Writes)
            {
                Assert.Equal(DicomListenerHeartbeat.SettingKey, write.Key);
                Assert.True(DicomListenerHeartbeat.TryParse(write.Value, out var snapshot));
                Assert.Equal(DicomListenerHeartbeat.StatusListening, snapshot.Status);
            }
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task PersistFailure_IsSwallowed()
    {
        var store = new FakeSettingStore { Failure = new InvalidOperationException("database offline") };
        var service = CreateService(store, new FixedTimeProvider(Start));

        await service.ReportListeningAsync(CancellationToken.None);
        await service.ReportStoppedAsync(CancellationToken.None);

        Assert.Equal(2, store.Writes.Count);
    }

    private static DicomListenerHeartbeatService CreateService(
        FakeSettingStore store,
        TimeProvider clock,
        int intervalSeconds = 10)
        => new(
            store,
            new DicomOptions
            {
                ListenIpAddress = "127.0.0.1",
                ListenPort = 11112,
                AeTitle = "GWTEST",
            },
            new ObservabilityOptions { DicomListenerHeartbeatIntervalSeconds = intervalSeconds },
            NullLogger<DicomListenerHeartbeatService>.Instance,
            clock);

    private sealed class FakeSettingStore : ISystemSettingStore
    {
        private readonly object _gate = new();

        public List<(string Key, string Value)> Writes { get; } = [];

        public DateTimeOffset? LastUpdatedAt { get; private set; }

        public Exception? Failure { get; init; }

        public Task<string?> GetAsync(string key, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                for (var i = Writes.Count - 1; i >= 0; i--)
                {
                    if (Writes[i].Key == key)
                    {
                        return Task.FromResult<string?>(Writes[i].Value);
                    }
                }
            }

            return Task.FromResult<string?>(null);
        }

        public Task SetAsync(string key, string value, DateTimeOffset updatedAt, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                Writes.Add((key, value));
                LastUpdatedAt = updatedAt;
            }

            if (Failure is not null)
            {
                return Task.FromException(Failure);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Set(DateTimeOffset value) => _now = value;
    }
}
