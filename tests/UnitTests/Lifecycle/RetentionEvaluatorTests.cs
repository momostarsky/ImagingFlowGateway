using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Lifecycle;

namespace ImagingFlow.Gateway.UnitTests.Lifecycle;

public sealed class RetentionEvaluatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Evaluate_Retains_WhenLocalStorageIsNotPersisted()
    {
        var facts = Fact(status: LocalStorageStatus.Missing, hasVerifiedArchive: true);

        var decision = RetentionEvaluator.Evaluate(facts, Policy(), Now);

        Assert.Equal(RetentionDecisionKind.Retain, decision.Kind);
        Assert.Equal(RetentionReasonCodes.LocalNotPersisted, decision.ReasonCode);
    }

    [Theory]
    [InlineData(TransferJobStatus.Pending)]
    [InlineData(TransferJobStatus.InProgress)]
    [InlineData(TransferJobStatus.RetryWait)]
    [InlineData(TransferJobStatus.Cancelled)]
    public void Evaluate_Retains_WhenTransferIncomplete(TransferJobStatus status)
    {
        var facts = Fact(transfers: [status, TransferJobStatus.Delivered]);

        var decision = RetentionEvaluator.Evaluate(facts, Policy(), Now);

        Assert.Equal(RetentionDecisionKind.Retain, decision.Kind);
        Assert.Equal(RetentionReasonCodes.TransferIncomplete, decision.ReasonCode);
    }

    [Fact]
    public void Evaluate_Retains_WhenNoTransferJobs()
    {
        var facts = Fact(transfers: []);

        var decision = RetentionEvaluator.Evaluate(facts, Policy(), Now);

        Assert.Equal(RetentionDecisionKind.Retain, decision.Kind);
        Assert.Equal(RetentionReasonCodes.TransferIncomplete, decision.ReasonCode);
    }

    [Fact]
    public void Evaluate_Retains_WhenAnyTransferFailed()
    {
        var facts = Fact(transfers: [TransferJobStatus.Delivered, TransferJobStatus.Failed]);

        var decision = RetentionEvaluator.Evaluate(facts, Policy(), Now);

        Assert.Equal(RetentionDecisionKind.Retain, decision.Kind);
        Assert.Equal(RetentionReasonCodes.TransferFailed, decision.ReasonCode);
    }

    [Fact]
    public void Evaluate_Retains_WhenRetentionNotReached()
    {
        var facts = Fact(createdAt: Now.AddDays(-10));

        var decision = RetentionEvaluator.Evaluate(facts, Policy(retentionDays: 90), Now);

        Assert.Equal(RetentionDecisionKind.Retain, decision.Kind);
        Assert.Equal(RetentionReasonCodes.RetentionNotReached, decision.ReasonCode);
    }

    [Fact]
    public void Evaluate_Retains_WhenCreatedAtMissing()
    {
        var facts = Fact() with { LocalCreatedAt = null };

        var decision = RetentionEvaluator.Evaluate(facts, Policy(), Now);

        Assert.Equal(RetentionDecisionKind.Retain, decision.Kind);
        Assert.Equal(RetentionReasonCodes.RetentionNotReached, decision.ReasonCode);
    }

    [Fact]
    public void Evaluate_Candidate_WhenExactlyAtRetentionBoundary_AndVerifiedArchive()
    {
        var facts = Fact(createdAt: Now.AddDays(-90), hasVerifiedArchive: true);

        var decision = RetentionEvaluator.Evaluate(facts, Policy(retentionDays: 90), Now);

        Assert.Equal(RetentionDecisionKind.Candidate, decision.Kind);
        Assert.Equal(RetentionReasonCodes.Candidate, decision.ReasonCode);
        Assert.True(decision.IsCandidate);
        Assert.False(decision.IsHighRiskCandidate);
    }

    [Fact]
    public void Evaluate_Retains_WhenOneSecondBeforeRetentionBoundary()
    {
        var facts = Fact(createdAt: Now.AddDays(-90).AddSeconds(1), hasVerifiedArchive: true);

        var decision = RetentionEvaluator.Evaluate(facts, Policy(retentionDays: 90), Now);

        Assert.Equal(RetentionDecisionKind.Retain, decision.Kind);
        Assert.Equal(RetentionReasonCodes.RetentionNotReached, decision.ReasonCode);
    }

    [Fact]
    public void Evaluate_Retains_WhenNoVerifiedArchive_AndHighRiskDisallowed()
    {
        var facts = Fact(createdAt: Now.AddDays(-100), hasVerifiedArchive: false);

        var decision = RetentionEvaluator.Evaluate(facts, Policy(allowCleanupWithoutArchive: false), Now);

        Assert.Equal(RetentionDecisionKind.Retain, decision.Kind);
        Assert.Equal(RetentionReasonCodes.NoVerifiedArchive, decision.ReasonCode);
        Assert.False(decision.IsCandidate);
    }

    [Fact]
    public void Evaluate_MarksHighRiskCandidate_WhenNoVerifiedArchive_AndHighRiskAllowed()
    {
        var facts = Fact(createdAt: Now.AddDays(-100), hasVerifiedArchive: false);

        var decision = RetentionEvaluator.Evaluate(facts, Policy(allowCleanupWithoutArchive: true), Now);

        Assert.Equal(RetentionDecisionKind.HighRiskCandidate, decision.Kind);
        Assert.Equal(RetentionReasonCodes.HighRiskNoArchive, decision.ReasonCode);
        Assert.True(decision.IsCandidate);
        Assert.True(decision.IsHighRiskCandidate);
    }

    [Fact]
    public void Evaluate_Retains_WhenCreatedAtInFuture()
    {
        var facts = Fact(createdAt: Now.AddDays(1), hasVerifiedArchive: true);

        var decision = RetentionEvaluator.Evaluate(facts, Policy(), Now);

        Assert.Equal(RetentionDecisionKind.Retain, decision.Kind);
        Assert.Equal(RetentionReasonCodes.RetentionNotReached, decision.ReasonCode);
    }

    private static CleanupObjectFacts Fact(
        LocalStorageStatus status = LocalStorageStatus.Persisted,
        DateTimeOffset? createdAt = null,
        IReadOnlyList<TransferJobStatus>? transfers = null,
        bool hasVerifiedArchive = true)
        => new(
            Guid.NewGuid(),
            "1.2.840.10008.5.1.4.1.1.7",
            1024,
            status,
            createdAt ?? Now.AddDays(-100),
            transfers ?? [TransferJobStatus.Delivered],
            hasVerifiedArchive);

    private static StoragePolicySnapshot Policy(
        int retentionDays = 90,
        bool allowCleanupWithoutArchive = false)
        => new(retentionDays, null, null, CleanupEnabled: true, allowCleanupWithoutArchive);
}
