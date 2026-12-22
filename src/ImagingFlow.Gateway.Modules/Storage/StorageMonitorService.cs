using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Periodically samples spool capacity, evaluates the protection state machine, publishes the
/// in-memory snapshot, persists volume snapshots, and writes state change events.
/// </summary>
public sealed partial class StorageMonitorService : BackgroundService
{
    public const string StateTransitionReasonCode = "CAPACITY_THRESHOLD_TRANSITION";
    public const string ProbeFailedReasonCode = "CAPACITY_PROBE_FAILED";

    private readonly StorageOptions _options;
    private readonly SpoolLayout _layout;
    private readonly IDiskCapacityProbe _probe;
    private readonly ISpoolCapacityState _state;
    private readonly IStorageVolumeStore _volumeStore;
    private readonly IStorageProtectionEventWriter _eventWriter;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<StorageMonitorService> _logger;
    private readonly SemaphoreSlim _sampleGate = new(1, 1);
    private Guid? _volumeId;

    public StorageMonitorService(
        StorageOptions options,
        SpoolLayout layout,
        IDiskCapacityProbe probe,
        ISpoolCapacityState state,
        IStorageVolumeStore volumeStore,
        IStorageProtectionEventWriter eventWriter,
        ILogger<StorageMonitorService> logger,
        TimeProvider? timeProvider = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _volumeStore = volumeStore ?? throw new ArgumentNullException(nameof(volumeStore));
        _eventWriter = eventWriter ?? throw new ArgumentNullException(nameof(eventWriter));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        var volume = await _volumeStore
            .EnsureVolumeAsync(_layout.SpoolPath, cancellationToken)
            .ConfigureAwait(false);
        _volumeId = volume.Id;

        await SampleOnceAsync(cancellationToken).ConfigureAwait(false);
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(_options.MonitorIntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, _timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await SampleOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogSampleFailed(_logger, exception.Message);
            }
        }
    }

    public async Task<StorageCapacitySnapshot> SampleOnceAsync(CancellationToken cancellationToken)
    {
        await _sampleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await SampleOnceCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sampleGate.Release();
        }
    }

    private async Task<StorageCapacitySnapshot> SampleOnceCoreAsync(CancellationToken cancellationToken)
    {
        var previous = _state.Current;
        var now = _timeProvider.GetUtcNow();
        var sample = _probe.Sample(_layout.SpoolPath);

        StorageCapacitySnapshot snapshot;
        if (!sample.Available)
        {
            snapshot = new StorageCapacitySnapshot(
                _volumeId,
                Available: false,
                CapacityBytes: 0,
                FreeBytes: 0,
                FreePercent: 0,
                SpoolUsedBytes: 0,
                ReservedBytes: _state.ReservedBytes,
                StorageVolumeStatus.Offline,
                now,
                previous?.Status == StorageVolumeStatus.Offline ? previous.StateChangedAt : now,
                sample.ErrorCode ?? ProbeFailedReasonCode);
        }
        else
        {
            var freePercent = StorageProtectionStateMachine.ComputeFreePercent(sample.CapacityBytes, sample.FreeBytes);
            var baseline = previous?.Status ?? StorageVolumeStatus.Normal;
            var status = StorageProtectionStateMachine.Evaluate(
                baseline,
                sample.CapacityBytes,
                sample.FreeBytes,
                _options);
            var stateChangedAt = previous is not null && previous.Status != status
                ? now
                : previous?.StateChangedAt;

            snapshot = new StorageCapacitySnapshot(
                _volumeId,
                Available: true,
                sample.CapacityBytes,
                sample.FreeBytes,
                freePercent,
                sample.SpoolUsedBytes,
                _state.ReservedBytes,
                status,
                now,
                stateChangedAt,
                null);
        }

        _state.Publish(snapshot);

        if (_volumeId.HasValue)
        {
            try
            {
                await _volumeStore.UpdateSnapshotAsync(
                    _volumeId.Value,
                    snapshot.CapacityBytes,
                    snapshot.FreeBytes,
                    snapshot.SpoolUsedBytes,
                    snapshot.ReservedBytes,
                    snapshot.Status,
                    snapshot.CheckedAt,
                    snapshot.StateChangedAt,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogSnapshotPersistFailed(_logger, exception.Message);
            }
        }

        if (previous is not null && previous.Status != snapshot.Status)
        {
            await WriteStateChangedEventAsync(previous.Status, snapshot, cancellationToken).ConfigureAwait(false);
        }

        return snapshot;
    }

    private async Task WriteStateChangedEventAsync(
        StorageVolumeStatus fromStatus,
        StorageCapacitySnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var isOffline = snapshot.Status == StorageVolumeStatus.Offline;
        var thresholdPercent = isOffline
            ? (double?)null
            : snapshot.Status switch
            {
                StorageVolumeStatus.Critical => _options.CriticalFreePercent,
                StorageVolumeStatus.Warning => _options.WarningFreePercent,
                StorageVolumeStatus.Recovery => _options.CriticalFreePercent + _options.RecoveryHysteresisPercent,
                _ => null,
            };
        var thresholdBytes = isOffline
            ? (long?)null
            : snapshot.Status switch
            {
                StorageVolumeStatus.Recovery => StorageProtectionStateMachine.RecoveryFreeThresholdBytes(_options),
                _ => StorageProtectionStateMachine.CriticalFreeThresholdBytes(_options),
            };

        await _eventWriter.WriteAsync(
            new StorageProtectionEventEntry(
                snapshot.VolumeId,
                StorageProtectionEventType.StateChanged,
                fromStatus,
                snapshot.Status,
                ReasonCode: isOffline ? ProbeFailedReasonCode : StateTransitionReasonCode,
                ReasonMessage: $"Storage protection state changed from {fromStatus} to {snapshot.Status} (free {snapshot.FreePercent:F2}%).",
                snapshot.CapacityBytes,
                snapshot.FreeBytes,
                snapshot.ReservedBytes,
                thresholdPercent,
                thresholdBytes,
                SopInstanceUid: null,
                snapshot.CheckedAt),
            cancellationToken).ConfigureAwait(false);

        LogStateChanged(_logger, fromStatus, snapshot.Status, snapshot.FreePercent);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Storage protection state changed From={FromStatus} To={ToStatus} FreePercent={FreePercent}")]
    private static partial void LogStateChanged(
        ILogger logger,
        StorageVolumeStatus fromStatus,
        StorageVolumeStatus toStatus,
        double freePercent);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Storage capacity sampling failed: {ErrorMessage}")]
    private static partial void LogSampleFailed(ILogger logger, string errorMessage);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to persist storage volume snapshot: {ErrorMessage}")]
    private static partial void LogSnapshotPersistFailed(ILogger logger, string errorMessage);
}
