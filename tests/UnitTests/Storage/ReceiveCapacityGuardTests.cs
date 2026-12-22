using FellowOakDicom.Network;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.UnitTests.Storage;

public sealed class ReceiveCapacityGuardTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "ifgw-guard");

    [Fact]
    public void Check_Allows_WhenFreeBytesAboveThreshold()
    {
        var guard = CreateGuard(
            new StorageOptions { MinimumFreeSpaceBytes = 0, EmergencyReserveBytes = 100 },
            new DiskCapacitySample(true, 1_000, 500, 100, null));

        var check = guard.Check();

        Assert.True(check.Allowed);
        Assert.Null(check.ErrorCode);
        Assert.Equal(500, check.FreeBytes);
        Assert.Equal(100, check.ThresholdBytes);
    }

    [Fact]
    public void Check_Rejects_WhenFreeBytesReachEmergencyReserve()
    {
        var guard = CreateGuard(
            new StorageOptions { MinimumFreeSpaceBytes = 50, EmergencyReserveBytes = 100 },
            new DiskCapacitySample(true, 1_000, 150, 100, null));

        var check = guard.Check();

        Assert.False(check.Allowed);
        Assert.Equal(ReceiveCapacityGuard.CapacityExhaustedErrorCode, check.ErrorCode);
        Assert.Equal(150, check.ThresholdBytes);
    }

    [Fact]
    public void Check_Rejects_WhenProbeUnavailable()
    {
        var guard = CreateGuard(
            new StorageOptions { MinimumFreeSpaceBytes = 0, EmergencyReserveBytes = 100 },
            new DiskCapacitySample(false, 0, 0, 0, "CAPACITY_PROBE_FAILED"));

        var check = guard.Check();

        Assert.False(check.Allowed);
        Assert.Equal("CAPACITY_PROBE_FAILED", check.ErrorCode);
    }

    [Fact]
    public async Task ReportAbortAsync_WritesReceiveAbortedEvent()
    {
        var events = new FakeEventWriter();
        var guard = CreateGuard(
            new StorageOptions { MinimumFreeSpaceBytes = 0, EmergencyReserveBytes = 100 },
            new DiskCapacitySample(true, 1_000, 50, 100, null),
            events);
        var check = new ReceiveCapacityCheck(
            false,
            ReceiveCapacityGuard.CapacityExhaustedErrorCode,
            "reserve breached",
            FreeBytes: 50,
            ThresholdBytes: 100);

        await guard.ReportAbortAsync(check, CancellationToken.None);

        var entry = Assert.Single(events.Entries);
        Assert.Equal(StorageProtectionEventType.ReceiveAborted, entry.EventType);
        Assert.Equal(ReceiveCapacityGuard.CapacityExhaustedErrorCode, entry.ReasonCode);
        Assert.Equal("reserve breached", entry.ReasonMessage);
        Assert.Equal(50, entry.FreeBytes);
        Assert.Equal(100, entry.ThresholdBytes);
    }

    [Fact]
    public async Task CapacityGuardNetworkStream_PassesBytes_WhenGuardAllows()
    {
        var guard = new FakeGuard(new ReceiveCapacityCheck(true, null, null, 500, 100));
        var inner = new FakeNetworkStream([1, 2, 3, 4, 5, 6, 7, 8]);
        var stream = new CapacityGuardNetworkStream(inner, guard, checkChunkBytes: 4);
        var buffer = new byte[8];

        var read = await stream.AsStream().ReadAsync(buffer, CancellationToken.None);

        Assert.Equal(8, read);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], buffer);
        Assert.Equal(1, guard.CheckCount);
        Assert.Null(stream.AbortReasonCode);
    }

    [Fact]
    public async Task CapacityGuardNetworkStream_ThrowsAndReportsAbort_WhenGuardRejects()
    {
        var guard = new FakeGuard(new ReceiveCapacityCheck(
            false,
            ReceiveCapacityGuard.CapacityExhaustedErrorCode,
            "reserve breached",
            50,
            100));
        var inner = new FakeNetworkStream([1, 2, 3, 4, 5, 6, 7, 8]);
        var stream = new CapacityGuardNetworkStream(inner, guard, checkChunkBytes: 4);
        var buffer = new byte[8];

        var exception = await Assert.ThrowsAsync<IOException>(async () =>
        {
            _ = await stream.AsStream().ReadAsync(buffer, CancellationToken.None);
        });

        Assert.Contains(ReceiveCapacityGuard.CapacityExhaustedErrorCode, exception.Message);
        Assert.Equal(ReceiveCapacityGuard.CapacityExhaustedErrorCode, stream.AbortReasonCode);
        Assert.Equal(1, guard.ReportCount);
        Assert.Same(guard.LastAbortCheck, guard.LastCheck);
    }

    [Fact]
    public async Task CapacityGuardNetworkStream_SyncRead_ChecksAndThrows()
    {
        var guard = new FakeGuard(new ReceiveCapacityCheck(
            false,
            ReceiveCapacityGuard.CapacityExhaustedErrorCode,
            "reserve breached",
            50,
            100));
        var inner = new FakeNetworkStream([1, 2, 3, 4]);
        var stream = new CapacityGuardNetworkStream(inner, guard, checkChunkBytes: 2);
        var buffer = new byte[4];

        Assert.Throws<IOException>(() => stream.AsStream().Read(buffer, 0, 4));
        Assert.Equal(1, guard.ReportCount);
    }

    private static ReceiveCapacityGuard CreateGuard(
        StorageOptions options,
        DiskCapacitySample sample,
        FakeEventWriter? events = null)
    {
        var state = new SpoolCapacityState();
        state.Publish(new StorageCapacitySnapshot(
            Guid.NewGuid(),
            true,
            1_000,
            sample.FreeBytes,
            sample.CapacityBytes > 0 ? sample.FreeBytes * 100d / sample.CapacityBytes : 0,
            sample.SpoolUsedBytes,
            0,
            StorageVolumeStatus.Normal,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            ErrorCode: null));
        return new ReceiveCapacityGuard(
            new FakeProbe(sample),
            new SpoolLayout(Root),
            options,
            state,
            events ?? new FakeEventWriter(),
            NullLogger<ReceiveCapacityGuard>.Instance);
    }

    private sealed class FakeProbe : IDiskCapacityProbe
    {
        private readonly DiskCapacitySample _sample;

        public FakeProbe(DiskCapacitySample sample) => _sample = sample;

        public DiskCapacitySample Sample(string spoolPath) => _sample;
    }

    private sealed class FakeEventWriter : IStorageProtectionEventWriter
    {
        public List<StorageProtectionEventEntry> Entries { get; } = [];

        public Task WriteAsync(StorageProtectionEventEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGuard : IReceiveCapacityGuard
    {
        private readonly ReceiveCapacityCheck _result;

        public FakeGuard(ReceiveCapacityCheck result) => _result = result;

        public int CheckCount { get; private set; }

        public int ReportCount { get; private set; }

        public ReceiveCapacityCheck? LastCheck { get; private set; }

        public ReceiveCapacityCheck? LastAbortCheck { get; private set; }

        public ReceiveCapacityCheck Check()
        {
            CheckCount++;
            LastCheck = _result;
            return _result;
        }

        public Task ReportAbortAsync(ReceiveCapacityCheck check, CancellationToken cancellationToken)
        {
            ReportCount++;
            LastAbortCheck = check;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeNetworkStream : INetworkStream
    {
        private readonly MemoryStream _stream;

        public FakeNetworkStream(byte[] data)
        {
            _stream = new MemoryStream(data);
        }

        public string RemoteHost => "127.0.0.1";

        public string LocalHost => "127.0.0.1";

        public int RemotePort => 11112;

        public int LocalPort => 11112;

        public Stream AsStream() => _stream;

        public void Dispose() => _stream.Dispose();
    }
}
