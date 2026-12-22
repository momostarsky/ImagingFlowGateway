using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.Core.Contracts;

public static class JobLeaseLimits
{
    public const int MaxLeaseOwnerLength = 200;
    public const int MaxActorLength = 200;
}

public sealed record JobLeaseClaim(
    TransferJobClaim Job,
    string LeaseOwner,
    DateTimeOffset AcquiredAt,
    DateTimeOffset ExpiresAt);

public interface IJobLeaseStore
{
    Task<JobLeaseClaim?> TryClaimNextAsync(
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken);

    Task<bool> TryRenewAsync(
        Guid jobId,
        string leaseOwner,
        DateTimeOffset now,
        DateTimeOffset leaseExpiresAt,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<Guid>> ReclaimExpiredAsync(
        DateTimeOffset now,
        string actor,
        CancellationToken cancellationToken);
}
