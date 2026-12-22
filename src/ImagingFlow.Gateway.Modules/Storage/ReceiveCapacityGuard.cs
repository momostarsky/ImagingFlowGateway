using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Re-samples disk capacity during C-STORE reception and aborts when the emergency reserve would be breached.
/// </summary>
public sealed partial class ReceiveCapacityGuard : IReceiveCapacityGuard
{
    public const string CapacityExhaustedErrorCode = "CAPACITY_EXHAUSTED";
    public const string ProbeFailedErrorCode = "CAPACITY_PROBE_FAILED";

    private readonly IDiskCapacityProbe _probe;
    private readonly SpoolLayout _layout;
    private readonly StorageOptions _options;
    private readonly ISpoolCapacityState _capacityState;
    private readonly IStorageProtectionEventWriter _eventWriter;
    private readonly ILogger<ReceiveCapacityGuard> _logger;

    public ReceiveCapacityGuard(
        IDiskCapacityProbe probe,
        SpoolLayout layout,
        StorageOptions options,
        ISpoolCapacityState capacityState,
        IStorageProtectionEventWriter eventWriter,
        ILogger<ReceiveCapacityGuard> logger)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _capacityState = capacityState ?? throw new ArgumentNullException(nameof(capacityState));
        _eventWriter = eventWriter ?? throw new ArgumentNullException(nameof(eventWriter));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public ReceiveCapacityCheck Check()
    {
        var sample = _probe.Sample(_layout.SpoolPath);
        var thresholdBytes = StorageProtectionStateMachine.CriticalFreeThresholdBytes(_options);

        if (!sample.Available)
        {
            return new ReceiveCapacityCheck(
                false,
                sample.ErrorCode ?? ProbeFailedErrorCode,
                "Storage capacity probe failed during reception.",
                FreeBytes: 0,
                thresholdBytes);
        }

        if (sample.FreeBytes <= thresholdBytes)
        {
            return new ReceiveCapacityCheck(
                false,
                CapacityExhaustedErrorCode,
                $"Free bytes ({sample.FreeBytes}) reached the storage emergency reserve threshold ({thresholdBytes}).",
                sample.FreeBytes,
                thresholdBytes);
        }

        return new ReceiveCapacityCheck(true, null, null, sample.FreeBytes, thresholdBytes);
    }

    public async Task ReportAbortAsync(ReceiveCapacityCheck check, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(check);
        LogReceiveAborted(_logger, check.ErrorCode, check.FreeBytes, check.ThresholdBytes, _capacityState.ReservedBytes);

        var snapshot = _capacityState.Current;
        try
        {
            await _eventWriter.WriteAsync(
                new StorageProtectionEventEntry(
                    snapshot?.VolumeId,
                    StorageProtectionEventType.ReceiveAborted,
                    FromStatus: snapshot?.Status,
                    ToStatus: snapshot?.Status,
                    check.ErrorCode,
                    check.ErrorMessage,
                    snapshot?.CapacityBytes ?? 0,
                    check.FreeBytes,
                    _capacityState.ReservedBytes,
                    _options.CriticalFreePercent,
                    check.ThresholdBytes,
                    SopInstanceUid: null,
                    DateTimeOffset.UtcNow),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogEventWriteFailed(_logger, check.ErrorCode, exception);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Receive aborted by capacity guard ErrorCode={ErrorCode} FreeBytes={FreeBytes} ThresholdBytes={ThresholdBytes} ReservedBytes={ReservedBytes}")]
    private static partial void LogReceiveAborted(ILogger logger, string? errorCode, long freeBytes, long thresholdBytes, long reservedBytes);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Failed to write receive abort protection event ErrorCode={ErrorCode}")]
    private static partial void LogEventWriteFailed(ILogger logger, string? errorCode, Exception exception);
}
