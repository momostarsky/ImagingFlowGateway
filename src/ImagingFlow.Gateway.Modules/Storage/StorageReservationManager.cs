using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Atomically reserves Spool capacity for in-flight C-STORE receptions.
/// Reservations are tracked in memory and published through the capacity state so snapshots report them.
/// </summary>
public sealed partial class StorageReservationManager : IStorageAdmissionControl
{
    public const string CriticalErrorCode = "STORAGE_PROTECTION_CRITICAL";
    public const string ReservationFailedErrorCode = "CAPACITY_RESERVATION_FAILED";
    public const string CapacityExhaustedErrorCode = "CAPACITY_EXHAUSTED";
    public const string VolumeLockNotHeldErrorCode = "VOLUME_LOCK_NOT_HELD";

    private readonly IVolumeCapacityProvider _capacityProvider;
    private readonly ISpoolCapacityState _capacityState;
    private readonly SpoolVolumeLockState _lockState;
    private readonly StorageOptions _options;
    private readonly IStorageProtectionEventWriter _eventWriter;
    private readonly ILogger<StorageReservationManager> _logger;
    private readonly object _gate = new();
    private long _outstandingReserved;

    public StorageReservationManager(
        IVolumeCapacityProvider capacityProvider,
        ISpoolCapacityState capacityState,
        SpoolVolumeLockState lockState,
        StorageOptions options,
        IStorageProtectionEventWriter eventWriter,
        ILogger<StorageReservationManager> logger)
    {
        _capacityProvider = capacityProvider ?? throw new ArgumentNullException(nameof(capacityProvider));
        _capacityState = capacityState ?? throw new ArgumentNullException(nameof(capacityState));
        _lockState = lockState ?? throw new ArgumentNullException(nameof(lockState));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _eventWriter = eventWriter ?? throw new ArgumentNullException(nameof(eventWriter));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public long ReservedBytes => Interlocked.Read(ref _outstandingReserved);

    public bool IsEnabled => _lockState.IsHeld;

    public async Task<StorageAdmissionResult> TryBeginAsync(string? sopInstanceUid, CancellationToken cancellationToken)
    {
        StorageCapacitySnapshot? snapshot;
        StorageAdmissionRejection? rejection = null;
        StorageReservationLease? lease = null;

        lock (_gate)
        {
            snapshot = _capacityProvider.Current;
            if (!_lockState.IsHeld)
            {
                rejection = new StorageAdmissionRejection(
                    StorageAdmissionRejectionReason.VolumeLockNotHeld,
                    VolumeLockNotHeldErrorCode,
                    "Storage volume lock is not held; capacity admission is disabled.");
            }
            else if (snapshot is null || !snapshot.Available)
            {
                rejection = new StorageAdmissionRejection(
                    StorageAdmissionRejectionReason.ProbeUnavailable,
                    CriticalErrorCode,
                    "Storage capacity is unavailable; reception is rejected.");
            }
            else if (!snapshot.ReceptionAllowed)
            {
                rejection = new StorageAdmissionRejection(
                    StorageAdmissionRejectionReason.StorageProtectionCritical,
                    CriticalErrorCode,
                    $"Storage protection status is {snapshot.Status}; reception is rejected.");
            }
            else
            {
                var available = EffectiveAvailableBytes(snapshot, _outstandingReserved);
                if (available < _options.InitialReservationBytes)
                {
                    rejection = new StorageAdmissionRejection(
                        StorageAdmissionRejectionReason.InsufficientCapacity,
                        ReservationFailedErrorCode,
                        $"Available capacity ({available} bytes) is below the initial reservation ({_options.InitialReservationBytes} bytes).");
                }
                else
                {
                    _outstandingReserved += _options.InitialReservationBytes;
                    _capacityState.SetReservedBytes(_outstandingReserved);
                    lease = new StorageReservationLease(this, Guid.NewGuid(), _options.InitialReservationBytes);
                }
            }
        }

        if (rejection is not null)
        {
            LogAdmissionRejected(
                _logger,
                rejection.ErrorCode,
                rejection.Reason,
                sopInstanceUid,
                snapshot?.Status,
                snapshot?.FreeBytes ?? 0,
                ReservedBytes);
            await TryWriteEventAsync(
                StorageProtectionEventType.CapacityRejected,
                rejection.ErrorCode,
                rejection.Message,
                snapshot,
                sopInstanceUid,
                cancellationToken).ConfigureAwait(false);
            return StorageAdmissionResult.Rejected(rejection);
        }

        LogReservationGranted(
            _logger,
            lease!.LeaseId,
            sopInstanceUid,
            lease.ReservedBytes,
            ReservedBytes,
            snapshot!.Status);
        return StorageAdmissionResult.Allowed(lease);
    }

    internal async Task<bool> EnsureLeaseCapacityAsync(
        StorageReservationLease lease,
        long totalWrittenBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);

        StorageAdmissionRejection? rejection = null;
        StorageCapacitySnapshot? snapshot;

        lock (_gate)
        {
            if (!lease.IsActive)
            {
                return false;
            }

            snapshot = _capacityProvider.Current;
            var reserved = lease.ReservedBytes;
            if (totalWrittenBytes > reserved)
            {
                if (snapshot is null || !snapshot.Available)
                {
                    rejection = new StorageAdmissionRejection(
                        StorageAdmissionRejectionReason.ProbeUnavailable,
                        CriticalErrorCode,
                        "Storage capacity became unavailable during reception.");
                }
                else
                {
                    var needed = totalWrittenBytes - reserved;
                    var step = _options.ReservationIncrementBytes;
                    var steps = (needed + step - 1) / step;
                    var additional = steps * step;
                    var available = EffectiveAvailableBytes(snapshot, _outstandingReserved);
                    if (available < additional)
                    {
                        rejection = new StorageAdmissionRejection(
                            StorageAdmissionRejectionReason.InsufficientCapacity,
                            CapacityExhaustedErrorCode,
                            $"Available capacity ({available} bytes) cannot cover additional reservation ({additional} bytes).");
                    }
                    else
                    {
                        _outstandingReserved += additional;
                        lease.SetReservedBytes(reserved + additional);
                        _capacityState.SetReservedBytes(_outstandingReserved);
                    }
                }
            }

            if (rejection is null)
            {
                if (totalWrittenBytes > lease.WrittenBytes)
                {
                    lease.SetWrittenBytes(totalWrittenBytes);
                }

                return true;
            }
        }

        LogAdmissionRejected(
            _logger,
            rejection.ErrorCode,
            rejection.Reason,
            sopInstanceUid: null,
            snapshot?.Status,
            snapshot?.FreeBytes ?? 0,
            ReservedBytes);
        await TryWriteEventAsync(
            StorageProtectionEventType.CapacityRejected,
            rejection.ErrorCode,
            rejection.Message,
            snapshot,
            sopInstanceUid: null,
            cancellationToken).ConfigureAwait(false);
        return false;
    }

