using System.Security.Cryptography;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Lifecycle;

namespace ImagingFlow.Gateway.UnitTests.Lifecycle;

public sealed class M5StorageSyncWorkerTests
{
    private static readonly DateTimeOffset OpenNow = new(2026, 6, 15, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RunCycle_Disabled_ReturnsDisabledWithoutIo()
    {
        using var fixture = new WorkerFixture(archiveEnabled: false);

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Disabled, result.Outcome);
        Assert.Null(result.JobId);
        Assert.Equal(0, fixture.PolicyStore.Calls);
        Assert.Empty(fixture.RemoteAdapter.Writes);
    }

    [Fact]
    public async Task RunCycle_NoActiveJob_NoCandidates_ReturnsNoCandidates()
    {
        using var fixture = new WorkerFixture();

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.NoCandidates, result.Outcome);
        Assert.Equal(ArchiveErrorCodes.NoCandidates, result.ErrorCode);
        Assert.Empty(fixture.Repository.Jobs);
    }

    [Fact]
    public async Task RunCycle_OutsideWindow_ReturnsOutsideWindow()
    {
        using var fixture = new WorkerFixture(now: new DateTimeOffset(2026, 6, 15, 16, 0, 0, TimeSpan.Zero));

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.OutsideWindow, result.Outcome);
        Assert.Empty(fixture.Repository.Jobs);
    }

    [Fact]
    public async Task RunCycle_RemoteRootMissing_ReturnsProbeFailed()
    {
        using var fixture = new WorkerFixture(facts: [fixtureFact()]);
        fixture.RemoteAdapter.RootPath = " ";

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.ProbeFailed, result.Outcome);
        Assert.Equal(ArchiveErrorCodes.RemoteNotConfigured, result.ErrorCode);
        Assert.Empty(fixture.Repository.Jobs);
    }

    [Fact]
    public async Task RunCycle_CycleProbeFailure_WritesAlertAndReturnsProbeFailed()
    {
        using var fixture = new WorkerFixture(facts: [fixtureFact()]);
        fixture.RemoteAdapter.ProbeHandler = _ => new RemoteStorageProbeResult(
            false,
            RemoteStorageProbeStatus.IoError,
            null,
            null,
            0,
            0);

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.ProbeFailed, result.Outcome);
        Assert.Equal(RemoteStorageErrorCodes.IoError, result.ErrorCode);
        Assert.Contains(fixture.AlertStore.Requests, request => request.AlertType == ArchiveAlertTypes.SyncFailed);
        Assert.Empty(fixture.Repository.Jobs);
    }

    [Fact]
    public async Task RunCycle_CreatesTransfersVerifiesAndFinalizes()
    {
        var objectId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/a.dcm", "abcdefgh")]);
        fixture.CreateLocalFile("obj/a.dcm", "abcdefgh");

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Completed, result.Outcome);
        Assert.Equal(1, result.CompletedObjects);
        Assert.Equal(0, result.FailedObjects);
        var job = Assert.Single(fixture.Repository.Jobs.Values);
        Assert.Equal(ArchiveJobStatus.Completed, job.Status);
        Assert.Equal(1, job.CompletedObjects);
        Assert.Equal(2, fixture.Repository.Transitions.Count);
        Assert.NotNull(job.StartedAt);
        Assert.NotNull(job.FinishedAt);
        var attempt = Assert.Single(fixture.Repository.Attempts);
        Assert.Equal(ArchiveAttemptResult.Success, attempt.Result);
        Assert.Equal(8, attempt.BytesTransferred);
        Assert.Equal(8, attempt.ResumeOffset);
        var commit = Assert.Single(fixture.Repository.Commits);
        Assert.Equal(objectId, commit.ObjectId);
        Assert.Equal(8, commit.SizeBytes);
        var remotePath = RemotePathBuilder.BuildRelativePath(objectId, fixture.CreatedAt);
        Assert.Equal("abcdefgh", fixture.RemoteAdapter.Text(remotePath));
        Assert.Empty(fixture.AlertStore.Requests);
        Assert.Empty(fixture.AuditWriter.Entries);
    }

    [Fact]
    public async Task RunCycle_ResumesAtRemoteOffsetAndSkipsVerifiedCopies()
    {
        var resumeId = Guid.NewGuid();
        var verifiedId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts:
        [
            fixtureFact(resumeId, "obj/resume.dcm", "abcdefgh", failedAttempts: 1, lastAttemptAt: OpenNow.AddMinutes(-5)),
            fixtureFact(verifiedId, "obj/verified.dcm", "1234"),
        ]);
        fixture.CreateLocalFile("obj/resume.dcm", "abcdefgh");
        fixture.CreateLocalFile("obj/verified.dcm", "1234");
        var resumePath = RemotePathBuilder.BuildRelativePath(resumeId, fixture.CreatedAt);
        fixture.RemoteAdapter.Seed(resumePath, "abcd"u8.ToArray());
        fixture.Repository.ResumeStates[(resumeId, fixture.VolumeId)] = new ArchiveResumeState(4, 1, false);
        fixture.Repository.ResumeStates[(verifiedId, fixture.VolumeId)] = new ArchiveResumeState(0, 0, true);

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Completed, result.Outcome);
        Assert.Equal(2, result.CompletedObjects);
        Assert.Equal(4, fixture.Repository.StartedAttempts[0].ResumeOffset);
        Assert.Equal(4, fixture.Repository.Attempts[0].BytesTransferred);
        Assert.DoesNotContain(fixture.Repository.Attempts, attempt => attempt.ObjectId == verifiedId);
        Assert.Equal("abcdefgh", fixture.RemoteAdapter.Text(resumePath));
        Assert.Empty(fixture.AlertStore.Requests);
    }

    [Fact]
    public async Task RunCycle_ResumeMismatchAndExistsError_RestartFromZero()
    {
        var mismatchId = Guid.NewGuid();
        var errorId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts:
        [
            fixtureFact(mismatchId, "obj/mismatch.dcm", "abcdefgh"),
            fixtureFact(errorId, "obj/error.dcm", "12345678"),
        ]);
        fixture.CreateLocalFile("obj/mismatch.dcm", "abcdefgh");
        fixture.CreateLocalFile("obj/error.dcm", "12345678");
        fixture.Repository.ResumeStates[(mismatchId, fixture.VolumeId)] = new ArchiveResumeState(4, 1, false);
        fixture.Repository.ResumeStates[(errorId, fixture.VolumeId)] = new ArchiveResumeState(4, 1, false);
        var mismatchPath = RemotePathBuilder.BuildRelativePath(mismatchId, fixture.CreatedAt);
        fixture.RemoteAdapter.Seed(mismatchPath, "ab"u8.ToArray());
        fixture.RemoteAdapter.ExistsHandler = path => path == mismatchPath
            ? true
            : throw new RemoteStorageException(RemoteStorageErrorCodes.IoError, "exists failed");

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Completed, result.Outcome);
        Assert.Equal(2, result.CompletedObjects);
        Assert.All(fixture.Repository.StartedAttempts, attempt => Assert.Equal(0, attempt.ResumeOffset));
        Assert.All(fixture.Repository.Attempts, attempt => Assert.Equal(8, attempt.BytesTransferred));
    }

    [Fact]
    public async Task RunCycle_VolumeStoreFailure_ReturnsRemoteNotConfigured()
    {
        var objectId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/a.dcm", "abcd")]);
        fixture.CreateLocalFile("obj/a.dcm", "abcd");
        fixture.VolumeStore.Error = new IOException("volume unavailable");

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Failed, result.Outcome);
        Assert.Equal(ArchiveErrorCodes.RemoteNotConfigured, result.ErrorCode);
        Assert.Equal("volume unavailable", result.ErrorMessage);
    }

    [Fact]
    public async Task RunCycle_PendingTransitionFails_HandlesRefreshedAndConflictStates()
    {
        var conflictedId = Guid.NewGuid();
        using (var fixture = new WorkerFixture(facts: [fixtureFact(conflictedId, "obj/c.dcm", "abcd")]))
        {
            fixture.CreateLocalFile("obj/c.dcm", "abcd");
            fixture.Repository.GetActiveJobHandler = () => new ArchiveJobRecord(
                Guid.NewGuid(),
                ArchiveJobStatus.Pending,
                "window",
                OpenNow.AddHours(-1),
                OpenNow.AddHours(1),
                1,
                0,
                0,
                null,
                null,
                null);
            fixture.Repository.TransitionHandler = (job, expected, next) => expected == ArchiveJobStatus.Pending && next == ArchiveJobStatus.Running
                ? false
                : true;

            var conflict = await fixture.Worker.RunCycleAsync(CancellationToken.None);

            Assert.Equal(SyncCycleOutcome.Failed, conflict.Outcome);
            Assert.Equal(ArchiveAttemptErrorCodes.StateConflict, conflict.ErrorCode);
        }

        var refreshedId = Guid.NewGuid();
        using (var fixture = new WorkerFixture(facts: [fixtureFact(refreshedId, "obj/r.dcm", "abcd", verified: true)]))
        {
            fixture.CreateLocalFile("obj/r.dcm", "abcd");
            fixture.Repository.GetActiveJobHandler = () => new ArchiveJobRecord(
                refreshedId,
                ArchiveJobStatus.Pending,
                "window",
                OpenNow.AddHours(-1),
                OpenNow.AddHours(1),
                1,
                0,
                0,
                null,
                null,
                null);
            fixture.Repository.Jobs[refreshedId] = new ArchiveJobRecord(
                refreshedId,
                ArchiveJobStatus.Pending,
                "window",
                OpenNow.AddHours(-1),
                OpenNow.AddHours(1),
                1,
                0,
                0,
                null,
                null,
                null);
            fixture.Repository.TransitionHandler = (job, expected, next) =>
            {
                if (expected == ArchiveJobStatus.Pending && next == ArchiveJobStatus.Running)
                {
                    fixture.Repository.Jobs[refreshedId] = fixture.Repository.Jobs[refreshedId] with
                    {
                        Status = ArchiveJobStatus.Running,
                        StartedAt = OpenNow,
                    };
                    return false;
                }

                return true;
            };

            var refreshed = await fixture.Worker.RunCycleAsync(CancellationToken.None);

            Assert.Equal(SyncCycleOutcome.Completed, refreshed.Outcome);
        }
    }

    [Fact]
    public async Task RunCycle_CandidateProbeFailure_RecordsFailureAndAudit()
    {
        var objectId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/p.dcm", "abcd")]);
        fixture.CreateLocalFile("obj/p.dcm", "abcd");
        var probes = 0;
        fixture.RemoteAdapter.ProbeHandler = _ => ++probes == 1
            ? new RemoteStorageProbeResult(true, RemoteStorageProbeStatus.Available, null, null, 100, 100)
            : new RemoteStorageProbeResult(false, RemoteStorageProbeStatus.PermissionDenied, null, null, 100, 100);

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Failed, result.Outcome);
        var attempt = Assert.Single(fixture.Repository.Attempts);
        Assert.Equal(ArchiveAttemptResult.Failure, attempt.Result);
        Assert.Equal(ArchiveAttemptErrorCodes.RemoteProbeFailed, attempt.ErrorCode);
        Assert.Single(fixture.Repository.CopyFailures);
        Assert.Contains(fixture.AlertStore.Requests, request => request.Message.Contains(ArchiveAttemptErrorCodes.RemoteProbeFailed, StringComparison.Ordinal));
        Assert.Contains(fixture.AuditWriter.Entries, entry => entry.Action == ArchiveAuditActions.Failed);
    }

    [Fact]
    public async Task RunCycle_TransferWindowClosesAfterChunk_CancelsAndKeepsResumeOffset()
    {
        var objectId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/w.dcm", "abcdefgh")], now: new DateTimeOffset(2026, 6, 15, 3, 59, 59, TimeSpan.Zero));
        fixture.CreateLocalFile("obj/w.dcm", "abcdefgh");
        fixture.RemoteAdapter.WriteHandler = (path, offset, data) =>
        {
            fixture.TimeProvider.Now = new DateTimeOffset(2026, 6, 15, 4, 0, 1, TimeSpan.Zero);
        };

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Cancelled, result.Outcome);
        Assert.Equal(ArchiveAttemptErrorCodes.WindowEnded, result.ErrorCode);
        var job = Assert.Single(fixture.Repository.Jobs.Values);
        Assert.Equal(ArchiveJobStatus.Cancelled, job.Status);
        Assert.NotNull(job.CancelledAt);
        var attempt = Assert.Single(fixture.Repository.Attempts);
        Assert.Equal(ArchiveAttemptErrorCodes.WindowEnded, attempt.ErrorCode);
        Assert.Equal(4, attempt.ResumeOffset);
        Assert.Single(fixture.Repository.CopyFailures);
        Assert.Contains(fixture.AlertStore.Requests, request => request.AlertType == ArchiveAlertTypes.SyncInterrupted);
    }

    [Fact]
    public async Task RunCycle_WindowClosesBeforeNextObject_CancelsRunningJob()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts:
        [
            fixtureFact(firstId, "obj/first.dcm", "abcd"),
            fixtureFact(secondId, "obj/second.dcm", "efgh"),
        ]);
        fixture.CreateLocalFile("obj/first.dcm", "abcd");
        fixture.CreateLocalFile("obj/second.dcm", "efgh");
        fixture.Repository.ProgressHandler = () =>
        {
            fixture.TimeProvider.Now = new DateTimeOffset(2026, 6, 15, 4, 0, 5, TimeSpan.Zero);
        };

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Cancelled, result.Outcome);
        Assert.Equal(1, result.CompletedObjects);
        Assert.Single(fixture.Repository.Attempts);
        var job = Assert.Single(fixture.Repository.Jobs.Values);
        Assert.Equal(ArchiveJobStatus.Cancelled, job.Status);
    }

    [Fact]
    public async Task RunCycle_ActiveJobOutsideWindow_CancelsPendingJob()
    {
        using var fixture = new WorkerFixture(now: new DateTimeOffset(2026, 6, 15, 16, 0, 0, TimeSpan.Zero));
        var pendingId = Guid.NewGuid();
        fixture.Repository.Jobs[pendingId] = new ArchiveJobRecord(
            pendingId,
            ArchiveJobStatus.Pending,
            "window",
            null,
            null,
            1,
            0,
            0,
            null,
            null,
            null);

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Cancelled, result.Outcome);
        Assert.Equal(ArchiveAttemptErrorCodes.WindowEnded, result.ErrorCode);
        var job = Assert.Single(fixture.Repository.Jobs.Values);
        Assert.Equal(ArchiveJobStatus.Cancelled, job.Status);
    }

    [Fact]
    public async Task RunCycle_ShutdownDuringCandidate_InterruptsWithShutdownCode()
    {
        var objectId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/s.dcm", "abcd")]);
        fixture.CreateLocalFile("obj/s.dcm", "abcd");
        using var cts = new CancellationTokenSource();
        var probes = 0;
        fixture.RemoteAdapter.ProbeHandler = _ =>
        {
            if (++probes == 2)
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            }

            return new RemoteStorageProbeResult(true, RemoteStorageProbeStatus.Available, null, null, 100, 100);
        };

        var result = await fixture.Worker.RunCycleAsync(cts.Token);

        Assert.Equal(SyncCycleOutcome.Cancelled, result.Outcome);
        Assert.Equal(ArchiveAttemptErrorCodes.Shutdown, result.ErrorCode);
        var attempt = Assert.Single(fixture.Repository.Attempts);
        Assert.Equal(ArchiveAttemptErrorCodes.Shutdown, attempt.ErrorCode);
        Assert.Equal(ArchiveJobStatus.Cancelled, Assert.Single(fixture.Repository.Jobs.Values).Status);
    }

    [Fact]
    public async Task RunCycle_TransferRemoteFailure_RecordsErrorAndClassifiedAlert()
    {
        var objectId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/e.dcm", "abcdefgh")]);
        fixture.CreateLocalFile("obj/e.dcm", "abcdefgh");
        fixture.RemoteAdapter.WriteHandler = (_, _, _) => throw new RemoteStorageException(RemoteStorageErrorCodes.CapacityInsufficient, "full");

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Failed, result.Outcome);
        var attempt = Assert.Single(fixture.Repository.Attempts);
        Assert.Equal(RemoteStorageErrorCodes.CapacityInsufficient, attempt.ErrorCode);
        Assert.Contains(fixture.AlertStore.Requests, request => request.Message.Contains("full", StringComparison.Ordinal));
        Assert.Contains(fixture.AuditWriter.Entries, entry => entry.Action == ArchiveAuditActions.Failed);
    }

    [Fact]
    public async Task RunCycle_TransferWriteIoFailure_ClassifiesErrorAndFailsJob()
    {
        var objectId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/i.dcm", "abcdefgh")]);
        fixture.CreateLocalFile("obj/i.dcm", "abcdefgh");
        fixture.RemoteAdapter.WriteHandler = (_, _, _) => throw new UnauthorizedAccessException("denied");

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Failed, result.Outcome);
        Assert.Equal(RemoteStorageErrorCodes.PermissionDenied, Assert.Single(fixture.Repository.Attempts).ErrorCode);
        Assert.Equal(ArchiveJobStatus.Failed, Assert.Single(fixture.Repository.Jobs.Values).Status);
    }

    [Fact]
    public async Task RunCycle_VerificationFailure_RecordsMismatchAndDoesNotCommit()
    {
        var objectId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/v.dcm", "abcdefgh", checksumOverride: "0000")]);
        fixture.CreateLocalFile("obj/v.dcm", "abcdefgh");

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Failed, result.Outcome);
        Assert.Empty(fixture.Repository.Commits);
        var attempt = Assert.Single(fixture.Repository.Attempts);
        Assert.Equal(ArchiveAttemptErrorCodes.ChecksumMismatch, attempt.ErrorCode);
        Assert.Equal(0, attempt.ResumeOffset);
        Assert.Contains(fixture.AlertStore.Requests, request => request.Message.Contains(ArchiveAttemptErrorCodes.ChecksumMismatch, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunCycle_LocalFileMissing_BeforeAttemptRecordsFailure()
    {
        var objectId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/missing.dcm", "abcd")]);
        fixture.Repository.ResumeStates[(objectId, fixture.VolumeId)] = new ArchiveResumeState(0, 2, false);

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Failed, result.Outcome);
        var attempt = Assert.Single(fixture.Repository.Attempts);
        Assert.Equal(ArchiveAttemptErrorCodes.LocalFileMissing, attempt.ErrorCode);
        var failure = Assert.Single(fixture.Repository.CopyFailures);
        Assert.Equal(3, failure.AttemptCount);
        Assert.Contains(fixture.AuditWriter.Entries, entry => entry.Action == ArchiveAuditActions.Failed);
    }

    [Fact]
    public async Task RunCycle_ResolvePathThrows_RecordsFailureBeforeAttempt()
    {
        var objectId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/bad.dcm", "abcd")]);
        fixture.ResolveOverride = _ => throw new IOException("bad path");

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Failed, result.Outcome);
        Assert.Empty(fixture.Repository.Attempts);
        Assert.Single(fixture.Repository.CopyFailures);
        Assert.Contains(fixture.AlertStore.Requests, request => request.Message.Contains(ArchiveAttemptErrorCodes.LocalFileMissing, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunCycle_TransferUnhandledIoExceptionInProbe_ClassifiesAndFails()
    {
        var objectId = Guid.NewGuid();
        using var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/io.dcm", "abcd")]);
        fixture.CreateLocalFile("obj/io.dcm", "abcd");
        var probes = 0;
        fixture.RemoteAdapter.ProbeHandler = _ =>
        {
            if (++probes == 2)
            {
                throw new IOException("probe exploded");
            }

            return new RemoteStorageProbeResult(true, RemoteStorageProbeStatus.Available, null, null, 100, 100);
        };

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Failed, result.Outcome);
        Assert.Equal(RemoteStorageErrorCodes.IoError, Assert.Single(fixture.Repository.Attempts).ErrorCode);
        Assert.Contains(fixture.AlertStore.Requests, request => request.Message.Contains("probe exploded", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunCycle_CreationConflictAndDisappearingJob_ReturnFailure()
    {
        var objectId = Guid.NewGuid();
        using (var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/x.dcm", "abcd")]))
        {
            fixture.CreateLocalFile("obj/x.dcm", "abcd");
            var calls = 0;
            fixture.Repository.GetActiveJobHandler = () => ++calls == 2
                ? new ArchiveJobRecord(Guid.NewGuid(), ArchiveJobStatus.Running, "other", null, null, 1, 0, 0, OpenNow, null, null)
                : null;

            var conflict = await fixture.Worker.RunCycleAsync(CancellationToken.None);

            Assert.Equal(SyncCycleOutcome.Failed, conflict.Outcome);
            Assert.Equal(ArchiveErrorCodes.JobConflict, conflict.ErrorCode);
        }

        using (var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/x.dcm", "abcd")]))
        {
            fixture.CreateLocalFile("obj/x.dcm", "abcd");
            fixture.Repository.HideCreatedJob = true;

            var disappeared = await fixture.Worker.RunCycleAsync(CancellationToken.None);

            Assert.Equal(SyncCycleOutcome.Failed, disappeared.Outcome);
            Assert.Equal(ArchiveErrorCodes.JobNotFound, disappeared.ErrorCode);
        }
    }

    [Fact]
    public async Task RunCycle_ActiveRunningWithNoCandidates_FinalizesCompleted()
    {
        var jobId = Guid.NewGuid();
        using var fixture = new WorkerFixture();
        fixture.Repository.Jobs[jobId] = new ArchiveJobRecord(jobId, ArchiveJobStatus.Running, "window", null, null, 0, 0, 0, OpenNow.AddMinutes(-1), null, null);

        var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

        Assert.Equal(SyncCycleOutcome.Completed, result.Outcome);
        Assert.Equal(ArchiveJobStatus.Completed, fixture.Repository.Jobs[jobId].Status);
        Assert.NotNull(fixture.Repository.Jobs[jobId].FinishedAt);
    }

    [Fact]
    public async Task RunCycle_FinalizeTransitionFails_ReflectsCurrentState()
    {
        var objectId = Guid.NewGuid();
        using (var fixture = new WorkerFixture(facts: [fixtureFact(objectId, "obj/r.dcm", "ab")]))
        {
            fixture.Repository.ResumeStates[(objectId, fixture.VolumeId)] = new ArchiveResumeState(0, 0, true);
            fixture.Repository.TransitionHandler = (job, expected, next) =>
                expected == ArchiveJobStatus.Running && next == ArchiveJobStatus.Completed ? false : true;

            var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

            Assert.Equal(SyncCycleOutcome.Failed, result.Outcome);
            Assert.Equal(ArchiveAttemptErrorCodes.StateConflict, result.ErrorCode);
        }

        var jobId = Guid.NewGuid();
        using (var fixture = new WorkerFixture())
        {
            fixture.Repository.Jobs[jobId] = new ArchiveJobRecord(jobId, ArchiveJobStatus.Running, "window", null, null, 0, 0, 0, OpenNow, null, null);
            fixture.Repository.TransitionHandler = (job, expected, next) =>
            {
                if (expected == ArchiveJobStatus.Running && next == ArchiveJobStatus.Completed)
                {
                    fixture.Repository.Jobs[jobId] = fixture.Repository.Jobs[jobId] with
                    {
                        Status = ArchiveJobStatus.Cancelled,
                        CancelledAt = OpenNow,
                    };
                    return false;
                }

                return true;
            };

            var result = await fixture.Worker.RunCycleAsync(CancellationToken.None);

            Assert.Equal(SyncCycleOutcome.Cancelled, result.Outcome);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ProcessesCyclesAndStopsOnCancellation()
    {
        using var fixture = new WorkerFixture(archiveEnabled: false);
        await fixture.Worker.StartAsync(CancellationToken.None);
        await Task.Delay(80);
        await fixture.Worker.StopAsync(CancellationToken.None);

        Assert.Equal(0, fixture.PolicyStore.Calls);
    }

    [Fact]
    public async Task ExecuteAsync_SwallowsCycleExceptionAndContinues()
    {
        using var fixture = new WorkerFixture();
        fixture.Options.Archive.PollIntervalSeconds = 1;
        fixture.PolicyStore.Error = new InvalidOperationException("boom");

        await fixture.Worker.StartAsync(CancellationToken.None);
        await Task.Delay(120);
        await fixture.Worker.StopAsync(CancellationToken.None);

        Assert.True(fixture.PolicyStore.Calls >= 1);
    }

    private static ArchiveCandidateFacts fixtureFact(
        Guid? objectId = null,
        string localPath = "obj/default.dcm",
        string content = "abcd",
        int failedAttempts = 0,
        DateTimeOffset? lastAttemptAt = null,
        bool verified = false,
        string? checksumOverride = null)
    {
        var id = objectId ?? Guid.NewGuid();
        var checksum = checksumOverride ?? Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
        return new ArchiveCandidateFacts(
            id,
            $"1.2.3.{id:N}"[..20],
            localPath,
            content.Length,
            checksum,
            LocalStorageStatus.Persisted,
            OpenNow.AddHours(-1),
            [TransferJobStatus.Delivered],
            verified,
            failedAttempts,
            lastAttemptAt,
            false);
    }

    private sealed class WorkerFixture : IDisposable
    {
        private readonly string _localRoot;
        private readonly string _remoteRoot;

        public WorkerFixture(
            bool archiveEnabled = true,
            DateTimeOffset? now = null,
            IReadOnlyList<ArchiveCandidateFacts>? facts = null)
        {
            _localRoot = Path.Combine(Path.GetTempPath(), "imagingflow-m5-worker-" + Guid.NewGuid().ToString("N"));
            _remoteRoot = Path.Combine(Path.GetTempPath(), "imagingflow-m5-remote-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_localRoot);
            Directory.CreateDirectory(_remoteRoot);
            TimeProvider = new MutableTimeProvider(now ?? OpenNow);
            CreatedAt = OpenNow.AddHours(-1);
            Options = new StorageOptions
            {
                Archive = new StorageArchiveOptions
                {
                    Enabled = archiveEnabled,
                    RemoteRootPath = _remoteRoot,
                    WindowStart = "10:00",
                    WindowEnd = "12:00",
                    PollIntervalSeconds = 3600,
                    ChunkSizeBytes = 4,
                    MinObjectAgeDays = 0,
                    MaxObjectsPerBatch = 10,
                    MaxBytesPerBatch = 10_000,
                    MaxAttemptsPerObject = 3,
                    RetryBaseDelaySeconds = 1,
                    RetryMaxDelaySeconds = 5,
                },
            };
            PolicyStore = new FakePolicyStore(new StoragePolicySnapshot(30, null, null, true, true));
            Repository = new FakeArchiveRepository();
            CandidateSource = new FakeCandidateSource(facts ?? []);
            VolumeStore = new FakeVolumeStore();
            VolumeStore.VolumeId = VolumeId;
            RemoteAdapter = new FakeRemoteAdapter(_remoteRoot);
            AlertStore = new FakeAlertStore();
            AuditWriter = new FakeAuditWriter();
            var timeProvider = TimeProvider;
            JobService = new ArchiveJobService(
                Repository,
                CandidateSource,
                PolicyStore,
                Options,
                timeProvider);
            CompletionService = new ArchiveCompletionService(Repository, RemoteAdapter);
            Worker = new StorageSyncWorker(
                Options,
                Repository,
                JobService,
                RemoteAdapter,
                VolumeStore,
                CompletionService,
                ResolveLocalPath,
                PolicyStore,
                timeProvider,
                AuditWriter,
                AlertStore);
        }

        public StorageOptions Options { get; }
        public MutableTimeProvider TimeProvider { get; }
        public DateTimeOffset CreatedAt { get; }
        public Guid VolumeId { get; } = Guid.NewGuid();
        public FakePolicyStore PolicyStore { get; }
        public FakeArchiveRepository Repository { get; }
        public FakeCandidateSource CandidateSource { get; }
        public FakeVolumeStore VolumeStore { get; }
        public FakeRemoteAdapter RemoteAdapter { get; }
        public FakeAlertStore AlertStore { get; }
        public FakeAuditWriter AuditWriter { get; }
        public ArchiveJobService JobService { get; }
        public ArchiveCompletionService CompletionService { get; }
        public StorageSyncWorker Worker { get; }
        public Func<string, string>? ResolveOverride { get; set; }

        public void CreateLocalFile(string relativePath, string content)
        {
            var full = Path.Combine(_localRoot, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        private string ResolveLocalPath(string relativePath)
            => ResolveOverride is not null ? ResolveOverride(relativePath) : Path.Combine(_localRoot, relativePath);

        public void Dispose()
        {
            try
            {
                Directory.Delete(_localRoot, recursive: true);
                Directory.Delete(_remoteRoot, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakePolicyStore(StoragePolicySnapshot policy) : IStoragePolicyStore
    {
        private StoragePolicySnapshot _policy = policy;

        public int Calls { get; private set; }
        public Exception? Error { get; set; }
        public Queue<StoragePolicySnapshot>? Sequence { get; set; }

        public Task<StoragePolicySnapshot> GetOrCreateAsync(CancellationToken cancellationToken)
        {
            Calls++;
            if (Error is not null)
            {
                throw Error;
            }

            if (Sequence is not null && Sequence.Count > 0)
            {
                _policy = Sequence.Dequeue();
            }

            return Task.FromResult(_policy);
        }

        public Task<StoragePolicyUpdateResult> UpdateAsync(
            StoragePolicySnapshot policy,
            bool confirmHighRisk,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class FakeVolumeStore : IRemoteStorageVolumeStore
    {
        public Guid VolumeId { get; set; }
        public Exception? Error { get; set; }

        public Task<Guid> EnsureRemoteVolumeAsync(string path, CancellationToken cancellationToken)
            => Error is not null ? Task.FromException<Guid>(Error) : Task.FromResult(VolumeId);
    }

    private sealed class FakeCandidateSource(IReadOnlyList<ArchiveCandidateFacts> facts) : IArchiveCandidateSource
    {
        public Task<IReadOnlyList<ArchiveCandidateFacts>> GetCandidateFactsAsync(CancellationToken cancellationToken)
            => Task.FromResult(facts);
    }

    private sealed class FakeArchiveRepository : IArchiveJobRepository
    {
        public Dictionary<Guid, ArchiveJobRecord> Jobs { get; } = [];
        public Dictionary<(Guid ObjectId, Guid VolumeId), ArchiveResumeState> ResumeStates { get; } = [];
        public List<ArchiveAttemptRecord> Attempts { get; } = [];
        public List<ArchiveAttemptRecord> StartedAttempts { get; } = [];
        public List<ArchiveCopyFailure> CopyFailures { get; } = [];
        public List<ArchiveVerifiedCopy> Commits { get; } = [];
        public List<(ArchiveJobStatus Expected, ArchiveJobStatus New, int Completed, int Failed)> Transitions { get; } = [];
        public Func<ArchiveJobRecord?>? GetActiveJobHandler { get; set; }
        public Func<ArchiveJobRecord, ArchiveJobStatus, ArchiveJobStatus, bool>? TransitionHandler { get; set; }
        public Action? ProgressHandler { get; set; }
        public bool HideCreatedJob { get; set; }

        public Task<ArchiveJobRecord> CreateJobAsync(ArchiveJobCreate create, CancellationToken cancellationToken)
        {
            var record = new ArchiveJobRecord(
                Guid.NewGuid(),
                ArchiveJobStatus.Pending,
                create.Window,
                create.WindowStart,
                create.WindowEnd,
                create.TotalObjects,
                0,
                0,
                null,
                null,
                null);
            Jobs[record.Id] = record;
            return Task.FromResult(record);
        }

        public Task<ArchiveJobRecord?> GetJobAsync(Guid id, CancellationToken cancellationToken)
        {
            if (Jobs.TryGetValue(id, out var existing)
                && HideCreatedJob
                && existing.Status == ArchiveJobStatus.Pending)
            {
                return Task.FromResult<ArchiveJobRecord?>(null);
            }

            return Task.FromResult(Jobs.TryGetValue(id, out var job) ? job : null);
        }

        public Task<ArchiveJobRecord?> GetActiveJobAsync(CancellationToken cancellationToken)
        {
            if (GetActiveJobHandler is not null)
            {
                return Task.FromResult(GetActiveJobHandler());
            }

            return Task.FromResult(Jobs.Values.FirstOrDefault(job => ArchiveJobTransitions.IsActive(job.Status)));
        }

        public Task<bool> TryTransitionJobAsync(
            Guid id,
            ArchiveJobStatus expectedStatus,
            ArchiveJobStatus newStatus,
            int completedObjects,
            int failedObjects,
            DateTimeOffset? startedAt,
            DateTimeOffset? finishedAt,
            DateTimeOffset? cancelledAt,
            CancellationToken cancellationToken)
        {
            if (!Jobs.TryGetValue(id, out var job))
            {
                return Task.FromResult(false);
            }

            if (TransitionHandler is not null && !TransitionHandler(job, expectedStatus, newStatus))
            {
                return Task.FromResult(false);
            }

            if (job.Status != expectedStatus)
            {
                return Task.FromResult(false);
            }

            Transitions.Add((expectedStatus, newStatus, completedObjects, failedObjects));
            Jobs[id] = Transition(job, newStatus, completedObjects, failedObjects, startedAt, finishedAt, cancelledAt);
            return Task.FromResult(true);
        }

        public Task UpdateJobProgressAsync(Guid id, int completedObjects, int failedObjects, CancellationToken cancellationToken)
        {
            if (Jobs.TryGetValue(id, out var job))
            {
                Jobs[id] = job with { CompletedObjects = completedObjects, FailedObjects = failedObjects };
            }

            ProgressHandler?.Invoke();
            return Task.CompletedTask;
        }

        public Task<ArchiveResumeState> GetResumeStateAsync(Guid objectId, Guid volumeId, CancellationToken cancellationToken)
            => Task.FromResult(ResumeStates.TryGetValue((objectId, volumeId), out var state)
                ? state
                : new ArchiveResumeState(0, 0, false));

        public Task<ArchiveAttemptRecord> StartAttemptAsync(
            Guid jobId,
            Guid objectId,
            long resumeOffset,
            DateTimeOffset startedAt,
            CancellationToken cancellationToken)
        {
            var attempt = new ArchiveAttemptRecord(
                Guid.NewGuid(),
                jobId,
                objectId,
                startedAt,
                null,
                ArchiveAttemptResult.Failure,
                null,
                null,
                0,
                resumeOffset,
                null);
            Attempts.Add(attempt);
            StartedAttempts.Add(attempt);
            return Task.FromResult(attempt);
        }

        public Task<ArchiveAttemptRecord> FinishAttemptAsync(
            Guid attemptId,
            ArchiveAttemptFinish finish,
            CancellationToken cancellationToken)
        {
            var index = Attempts.FindIndex(item => item.Id == attemptId);
            if (index < 0)
            {
                throw new InvalidOperationException("attempt not found");
            }

            var updated = Attempts[index] with
            {
                EndedAt = finish.EndedAt,
                Result = finish.Result,
                BytesTransferred = finish.BytesTransferred,
                ResumeOffset = finish.ResumeOffset,
                ChecksumRemote = finish.ChecksumRemote,
                ErrorCode = finish.ErrorCode,
                ErrorMessage = finish.ErrorMessage,
            };
            Attempts[index] = updated;
            return Task.FromResult(updated);
        }

        public Task RecordCopyFailureAsync(ArchiveCopyFailure failure, CancellationToken cancellationToken)
        {
            CopyFailures.Add(failure);
            return Task.CompletedTask;
        }

        public Task<ArchiveCommitResult> CommitVerifiedCopyAsync(ArchiveVerifiedCopy commit, CancellationToken cancellationToken)
        {
            Commits.Add(commit);
            return Task.FromResult(new ArchiveCommitResult(ArchiveCommitOutcome.Committed, Guid.NewGuid(), null, null));
        }

        private static ArchiveJobRecord Transition(
            ArchiveJobRecord job,
            ArchiveJobStatus newStatus,
            int completed,
            int failed,
            DateTimeOffset? startedAt,
            DateTimeOffset? finishedAt,
            DateTimeOffset? cancelledAt)
            => job with
            {
                Status = newStatus,
                CompletedObjects = completed,
                FailedObjects = failed,
                StartedAt = startedAt ?? job.StartedAt,
                FinishedAt = finishedAt ?? job.FinishedAt,
                CancelledAt = cancelledAt ?? job.CancelledAt,
            };
    }

    private sealed class FakeRemoteAdapter(string rootPath) : IRemoteStorageAdapter
    {
        private readonly Dictionary<string, List<byte>> _files = [];
        private readonly object _gate = new();

        public string RootPath { get; set; } = rootPath;
        public List<string> Writes { get; } = [];
        public Func<long, RemoteStorageProbeResult>? ProbeHandler { get; set; }
        public Action<string, long, ReadOnlyMemory<byte>>? WriteHandler { get; set; }
        public Func<string, bool>? ExistsHandler { get; set; }
        public Func<string, Stream>? ReadHandler { get; set; }

        public Task<RemoteStorageProbeResult> ProbeAsync(long requiredBytes, CancellationToken cancellationToken)
            => Task.FromResult(ProbeHandler?.Invoke(requiredBytes)
                ?? new RemoteStorageProbeResult(true, RemoteStorageProbeStatus.Available, null, null, 10_000, 10_000));

        public Task WriteChunkAsync(string remotePath, long offset, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            Writes.Add(remotePath);
            if (WriteHandler is not null)
            {
                WriteHandler(remotePath, offset, data);
                return Task.CompletedTask;
            }

            lock (_gate)
            {
                if (!_files.TryGetValue(remotePath, out var bytes))
                {
                    bytes = [];
                    _files[remotePath] = bytes;
                }

                var end = checked((int)(offset + data.Length));
                while (bytes.Count < end)
                {
                    bytes.Add(0);
                }

                for (var index = 0; index < data.Length; index++)
                {
                    bytes[checked((int)offset) + index] = data.Span[index];
                }
            }

            return Task.CompletedTask;
        }

        public Task<Stream> ReadAsync(string remotePath, long offset, CancellationToken cancellationToken)
        {
            if (ReadHandler is not null)
            {
                return Task.FromResult(ReadHandler(remotePath));
            }

            lock (_gate)
            {
                if (!_files.TryGetValue(remotePath, out var bytes))
                {
                    throw new RemoteStorageException(RemoteStorageErrorCodes.NotFound, "missing");
                }

                var remaining = bytes.Skip(checked((int)offset)).ToArray();
                return Task.FromResult<Stream>(new MemoryStream(remaining, writable: false));
            }
        }

        public Task<long> GetSizeAsync(string remotePath, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (!_files.TryGetValue(remotePath, out var bytes))
                {
                    throw new RemoteStorageException(RemoteStorageErrorCodes.NotFound, "missing");
                }

                return Task.FromResult((long)bytes.Count);
            }
        }

        public Task<bool> ExistsAsync(string remotePath, CancellationToken cancellationToken)
        {
            if (ExistsHandler is not null)
            {
                return Task.FromResult(ExistsHandler(remotePath));
            }

            lock (_gate)
            {
                return Task.FromResult(_files.ContainsKey(remotePath));
            }
        }

        public Task DeleteAsync(string remotePath, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _files.Remove(remotePath);
            }

            return Task.CompletedTask;
        }

        public void Seed(string remotePath, byte[] bytes)
        {
            lock (_gate)
            {
                _files[remotePath] = [.. bytes];
            }
        }

        public string Text(string remotePath)
        {
            lock (_gate)
            {
                return System.Text.Encoding.UTF8.GetString([.. _files[remotePath]]);
            }
        }
    }

    private sealed class FakeAlertStore : IAlertEventStore
    {
        public List<AlertEventWriteRequest> Requests { get; } = [];

        public Task<AlertEventRecord?> TryWriteAsync(
            AlertEventWriteRequest request,
            TimeSpan cooldown,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult<AlertEventRecord?>(new AlertEventRecord(
                Guid.NewGuid(),
                request.AlertType,
                request.DedupKey,
                request.Severity,
                request.Message,
                "Open",
                request.TriggeredAt));
        }

        public Task<AlertEventQueryResult> QueryAsync(AlertEventQuery query, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class FakeAuditWriter : IAuditEventWriter
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
