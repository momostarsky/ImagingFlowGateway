using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

public sealed class StorageRealDiskBudgetTests
{
    private const long UnitBytes = 64 * 1024;

    [Fact]
    public async Task ConcurrentReservations_RespectRealDiskBudget_AndNeverExceedBudget()
    {
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-realdisk-budget-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();

        try
        {
            var budget = UnitBytes * 3;
            var harness = CreateHarness(layout, budget);
            var tasks = Enumerable.Range(0, 6)
                .Select(index => Task.Run(
                    () => harness.Manager.TryBeginAsync(
                        $"2.25.{index}",
                        CancellationToken.None)))
                .ToArray();

            var results = await Task.WhenAll(tasks);
            var granted = results.Where(result => result.Granted).ToArray();
            var rejected = results.Where(result => !result.Granted).ToArray();

            Assert.Equal(3, granted.Length);
            Assert.Equal(3, rejected.Length);
            Assert.All(
                rejected,
                result => Assert.Equal(
                    StorageReservationManager.ReservationFailedErrorCode,
                    result.Rejection!.ErrorCode));
            Assert.Equal(budget, harness.Manager.ReservedBytes);
            Assert.Equal(budget, harness.State.ReservedBytes);
            Assert.True(harness.Manager.ReservedBytes <= budget);
            Assert.Equal(
                3,
                harness.Writer.Entries.Count(
                    entry => entry.ReasonCode == StorageReservationManager.ReservationFailedErrorCode));

            try
            {
                Assert.Equal(budget, harness.State.ReservedBytes);
            }
            finally
            {
                foreach (var result in granted)
                {
                    result.Lease!.Release();
                }
            }

            Assert.Equal(0, harness.Manager.ReservedBytes);
            Assert.Equal(0, harness.State.ReservedBytes);
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task MidWriteExhaustion_ReleasesReservation_AndCleansTempFile()
    {
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-realdisk-write-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var layout = new SpoolLayout(dataRoot);
        layout.EnsureDirectories();
        var sourcePath = Path.Combine(workRoot, "large-source.bin");

        try
        {
            await File.WriteAllBytesAsync(sourcePath, new byte[UnitBytes * 3]);
            var budget = UnitBytes * 2;
            var harness = CreateHarness(layout, budget);
            var admission = await harness.Manager.TryBeginAsync("2.25.large", CancellationToken.None);
            Assert.True(admission.Granted);
            var lease = admission.Lease!;
            var objectId = Guid.NewGuid();

            try
            {
                var exception = await Assert.ThrowsAsync<StorageCapacityException>(
                    () => harness.Storage.WriteAsync(
                        sourcePath,
                        objectId,
                        "2.25.large",
                        lease,
                        CancellationToken.None));

                Assert.Equal(StorageReservationManager.CapacityExhaustedErrorCode, exception.ErrorCode);
                Assert.Equal(budget, harness.Manager.ReservedBytes);
                Assert.Contains(
                    harness.Writer.Entries,
                    entry => entry.ReasonCode == StorageReservationManager.CapacityExhaustedErrorCode);
                Assert.False(Directory.EnumerateFiles(layout.TempPath).Any());
                var targetPath = layout.ResolvePath(SpoolLayout.GetObjectRelativePath(objectId));
                Assert.False(File.Exists(targetPath));
            }
            finally
            {
                lease.Release();
            }

            Assert.Equal(0, harness.Manager.ReservedBytes);
            Assert.Equal(0, harness.State.ReservedBytes);
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private static StorageHarness CreateHarness(SpoolLayout layout, long budget)
    {
        var probe = new FileSystemDiskCapacityProbe();
        var sample = probe.Sample(layout.SpoolPath);
        Assert.True(sample.Available, $"Disk capacity probe was unavailable: {sample.ErrorCode}");
        Assert.True(sample.FreeBytes > budget, $"Insufficient free disk space ({sample.FreeBytes} bytes) for test budget {budget}.");

        var options = new StorageOptions
        {
            MonitorIntervalSeconds = 1,
            WarningFreePercent = 100,
            CriticalFreePercent = 0.000001,
            RecoveryHysteresisPercent = 0.000001,
            MinimumFreeSpaceBytes = 0,
            EmergencyReserveBytes = sample.FreeBytes - budget,
            RecoveryBufferBytes = 0,
            InitialReservationBytes = UnitBytes,
            ReservationIncrementBytes = UnitBytes,
            ReceiveGuardChunkBytes = UnitBytes,
        };
        Assert.Empty(StorageOptionsValidator.Validate(options));

        var status = StorageProtectionStateMachine.Evaluate(
            StorageVolumeStatus.Normal,
            sample.CapacityBytes,
            sample.FreeBytes,
            options);
        Assert.True(
            status is StorageVolumeStatus.Normal or StorageVolumeStatus.Warning,
            $"Unexpected protection status for budget test: {status}");

        var state = new SpoolCapacityState();
        state.Publish(new StorageCapacitySnapshot(
            Guid.NewGuid(),
            Available: true,
            sample.CapacityBytes,
            sample.FreeBytes,
            StorageProtectionStateMachine.ComputeFreePercent(sample.CapacityBytes, sample.FreeBytes),
            sample.SpoolUsedBytes,
            ReservedBytes: 0,
            status,
            DateTimeOffset.UtcNow,
            StateChangedAt: DateTimeOffset.UtcNow,
            ErrorCode: null));
        var lockState = new SpoolVolumeLockState();
        lockState.MarkHeld();
        var writer = new RecordingEventWriter();
        var manager = new StorageReservationManager(
            new SpoolVolumeCapacityProvider(state, layout),
            state,
            lockState,
            options,
            writer,
            NullLogger<StorageReservationManager>.Instance);
        return new StorageHarness(manager, state, writer, new SpoolStorage(layout.RootPath));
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

    private sealed record StorageHarness(
        StorageReservationManager Manager,
        SpoolCapacityState State,
        RecordingEventWriter Writer,
        SpoolStorage Storage);

    private sealed class RecordingEventWriter : IStorageProtectionEventWriter
    {
        private readonly object _gate = new();

        public List<StorageProtectionEventEntry> Entries { get; } = [];

        public Task WriteAsync(StorageProtectionEventEntry entry, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                Entries.Add(entry);
            }

            return Task.CompletedTask;
        }
    }
}
