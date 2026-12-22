using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Jobs;

/// <summary>
/// Options for queue scheduler workers, lease duration, renewal, and poll cadence.
/// </summary>
public sealed class QueueSchedulerOptions
{
    public const int DefaultWorkerCount = 2;
    public const int MaxWorkerCount = DeliveryOptionsValidator.MaxWorkerCount;

    public int WorkerCount { get; set; } = DefaultWorkerCount;

    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan LeaseRenewInterval { get; set; } = TimeSpan.FromSeconds(20);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (WorkerCount is < 1 or > MaxWorkerCount)
        {
            errors.Add($"WorkerCount must be between 1 and {MaxWorkerCount}.");
        }

        if (LeaseDuration <= TimeSpan.Zero)
        {
            errors.Add("LeaseDuration must be greater than zero.");
        }

        if (LeaseRenewInterval <= TimeSpan.Zero)
        {
            errors.Add("LeaseRenewInterval must be greater than zero.");
        }
        else if (LeaseDuration > TimeSpan.Zero && LeaseRenewInterval >= LeaseDuration)
        {
            errors.Add("LeaseRenewInterval must be less than LeaseDuration.");
        }

        if (PollInterval <= TimeSpan.Zero)
        {
            errors.Add("PollInterval must be greater than zero.");
        }

        return errors;
    }
}

/// <summary>
/// Generates bounded, unique worker identities for lease ownership.
/// </summary>
public static class QueueWorkerIdentity
{
    public static string CreateInstanceId()
        => $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    public static string CreateWorkerId(string instanceId, int workerIndex)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new ArgumentException("Instance id must not be empty.", nameof(instanceId));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(workerIndex);

        var suffix = $":w{workerIndex}";
        var maxPrefixLength = JobLeaseLimits.MaxLeaseOwnerLength - suffix.Length;
        var prefix = instanceId.Trim();
        if (prefix.Length > maxPrefixLength)
        {
            prefix = prefix[..maxPrefixLength];
        }

        return prefix + suffix;
    }
}

/// <summary>
/// Coordinates atomic job claims, lease renewals, and expired lease reclamation.
/// </summary>
public sealed class QueueScheduler
{
    public const string ReclaimActor = "QUEUE_SCHEDULER";

    private readonly IJobLeaseStore _leaseStore;
    private readonly QueueSchedulerOptions _options;
    private readonly TimeProvider _timeProvider;

    public QueueScheduler(
        IJobLeaseStore leaseStore,
        QueueSchedulerOptions options,
        TimeProvider timeProvider)
    {
        _leaseStore = leaseStore ?? throw new ArgumentNullException(nameof(leaseStore));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        var errors = options.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException(
                $"Invalid queue scheduler options: {string.Join(" ", errors)}",
                nameof(options));
        }
    }

    public int WorkerCount => _options.WorkerCount;

    public TimeSpan LeaseDuration => _options.LeaseDuration;

    public TimeSpan LeaseRenewInterval => _options.LeaseRenewInterval;

    public TimeSpan PollInterval => _options.PollInterval;

    public Task<JobLeaseClaim?> TryClaimNextAsync(string workerId, CancellationToken cancellationToken)
        => _leaseStore.TryClaimNextAsync(
            workerId,
            _timeProvider.GetUtcNow(),
            _options.LeaseDuration,
            cancellationToken);

    public Task<bool> TryRenewAsync(Guid jobId, string leaseOwner, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        return _leaseStore.TryRenewAsync(
            jobId,
            leaseOwner,
            now,
            now + _options.LeaseDuration,
            cancellationToken);
    }

    public Task<IReadOnlyList<Guid>> ReclaimExpiredAsync(CancellationToken cancellationToken)
        => _leaseStore.ReclaimExpiredAsync(
            _timeProvider.GetUtcNow(),
            ReclaimActor,
            cancellationToken);

    public bool IsLeaseExpired(JobLeaseClaim lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        return _timeProvider.GetUtcNow() >= lease.ExpiresAt;
    }
}
