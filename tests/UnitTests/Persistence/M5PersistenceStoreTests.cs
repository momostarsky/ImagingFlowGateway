using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class M5PersistenceStoreTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 3, 10, 0, TimeSpan.Zero);

    [Fact]
    public void Constructors_RejectNullDependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new ArchiveJobStore(null!));
        Assert.Throws<ArgumentNullException>(() => new ArchiveCandidateSource(null!));
        Assert.Throws<ArgumentNullException>(() => new CleanupExecutionStore(null!));
        Assert.Throws<ArgumentNullException>(() => new RemoteStorageVolumeStore(null!));
        Assert.Throws<ArgumentNullException>(() => new RestoreCandidateSource(null!));
        Assert.Throws<ArgumentNullException>(() => new RestoreCommitStore(null!, new StorageOptions(), new StubRoutingEngine()));
        Assert.Throws<ArgumentNullException>(() => new RestoreCommitStore(null!, null!, new StubRoutingEngine()));
        Assert.Throws<ArgumentNullException>(() => new RestoreCommitStore(null!, new StorageOptions(), null!));
    }

    [Fact]
    public async Task ArchiveJobStore_CreatesReadsTransitionsAndUpdatesProgress()
    {
        await using var database = new SqliteGatewayDatabase();
        var store = new ArchiveJobStore(database);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.CreateJobAsync(
            new ArchiveJobCreate(BaseTime, BaseTime.AddHours(1), "2026-06-15 03:00-04:00", -1),
            CancellationToken.None));

        var pending = await store.CreateJobAsync(
            new ArchiveJobCreate(BaseTime, BaseTime.AddHours(1), "2026-06-15 03:00-04:00", 2),
            CancellationToken.None);
        var older = await store.CreateJobAsync(
            new ArchiveJobCreate(BaseTime.AddHours(-1), BaseTime, "window-old", 1),
            CancellationToken.None);

        Assert.Equal(ArchiveJobStatus.Pending, pending.Status);
        Assert.Equal(pending.Id, (await store.GetJobAsync(pending.Id, CancellationToken.None))!.Id);
        Assert.Null(await store.GetJobAsync(Guid.NewGuid(), CancellationToken.None));
        var initialActive = await store.GetActiveJobAsync(CancellationToken.None);
        Assert.NotNull(initialActive);
        Assert.Contains(initialActive.Id, new[] { pending.Id, older.Id });

        Assert.False(await store.TryTransitionJobAsync(
            pending.Id,
            ArchiveJobStatus.Completed,
            ArchiveJobStatus.Running,
            0,
            0,
            null,
            null,
            null,
            CancellationToken.None));
        Assert.False(await store.TryTransitionJobAsync(
            Guid.NewGuid(),
            ArchiveJobStatus.Pending,
            ArchiveJobStatus.Running,
            0,
            0,
            null,
            null,
            null,
            CancellationToken.None));

        Assert.True(await store.TryTransitionJobAsync(
            pending.Id,
            ArchiveJobStatus.Pending,
            ArchiveJobStatus.Running,
            1,
            0,
            BaseTime,
            null,
            null,
            CancellationToken.None));
        Assert.Equal(pending.Id, (await store.GetActiveJobAsync(CancellationToken.None))!.Id);

        await store.UpdateJobProgressAsync(pending.Id, 1, 1, CancellationToken.None);
        var running = await store.GetJobAsync(pending.Id, CancellationToken.None);
        Assert.NotNull(running);
        Assert.Equal(ArchiveJobStatus.Running, running.Status);
        Assert.Equal(1, running.CompletedObjects);
        Assert.Equal(1, running.FailedObjects);
        Assert.Equal(BaseTime, running.StartedAt);

        Assert.True(await store.TryTransitionJobAsync(
            pending.Id,
            ArchiveJobStatus.Running,
            ArchiveJobStatus.Completed,
            2,
            1,
            null,
            BaseTime.AddMinutes(5),
            null,
            CancellationToken.None));
        var completed = await store.GetJobAsync(pending.Id, CancellationToken.None);
        Assert.Equal(ArchiveJobStatus.Completed, completed!.Status);
        Assert.Equal(BaseTime, completed.StartedAt);
        Assert.Equal(BaseTime.AddMinutes(5), completed.FinishedAt);
        Assert.Null(completed.CancelledAt);

        await store.UpdateJobProgressAsync(pending.Id, 99, 99, CancellationToken.None);
        Assert.Equal(2, (await store.GetJobAsync(pending.Id, CancellationToken.None))!.CompletedObjects);
        Assert.Equal(older.Id, (await store.GetJobAsync(older.Id, CancellationToken.None))!.Id);
    }

    [Fact]
    public async Task ArchiveJobStore_ResumeAttemptsFailuresAndVerifiedCommit()
    {
        await using var database = new SqliteGatewayDatabase();
        var store = new ArchiveJobStore(database);
        var objectId = await SeedObjectAsync(database, "1.2.3.4", "1.2.3", "1.2.3.4", "spool/objects/a.dcm", 100, "hash-a");
        var volumeId = Guid.NewGuid();
        var job = await store.CreateJobAsync(
            new ArchiveJobCreate(BaseTime, BaseTime.AddHours(1), "window", 1),
            CancellationToken.None);

        var initial = await store.GetResumeStateAsync(objectId, volumeId, CancellationToken.None);
        Assert.Equal(0, initial.ResumeOffset);
        Assert.Equal(0, initial.AttemptCount);
        Assert.False(initial.HasVerifiedCopy);

        var attempt = await store.StartAttemptAsync(job.Id, objectId, 40, BaseTime, CancellationToken.None);
        Assert.Equal(ArchiveAttemptResult.Failure, attempt.Result);
        Assert.Equal(40, attempt.ResumeOffset);
        var finished = await store.FinishAttemptAsync(
            attempt.Id,
            new ArchiveAttemptFinish(ArchiveAttemptResult.Success, BaseTime.AddMinutes(1), 60, 100, "remote-hash", null, null),
            CancellationToken.None);
        Assert.Equal(ArchiveAttemptResult.Success, finished.Result);
        Assert.Equal(60, finished.BytesTransferred);
        Assert.Equal("remote-hash", finished.ChecksumRemote);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.FinishAttemptAsync(
            Guid.NewGuid(),
            new ArchiveAttemptFinish(ArchiveAttemptResult.Failure, BaseTime, 0, 0, null, "E", "M"),
            CancellationToken.None));

        await Assert.ThrowsAsync<ArgumentNullException>(() => store.FinishAttemptAsync(
            attempt.Id,
            null!,
            CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.RecordCopyFailureAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.CommitVerifiedCopyAsync(null!, CancellationToken.None));

        await store.RecordCopyFailureAsync(
            new ArchiveCopyFailure(objectId, volumeId, "remote/a.dcm", 100, "hash-a", 2),
            CancellationToken.None);
        var failedResume = await store.GetResumeStateAsync(objectId, volumeId, CancellationToken.None);
        Assert.Equal(2, failedResume.AttemptCount);
        Assert.Equal(100, failedResume.ResumeOffset);
        Assert.False(failedResume.HasVerifiedCopy);

        var afterFailure = await GetStorageAsync(database, objectId);
        Assert.Equal(ArchiveStatus.Failed, afterFailure.ArchiveStatus);
        Assert.Null(afterFailure.ArchiveVerifiedAt);

        await store.RecordCopyFailureAsync(
            new ArchiveCopyFailure(objectId, volumeId, "remote/b.dcm", 100, "hash-a", 1),
            CancellationToken.None);
        var copy = await GetCopyAsync(database, objectId, volumeId);
        Assert.Equal("remote/b.dcm", copy.RemotePath);
        Assert.Equal(2, copy.AttemptCount);

        var missingCommit = await store.CommitVerifiedCopyAsync(
            new ArchiveVerifiedCopy(Guid.NewGuid(), volumeId, "remote/x.dcm", 1, "x", 1, BaseTime, 1),
            CancellationToken.None);
        Assert.Equal(ArchiveCommitOutcome.NotFound, missingCommit.Outcome);

        var commit = new ArchiveVerifiedCopy(objectId, volumeId, "remote/a.dcm", 100, "hash-a", 100, BaseTime.AddMinutes(2), 3);
        var committed = await store.CommitVerifiedCopyAsync(commit, CancellationToken.None);
        Assert.Equal(ArchiveCommitOutcome.Committed, committed.Outcome);
        Assert.NotNull(committed.CopyId);

        var stored = await GetStorageAsync(database, objectId);
        Assert.Equal(ArchiveStatus.Archived, stored.ArchiveStatus);
        Assert.Equal(BaseTime.AddMinutes(2), stored.ArchiveVerifiedAt);
        var verifiedCopy = await GetCopyAsync(database, objectId, volumeId);
        Assert.Equal(ArchiveCopyStatus.Verified, verifiedCopy.Status);
        Assert.Equal(100, verifiedCopy.VerifiedSize);
        Assert.Equal(3, verifiedCopy.AttemptCount);

        var verifiedResume = await store.GetResumeStateAsync(objectId, volumeId, CancellationToken.None);
        Assert.True(verifiedResume.HasVerifiedCopy);

        await store.RecordCopyFailureAsync(
            new ArchiveCopyFailure(objectId, volumeId, "remote/fail.dcm", 100, "hash-a", 9),
            CancellationToken.None);
        var unchangedCopy = await GetCopyAsync(database, objectId, volumeId);
        Assert.Equal(ArchiveCopyStatus.Verified, unchangedCopy.Status);
        Assert.Equal("remote/a.dcm", unchangedCopy.RemotePath);

        var repeated = await store.CommitVerifiedCopyAsync(commit, CancellationToken.None);
        Assert.Equal(ArchiveCommitOutcome.AlreadyVerified, repeated.Outcome);
        Assert.Equal(committed.CopyId, repeated.CopyId);
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.QueryJobsAsync(null!, CancellationToken.None));
        Assert.Null(await store.GetCopyBySopInstanceUidAsync(" ", CancellationToken.None));
    }

    [Fact]
    public async Task ArchiveJobStore_QueriesJobsDetailsAndCopies()
    {
        await using var database = new SqliteGatewayDatabase();
        var store = new ArchiveJobStore(database);
        var first = await store.CreateJobAsync(new ArchiveJobCreate(BaseTime, BaseTime.AddHours(1), "w1", 1), CancellationToken.None);
        var second = await store.CreateJobAsync(new ArchiveJobCreate(BaseTime.AddMinutes(1), BaseTime.AddHours(1), "w2", 2), CancellationToken.None);
        await store.TryTransitionJobAsync(first.Id, ArchiveJobStatus.Pending, ArchiveJobStatus.Running, 0, 0, BaseTime, null, null, CancellationToken.None);
        await store.TryTransitionJobAsync(first.Id, ArchiveJobStatus.Running, ArchiveJobStatus.Completed, 1, 0, null, BaseTime.AddMinutes(2), null, CancellationToken.None);
        await store.TryTransitionJobAsync(second.Id, ArchiveJobStatus.Pending, ArchiveJobStatus.Cancelled, 0, 0, null, BaseTime.AddMinutes(3), BaseTime.AddMinutes(3), CancellationToken.None);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.QueryJobsAsync(
            new ArchiveJobQuery(null, 0, 0),
            CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.QueryJobsAsync(
            new ArchiveJobQuery(null, ArchiveJobQueryLimits.MaxListLimit + 1, 0),
            CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.QueryJobsAsync(
            new ArchiveJobQuery(null, 10, -1),
            CancellationToken.None));

        var all = await store.QueryJobsAsync(new ArchiveJobQuery(null, 10, 0), CancellationToken.None);
        Assert.Equal(2, all.Total);
        Assert.Equal([first.Id, second.Id], all.Items.Select(item => item.Id));

        var completed = await store.QueryJobsAsync(new ArchiveJobQuery(ArchiveJobStatus.Completed, 10, 0), CancellationToken.None);
        Assert.Equal(first.Id, Assert.Single(completed.Items).Id);

        var byIdAsc = await store.QueryJobsAsync(
            new ArchiveJobQuery(null, 10, 0, ArchiveJobSortField.Id, false),
            CancellationToken.None);
        Assert.Equal(2, byIdAsc.Items.Count);
        var byIdDesc = await store.QueryJobsAsync(
            new ArchiveJobQuery(null, 10, 0, ArchiveJobSortField.Id, true),
            CancellationToken.None);
        Assert.Equal(2, byIdDesc.Items.Count);
        var byStatusAsc = await store.QueryJobsAsync(
            new ArchiveJobQuery(null, 10, 0, ArchiveJobSortField.Status, false),
            CancellationToken.None);
        Assert.Equal(2, byStatusAsc.Items.Count);
        var byStatusDesc = await store.QueryJobsAsync(
            new ArchiveJobQuery(null, 10, 0, ArchiveJobSortField.Status, true),
            CancellationToken.None);
        Assert.Equal(2, byStatusDesc.Items.Count);
        var byStartedAsc = await store.QueryJobsAsync(
            new ArchiveJobQuery(null, 10, 0, ArchiveJobSortField.StartedAt, false),
            CancellationToken.None);
        Assert.Equal(2, byStartedAsc.Items.Count);
        var page = await store.QueryJobsAsync(new ArchiveJobQuery(null, 1, 1), CancellationToken.None);
        Assert.Equal(2, page.Total);
        Assert.Single(page.Items);
        var empty = await store.QueryJobsAsync(new ArchiveJobQuery(null, 10, 5), CancellationToken.None);
        Assert.Empty(empty.Items);

        IArchiveJobQueryService queryService = store;
        Assert.Null(await queryService.GetJobAsync(Guid.NewGuid(), CancellationToken.None));
        var objectId = await SeedObjectAsync(database, "1.2.3.99", "1.2.3", "1.2.3.99", "spool/objects/z.dcm", 10, "hash-z");
        await database.WithContextAsync(async context =>
        {
            var runningJob = await store.CreateJobAsync(new ArchiveJobCreate(BaseTime, BaseTime.AddHours(1), "w3", 2), CancellationToken.None);
            context.ArchiveJobs.Add(new ArchiveJob
            {
                Id = Guid.NewGuid(),
                Status = ArchiveJobStatus.Completed,
                Window = "legacy",
                TotalObjects = 1,
                CompletedObjects = 1,
                StartedAt = BaseTime,
                FinishedAt = BaseTime.AddMinutes(1),
            });
            context.ArchiveAttempts.AddRange(
                new ArchiveAttempt
                {
                    Id = Guid.NewGuid(),
                    ArchiveJobId = runningJob.Id,
                    ObjectId = objectId,
                    StartedAt = BaseTime,
                    EndedAt = BaseTime.AddMinutes(1),
                    Result = ArchiveAttemptResult.Success,
                    BytesTransferred = 10,
                    ResumeOffset = 10,
                    ChecksumRemote = "remote-h",
                },
                new ArchiveAttempt
                {
                    Id = Guid.NewGuid(),
                    ArchiveJobId = runningJob.Id,
                    ObjectId = Guid.NewGuid(),
                    StartedAt = BaseTime.AddMinutes(2),
                    Result = ArchiveAttemptResult.Failure,
                    ErrorCode = "ERR",
                    ErrorMessage = "boom",
                });
            await context.SaveChangesAsync();
            var details = await queryService.GetJobAsync(runningJob.Id, CancellationToken.None);
            Assert.NotNull(details);
            Assert.Equal(2, details.Attempts.Count);
            Assert.Equal("1.2.3.99", details.Attempts[0].SopInstanceUid);
            Assert.Null(details.Attempts[1].SopInstanceUid);
        });

        var volumeId = Guid.NewGuid();
        await database.WithContextAsync(async context =>
        {
            context.ArchiveCopies.AddRange(
                new ArchiveCopy
                {
                    Id = Guid.NewGuid(),
                    ObjectId = objectId,
                    VolumeId = volumeId,
                    RemotePath = "remote/failed.dcm",
                    Size = 10,
                    Checksum = "hash-z",
                    Status = ArchiveCopyStatus.Failed,
                    AttemptCount = 1,
                },
                new ArchiveCopy
                {
                    Id = Guid.NewGuid(),
                    ObjectId = objectId,
                    VolumeId = Guid.NewGuid(),
                    RemotePath = "remote/verified.dcm",
                    Size = 10,
                    Checksum = "hash-z",
                    Status = ArchiveCopyStatus.Verified,
                    VerifiedAt = BaseTime,
                    VerifiedSize = 10,
                    AttemptCount = 2,
                });
            await context.SaveChangesAsync();
        });

        Assert.Null(await store.GetCopyBySopInstanceUidAsync(" ", CancellationToken.None));
        Assert.Null(await store.GetCopyBySopInstanceUidAsync("9.9.9", CancellationToken.None));
        var copyDetails = await store.GetCopyBySopInstanceUidAsync(" 1.2.3.99 ", CancellationToken.None);
        Assert.NotNull(copyDetails);
        Assert.Equal("remote/verified.dcm", copyDetails.RemotePath);
        Assert.Equal(ArchiveCopyStatus.Verified, copyDetails.Status);
        Assert.Equal("1.2.3", copyDetails.StudyUid);
        Assert.Equal("1.2.3.99", copyDetails.SeriesUid);
    }

    [Fact]
    public async Task ArchiveCandidateSource_ProjectsFactsWithFallbacks()
    {
        await using var database = new SqliteGatewayDatabase();
        var source = new ArchiveCandidateSource(database);
        Assert.Empty(await source.GetCandidateFactsAsync(CancellationToken.None));

        var objectId = await SeedObjectAsync(database, "1.2.3.5", "study-1", "series-1", "spool/a.dcm", 100, "hash-a");
        var orphanObjectId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        await database.WithContextAsync(async context =>
        {
            context.StorageObjects.Add(new StorageObject
            {
                ObjectId = orphanObjectId,
                LocalPath = "spool/orphan.dcm",
                LocalSize = 5,
                ChecksumValue = "orphan-hash",
                LocalStorageStatus = LocalStorageStatus.Persisted,
                LocalCreatedAt = BaseTime.AddMinutes(1),
            });
            context.TransferJobs.AddRange(
                new TransferJob { ObjectId = objectId, DestinationId = Guid.NewGuid(), Status = TransferJobStatus.Delivered },
                new TransferJob { ObjectId = objectId, DestinationId = Guid.NewGuid(), Status = TransferJobStatus.Failed },
                new TransferJob { ObjectId = orphanObjectId, DestinationId = Guid.NewGuid(), Status = TransferJobStatus.Pending });
            context.ArchiveCopies.AddRange(
                new ArchiveCopy
                {
                    ObjectId = objectId,
                    VolumeId = Guid.NewGuid(),
                    RemotePath = "r/a.dcm",
                    Size = 100,
                    Checksum = "hash-a",
                    Status = ArchiveCopyStatus.Verified,
                    VerifiedAt = BaseTime,
                    AttemptCount = 1,
                },
                new ArchiveCopy
                {
                    ObjectId = orphanObjectId,
                    VolumeId = Guid.NewGuid(),
                    RemotePath = "r/b.dcm",
                    Size = 5,
                    Checksum = "orphan-hash",
                    Status = ArchiveCopyStatus.Failed,
                    AttemptCount = 3,
                });
            context.ArchiveAttempts.AddRange(
                new ArchiveAttempt { ArchiveJobId = jobId, ObjectId = objectId, StartedAt = BaseTime, EndedAt = BaseTime.AddMinutes(1) },
                new ArchiveAttempt { ArchiveJobId = jobId, ObjectId = objectId, StartedAt = BaseTime.AddMinutes(2) },
                new ArchiveAttempt { ArchiveJobId = jobId, ObjectId = orphanObjectId, StartedAt = BaseTime.AddMinutes(3), EndedAt = BaseTime.AddMinutes(4) });
            await context.SaveChangesAsync();
        });

        var facts = await source.GetCandidateFactsAsync(CancellationToken.None);
        Assert.Equal(2, facts.Count);
        var first = facts.Single(fact => fact.ObjectId == objectId);
        Assert.Equal("1.2.3.5", first.SopInstanceUid);
        Assert.True(first.HasVerifiedCopy);
        Assert.True(first.HasActiveAttempt);
        Assert.Equal(0, first.FailedCopyAttempts);
        Assert.Equal(BaseTime.AddMinutes(2), first.LastAttemptAt);
        Assert.Equal(
            [TransferJobStatus.Delivered, TransferJobStatus.Failed],
            first.TransferStatuses.OrderBy(status => status));
        var orphan = facts.Single(fact => fact.ObjectId == orphanObjectId);
        Assert.Equal(string.Empty, orphan.SopInstanceUid);
        Assert.False(orphan.HasVerifiedCopy);
        Assert.False(orphan.HasActiveAttempt);
        Assert.Equal(3, orphan.FailedCopyAttempts);
        Assert.Single(orphan.TransferStatuses);
    }

    [Fact]
    public async Task CleanupExecutionStore_PersistsRecordsAndQueriesByJob()
    {
        await using var database = new SqliteGatewayDatabase();
        var store = new CleanupExecutionStore(database);
        var objectId = await SeedObjectAsync(database, "1.2.3.6", "study-1", "series-1", "spool/b.dcm", 200, "hash-b");
        var copyId = Guid.NewGuid();
        var verifiedCopyId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        await database.WithContextAsync(async context =>
        {
            context.ArchiveCopies.AddRange(
                new ArchiveCopy
                {
                    Id = copyId,
                    ObjectId = objectId,
                    VolumeId = Guid.NewGuid(),
                    RemotePath = "r/b.dcm",
                    Size = 200,
                    Checksum = "hash-b",
                    Status = ArchiveCopyStatus.Failed,
                    AttemptCount = 1,
                },
                new ArchiveCopy
                {
                    Id = verifiedCopyId,
                    ObjectId = objectId,
                    VolumeId = Guid.NewGuid(),
                    RemotePath = "r/b2.dcm",
                    Size = 200,
                    Checksum = "hash-b",
                    Status = ArchiveCopyStatus.Verified,
                    VerifiedAt = BaseTime,
                    VerifiedSize = 200,
                });
            context.TransferJobs.Add(new TransferJob { ObjectId = objectId, DestinationId = Guid.NewGuid(), Status = TransferJobStatus.Delivered });
            context.CleanupJobs.Add(new CleanupJob
            {
                Id = jobId,
                Mode = CleanupJobMode.VerifiedCleanup,
                Status = CleanupJobStatus.Running,
                CandidateCount = 1,
                CandidateBytes = 200,
                TotalBytes = 200,
                StartedAt = BaseTime,
            });
            context.CleanupRecords.Add(new CleanupRecord
            {
                CleanupJobId = jobId,
                ObjectId = objectId,
                LocalPath = "spool/b.dcm",
                SizeBytes = 200,
                VerifiedCopyId = copyId,
                Reason = "retention",
                Outcome = CleanupRecordOutcome.Pending,
            });
            context.StorageObjects.Add(new StorageObject
            {
                ObjectId = Guid.NewGuid(),
                LocalPath = "spool/orphan.dcm",
                LocalSize = 1,
                ChecksumValue = "orphan",
                LocalStorageStatus = LocalStorageStatus.Persisted,
                LocalCreatedAt = BaseTime.AddMinutes(5),
            });
            await context.SaveChangesAsync();
        });

        var candidates = await store.GetCandidatesAsync(CancellationToken.None);
        Assert.Equal(2, candidates.Count);
        var candidate = candidates.Single(item => item.ObjectId == objectId);
        Assert.Equal("1.2.3.6", candidate.SopInstanceUid);
        Assert.Equal(verifiedCopyId, candidate.VerifiedCopyId);
        Assert.Equal(ArchiveCopyStatus.Verified, candidate.CopyStatus);
        Assert.Equal(LocalStorageStatus.Persisted, candidate.LocalStorageStatus);
        Assert.Equal([TransferJobStatus.Delivered], candidate.TransferStatuses);
        Assert.Empty(candidates.Single(item => item.ObjectId != objectId).TransferStatuses);

        Assert.Empty(await store.ListByJobAsync(Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.CreateCleanupJobAsync(
            CleanupJobMode.VerifiedCleanup,
            null!,
            0,
            BaseTime,
            CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.CreateCleanupJobAsync(
            CleanupJobMode.VerifiedCleanup,
            [],
            0,
            BaseTime,
            CancellationToken.None));

        var created = await store.CreateCleanupJobAsync(
            CleanupJobMode.VerifiedCleanup,
            [
                new CleanupPreparedRecord(objectId, "1.2.3.6", "spool/b.dcm", 200, verifiedCopyId, "retention"),
                new CleanupPreparedRecord(Guid.NewGuid(), null, "spool/c.dcm", 50, null, "retention"),
            ],
            totalBytes: 250,
            startedAt: BaseTime,
            CancellationToken.None);
        Assert.Equal(2, created.Job.CandidateCount);
        Assert.Equal(250, created.Job.CandidateBytes);
        Assert.Equal(250, created.Job.TotalBytes);
        Assert.Equal(2, created.Records.Count);

        IReadOnlyList<CleanupRecordDetails> records = await store.ListByJobAsync(created.Job.Id, CancellationToken.None);
        Assert.Equal(2, records.Count);
        Assert.Equal("1.2.3.6", records.Single(record => record.ObjectId == objectId).SopInstanceUid);
        Assert.Null(records.Single(record => record.ObjectId != objectId).SopInstanceUid);

        var deletedId = created.Records[0].RecordId;
        await store.MarkRecordDeletedAsync(deletedId, BaseTime.AddMinutes(1), CancellationToken.None);
        await store.MarkRecordDeletedAsync(Guid.NewGuid(), BaseTime.AddMinutes(1), CancellationToken.None);
        var afterDeleted = await store.ListByJobAsync(created.Job.Id, CancellationToken.None);
        Assert.Equal(CleanupRecordOutcome.Deleted, afterDeleted.Single(record => record.Id == deletedId).Outcome);
        Assert.Equal(BaseTime.AddMinutes(1), afterDeleted.Single(record => record.Id == deletedId).DeletedAt);

        var failedId = created.Records[1].RecordId;
        await store.MarkRecordFailedAsync(failedId, "E_DENY", "blocked", BaseTime.AddMinutes(2), CancellationToken.None);
        await store.MarkRecordFailedAsync(Guid.NewGuid(), "E", "m", BaseTime, CancellationToken.None);
        var afterFailed = await store.ListByJobAsync(created.Job.Id, CancellationToken.None);
        var failedRecord = afterFailed.Single(record => record.Id == failedId);
        Assert.Equal(CleanupRecordOutcome.Failed, failedRecord.Outcome);
        Assert.Equal("E_DENY", failedRecord.ErrorCode);
        Assert.Null(failedRecord.DeletedAt);

        await store.MarkObjectDeletedAsync(objectId, BaseTime.AddMinutes(3), CancellationToken.None);
        await store.MarkObjectDeletedAsync(Guid.NewGuid(), BaseTime.AddMinutes(3), CancellationToken.None);
        var storage = await GetStorageAsync(database, objectId);
        Assert.Equal(LocalStorageStatus.Deleted, storage.LocalStorageStatus);
        Assert.Equal(BaseTime.AddMinutes(3), storage.LocalDeletedAt);

        await store.FinalizeCleanupJobAsync(created.Job.Id, CleanupJobStatus.Failed, 1, 1, BaseTime.AddMinutes(4), CancellationToken.None);
        await store.FinalizeCleanupJobAsync(Guid.NewGuid(), CleanupJobStatus.Failed, 0, 0, BaseTime, CancellationToken.None);
        await database.WithContextAsync(async context =>
        {
            var job = await context.CleanupJobs.SingleAsync(item => item.Id == created.Job.Id);
            Assert.Equal(CleanupJobStatus.Failed, job.Status);
            Assert.Equal(1, job.DeletedCount);
            Assert.Equal(1, job.FailedCount);
            Assert.Equal(BaseTime.AddMinutes(4), job.FinishedAt);
        });
    }

    [Fact]
    public async Task RemoteStorageVolumeStore_ReusesOrCreatesRemoteVolume()
    {
        await using var database = new SqliteGatewayDatabase();
        var store = new RemoteStorageVolumeStore(database);
        await Assert.ThrowsAsync<ArgumentException>(() => store.EnsureRemoteVolumeAsync(" ", CancellationToken.None));

        var localId = Guid.NewGuid();
        await database.WithContextAsync(async context =>
        {
            context.StorageVolumes.Add(new StorageVolume
            {
                Id = localId,
                Path = "/mnt/archive",
                Kind = StorageVolumeKind.Local,
                Status = StorageVolumeStatus.Normal,
            });
            await context.SaveChangesAsync();
        });

        var adopted = await store.EnsureRemoteVolumeAsync(" /mnt/archive ", CancellationToken.None);
        Assert.Equal(localId, adopted);
        await database.WithContextAsync(async context =>
        {
            Assert.Equal(StorageVolumeKind.Remote, (await context.StorageVolumes.SingleAsync(item => item.Id == localId)).Kind);
        });
        Assert.Equal(localId, await store.EnsureRemoteVolumeAsync("/mnt/archive", CancellationToken.None));

        var created = await store.EnsureRemoteVolumeAsync("/mnt/new-archive", CancellationToken.None);
        Assert.NotEqual(Guid.Empty, created);
        await database.WithContextAsync(async context =>
        {
            var volume = await context.StorageVolumes.SingleAsync(item => item.Id == created);
            Assert.Equal("/mnt/new-archive", volume.Path);
            Assert.Equal(StorageVolumeKind.Remote, volume.Kind);
            Assert.Equal(StorageVolumeStatus.Normal, volume.Status);
        });
        Assert.Equal(created, await store.EnsureRemoteVolumeAsync("/mnt/new-archive", CancellationToken.None));
    }

    [Fact]
    public async Task RestoreCandidateSource_FiltersVerifiedCopiesByStudyAndSeries()
    {
        await using var database = new SqliteGatewayDatabase();
        var source = new RestoreCandidateSource(database);
        Assert.Empty(await source.GetVerifiedCandidatesAsync(null, null, CancellationToken.None));

        var objectId = await SeedObjectAsync(database, "1.2.3.7", "study-a", "series-a", "spool/c.dcm", 300, "hash-c");
        var otherId = await SeedObjectAsync(database, "1.2.3.8", "study-b", "series-b", "spool/d.dcm", 400, "hash-d");
        var pendingOnlyId = await SeedObjectAsync(database, "1.2.3.9", "study-a", "series-a", "spool/e.dcm", 500, "hash-e");
        await database.WithContextAsync(async context =>
        {
            context.ArchiveCopies.AddRange(
                new ArchiveCopy
                {
                    Id = Guid.NewGuid(),
                    ObjectId = objectId,
                    VolumeId = Guid.NewGuid(),
                    RemotePath = "remote/c.dcm",
                    Size = 300,
                    Checksum = "hash-c",
                    Status = ArchiveCopyStatus.Verified,
                    VerifiedAt = BaseTime,
                },
                new ArchiveCopy
                {
                    Id = Guid.NewGuid(),
                    ObjectId = otherId,
                    VolumeId = Guid.NewGuid(),
                    RemotePath = "remote/d.dcm",
                    Size = 400,
                    Checksum = "hash-d",
                    Status = ArchiveCopyStatus.Verified,
                    VerifiedAt = BaseTime,
                },
                new ArchiveCopy
                {
                    Id = Guid.NewGuid(),
                    ObjectId = pendingOnlyId,
                    VolumeId = Guid.NewGuid(),
                    RemotePath = "remote/e.dcm",
                    Size = 500,
                    Checksum = "hash-e",
                    Status = ArchiveCopyStatus.Pending,
                });
            await context.SaveChangesAsync();
        });

        var all = await source.GetVerifiedCandidatesAsync(null, null, CancellationToken.None);
        Assert.Equal([objectId, otherId], all.Select(candidate => candidate.ObjectId));
        var byStudy = await source.GetVerifiedCandidatesAsync(" study-a ", null, CancellationToken.None);
        Assert.Equal(objectId, Assert.Single(byStudy).ObjectId);
        var bySeries = await source.GetVerifiedCandidatesAsync(null, " series-b ", CancellationToken.None);
        Assert.Equal(otherId, Assert.Single(bySeries).ObjectId);
        Assert.Empty(await source.GetVerifiedCandidatesAsync("study-a", "series-b", CancellationToken.None));
        var unfiltered = await source.GetVerifiedCandidatesAsync(" ", " ", CancellationToken.None);
        Assert.DoesNotContain(unfiltered, candidate => candidate.ObjectId == pendingOnlyId);
    }

    [Fact]
    public async Task RestoreCommitStore_HandlesMissingAlreadyRestoredAndRoutingModes()
    {
        await using var database = new SqliteGatewayDatabase();
        var optionsNone = new StorageOptions
        {
            Archive = new StorageArchiveOptions { RestoreJobRoutingMode = ArchiveRestoreJobRoutingMode.None },
        };
        var store = new RestoreCommitStore(database, optionsNone, new StubRoutingEngine());
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.CommitRestoreAsync(null!, CancellationToken.None));

        var objectId = await SeedObjectAsync(database, "1.2.3.10", "study-r", "series-r", "spool/r.dcm", 600, "hash-r");
        var state = await store.GetObjectStateAsync(objectId, CancellationToken.None);
        Assert.NotNull(state);
        Assert.Equal("1.2.3.10", state.SopInstanceUid);
        Assert.Null(await store.GetObjectStateAsync(Guid.NewGuid(), CancellationToken.None));

        var dicomMissing = await store.CommitRestoreAsync(
            new RestoreCommitRequest(Guid.NewGuid(), Guid.NewGuid(), "operator", BaseTime),
            CancellationToken.None);
        Assert.Equal(RestoreCommitOutcome.ObjectMissing, dicomMissing.Outcome);

        await database.WithContextAsync(async context =>
        {
            context.DicomObjects.Add(new DicomObject
            {
                Id = Guid.NewGuid(),
                SopInstanceUid = "1.2.3.11",
                SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                StudyUid = "study-orphan",
                SeriesUid = "series-orphan",
                FilePath = "spool/orphan.dcm",
                Size = 1,
                Checksum = "orphan",
            });
            await context.SaveChangesAsync();
        });
        var orphanDicomId = await database.WithContextAsync(async context =>
        {
            var dicom = await context.DicomObjects.SingleAsync(item => item.SopInstanceUid == "1.2.3.11");
            return dicom.Id;
        });
        var storageMissing = await store.CommitRestoreAsync(
            new RestoreCommitRequest(orphanDicomId, Guid.NewGuid(), "operator", BaseTime),
            CancellationToken.None);
        Assert.Equal(RestoreCommitOutcome.StorageMissing, storageMissing.Outcome);

        var restored = await store.CommitRestoreAsync(
            new RestoreCommitRequest(objectId, Guid.NewGuid(), "operator", BaseTime),
            CancellationToken.None);
        Assert.Equal(RestoreCommitOutcome.Committed, restored.Outcome);
        Assert.Equal(0, restored.CreatedJobCount);
        var storage = await GetStorageAsync(database, objectId);
        Assert.Equal(LocalStorageStatus.Persisted, storage.LocalStorageStatus);
        Assert.Equal(ArchiveStatus.Restored, storage.ArchiveStatus);
        Assert.Null(storage.LocalDeletedAt);

        var repeated = await store.CommitRestoreAsync(
            new RestoreCommitRequest(objectId, Guid.NewGuid(), "operator", BaseTime.AddMinutes(1)),
            CancellationToken.None);
        Assert.Equal(RestoreCommitOutcome.AlreadyRestored, repeated.Outcome);

        await store.WriteRestoreAuditAsync(objectId, "operator", AuditOutcome.Success, BaseTime, null, CancellationToken.None);
        await store.WriteRestoreAuditAsync(objectId, "operator", AuditOutcome.Failure, BaseTime, "E_RESTORE", CancellationToken.None);
        await store.WriteRestoreAlertAsync(objectId, "1.2.3.10", "E_RESTORE", "broken", BaseTime, CancellationToken.None);
        await database.WithContextAsync(async context =>
        {
            var audits = await context.AuditEvents.Where(entry => entry.Resource.Contains("storage_object")).ToArrayAsync();
            Assert.Contains(audits, entry => entry.Action == ArchiveAuditActions.Restored && !entry.Resource.Contains("error="));
            Assert.Contains(audits, entry => entry.Action == ArchiveAuditActions.RestoreFailed && entry.Resource.Contains("error=E_RESTORE"));
            var alert = await context.AlertEvents.SingleAsync(entry => entry.AlertType == ArchiveAlertTypes.RestoreFailed);
            Assert.Contains("E_RESTORE", alert.Message);
        });

        var matchedDestination = Guid.NewGuid();
        var unmatchedDestination = Guid.NewGuid();
        var routing = new StubRoutingEngine
        {
            Next = new RoutingDecision(true, [matchedDestination, matchedDestination], Guid.NewGuid(), null, "snapshot-1"),
        };
        var storeCurrent = new RestoreCommitStore(
            database,
            new StorageOptions { Archive = new StorageArchiveOptions { RestoreJobRoutingMode = ArchiveRestoreJobRoutingMode.CurrentRules } },
            routing);
        await ResetStorageAsync(database, objectId);
        var current = await storeCurrent.CommitRestoreAsync(
            new RestoreCommitRequest(objectId, Guid.NewGuid(), "operator", BaseTime.AddMinutes(2)),
            CancellationToken.None);
        Assert.Equal(RestoreCommitOutcome.Committed, current.Outcome);
        Assert.Equal(1, current.CreatedJobCount);

        routing.Next = RoutingDecision.NoRoute("NO_MATCHING_RULE");
        await ResetStorageAsync(database, objectId);
        var noRoute = await storeCurrent.CommitRestoreAsync(
            new RestoreCommitRequest(objectId, Guid.NewGuid(), "operator", BaseTime.AddMinutes(3)),
            CancellationToken.None);
        Assert.Equal(RestoreCommitOutcome.Committed, noRoute.Outcome);
        Assert.Equal(0, noRoute.CreatedJobCount);
        await database.WithContextAsync(async context =>
        {
            var dicom = await context.DicomObjects.SingleAsync(item => item.Id == objectId);
            Assert.Equal(RoutingStatus.NoRoute, dicom.RoutingStatus);
            Assert.Null(dicom.RouteRuleId);
        });

        var storeOriginal = new RestoreCommitStore(
            database,
            new StorageOptions { Archive = new StorageArchiveOptions { RestoreJobRoutingMode = ArchiveRestoreJobRoutingMode.OriginalDestinations } },
            routing);
        await ResetStorageAsync(database, objectId);
        var originalRuleId = Guid.NewGuid();
        await database.WithContextAsync(async context =>
        {
            context.TransferJobs.Add(new TransferJob
            {
                Id = Guid.NewGuid(),
                ObjectId = objectId,
                DestinationId = unmatchedDestination,
                Status = TransferJobStatus.Delivered,
                StatusChangedAt = BaseTime.AddMinutes(3),
                CreatedAt = BaseTime.AddMinutes(3),
                RouteRuleId = originalRuleId,
                RouteSnapshotHash = "snapshot-old",
            });
            await context.SaveChangesAsync();
        });
        var original = await storeOriginal.CommitRestoreAsync(
            new RestoreCommitRequest(objectId, Guid.NewGuid(), "operator", BaseTime.AddMinutes(4)),
            CancellationToken.None);
        Assert.Equal(RestoreCommitOutcome.Committed, original.Outcome);
        Assert.Equal(1, original.CreatedJobCount);
        await database.WithContextAsync(async context =>
        {
            var jobs = await context.TransferJobs.Where(job => job.ObjectId == objectId).ToArrayAsync();
            Assert.Equal(3, jobs.Length);
            var created = jobs.Single(job => job.DestinationId == unmatchedDestination && job.Status == TransferJobStatus.Pending);
            Assert.Equal(originalRuleId, created.RouteRuleId);
            Assert.Equal("snapshot-old", created.RouteSnapshotHash);
        });
    }

    [Fact]
    public async Task StorageVolumeStore_CreatesUpdatesAndSnapshotsVolumes()
    {
        await using var database = new SqliteGatewayDatabase();
        Assert.Throws<ArgumentNullException>(() => new StorageVolumeStore(null!));
        var store = new StorageVolumeStore(database);
        await Assert.ThrowsAsync<ArgumentException>(() => store.EnsureLocalVolumeAsync(" ", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.GetByPathAsync(" ", CancellationToken.None));

        var created = await store.EnsureLocalVolumeAsync(" /mnt/local ", CancellationToken.None);
        Assert.Equal("/mnt/local", created.Path);
        Assert.Equal(StorageVolumeKind.Local, created.Kind);
        Assert.Equal(StorageVolumeStatus.Normal, created.Status);
        var again = await store.EnsureLocalVolumeAsync("/mnt/local", CancellationToken.None);
        Assert.Equal(created.Id, again.Id);

        var reference = await store.EnsureVolumeAsync("/mnt/local", CancellationToken.None);
        Assert.Equal(created.Id, reference.Id);
        Assert.Equal("/mnt/local", reference.Path);

        Assert.Null(await store.GetByPathAsync("/mnt/missing", CancellationToken.None));
        Assert.Null(await store.GetSnapshotByPathAsync("/mnt/missing", CancellationToken.None));
        var found = await store.GetByPathAsync("/mnt/local", CancellationToken.None);
        Assert.Equal(created.Id, found!.Id);

        var checkedAt = BaseTime.AddMinutes(10);
        var changedAt = BaseTime.AddMinutes(5);
        await store.UpdateSnapshotAsync(
            created.Id,
            capacityBytes: 1000,
            freeBytes: 200,
            spoolUsedBytes: 300,
            reservedBytes: 100,
            StorageVolumeStatus.Warning,
            checkedAt,
            changedAt,
            CancellationToken.None);
        await store.UpdateSnapshotAsync(
            Guid.NewGuid(),
            1,
            1,
            1,
            1,
            StorageVolumeStatus.Normal,
            checkedAt,
            null,
            CancellationToken.None);

        var snapshot = await store.GetSnapshotByPathAsync("/mnt/local", CancellationToken.None);
        Assert.NotNull(snapshot);
        Assert.Equal(created.Id, snapshot.VolumeId);
        Assert.Equal(1000, snapshot.CapacityBytes);
        Assert.Equal(200, snapshot.FreeBytes);
        Assert.Equal(300, snapshot.SpoolUsedBytes);
        Assert.Equal(100, snapshot.ReservedBytes);
        Assert.Equal(StorageVolumeStatus.Warning, snapshot.Status);
        Assert.Equal(checkedAt, snapshot.LastCheckedAt);
        Assert.Equal(changedAt, snapshot.StateChangedAt);
    }

    [Fact]
    public async Task SpoolObjectIndex_IndexesKnownPathsAndMarksMissingObjects()
    {
        await using var database = new SqliteGatewayDatabase();
        Assert.Throws<ArgumentNullException>(() => new SpoolObjectIndex(null!));
        var index = new SpoolObjectIndex(database);
        await Assert.ThrowsAsync<ArgumentNullException>(() => index.MarkMissingAsync(null!, BaseTime, CancellationToken.None));
        Assert.Empty(await index.MarkMissingAsync([], BaseTime, CancellationToken.None));

        var persistedId = await SeedObjectAsync(database, "1.2.3.20", "study-s", "series-s", "spool/keep.dcm", 10, "hash-keep");
        var deletedId = await SeedObjectAsync(database, "1.2.3.21", "study-s", "series-s", "spool/deleted.dcm", 10, "hash-del");
        var orphanId = Guid.NewGuid();
        await database.WithContextAsync(async context =>
        {
            var deleted = await context.StorageObjects.SingleAsync(item => item.ObjectId == deletedId);
            deleted.LocalStorageStatus = LocalStorageStatus.Deleted;
            context.StorageObjects.Add(new StorageObject
            {
                ObjectId = orphanId,
                LocalPath = "spool/orphan.dcm",
                LocalSize = 3,
                ChecksumValue = "hash-orphan",
                LocalStorageStatus = LocalStorageStatus.Persisted,
                LocalCreatedAt = BaseTime,
            });
            await context.SaveChangesAsync();
        });

        var known = await index.GetKnownObjectPathsAsync(CancellationToken.None);
        Assert.Contains("spool/keep.dcm", known);
        Assert.Contains("spool/orphan.dcm", known);
        Assert.DoesNotContain("spool/deleted.dcm", known);

        Assert.Empty(await index.MarkMissingAsync(["spool/unknown.dcm"], BaseTime, CancellationToken.None));
        Assert.Empty(await index.MarkMissingAsync(["spool/deleted.dcm"], BaseTime, CancellationToken.None));

        var results = await index.MarkMissingAsync(["spool/keep.dcm"], BaseTime.AddMinutes(1), CancellationToken.None);
        var result = Assert.Single(results);
        Assert.Equal(persistedId, result.ObjectId);
        Assert.Equal("1.2.3.20", result.SopInstanceUid);
        var storage = await GetStorageAsync(database, persistedId);
        Assert.Equal(LocalStorageStatus.Missing, storage.LocalStorageStatus);
        await database.WithContextAsync(async context =>
        {
            var protectionEvent = await context.StorageProtectionEvents.SingleAsync();
            Assert.Equal(StorageProtectionEventType.StartupConsistency, protectionEvent.EventType);
            Assert.Equal(SpoolObjectIndex.MissingObjectReasonCode, protectionEvent.ReasonCode);
            Assert.Equal("1.2.3.20", protectionEvent.SopInstanceUid);
            Assert.Equal(BaseTime.AddMinutes(1), protectionEvent.OccurredAt);
        });
    }

    [Fact]
    public async Task StorageProtectionEventWriter_PersistsTruncatedEntries()
    {
        await using var database = new SqliteGatewayDatabase();
        Assert.Throws<ArgumentNullException>(() => new StorageProtectionEventWriter(null!));
        var writer = new StorageProtectionEventWriter(database);
        await Assert.ThrowsAsync<ArgumentNullException>(() => writer.WriteAsync(null!, CancellationToken.None));

        var explicitId = Guid.NewGuid();
        await writer.WriteAsync(
            new StorageProtectionEventEntry(
                null,
                StorageProtectionEventType.CapacityRejected,
                StorageVolumeStatus.Normal,
                StorageVolumeStatus.Warning,
                new string('C', StorageProtectionEventWriter.MaxReasonCodeLength + 10),
                new string('M', StorageProtectionEventWriter.MaxReasonMessageLength + 10),
                100,
                20,
                5,
                null,
                null,
                new string('S', StorageProtectionEventWriter.MaxSopInstanceUidLength + 5),
                BaseTime,
                explicitId),
            CancellationToken.None);
        await writer.WriteAsync(
            new StorageProtectionEventEntry(
                Guid.NewGuid(),
                StorageProtectionEventType.StartupConsistency,
                null,
                null,
                null,
                "short",
                0,
                0,
                0,
                0.5,
                10,
                null,
                BaseTime),
            CancellationToken.None);
        await writer.WriteAsync(
            new StorageProtectionEventEntry(
                null,
                StorageProtectionEventType.StartupConsistency,
                null,
                null,
                string.Empty,
                string.Empty,
                0,
                0,
                0,
                null,
                null,
                string.Empty,
                BaseTime),
            CancellationToken.None);

        await database.WithContextAsync(async context =>
        {
            var rows = await context.StorageProtectionEvents.OrderBy(item => item.OccurredAt).ToArrayAsync();
            Assert.Equal(3, rows.Length);
            var first = rows.Single(item => item.Id == explicitId);
            Assert.Equal(StorageProtectionEventWriter.MaxReasonCodeLength, first.ReasonCode!.Length);
            Assert.Equal(StorageProtectionEventWriter.MaxReasonMessageLength, first.ReasonMessage!.Length);
            Assert.Equal(StorageProtectionEventWriter.MaxSopInstanceUidLength, first.SopInstanceUid!.Length);
            Assert.Equal(StorageVolumeStatus.Normal, first.FromStatus);
            Assert.Equal(StorageVolumeStatus.Warning, first.ToStatus);
            Assert.Contains(rows, row => row.Id != explicitId && row.ReasonMessage == "short" && row.ThresholdPercent == 0.5);
            Assert.Contains(rows, row => row.ReasonCode == string.Empty && row.ReasonMessage == string.Empty);
        });
    }

    [Fact]
    public async Task ArchiveJobStore_CommitWithoutExistingCopy_CreatesVerifiedCopy()
    {
        await using var database = new SqliteGatewayDatabase();
        var store = new ArchiveJobStore(database);
        var objectId = await SeedObjectAsync(database, "1.2.3.30", "study-c", "series-c", "spool/c.dcm", 10, "hash-c");

        var result = await store.CommitVerifiedCopyAsync(
            new ArchiveVerifiedCopy(objectId, Guid.NewGuid(), "remote/c.dcm", 10, "hash-c", 10, BaseTime, 1),
            CancellationToken.None);

        Assert.Equal(ArchiveCommitOutcome.Committed, result.Outcome);
        Assert.NotNull(result.CopyId);
        await database.WithContextAsync(async context =>
        {
            var copy = await context.ArchiveCopies.SingleAsync(item => item.ObjectId == objectId);
            Assert.Equal(result.CopyId, copy.Id);
            Assert.Equal(ArchiveCopyStatus.Verified, copy.Status);
            Assert.Equal("remote/c.dcm", copy.RemotePath);
        });
    }

    private static async Task<Guid> SeedObjectAsync(
        SqliteGatewayDatabase database,
        string sopInstanceUid,
        string studyUid,
        string seriesUid,
        string localPath,
        long size,
        string checksum)
    {
        var objectId = Guid.NewGuid();
        await using var context = database.CreateDbContext();
        context.DicomObjects.Add(new DicomObject
        {
            Id = objectId,
            SopInstanceUid = sopInstanceUid,
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = studyUid,
            SeriesUid = seriesUid,
            Modality = "OT",
            FilePath = localPath,
            Size = size,
            Checksum = checksum,
            RoutingStatus = RoutingStatus.Routed,
        });
        context.StorageObjects.Add(new StorageObject
        {
            ObjectId = objectId,
            LocalPath = localPath,
            LocalSize = size,
            ChecksumValue = checksum,
            LocalStorageStatus = LocalStorageStatus.Persisted,
            LocalCreatedAt = BaseTime.AddMinutes(-10),
        });
        await context.SaveChangesAsync();
        return objectId;
    }

    private static async Task ResetStorageAsync(SqliteGatewayDatabase database, Guid objectId)
    {
        await using var context = database.CreateDbContext();
        var storage = await context.StorageObjects.SingleAsync(item => item.ObjectId == objectId);
        storage.LocalStorageStatus = LocalStorageStatus.Deleted;
        storage.ArchiveStatus = ArchiveStatus.Archived;
        storage.LocalDeletedAt = BaseTime;
        await context.SaveChangesAsync();
    }

    private static async Task<StorageObject> GetStorageAsync(SqliteGatewayDatabase database, Guid objectId)
    {
        await using var context = database.CreateDbContext();
        return await context.StorageObjects.AsNoTracking().SingleAsync(item => item.ObjectId == objectId);
    }

    private static async Task<ArchiveCopy> GetCopyAsync(SqliteGatewayDatabase database, Guid objectId, Guid volumeId)
    {
        await using var context = database.CreateDbContext();
        return await context.ArchiveCopies.AsNoTracking().SingleAsync(item => item.ObjectId == objectId && item.VolumeId == volumeId);
    }

    private sealed class StubRoutingEngine : IRoutingEngine
    {
        public RoutingDecision Next { get; set; } = RoutingDecision.NoRoute("NO_ROUTE_RULES");

        public Task<RoutingDecision> RouteAsync(CStoreMetadata metadata, CancellationToken cancellationToken)
            => Task.FromResult(Next);
    }

    private sealed class SqliteGatewayDatabase : IDbContextFactory<GatewayDbContext>, IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<GatewayDbContext> _options;

        public SqliteGatewayDatabase()
        {
            _connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
            _connection.Open();
            _options = new DbContextOptionsBuilder<GatewayDbContext>()
                .UseSqlite(_connection)
                .ReplaceService<IModelCustomizer, DateTimeOffsetSqliteModelCustomizer>()
                .Options;
            using var context = new GatewayDbContext(_options);
            context.Database.EnsureCreated();
        }

        public GatewayDbContext CreateDbContext() => new(_options);

        public Task<GatewayDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());

        public async Task WithContextAsync(Func<GatewayDbContext, Task> action)
        {
            await using var context = CreateDbContext();
            await action(context);
        }

        public async Task<T> WithContextAsync<T>(Func<GatewayDbContext, Task<T>> action)
        {
            await using var context = CreateDbContext();
            return await action(context);
        }

        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }

    private sealed class DateTimeOffsetSqliteModelCustomizer : IModelCustomizer
    {
        private readonly ModelCustomizer _inner;

        public DateTimeOffsetSqliteModelCustomizer(ModelCustomizerDependencies dependencies)
        {
            _inner = new ModelCustomizer(dependencies);
        }

        public void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            _inner.Customize(modelBuilder, context);
            var converter = new ValueConverter<DateTimeOffset, long>(
                value => value.UtcTicks,
                value => new DateTimeOffset(value, TimeSpan.Zero));
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTimeOffset) || property.ClrType == typeof(DateTimeOffset?))
                    {
                        property.SetValueConverter(converter);
                    }
                }
            }
        }
    }
}
