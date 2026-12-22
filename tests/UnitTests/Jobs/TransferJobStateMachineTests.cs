using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Jobs;

namespace ImagingFlow.Gateway.UnitTests.Jobs;

public sealed class TransferJobStateMachineTests
{
    private static readonly (TransferJobStatus From, TransferJobStatus To)[] AllowedTransitions =
    [
        (TransferJobStatus.Pending, TransferJobStatus.InProgress),
        (TransferJobStatus.Pending, TransferJobStatus.Cancelled),
        (TransferJobStatus.InProgress, TransferJobStatus.Delivered),
        (TransferJobStatus.InProgress, TransferJobStatus.RetryWait),
        (TransferJobStatus.InProgress, TransferJobStatus.Failed),
        (TransferJobStatus.InProgress, TransferJobStatus.Unknown),
        (TransferJobStatus.InProgress, TransferJobStatus.DeadLetter),
        (TransferJobStatus.InProgress, TransferJobStatus.Pending),
        (TransferJobStatus.RetryWait, TransferJobStatus.InProgress),
        (TransferJobStatus.RetryWait, TransferJobStatus.Cancelled),
        (TransferJobStatus.RetryWait, TransferJobStatus.DeadLetter),
        (TransferJobStatus.Unknown, TransferJobStatus.RetryWait),
        (TransferJobStatus.Unknown, TransferJobStatus.Delivered),
        (TransferJobStatus.Unknown, TransferJobStatus.Failed),
        (TransferJobStatus.Failed, TransferJobStatus.Pending),
        (TransferJobStatus.DeadLetter, TransferJobStatus.Pending),
    ];

    [Fact]
    public void CanTransition_MatchesFullMatrix()
    {
        var statuses = Enum.GetValues<TransferJobStatus>();
        foreach (var fromStatus in statuses)
        {
            foreach (var toStatus in statuses)
            {
                var expected = AllowedTransitions.Contains((fromStatus, toStatus));
                Assert.Equal(expected, TransferJobStateMachine.CanTransition(fromStatus, toStatus));
            }
        }
    }

    [Theory]
    [InlineData(TransferJobStatus.Delivered, true)]
    [InlineData(TransferJobStatus.Cancelled, true)]
    [InlineData(TransferJobStatus.Pending, false)]
    [InlineData(TransferJobStatus.InProgress, false)]
    [InlineData(TransferJobStatus.RetryWait, false)]
    [InlineData(TransferJobStatus.Failed, false)]
    [InlineData(TransferJobStatus.Unknown, false)]
    [InlineData(TransferJobStatus.DeadLetter, false)]
    public void IsTerminal_ReturnsExpectedValue(TransferJobStatus status, bool expected)
    {
        Assert.Equal(expected, TransferJobStateMachine.IsTerminal(status));
    }

    [Fact]
    public void GetAllowedTargets_MatchesMatrix()
    {
        foreach (var status in Enum.GetValues<TransferJobStatus>())
        {
            var expected = AllowedTransitions
                .Where(item => item.From == status)
                .Select(item => item.To)
                .ToArray();
            var actual = TransferJobStateMachine.GetAllowedTargets(status);

            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void DeadLetter_OnlyAllowsManualReplayToPending()
    {
        Assert.True(TransferJobStateMachine.CanTransition(TransferJobStatus.InProgress, TransferJobStatus.DeadLetter));
        Assert.True(TransferJobStateMachine.CanTransition(TransferJobStatus.RetryWait, TransferJobStatus.DeadLetter));
        Assert.True(TransferJobStateMachine.CanTransition(TransferJobStatus.DeadLetter, TransferJobStatus.Pending));

        Assert.False(TransferJobStateMachine.CanTransition(TransferJobStatus.DeadLetter, TransferJobStatus.Delivered));
        Assert.False(TransferJobStateMachine.CanTransition(TransferJobStatus.DeadLetter, TransferJobStatus.InProgress));
        Assert.False(TransferJobStateMachine.CanTransition(TransferJobStatus.Pending, TransferJobStatus.DeadLetter));
        Assert.False(TransferJobStateMachine.CanTransition(TransferJobStatus.Unknown, TransferJobStatus.DeadLetter));
        Assert.False(TransferJobStateMachine.CanTransition(TransferJobStatus.DeadLetter, TransferJobStatus.DeadLetter));
    }
}