    internal void FinalizeLease(StorageReservationLease lease, long actualBytes)
    {
        ArgumentNullException.ThrowIfNull(lease);

        long remaining;
        lock (_gate)
        {
            var reserved = lease.ReservedBytes;
            if (reserved > 0)
            {
                _outstandingReserved = Math.Max(0, _outstandingReserved - reserved);
            }

            lease.SetReservedBytes(0);
            if (actualBytes > 0)
            {
                lease.SetWrittenBytes(actualBytes);
            }

            remaining = _outstandingReserved;
            _capacityState.SetReservedBytes(remaining);
        }

        LogReservationFinalized(_logger, lease.LeaseId, actualBytes, remaining);
    }

    private long EffectiveAvailableBytes(StorageCapacitySnapshot snapshot, long outstandingReserved)
        => snapshot.FreeBytes - outstandingReserved - _options.EmergencyReserveBytes;

    private async Task TryWriteEventAsync(
        StorageProtectionEventType eventType,
        string reasonCode,
        string reasonMessage,
        StorageCapacitySnapshot? snapshot,
        string? sopInstanceUid,
        CancellationToken cancellationToken)
    {
        try
        {
            await _eventWriter.WriteAsync(
                new StorageProtectionEventEntry(
                    snapshot?.VolumeId,
                    eventType,
                    FromStatus: null,
                    ToStatus: snapshot?.Status,
                    reasonCode,
                    reasonMessage,
                    snapshot?.CapacityBytes ?? 0,
                    snapshot?.FreeBytes ?? 0,
                    ReservedBytes,
                    _options.CriticalFreePercent,
                    StorageProtectionStateMachine.CriticalFreeThresholdBytes(_options),
                    sopInstanceUid,
                    DateTimeOffset.UtcNow),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogEventWriteFailed(_logger, eventType.ToString(), reasonCode, exception);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Storage admission rejected ErrorCode={ErrorCode} Reason={Reason} SopInstanceUid={SopInstanceUid} Status={Status} FreeBytes={FreeBytes} ReservedBytes={ReservedBytes}")]
    private static partial void LogAdmissionRejected(
        ILogger logger,
        string errorCode,
        StorageAdmissionRejectionReason reason,
        string? sopInstanceUid,
        StorageVolumeStatus? status,
        long freeBytes,
        long reservedBytes);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Storage reservation granted LeaseId={LeaseId} SopInstanceUid={SopInstanceUid} ReservedBytes={ReservedBytes} OutstandingReservedBytes={OutstandingReservedBytes} Status={Status}")]
    private static partial void LogReservationGranted(
        ILogger logger,
        Guid leaseId,
        string? sopInstanceUid,
        long reservedBytes,
        long outstandingReservedBytes,
        StorageVolumeStatus status);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Storage reservation finalized LeaseId={LeaseId} ActualBytes={ActualBytes} OutstandingReservedBytes={OutstandingReservedBytes}")]
    private static partial void LogReservationFinalized(
        ILogger logger,
        Guid leaseId,
        long actualBytes,
        long outstandingReservedBytes);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Failed to write storage protection event EventType={EventType} ReasonCode={ReasonCode}")]
    private static partial void LogEventWriteFailed(ILogger logger, string eventType, string reasonCode, Exception exception);
}
