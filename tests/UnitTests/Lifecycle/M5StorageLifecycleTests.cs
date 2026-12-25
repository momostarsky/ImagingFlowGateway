using System.Security.Cryptography;
using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Lifecycle;

namespace ImagingFlow.Gateway.UnitTests.Lifecycle;

public sealed class M5StorageLifecycleTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 2, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Old = Now.AddDays(-10);
    private static readonly string[] RestorePaths = ["a.dcm", "b.dcm"];

    [Fact]
    public void ArchiveOptionsValidator_ReportsInvalidValues()
    {
        var invalid = new StorageArchiveOptions
        {
            Enabled = true,
            RemoteRootPath = "relative/path",
            WindowStart = "25:00",
            WindowEnd = "bad",
            ChunkSizeBytes = 0,
            OperationTimeoutSeconds = 0,
            MaxAttemptsPerObject = 0,
            RetryBaseDelaySeconds = 10,
            RetryMaxDelaySeconds = 1,
            PollIntervalSeconds = 0,
            MinObjectAgeDays = -1,
            MaxObjectsPerBatch = 0,
            MaxBytesPerBatch = 0,
            RestoreJobRoutingMode = (ArchiveRestoreJobRoutingMode)999,
        };
        var errors = StorageArchiveOptionsValidator.Validate(invalid);
        Assert.True(errors.Count >= 10);
        Assert.Contains(errors, error => error.Contains("RemoteRootPath", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("WindowStart", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("RetryMaxDelaySeconds", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("RestoreJobRoutingMode", StringComparison.Ordinal));

        var valid = new StorageArchiveOptions { Enabled = false };
        Assert.Empty(StorageArchiveOptionsValidator.Validate(valid));

        Assert.True(StorageArchiveOptions.TryParseWindowTime(" 3:05 ", out var parsed));
        Assert.Equal(new TimeOnly(3, 5), parsed);
        Assert.False(StorageArchiveOptions.TryParseWindowTime("24:00", out _));
    }

    [Fact]
    public void SyncWindow_OpenAndClosedBoundaries_AreLeftClosedRightOpen()
    {
        var open = SyncWindow.Evaluate(new DateTimeOffset(2026, 6, 15, 3, 0, 0, TimeSpan.Zero), new TimeOnly(3, 0), new TimeOnly(6, 0), TimeZoneInfo.Utc);
        var closeBoundary = SyncWindow.Evaluate(new DateTimeOffset(2026, 6, 15, 6, 0, 0, TimeSpan.Zero), new TimeOnly(3, 0), new TimeOnly(6, 0), TimeZoneInfo.Utc);
        var before = SyncWindow.Evaluate(new DateTimeOffset(2026, 6, 15, 2, 59, 59, TimeSpan.Zero), new TimeOnly(3, 0), new TimeOnly(6, 0), TimeZoneInfo.Utc);
        var invalid = SyncWindow.Evaluate(new DateTimeOffset(2026, 6, 15, 4, 0, 0, TimeSpan.Zero), new TimeOnly(3, 0), new TimeOnly(3, 0), TimeZoneInfo.Utc);

        Assert.True(open.IsOpen);
        Assert.Equal("2026-06-15 03:00-06:00", open.WindowKey);
        Assert.False(closeBoundary.IsOpen);
        Assert.Equal(SyncWindowReasons.OutsideWindow, closeBoundary.Reason);
        Assert.False(before.IsOpen);
        Assert.Equal(SyncWindowReasons.InvalidConfig, invalid.Reason);
    }

    [Fact]
    public void SyncWindow_CrossesMidnight_AndHandlesDstBoundaryWithoutThrowing()
    {
        var late = SyncWindow.Evaluate(new DateTimeOffset(2026, 6, 15, 23, 30, 0, TimeSpan.Zero), new TimeOnly(22, 0), new TimeOnly(2, 0), TimeZoneInfo.Utc);
        var early = SyncWindow.Evaluate(new DateTimeOffset(2026, 6, 15, 1, 30, 0, TimeSpan.Zero), new TimeOnly(22, 0), new TimeOnly(2, 0), TimeZoneInfo.Utc);
        var outside = SyncWindow.Evaluate(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero), new TimeOnly(22, 0), new TimeOnly(2, 0), TimeZoneInfo.Utc);

        Assert.True(late.IsOpen);
        Assert.Equal(TimeSpan.FromHours(4), late.WindowEndUtc - late.WindowStartUtc);
        Assert.True(early.IsOpen);
        Assert.True(early.WindowStartUtc < early.WindowEndUtc);
        Assert.False(outside.IsOpen);

        var pacific = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        var utcNow = new DateTimeOffset(2026, 3, 8, 10, 30, 0, TimeSpan.Zero);
        var dst = SyncWindow.Evaluate(utcNow, new TimeOnly(2, 15), new TimeOnly(4, 0), pacific);
        Assert.True(dst.IsOpen);
        Assert.NotNull(dst.WindowStartUtc);
    }

    [Fact]
    public void ArchiveRetryPolicy_ComputesExponentialBackoffWithCap()
    {
        var options = new StorageArchiveOptions { MaxAttemptsPerObject = 3, RetryBaseDelaySeconds = 30, RetryMaxDelaySeconds = 100 };
        Assert.True(ArchiveRetryPolicy.CanRetry(0, options));
        Assert.True(ArchiveRetryPolicy.CanRetry(2, options));
        Assert.False(ArchiveRetryPolicy.CanRetry(3, options));
        Assert.Equal(TimeSpan.Zero, ArchiveRetryPolicy.ComputeDelay(0, options));
        Assert.Equal(TimeSpan.FromSeconds(30), ArchiveRetryPolicy.ComputeDelay(1, options));
        Assert.Equal(TimeSpan.FromSeconds(60), ArchiveRetryPolicy.ComputeDelay(2, options));
        Assert.Equal(TimeSpan.FromSeconds(100), ArchiveRetryPolicy.ComputeDelay(3, options));
        Assert.False(ArchiveRetryPolicy.IsBackoffElapsed(1, Now.AddSeconds(-10), Now, options));
        Assert.True(ArchiveRetryPolicy.IsBackoffElapsed(1, Now.AddSeconds(-31), Now, options));
    }

    [Fact]
    public void CandidateSelector_FiltersInvalidAndAppliesBatchLimits()
    {
        var options = new StorageArchiveOptions { MaxObjectsPerBatch = 2, MaxBytesPerBatch = 100, MaxAttemptsPerObject = 3, RetryBaseDelaySeconds = 30 };
        var objectA = Guid.NewGuid();
        var objectB = Guid.NewGuid();
        var facts = new List<ArchiveCandidateFacts>
        {
            new(objectA, "1.2.1", "spool/objects/a.dcm", 40, "A", LocalStorageStatus.Persisted, Old, [TransferJobStatus.Delivered], false),
            new(objectA, "1.2.1", "spool/objects/a.dcm", 40, "A", LocalStorageStatus.Persisted, Old, [TransferJobStatus.Delivered], false),
            new(objectB, "1.2.2", "spool/objects/b.dcm", 60, "B", LocalStorageStatus.Persisted, Old.AddMinutes(1), [TransferJobStatus.Delivered], false),
            new(Guid.NewGuid(), "1.2.3", "spool/objects/c.dcm", 10, "C", LocalStorageStatus.Persisted, Old.AddMinutes(2), [TransferJobStatus.Delivered], false),
            new(Guid.NewGuid(), "1.2.4", "spool/objects/d.dcm", 10, "D", LocalStorageStatus.Persisted, Old.AddMinutes(2), [TransferJobStatus.Pending], false),
            new(Guid.NewGuid(), "1.2.5", "spool/objects/e.dcm", 10, "E", LocalStorageStatus.Persisted, Old.AddMinutes(2), [TransferJobStatus.Delivered], HasVerifiedCopy: true),
            new(Guid.NewGuid(), "1.2.6", "spool/objects/f.dcm", 10, "F", LocalStorageStatus.Persisted, Now.AddMinutes(-1), [TransferJobStatus.Delivered], false),
            new(Guid.NewGuid(), "1.2.7", "spool/objects/g.dcm", 10, "G", LocalStorageStatus.Persisted, Old.AddMinutes(2), [TransferJobStatus.Delivered], false, FailedCopyAttempts: 3),
            new(Guid.NewGuid(), "1.2.8", "spool/objects/h.dcm", 10, "H", LocalStorageStatus.Persisted, Old.AddMinutes(2), [TransferJobStatus.Delivered], false, FailedCopyAttempts: 1, LastAttemptAt: Now.AddSeconds(-5)),
            new(Guid.NewGuid(), "1.2.9", "spool/objects/i.dcm", 10, "I", LocalStorageStatus.Persisted, Old.AddMinutes(2), [TransferJobStatus.Delivered], false, HasActiveAttempt: true),
            new(Guid.NewGuid(), "1.2.10", "spool/objects/j.dcm", 10, "J", LocalStorageStatus.Pending, Old.AddMinutes(2), [TransferJobStatus.Delivered], false),
        };

        var selected = ArchiveCandidateSelector.Select(facts, Now, options);
        Assert.Equal(2, selected.Count);
        Assert.Equal(objectA, selected[0].ObjectId);
        Assert.Equal(objectB, selected[1].ObjectId);
    }

    [Fact]
    public void RemotePathBuilder_BuildsExpectedPathAndRejectsTraversal()
    {
        var objectId = Guid.Parse("ab123456-0000-0000-0000-000000000000");
        var relative = RemotePathBuilder.BuildRelativePath(objectId, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        Assert.Equal($"2026/01/ab/{objectId:D}.dcm", relative);
        Assert.Throws<ArgumentException>(() => RemotePathBuilder.BuildRelativePath(Guid.Empty, Now));

        var root = Path.Combine(Path.GetTempPath(), $"m5-remote-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            Assert.True(RemotePathBuilder.TryResolveUnderRoot(root, "2026/01/ab/x.dcm", out var full, out _));
            Assert.StartsWith(Path.GetFullPath(root), full, StringComparison.Ordinal);
            Assert.False(RemotePathBuilder.TryResolveUnderRoot(root, "../escape.dcm", out _, out _));
            Assert.False(RemotePathBuilder.TryResolveUnderRoot(root, "a//b.dcm", out _, out _));
            Assert.False(RemotePathBuilder.TryResolveUnderRoot(root, "/abs.dcm", out _, out _));
            Assert.False(RemotePathBuilder.TryResolveUnderRoot("relative", "a.dcm", out _, out _));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MountedAdapter_ProbeWriteReadExistsSizeDelete_AndRejectsInvalidPath()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-adapter-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var adapter = new MountedFileSystemRemoteAdapter(root);
            var probe = await adapter.ProbeAsync(0, CancellationToken.None);
            Assert.True(probe.Available);
            Assert.True(probe.FreeBytes > 0);
            Assert.False((await adapter.ProbeAsync(long.MaxValue, CancellationToken.None)).Available);

            Assert.False((await new MountedFileSystemRemoteAdapter("").ProbeAsync(0, CancellationToken.None)).Available);
            Assert.False((await new MountedFileSystemRemoteAdapter(Path.Combine(root, "missing")).ProbeAsync(0, CancellationToken.None)).Available);

            const string path = "2026/06/aa/object.dcm";
            await adapter.WriteChunkAsync(path, 0, "hello "u8.ToArray(), CancellationToken.None);
            await adapter.WriteChunkAsync(path, 6, "world"u8.ToArray(), CancellationToken.None);
            Assert.Equal(11, await adapter.GetSizeAsync(path, CancellationToken.None));
            Assert.True(await adapter.ExistsAsync(path, CancellationToken.None));
            await using (var stream = await adapter.ReadAsync(path, 0, CancellationToken.None))
            using (var reader = new StreamReader(stream))
            {
                Assert.Equal("hello world", await reader.ReadToEndAsync());
            }

            await adapter.WriteChunkAsync(path, 0, "abc"u8.ToArray(), CancellationToken.None);
            Assert.Equal(3, await adapter.GetSizeAsync(path, CancellationToken.None));
            await adapter.DeleteAsync(path, CancellationToken.None);
            Assert.False(await adapter.ExistsAsync(path, CancellationToken.None));

            var invalid = await Assert.ThrowsAsync<RemoteStorageException>(
                () => adapter.WriteChunkAsync("../bad.dcm", 0, "x"u8.ToArray(), CancellationToken.None));
            Assert.Equal(RemoteStorageErrorCodes.InvalidPath, invalid.ErrorCode);
            var missing = await Assert.ThrowsAsync<RemoteStorageException>(
                () => adapter.ReadAsync("2026/06/aa/missing.dcm", 0, CancellationToken.None));
            Assert.Equal(RemoteStorageErrorCodes.NotFound, missing.ErrorCode);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RemoteStorageErrorClassifier_ClassifiesCommonFailures()
    {
        Assert.Equal(RemoteStorageErrorCodes.PermissionDenied, RemoteStorageErrorClassifier.Classify(new UnauthorizedAccessException()));
        Assert.Equal(RemoteStorageErrorCodes.Timeout, RemoteStorageErrorClassifier.Classify(new TimeoutException()));
        Assert.Equal(RemoteStorageErrorCodes.IoError, RemoteStorageErrorClassifier.Classify(new IOException()));
    }

    [Fact]
    public async Task ChunkedTransfer_SupportsFullResumeAndInterruption()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-transfer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var local = Path.Combine(root, "local.dcm");
            await File.WriteAllBytesAsync(local, Enumerable.Range(0, 10).Select(i => (byte)i).ToArray());
            var remote = Path.Combine(root, "remote");
            Directory.CreateDirectory(remote);
            var adapter = new MountedFileSystemRemoteAdapter(remote);
            var transfer = new ChunkedTransfer(3);

            var full = await transfer.TransferAsync(local, "a/b/c.dcm", 10, 0, adapter, null, CancellationToken.None);
            Assert.True(full.Completed);
            Assert.Equal(10, full.BytesTransferred);

            var initial = await transfer.TransferAsync(local, "a/b/c2seed.dcm", 10, 0, adapter, () => true, CancellationToken.None);
            Assert.False(initial.Completed);
            await adapter.WriteChunkAsync("a/b/c2.dcm", 0, new byte[] { 0, 1, 2, 3 }, CancellationToken.None);
            var resumed = await transfer.TransferAsync(local, "a/b/c2.dcm", 10, 4, adapter, null, CancellationToken.None);
            Assert.True(resumed.Completed);
            Assert.Equal(6, resumed.BytesTransferred);

            var chunks = 0;
            var interrupted = await transfer.TransferAsync(local, "a/b/c3.dcm", 10, 0, adapter, () => ++chunks >= 2, CancellationToken.None);
            Assert.False(interrupted.Completed);
            Assert.True(interrupted.Interrupted);
            Assert.Equal(6, interrupted.ResumeOffset);

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var cancelled = await transfer.TransferAsync(local, "a/b/c4.dcm", 10, 0, adapter, null, cts.Token);
            Assert.True(cancelled.Interrupted);
            Assert.Equal(ArchiveAttemptErrorCodes.Shutdown, cancelled.ErrorCode);

            var mismatch = await transfer.TransferAsync(local, "a/b/c5.dcm", 99, 0, adapter, null, CancellationToken.None);
            Assert.Equal(ArchiveAttemptErrorCodes.LocalFileSizeMismatch, mismatch.ErrorCode);

            var missing = await transfer.TransferAsync(Path.Combine(root, "none.dcm"), "a/b/c6.dcm", 10, 0, adapter, null, CancellationToken.None);
            Assert.Equal(ArchiveAttemptErrorCodes.LocalFileMissing, missing.ErrorCode);

            var invalidOffset = await transfer.TransferAsync(local, "a/b/c7.dcm", 10, 11, adapter, null, CancellationToken.None);
            Assert.Equal(ArchiveAttemptErrorCodes.ResumeOffsetInvalid, invalidOffset.ErrorCode);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemoteIntegrityVerifier_ChecksSizeChecksumMissingLocalAndReadFailure()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-verify-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var local = Path.Combine(root, "local.dcm");
            var payload = "verified-payload"u8.ToArray();
            await File.WriteAllBytesAsync(local, payload);
            var checksum = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            var remote = Path.Combine(root, "remote");
            Directory.CreateDirectory(remote);
            var adapter = new MountedFileSystemRemoteAdapter(remote);
            await adapter.WriteChunkAsync("x.dcm", 0, payload, CancellationToken.None);

            var success = await RemoteIntegrityVerifier.VerifyAsync(local, "x.dcm", payload.Length, checksum, adapter, CancellationToken.None);
            Assert.True(success.Success);
            Assert.Equal(checksum, success.RemoteSha256);

            var checksumMismatch = await RemoteIntegrityVerifier.VerifyAsync(local, "x.dcm", payload.Length, new string('0', 64), adapter, CancellationToken.None);
            Assert.Equal(ArchiveAttemptErrorCodes.ChecksumMismatch, checksumMismatch.ErrorCode);

            await adapter.WriteChunkAsync("short.dcm", 0, payload.AsMemory(0, 5), CancellationToken.None);
            var sizeMismatch = await RemoteIntegrityVerifier.VerifyAsync(local, "short.dcm", payload.Length, checksum, adapter, CancellationToken.None);
            Assert.Equal(ArchiveAttemptErrorCodes.SizeMismatch, sizeMismatch.ErrorCode);

            var missingLocal = await RemoteIntegrityVerifier.VerifyAsync(Path.Combine(root, "none"), "x.dcm", 1, checksum, adapter, CancellationToken.None);
            Assert.Equal(ArchiveAttemptErrorCodes.LocalFileMissing, missingLocal.ErrorCode);

            var remoteMissing = await RemoteIntegrityVerifier.VerifyAsync(local, "none.dcm", payload.Length, checksum, adapter, CancellationToken.None);
            Assert.False(remoteMissing.Success);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArchiveCompletionService_CommitsOnlyAfterVerificationAndHandlesIdempotency()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-complete-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var local = Path.Combine(root, "local.dcm");
            var payload = "complete-me"u8.ToArray();
            await File.WriteAllBytesAsync(local, payload);
            var checksum = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            var adapter = new RecordingAdapter(root, payload);
            var repo = new FakeArchiveRepository();
            var service = new ArchiveCompletionService(repo, adapter);
            var objectId = Guid.NewGuid();
            var volumeId = Guid.NewGuid();

            var failed = await service.CompleteAsync(
                new ArchiveCompletionRequest(objectId, volumeId, local, "x.dcm", payload.Length, new string('0', 64), 1, Now),
                CancellationToken.None);
            Assert.False(failed.Verified);
            Assert.Null(repo.LastVerifiedCommit);

            var ok = await service.CompleteAsync(
                new ArchiveCompletionRequest(objectId, volumeId, local, "x.dcm", payload.Length, checksum, 1, Now),
                CancellationToken.None);
            Assert.True(ok.Verified);
            Assert.Equal(ArchiveCommitOutcome.Committed, ok.CommitOutcome);
            Assert.NotNull(repo.LastVerifiedCommit);

            repo.CommitResult = new ArchiveCommitResult(ArchiveCommitOutcome.AlreadyVerified, Guid.NewGuid(), null, null);
            var again = await service.CompleteAsync(
                new ArchiveCompletionRequest(objectId, volumeId, local, "x.dcm", payload.Length, checksum, 1, Now),
                CancellationToken.None);
            Assert.True(again.Verified);
            Assert.Equal(ArchiveCommitOutcome.AlreadyVerified, again.CommitOutcome);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArchiveJobService_EnforcesConfigWindowConflictAndCandidates_OnStartAndRetry()
    {
        var disabledOptions = new StorageOptions();
        var source = new FakeCandidateSource();
        var repo = new FakeArchiveRepository();
        var policy = new FakePolicyStore(new StoragePolicySnapshot(30, null, null, false, false));
        var audit = new FakeAuditWriter();
        var time = new FixedTimeProvider(Now);
        var service = new ArchiveJobService(repo, source, policy, disabledOptions, time, audit);

        var disabled = await service.StartScheduledJobAsync(CancellationToken.None);
        Assert.Equal(ArchiveJobOperationOutcome.SyncDisabled, disabled.Outcome);

        var enabledOptions = new StorageOptions
        {
            Archive = new StorageArchiveOptions
            {
                Enabled = true,
                RemoteRootPath = Path.GetTempPath(),
                WindowStart = "10:00",
                WindowEnd = "12:00",
                MaxObjectsPerBatch = 10,
                MaxBytesPerBatch = 1000,
            },
        };
        service = new ArchiveJobService(repo, source, policy, enabledOptions, new FixedTimeProvider(Now.AddHours(5)), audit);
        var outside = await service.StartScheduledJobAsync(CancellationToken.None);
        Assert.Equal(ArchiveJobOperationOutcome.OutsideWindow, outside.Outcome);

        var openTime = new FixedTimeProvider(Now);
        service = new ArchiveJobService(repo, source, policy, enabledOptions, openTime, audit);
        var noCandidates = await service.StartScheduledJobAsync(CancellationToken.None);
        Assert.Equal(ArchiveJobOperationOutcome.NoCandidates, noCandidates.Outcome);

        source.Facts = [new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", "spool/objects/a.dcm", 12, "A", LocalStorageStatus.Persisted, Now.AddDays(-5), [TransferJobStatus.Delivered], false)];
        repo.ActiveJob = new ArchiveJobRecord(Guid.NewGuid(), ArchiveJobStatus.Running, "w", null, null, 1, 0, 0, Now, null, null);
        var conflict = await service.StartScheduledJobAsync(CancellationToken.None);
        Assert.Equal(ArchiveJobOperationOutcome.Conflict, conflict.Outcome);

        repo.ActiveJob = null;
        var started = await service.StartScheduledJobAsync(CancellationToken.None);
        Assert.True(started.Success);
        Assert.NotNull(started.Job);

        var missingRetry = await service.RetryAsync(Guid.NewGuid(), "tester", CancellationToken.None);
        Assert.Equal(ArchiveJobOperationOutcome.JobNotFound, missingRetry.Outcome);

        var failedJobId = Guid.NewGuid();
        repo.Jobs[failedJobId] = new ArchiveJobRecord(failedJobId, ArchiveJobStatus.Failed, "w", null, null, 1, 0, 1, Now, Now, null);
        var retried = await service.RetryAsync(failedJobId, "tester", CancellationToken.None);
        Assert.True(retried.Success);
        Assert.Equal(ArchiveAuditActions.Retried, audit.Entries.Single().Action);
        Assert.Equal("tester", audit.Entries.Single().Actor);

        var activeJobId = Guid.NewGuid();
        repo.Jobs[activeJobId] = new ArchiveJobRecord(activeJobId, ArchiveJobStatus.Running, "w", null, null, 1, 0, 0, Now, null, null);
        var activeConflict = await service.RetryAsync(activeJobId, "tester", CancellationToken.None);
        Assert.Equal(ArchiveJobOperationOutcome.Conflict, activeConflict.Outcome);
    }

    [Fact]
    public async Task ArchiveRestoreService_RestoresAtomicallyCleansTempAndIsIdempotent()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-restore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var remoteRoot = Path.Combine(root, "remote");
            Directory.CreateDirectory(Path.Combine(remoteRoot, "2026", "06", "aa"));
            var payload = "restore-data"u8.ToArray();
            var checksum = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            await File.WriteAllBytesAsync(Path.Combine(remoteRoot, "2026", "06", "aa", "obj.dcm"), payload);
            var objectId = Guid.NewGuid();
            var candidate = new RestoreSourceCandidate(
                Guid.NewGuid(), objectId, "1.2.3", "1.2", "1.2.1", "1.2.840", "CT", "AET",
                "2026/06/aa/obj.dcm", payload.Length, checksum, "spool/objects/aa/obj.dcm");
            var source = new FakeRestoreSource([candidate]);
            var state = new RestoreObjectState(objectId, "1.2.3", "spool/objects/aa/obj.dcm", LocalStorageStatus.Deleted, ArchiveStatus.Verified, payload.Length, checksum);
            var commit = new FakeRestoreCommitStore { State = state, Result = new RestoreCommitResult(RestoreCommitOutcome.Committed, 1, null, null) };
            var adapter = new MountedFileSystemRemoteAdapter(remoteRoot);
            var options = new GatewayOptions { DataRootPath = root };
            var service = new ArchiveRestoreService(source, commit, adapter, new RestorePathResolver(options), timeProvider: new FixedTimeProvider(Now));

            var invalid = await service.RestoreAsync(" ", " ", "tester", CancellationToken.None);
            Assert.Equal(ArchiveErrorCodes.InvalidRequest, invalid.ErrorCode);

            var success = await service.RestoreAsync("1.2", null, "tester", CancellationToken.None);
            Assert.True(success.Success);
            Assert.Equal(1, success.RestoredCount);
            Assert.Equal(1, success.Items.Single().CreatedJobCount);
            var finalPath = Path.Combine(root, "spool", "objects", "aa", "obj.dcm");
            Assert.True(File.Exists(finalPath));
            Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
            Assert.False(Directory.Exists(Path.Combine(root, "spool", "restore")) && Directory.EnumerateFileSystemEntries(Path.Combine(root, "spool", "restore")).Any());
            Assert.Equal(1, commit.CommitCount);

            commit.Result = new RestoreCommitResult(RestoreCommitOutcome.AlreadyRestored, 0, null, null);
            var again = await service.RestoreAsync("1.2", null, "tester", CancellationToken.None);
            Assert.True(again.Success);
            Assert.True(again.Items.Single().AlreadyRestored);
            Assert.Equal(0, again.Items.Single().CreatedJobCount);
            Assert.Equal(2, commit.CommitCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArchiveRestoreService_ChecksumMismatchDoesNotMoveOrCommitAndAlerts()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-restore-bad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var remoteRoot = Path.Combine(root, "remote");
            Directory.CreateDirectory(remoteRoot);
            var payload = "tampered"u8.ToArray();
            await File.WriteAllBytesAsync(Path.Combine(remoteRoot, "x.dcm"), payload);
            var checkSum = Convert.ToHexString(SHA256.HashData("original"u8)).ToLowerInvariant();
            var objectId = Guid.NewGuid();
            var candidate = new RestoreSourceCandidate(Guid.NewGuid(), objectId, "1.2.3", "1.2", "1.2.1", "1.2.840", "CT", "AET", "x.dcm", payload.Length, checkSum, "spool/objects/x.dcm");
            var commit = new FakeRestoreCommitStore
            {
                State = new RestoreObjectState(objectId, "1.2.3", "spool/objects/x.dcm", LocalStorageStatus.Deleted, ArchiveStatus.Verified, payload.Length, checkSum),
            };
            var service = new ArchiveRestoreService(
                new FakeRestoreSource([candidate]),
                commit,
                new MountedFileSystemRemoteAdapter(remoteRoot),
                new RestorePathResolver(new GatewayOptions { DataRootPath = root }),
                new FixedTimeProvider(Now));

            var result = await service.RestoreAsync(null, "1.2.1", "tester", CancellationToken.None);
            Assert.False(result.Success);
            Assert.Equal(1, result.FailedCount);
            Assert.Equal(ArchiveErrorCodes.RestoreChecksumMismatch, result.Items.Single().ErrorCode);
            Assert.False(File.Exists(Path.Combine(root, "spool", "objects", "x.dcm")));
            Assert.Equal(0, commit.CommitCount);
            Assert.Single(commit.Alerts);
            Assert.Single(commit.Audits);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RestorePlanner_FiltersAndDeduplicates()
    {
        var objectId = Guid.NewGuid();
        var candidates = new List<RestoreSourceCandidate>
        {
            new(Guid.NewGuid(), objectId, "1.2.3", "1.2", "1.2.1", "1.2.840", "CT", null, "a.dcm", 1, "A", "a"),
            new(Guid.NewGuid(), objectId, "1.2.3", "1.2", "1.2.1", "1.2.840", "CT", null, "b.dcm", 1, "A", "b"),
            new(Guid.NewGuid(), Guid.NewGuid(), "1.2.4", "1.3", "1.3.1", "1.2.840", "CT", null, "c.dcm", 1, "A", "c"),
        };
        var selected = RestorePlanner.Select(candidates, "1.2", null);
        Assert.Single(selected);
        Assert.Contains(selected[0].RemotePath, RestorePaths);
        Assert.True(RestorePlanner.IsValidUid("1.2.840.10008", out var normalized));
        Assert.Equal("1.2.840.10008", normalized);
        Assert.False(RestorePlanner.IsValidUid("1.2.abc", out _));
        Assert.False(RestorePlanner.IsValidUid("", out _));
        Assert.False(RestorePlanner.IsValidUid(new string('1', 65), out _));
    }

    [Fact]
    public async Task ProtectedCleanup_DisabledAndVolumeLock_DoNotTouchStore()
    {
        var store = new FakeCleanupStore();
        var deleter = new RecordingDeleter([], string.Empty);
        var disabled = new ProtectedCleanupService(
            new StorageOptions(),
            new FakePolicyStore(new StoragePolicySnapshot(1, null, null, false, false)),
            store,
            path => path,
            deleter);
        Assert.Equal(CleanupRunOutcome.Disabled, (await disabled.RunOnceAsync(CancellationToken.None)).Outcome);

        var locked = new ProtectedCleanupService(
            new StorageOptions(),
            new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, false)),
            store,
            path => path,
            deleter,
            admissionControl: new FakeAdmissionControl { IsEnabled = false });
        var lockedResult = await locked.RunOnceAsync(CancellationToken.None);
        Assert.Equal(CleanupRunOutcome.VolumeLockNotHeld, lockedResult.Outcome);
        Assert.Empty(store.Events);
    }

    [Fact]
    public async Task ProtectedCleanup_VerifiedPersistsRecordBeforeDeleteAndMarksObjectDeleted()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-cleanup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "object.dcm");
            await File.WriteAllBytesAsync(file, "data"u8.ToArray());
            var candidate = StrictCandidate(file, 4, "new-cleanup");
            var store = new FakeCleanupStore { Candidates = [candidate] };
            var deleter = new RecordingDeleter(store.Events, file);
            var audit = new FakeAuditWriter();
            var service = new ProtectedCleanupService(
                new StorageOptions(),
                new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, false)),
                store,
                path => path,
                deleter,
                new FixedTimeProvider(Now),
                auditWriter: audit,
                admissionControl: new FakeAdmissionControl { IsEnabled = true });

            var result = await service.RunOnceAsync(CancellationToken.None);
            Assert.Equal(CleanupRunOutcome.Completed, result.Outcome);
            Assert.Equal(1, result.DeletedCount);
            Assert.Equal(4, result.DeletedBytes);
            Assert.Equal(["create-job", "delete:file", "record-deleted", "object-deleted", "finalize-job"], store.Events);
            Assert.False(File.Exists(file));
            Assert.Contains(audit.Entries, entry => entry.Action == ArchiveAuditActions.CleanupDeleted);
            Assert.Equal(CleanupJobStatus.Completed, result.Jobs.Single().Status);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ProtectedCleanup_RejectsMismatchTraversalAndLicenseRestrictedHighRisk()
    {
        var mismatch = StrictCandidate("spool/objects/m.dcm", 4, "new-cleanup");
        mismatch = mismatch with { CopyChecksum = "DIFFERENT" };
        var traversal = StrictCandidate("spool/objects/t.dcm", 4, "new-cleanup");
        traversal = traversal with { LocalPath = "../escape.dcm" };
        var highRisk = new CleanupExecutionCandidate(
            Guid.NewGuid(),
            "1.2.9",
            "highrisk.dcm",
            12,
            LocalStorageStatus.Persisted,
            Old,
            [TransferJobStatus.Delivered],
            ArchiveStatus.NotArchived,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            12,
            "CHK");
        var store = new FakeCleanupStore { Candidates = [mismatch, traversal, highRisk] };
        var deleter = new RecordingDeleter(store.Events, "highrisk.dcm");
        var service = new ProtectedCleanupService(
            new StorageOptions(),
            new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, true)),
            store,
            path => path.Contains("escape", StringComparison.Ordinal) ? throw new ArgumentException("traversal") : path,
            deleter,
            new FixedTimeProvider(Now),
            licenseService: new FakeLicenseService(LicenseState.Expired),
            admissionControl: new FakeAdmissionControl { IsEnabled = true });

        var result = await service.RunOnceAsync(CancellationToken.None);
        Assert.Equal(CleanupRunOutcome.NothingToClean, result.Outcome);
        Assert.Contains(result.Skipped, item => item.ReasonCode == ProtectedCleanupReasonCodes.ArchiveChecksumMismatch);
        Assert.Contains(result.Skipped, item => item.ReasonCode == ProtectedCleanupReasonCodes.LocalPathInvalid);
        Assert.Contains(result.Skipped, item => item.ReasonCode == ProtectedCleanupReasonCodes.LicenseRestricted);
        Assert.DoesNotContain("delete:file", store.Events);
    }

    [Fact]
    public async Task ProtectedCleanup_DeleteFailureMarksRecordAndAlerts_ThenValidLicenseAllowsHighRisk()
    {
        var store = new FakeCleanupStore
        {
            Candidates =
            [
                new CleanupExecutionCandidate(
                    Guid.NewGuid(), "1.2.9", "highrisk.dcm", 12, LocalStorageStatus.Persisted, Old,
                    [TransferJobStatus.Delivered], ArchiveStatus.NotArchived, null, null, null, null, null, null, null, 12, "CHK"),
            ],
        };
        var deleter = new RecordingDeleter(store.Events, "highrisk.dcm") { ThrowFor = "highrisk.dcm" };
        var audit = new FakeAuditWriter();
        var alerts = new FakeAlertStore();
        var service = new ProtectedCleanupService(
            new StorageOptions(),
            new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, true)),
            store,
            path => path,
            deleter,
            new FixedTimeProvider(Now),
            licenseService: new FakeLicenseService(LicenseState.Valid),
            auditWriter: audit,
            alertStore: alerts,
            admissionControl: new FakeAdmissionControl { IsEnabled = true });

        var result = await service.RunOnceAsync(CancellationToken.None);
        Assert.Equal(CleanupRunOutcome.Failed, result.Outcome);
        Assert.Equal(1, result.FailedCount);
        Assert.True(store.RecordFailed);
        Assert.True(store.FinalizedWithFailed);
        Assert.Single(alerts.Requests);
        Assert.Equal(CleanupAlertTypes.DeleteFailed, alerts.Requests[0].AlertType);
        Assert.Contains(audit.Entries, entry => entry.Action == ArchiveAuditActions.CleanupFailed);
    }

    [Fact]
    public void ArchiveApiMapper_ValidatesQueriesAndMapsResponses()
    {
        Assert.True(ArchiveApiMapper.TryParseJobsQuery("Completed", "2", "10", "status", out var query, out var errors));
        Assert.Empty(errors);
        Assert.Equal(ArchiveJobStatus.Completed, query!.Status);
        Assert.Equal(10, query.Offset);
        Assert.Equal(ArchiveJobSortField.Status, query.SortField);

        Assert.False(ArchiveApiMapper.TryParseJobsQuery("bogus", "0", "9999", "unknown", out _, out var badErrors));
        Assert.Equal(4, badErrors.Count);

        var id = Guid.NewGuid();
        var operation = ArchiveApiMapper.ToOperationResponse(
            new ArchiveJobOperationResult(
                ArchiveJobOperationOutcome.Success,
                new ArchiveJobListItem(id, ArchiveJobStatus.Pending, "w", null, null, 1, 0, 0, Now, null, null),
                null,
                null));
        Assert.Equal("Success", operation.Outcome);
        Assert.Equal(id, operation.Job!.Id);

        var restore = ArchiveApiMapper.ToRestoreResponse(
            new ArchiveRestoreResult(true, 1, 1, 0, [new ArchiveRestoreItemResult(id, "1.2.3", true, false, 2, null, null)], null, null));
        Assert.Equal(1, restore.TotalCount);
        Assert.Equal(2, restore.Items.Single().CreatedTransferJobs);
        Assert.Equal("API", ArchiveApiMapper.ResolveActor(null));
    }

    [Fact]
    public void CleanupApiMapper_MapsNewCleanupCounters()
    {
        var result = new CleanupJobQueryResult(
            [new CleanupJobRecord(Guid.NewGuid(), CleanupJobMode.VerifiedCleanup, CleanupJobStatus.Completed, 2, 20, 2, Now, Now, TotalBytes: 20, FailedCount: 0)],
            1);
        var paged = CleanupApiMapper.ToPagedResponse(result, new CleanupJobQuery(10, 0));
        Assert.Equal(20, paged.Items.Single().TotalBytes);
        Assert.Equal(0, paged.Items.Single().FailedCount);
    }

    [Fact]
    public async Task ArchiveRestoreService_ValidatesRequestsProbeAndCandidates()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-restore-args-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var adapter = new ScriptedAdapter { RootPath = string.Empty };
            var resolver = new RestorePathResolver(new GatewayOptions { DataRootPath = root });
            var source = new FakeRestoreSource([]);
            var commit = new FakeRestoreCommitStore();
            Assert.Throws<ArgumentNullException>(() => new ArchiveRestoreService(null!, commit, adapter, resolver));
            Assert.Throws<ArgumentNullException>(() => new ArchiveRestoreService(source, null!, adapter, resolver));
            Assert.Throws<ArgumentNullException>(() => new ArchiveRestoreService(source, commit, null!, resolver));
            Assert.Throws<ArgumentNullException>(() => new ArchiveRestoreService(source, commit, adapter, null!));
            var service = new ArchiveRestoreService(source, commit, adapter, resolver, new FixedTimeProvider(Now));

            Assert.Equal(ArchiveErrorCodes.InvalidRequest, (await service.RestoreAsync(" ", null, "actor", CancellationToken.None)).ErrorCode);
            Assert.Equal(ArchiveErrorCodes.InvalidRequest, (await service.RestoreAsync("1..2", null, "actor", CancellationToken.None)).ErrorCode);
            Assert.Equal(ArchiveErrorCodes.InvalidRequest, (await service.RestoreAsync("1.2", "1.2.3.", "actor", CancellationToken.None)).ErrorCode);

            adapter.RootPath = " ";
            Assert.Equal(ArchiveErrorCodes.RemoteNotConfigured, (await service.RestoreAsync("1.2", null, "actor", CancellationToken.None)).ErrorCode);

            adapter.RootPath = root;
            adapter.ProbeResult = new RemoteStorageProbeResult(false, RemoteStorageProbeStatus.IoError, null, null, 0, 0);
            Assert.Equal(ArchiveErrorCodes.RestoreRemoteFailed, (await service.RestoreAsync("1.2", null, "actor", CancellationToken.None)).ErrorCode);
            adapter.ProbeResult = new RemoteStorageProbeResult(false, RemoteStorageProbeStatus.PermissionDenied, "PROBE_DENY", "denied", 0, 0);
            var probeFailure = await service.RestoreAsync("1.2", null, "actor", CancellationToken.None);
            Assert.Equal("PROBE_DENY", probeFailure.ErrorCode);
            Assert.Equal("denied", probeFailure.ErrorMessage);

            adapter.ProbeResult = new RemoteStorageProbeResult(true, RemoteStorageProbeStatus.Available, null, null, 1, 1);
            Assert.Equal(ArchiveErrorCodes.RestoreNotFound, (await service.RestoreAsync("1.2", null, "actor", CancellationToken.None)).ErrorCode);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArchiveRestoreService_RecordsPerItemFailuresAndCleansTempFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-restore-fail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var payload = "good"u8.ToArray();
            var checksum = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            var adapter = new ScriptedAdapter { RootPath = root };
            adapter.Files["good.dcm"] = payload;
            adapter.Files["revoked.dcm"] = payload;
            adapter.Files["explicit.dcm"] = payload;
            var missingId = Guid.NewGuid();
            var mismatchId = Guid.NewGuid();
            var traversalId = Guid.NewGuid();
            var remoteErrorId = Guid.NewGuid();
            var moveErrorId = Guid.NewGuid();
            var commitFallbackId = Guid.NewGuid();
            var commitExplicitId = Guid.NewGuid();
            var candidates = new List<RestoreSourceCandidate>
            {
                Candidate(missingId, "remote-missing.dcm", "spool/objects/missing.dcm", payload.Length, checksum),
                Candidate(mismatchId, "mismatch.dcm", "spool/objects/mismatch.dcm", payload.Length + 1, checksum),
                Candidate(traversalId, "traversal.dcm", "../escape.dcm", payload.Length, checksum),
                Candidate(remoteErrorId, "revoked.dcm", "spool/objects/revoked.dcm", payload.Length, checksum),
                Candidate(moveErrorId, "good.dcm", "spool/objects/move-target.dcm", payload.Length, checksum),
                Candidate(commitFallbackId, "good.dcm", "spool/objects/fallback.dcm", payload.Length, checksum),
                Candidate(commitExplicitId, "explicit.dcm", "spool/objects/explicit.dcm", payload.Length, checksum),
            };
            var commit = new FakeRestoreCommitStore();
            foreach (var candidate in candidates.Skip(1))
            {
                commit.States[candidate.ObjectId] = new RestoreObjectState(
                    candidate.ObjectId,
                    candidate.SopInstanceUid,
                    candidate.LocalRelativePath,
                    LocalStorageStatus.Deleted,
                    ArchiveStatus.Verified,
                    candidate.SizeBytes,
                    candidate.Checksum);
            }

            commit.States[mismatchId] = commit.States[mismatchId] with { LocalSize = payload.Length };
            Directory.CreateDirectory(Path.Combine(root, "spool", "objects", "move-target.dcm"));
            commit.CommitResults.Enqueue(new RestoreCommitResult(RestoreCommitOutcome.Failed, 0, null, null));
            commit.CommitResults.Enqueue(new RestoreCommitResult(RestoreCommitOutcome.Failed, 0, "COMMIT_EX", "bad commit"));
            adapter.RemoteError["revoked.dcm"] = new RemoteStorageException("REMOTE_REVOKED", "download denied");
            var service = new ArchiveRestoreService(
                new FakeRestoreSource(candidates),
                commit,
                adapter,
                new RestorePathResolver(new GatewayOptions { DataRootPath = root }),
                new FixedTimeProvider(Now));

            var result = await service.RestoreAsync("1.2", null, " actor ", CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal(0, result.RestoredCount);
            Assert.Equal(candidates.Count, result.FailedCount);
            Assert.Equal(ArchiveErrorCodes.RestoreFailed, result.ErrorCode);
            Assert.Contains(result.Items, item => item.ObjectId == missingId && item.ErrorCode == ArchiveErrorCodes.RestoreObjectMissing);
            Assert.Contains(result.Items, item => item.ObjectId == mismatchId && item.ErrorCode == ArchiveErrorCodes.RestoreIntegrityFailed);
            Assert.Contains(result.Items, item => item.ObjectId == traversalId && item.ErrorCode == ArchiveErrorCodes.RestoreLocalFailed);
            Assert.Contains(result.Items, item => item.ObjectId == remoteErrorId && item.ErrorCode == ArchiveErrorCodes.RestoreRemoteFailed);
            Assert.Contains(result.Items, item => item.ObjectId == moveErrorId && item.ErrorCode == ArchiveErrorCodes.RestoreLocalFailed);
            Assert.Contains(result.Items, item => item.ObjectId == commitFallbackId && !item.Success);
            Assert.Contains(result.Items, item => item.ObjectId == commitExplicitId && !item.Success);
            Assert.Contains(result.Items, item => item.ErrorCode == ArchiveErrorCodes.RestoreCommitFailed);
            Assert.Contains(result.Items, item => item.ErrorCode == "COMMIT_EX");
            Assert.Contains(commit.Audits, audit => audit.ObjectId == remoteErrorId && audit.ErrorCode == "REMOTE_REVOKED");
            Assert.Equal(candidates.Count, commit.Audits.Count);
            Assert.Equal(candidates.Count, commit.Alerts.Count);
            Assert.Equal(2, commit.CommitCount);
            var restoreDir = Path.Combine(root, "spool", "restore");
            Assert.True(!Directory.Exists(restoreDir) || !Directory.EnumerateFileSystemEntries(restoreDir).Any());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArchiveRestoreService_ShutdownDuringDownload_ThrowsAndCleansTemp()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-restore-cancel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var cts = new CancellationTokenSource();
            var objectId = Guid.NewGuid();
            var candidate = Candidate(objectId, "cancel.dcm", "spool/objects/cancel.dcm", 4, "ABCD");
            var commit = new FakeRestoreCommitStore
            {
                States =
                {
                    [objectId] = new RestoreObjectState(objectId, candidate.SopInstanceUid, candidate.LocalRelativePath, LocalStorageStatus.Deleted, ArchiveStatus.Verified, 4, "ABCD"),
                },
            };
            var adapter = new ScriptedAdapter { RootPath = root };
            adapter.ReadInterceptor = (_, _, _) =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            };
            var service = new ArchiveRestoreService(
                new FakeRestoreSource([candidate]),
                commit,
                adapter,
                new RestorePathResolver(new GatewayOptions { DataRootPath = root }),
                new FixedTimeProvider(Now));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => service.RestoreAsync("1.2", null, "actor", cts.Token));

            Assert.Empty(commit.Audits);
            Assert.Empty(commit.Alerts);
            var restoreDir = Path.Combine(root, "spool", "restore");
            Assert.True(!Directory.Exists(restoreDir) || !Directory.EnumerateFileSystemEntries(restoreDir).Any());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task IntegrityVerifiers_CoverValidationAndFailureBranches()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-integrity-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "payload.dcm");
            var payload = "payload"u8.ToArray();
            await File.WriteAllBytesAsync(file, payload);
            var checksum = Convert.ToHexString(SHA256.HashData(payload));

            await Assert.ThrowsAsync<ArgumentException>(() => RestoreIntegrityVerifier.VerifyFileAsync(" ", 1, "x", CancellationToken.None));
            Assert.Equal(ArchiveErrorCodes.RestoreIntegrityFailed, (await RestoreIntegrityVerifier.VerifyFileAsync(file, -1, checksum, CancellationToken.None)).ErrorCode);
            Assert.Equal(ArchiveErrorCodes.RestoreFileMissing, (await RestoreIntegrityVerifier.VerifyFileAsync(Path.Combine(root, "missing"), 1, checksum, CancellationToken.None)).ErrorCode);
            Assert.Equal(ArchiveErrorCodes.RestoreSizeMismatch, (await RestoreIntegrityVerifier.VerifyFileAsync(file, payload.Length + 1, checksum, CancellationToken.None)).ErrorCode);
            Assert.Equal(ArchiveErrorCodes.RestoreChecksumMismatch, (await RestoreIntegrityVerifier.VerifyFileAsync(file, payload.Length, "BAD", CancellationToken.None)).ErrorCode);
            var restoredOk = await RestoreIntegrityVerifier.VerifyFileAsync(file, payload.Length, $" {checksum} ", CancellationToken.None);
            Assert.True(restoredOk.Success);
            Assert.Equal(checksum.ToLowerInvariant(), restoredOk.ActualSha256);

            var adapter = new ScriptedAdapter { RootPath = root };
            adapter.Files["r.dcm"] = payload;
            await Assert.ThrowsAsync<ArgumentException>(() => RemoteIntegrityVerifier.VerifyAsync(" ", "r.dcm", 1, checksum, adapter, CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => RemoteIntegrityVerifier.VerifyAsync(file, " ", 1, checksum, adapter, CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentNullException>(() => RemoteIntegrityVerifier.VerifyAsync(file, "r.dcm", 1, checksum, null!, CancellationToken.None));

            var missingLocal = await RemoteIntegrityVerifier.VerifyAsync(Path.Combine(root, "missing"), "r.dcm", payload.Length, checksum, adapter, CancellationToken.None);
            Assert.Equal(ArchiveAttemptErrorCodes.LocalFileMissing, missingLocal.ErrorCode);
            var localSizeMismatch = await RemoteIntegrityVerifier.VerifyAsync(file, "r.dcm", payload.Length + 1, checksum, adapter, CancellationToken.None);
            Assert.Equal(ArchiveAttemptErrorCodes.SizeMismatch, localSizeMismatch.ErrorCode);

            adapter.SizeError = new IOException("size failed");
            Assert.Equal(RemoteStorageErrorCodes.IoError, (await RemoteIntegrityVerifier.VerifyAsync(file, "r.dcm", payload.Length, checksum, adapter, CancellationToken.None)).ErrorCode);
            adapter.SizeError = null;
            adapter.SizeOverride = payload.Length + 2;
            Assert.Equal(ArchiveAttemptErrorCodes.SizeMismatch, (await RemoteIntegrityVerifier.VerifyAsync(file, "r.dcm", payload.Length, checksum, adapter, CancellationToken.None)).ErrorCode);
            adapter.SizeOverride = null;

            adapter.ReadError = new RemoteStorageException(RemoteStorageErrorCodes.NotFound, "gone");
            Assert.Equal(RemoteStorageErrorCodes.NotFound, (await RemoteIntegrityVerifier.VerifyAsync(file, "r.dcm", payload.Length, checksum, adapter, CancellationToken.None)).ErrorCode);
            adapter.ReadError = new IOException("read failed");
            Assert.Equal(ArchiveAttemptErrorCodes.RemoteReadFailed, (await RemoteIntegrityVerifier.VerifyAsync(file, "r.dcm", payload.Length, checksum, adapter, CancellationToken.None)).ErrorCode);
            adapter.ReadError = null;

            adapter.ReadLengthOverride = 2;
            Assert.Equal(ArchiveAttemptErrorCodes.SizeMismatch, (await RemoteIntegrityVerifier.VerifyAsync(file, "r.dcm", payload.Length, checksum, adapter, CancellationToken.None)).ErrorCode);
            adapter.ReadLengthOverride = null;
            Assert.Equal(ArchiveAttemptErrorCodes.ChecksumMismatch, (await RemoteIntegrityVerifier.VerifyAsync(file, "r.dcm", payload.Length, "BAD", adapter, CancellationToken.None)).ErrorCode);
            var remoteOk = await RemoteIntegrityVerifier.VerifyAsync(file, "r.dcm", payload.Length, checksum, adapter, CancellationToken.None);
            Assert.True(remoteOk.Success);
            Assert.Equal(payload.Length, remoteOk.LocalSize);
            Assert.Equal(payload.Length, remoteOk.RemoteSize);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ChunkedTransfer_ValidatesInputsAndCoversEdgeResults()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-chunk-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ChunkedTransfer(0));
            var transfer = new ChunkedTransfer(2);
            var file = Path.Combine(root, "data.dcm");
            await File.WriteAllBytesAsync(file, "abcd"u8.ToArray());
            var adapter = new ScriptedAdapter { RootPath = root };

            await Assert.ThrowsAsync<ArgumentException>(() => transfer.TransferAsync(" ", "r", 1, 0, adapter, null, CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => transfer.TransferAsync(file, " ", 1, 0, adapter, null, CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentNullException>(() => transfer.TransferAsync(file, "r", 1, 0, null!, null, CancellationToken.None));
            Assert.Equal(ArchiveAttemptErrorCodes.ResumeOffsetInvalid, (await transfer.TransferAsync(file, "r", 4, -1, adapter, null, CancellationToken.None)).ErrorCode);
            Assert.Equal(ArchiveAttemptErrorCodes.ResumeOffsetInvalid, (await transfer.TransferAsync(file, "r", -1, 0, adapter, null, CancellationToken.None)).ErrorCode);
            Assert.Equal(ArchiveAttemptErrorCodes.ResumeOffsetInvalid, (await transfer.TransferAsync(file, "r", 4, 5, adapter, null, CancellationToken.None)).ErrorCode);
            Assert.Equal(ArchiveAttemptErrorCodes.LocalFileMissing, (await transfer.TransferAsync(Path.Combine(root, "missing"), "r", 4, 0, adapter, null, CancellationToken.None)).ErrorCode);
            Assert.Equal(ArchiveAttemptErrorCodes.LocalFileSizeMismatch, (await transfer.TransferAsync(file, "r", 5, 0, adapter, null, CancellationToken.None)).ErrorCode);

            var alreadyDone = await transfer.TransferAsync(file, "r", 4, 4, adapter, null, CancellationToken.None);
            Assert.True(alreadyDone.Completed);
            Assert.Equal(4, alreadyDone.ResumeOffset);

            using (var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                var stopped = await transfer.TransferAsync(file, "r", 4, 0, adapter, null, canceled.Token);
                Assert.True(stopped.Interrupted);
                Assert.Equal(ArchiveAttemptErrorCodes.Shutdown, stopped.ErrorCode);
            }

            adapter.WriteError = new OperationCanceledException();
            var writeCanceled = await transfer.TransferAsync(file, "r", 4, 0, adapter, null, CancellationToken.None);
            Assert.True(writeCanceled.Interrupted);
            Assert.Equal(0, writeCanceled.ResumeOffset);
            adapter.WriteError = new RemoteStorageException(RemoteStorageErrorCodes.CapacityInsufficient, "full");
            var writeRemote = await transfer.TransferAsync(file, "r", 4, 0, adapter, null, CancellationToken.None);
            Assert.False(writeRemote.Interrupted);
            Assert.Equal(RemoteStorageErrorCodes.CapacityInsufficient, writeRemote.ErrorCode);
            adapter.WriteError = new UnauthorizedAccessException("denied");
            Assert.Equal(RemoteStorageErrorCodes.PermissionDenied, (await transfer.TransferAsync(file, "r", 4, 0, adapter, null, CancellationToken.None)).ErrorCode);
            adapter.WriteError = null;

            var interrupted = await transfer.TransferAsync(file, "r", 4, 0, adapter, stopAfterChunk: () => true, CancellationToken.None);
            Assert.True(interrupted.Interrupted);
            Assert.Equal(2, interrupted.ResumeOffset);
            Assert.Equal(2, interrupted.BytesTransferred);
            Assert.Null(interrupted.ErrorCode);
            var completed = await transfer.TransferAsync(file, "r", 4, 0, adapter, null, CancellationToken.None);
            Assert.True(completed.Completed);
            Assert.Equal(4, completed.BytesTransferred);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MountedAdapter_CoversProbePathsOffsetsErrorsAndCancellation()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-adapter-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var invalid = new MountedFileSystemRemoteAdapter("relative");
            var invalidProbe = await invalid.ProbeAsync(-1, CancellationToken.None);
            Assert.False(invalidProbe.Available);
            Assert.Equal(RemoteStorageErrorCodes.InvalidPath, invalidProbe.ErrorCode);

            var missingRoot = new MountedFileSystemRemoteAdapter(Path.Combine(root, "missing-root"));
            Assert.Equal(RemoteStorageErrorCodes.Unreachable, (await missingRoot.ProbeAsync(1, CancellationToken.None)).ErrorCode);

            var adapter = new MountedFileSystemRemoteAdapter(root);
            Assert.True((await adapter.ProbeAsync(-1, CancellationToken.None)).Available);
            var huge = await adapter.ProbeAsync(long.MaxValue, CancellationToken.None);
            Assert.False(huge.Available);
            Assert.Equal(RemoteStorageProbeStatus.InsufficientCapacity, huge.Status);
            Assert.Equal(RemoteStorageErrorCodes.CapacityInsufficient, huge.ErrorCode);

            using (var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => remoteProbe(adapter, canceled.Token));
            }

            await Assert.ThrowsAsync<RemoteStorageException>(() => adapter.WriteChunkAsync("a.dcm", -1, "x"u8.ToArray(), CancellationToken.None));
            await Assert.ThrowsAsync<RemoteStorageException>(() => adapter.ReadAsync("a.dcm", -1, CancellationToken.None));
            await Assert.ThrowsAsync<RemoteStorageException>(() => adapter.WriteChunkAsync("../escape.dcm", 0, "x"u8.ToArray(), CancellationToken.None));
            await Assert.ThrowsAsync<RemoteStorageException>(() => new MountedFileSystemRemoteAdapter("relative").WriteChunkAsync("a.dcm", 0, "x"u8.ToArray(), CancellationToken.None));

            await adapter.WriteChunkAsync("nested/a.dcm", 0, "abcd"u8.ToArray(), CancellationToken.None);
            await adapter.WriteChunkAsync("nested/a.dcm", 2, "XY"u8.ToArray(), CancellationToken.None);
            await adapter.WriteChunkAsync("nested/empty.dcm", 0, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
            Assert.True(await adapter.ExistsAsync("nested/a.dcm", CancellationToken.None));
            Assert.False(await adapter.ExistsAsync("nested/none.dcm", CancellationToken.None));
            Assert.Equal(4, await adapter.GetSizeAsync("nested/a.dcm", CancellationToken.None));

            await using (var stream = await adapter.ReadAsync("nested/a.dcm", 1, CancellationToken.None))
            {
                using var reader = new StreamReader(stream);
                Assert.Equal("bXY", await reader.ReadToEndAsync());
            }

            await using (var stream = await adapter.ReadAsync("nested/a.dcm", 4, CancellationToken.None))
            {
                using var reader = new StreamReader(stream);
                Assert.Equal(string.Empty, await reader.ReadToEndAsync());
            }

            var overOffset = await Assert.ThrowsAsync<RemoteStorageException>(
                () => adapter.ReadAsync("nested/a.dcm", 5, CancellationToken.None));
            Assert.Equal(RemoteStorageErrorCodes.IoError, overOffset.ErrorCode);
            var missingRead = await Assert.ThrowsAsync<RemoteStorageException>(
                () => adapter.ReadAsync("nested/missing.dcm", 0, CancellationToken.None));
            Assert.Equal(RemoteStorageErrorCodes.NotFound, missingRead.ErrorCode);
            var missingSize = await Assert.ThrowsAsync<RemoteStorageException>(
                () => adapter.GetSizeAsync("nested/missing.dcm", CancellationToken.None));
            Assert.Equal(RemoteStorageErrorCodes.NotFound, missingSize.ErrorCode);

            await adapter.DeleteAsync("nested/a.dcm", CancellationToken.None);
            Assert.False(await adapter.ExistsAsync("nested/a.dcm", CancellationToken.None));
            await adapter.DeleteAsync("nested/missing.dcm", CancellationToken.None);

            using var readCanceled = new CancellationTokenSource();
            readCanceled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(
                () => adapter.ReadAsync("nested/empty.dcm", 0, readCanceled.Token));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        static async Task<RemoteStorageProbeResult> remoteProbe(IRemoteStorageAdapter target, CancellationToken token)
        {
            var result = await target.ProbeAsync(1, token);
            return result;
        }
    }

    [Fact]
    public void PathClassifierAndPlanner_CoverEdgeValidation()
    {
        Assert.Throws<ArgumentException>(() => RemotePathBuilder.BuildRelativePath(Guid.Empty, Now));
        var path = RemotePathBuilder.BuildRelativePath(Guid.Parse("01234567-89ab-cdef-0123-456789abcdef"), Now);
        Assert.Equal("2026/06/01/01234567-89ab-cdef-0123-456789abcdef.dcm", path);
        Assert.False(RemotePathBuilder.TryResolveUnderRoot(" ", "a.dcm", out _, out _));
        Assert.False(RemotePathBuilder.TryResolveUnderRoot("relative", "a.dcm", out _, out _));
        Assert.False(RemotePathBuilder.TryResolveUnderRoot("/tmp/root", " ", out _, out _));
        Assert.False(RemotePathBuilder.TryResolveUnderRoot("/tmp/root", "/abs.dcm", out _, out _));
        Assert.False(RemotePathBuilder.TryResolveUnderRoot("/tmp/root", "\\abs.dcm", out _, out _));
        Assert.False(RemotePathBuilder.TryResolveUnderRoot("/tmp/root", "a\0b.dcm", out _, out _));
        Assert.False(RemotePathBuilder.TryResolveUnderRoot("/tmp/root", "a//b.dcm", out _, out _));
        Assert.False(RemotePathBuilder.TryResolveUnderRoot("/tmp/root", "a/./b.dcm", out _, out _));
        Assert.False(RemotePathBuilder.TryResolveUnderRoot("/tmp/root", "a/../b.dcm", out _, out _));
        Assert.True(RemotePathBuilder.TryResolveUnderRoot("/tmp/root", "2026/06/a.dcm", out var resolved, out _));
        Assert.Equal(Path.GetFullPath("/tmp/root/2026/06/a.dcm"), resolved);
        Assert.True(RemotePathBuilder.TryResolveUnderRoot("/", "tmp/a.dcm", out var rootResolved, out _));
        Assert.Equal(Path.GetFullPath("/tmp/a.dcm"), rootResolved);

        Assert.Throws<ArgumentNullException>(() => RemoteStorageErrorClassifier.Classify(null!));
        Assert.Equal(RemoteStorageErrorCodes.Timeout, RemoteStorageErrorClassifier.Classify(new IOException("x"), timedOut: true));
        Assert.Equal(RemoteStorageErrorCodes.Timeout, RemoteStorageErrorClassifier.Classify(new OperationCanceledException()));
        Assert.Equal(RemoteStorageErrorCodes.Timeout, RemoteStorageErrorClassifier.Classify(new TimeoutException()));
        Assert.Equal(RemoteStorageErrorCodes.PermissionDenied, RemoteStorageErrorClassifier.Classify(new UnauthorizedAccessException()));
        Assert.Equal(RemoteStorageErrorCodes.PermissionDenied, RemoteStorageErrorClassifier.Classify(new System.Security.SecurityException()));
        Assert.Equal(RemoteStorageErrorCodes.NotFound, RemoteStorageErrorClassifier.Classify(new FileNotFoundException()));
        Assert.Equal(RemoteStorageErrorCodes.Unreachable, RemoteStorageErrorClassifier.Classify(new DirectoryNotFoundException()));
        Assert.Equal(RemoteStorageErrorCodes.IoError, RemoteStorageErrorClassifier.Classify(new IOException()));
        Assert.Equal(RemoteStorageErrorCodes.IoError, RemoteStorageErrorClassifier.Classify(new InvalidOperationException()));
        Assert.Throws<ArgumentNullException>(() => RemoteStorageErrorClassifier.ToRemoteException(null!));
        var remote = new RemoteStorageException(RemoteStorageErrorCodes.NotFound, "gone");
        Assert.Same(remote, RemoteStorageErrorClassifier.ToRemoteException(remote));
        var timedOutRemote = RemoteStorageErrorClassifier.ToRemoteException(remote, timedOut: true);
        Assert.NotSame(remote, timedOutRemote);
        Assert.Equal(RemoteStorageErrorCodes.Timeout, timedOutRemote.ErrorCode);
        var wrapped = RemoteStorageErrorClassifier.ToRemoteException(new IOException("io"));
        Assert.Equal(RemoteStorageErrorCodes.IoError, wrapped.ErrorCode);
        Assert.Equal("io", wrapped.Message);

        Assert.Throws<ArgumentNullException>(() => RestorePlanner.Select(null!, "1.2", null));
        Assert.Empty(RestorePlanner.Select([], null, null));
        Assert.False(RestorePlanner.IsValidUid(".1.2", out _));
        Assert.False(RestorePlanner.IsValidUid("1.2.", out _));
        Assert.False(RestorePlanner.IsValidUid("1..2", out _));
        Assert.False(RestorePlanner.IsValidUid("1.2A", out _));
        Assert.True(RestorePlanner.IsValidUid(new string('1', 64), out _));
        Assert.False(RestorePlanner.IsValidUid(new string('1', 65), out _));

        Assert.Throws<ArgumentNullException>(() => new RestorePathResolver(null!));
        Assert.Throws<ArgumentException>(() => new RestorePathResolver(new GatewayOptions { DataRootPath = " " }));
    }

    [Fact]
    public async Task RestorePathResolver_ValidatesPathsAndCleansDirectories()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-pathresolver-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var resolver = new RestorePathResolver(new GatewayOptions { DataRootPath = root + Path.DirectorySeparatorChar });
            Assert.Equal(root + Path.DirectorySeparatorChar, resolver.RootPath);
            Assert.Equal(Path.Combine(root, "spool"), resolver.SpoolPath.TrimEnd(Path.DirectorySeparatorChar));
            await Assert.ThrowsAsync<ArgumentNullException>(() => RestorePathResolver.DownloadToTempAsync(null!, "r", "t", CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => RestorePathResolver.DownloadToTempAsync(new ScriptedAdapter { RootPath = root }, " ", "t", CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => RestorePathResolver.DownloadToTempAsync(new ScriptedAdapter { RootPath = root }, "r", " ", CancellationToken.None));

            Assert.Throws<ArgumentException>(() => resolver.ResolveLocalPath(" "));
            Assert.Throws<ArgumentException>(() => resolver.ResolveLocalPath("/abs.dcm"));
            Assert.Throws<ArgumentException>(() => resolver.ResolveLocalPath("a/./b.dcm"));
            Assert.Throws<ArgumentException>(() => resolver.ResolveLocalPath("a/../b.dcm"));
            var resolved = resolver.ResolveLocalPath(@"a\b.dcm");
            Assert.Equal(Path.GetFullPath(Path.Combine(root, "a/b.dcm")), resolved);

            var jobId = Guid.NewGuid();
            var objectId = Guid.NewGuid();
            var tempPath = resolver.BuildTempPath(jobId, objectId);
            Assert.EndsWith($"{objectId:D}.part", tempPath, StringComparison.Ordinal);
            var finalPath = Path.Combine(root, "final", "file.dcm");
            var adapter = new ScriptedAdapter { RootPath = root };
            adapter.Files["remote.dcm"] = "moved"u8.ToArray();
            await RestorePathResolver.DownloadToTempAsync(adapter, "remote.dcm", tempPath, CancellationToken.None);
            RestorePathResolver.MoveIntoPlace(tempPath, finalPath);
            Assert.True(File.Exists(finalPath));
            Assert.Equal("moved", await File.ReadAllTextAsync(finalPath));

            RestorePathResolver.TryDeleteFile(finalPath);
            Assert.False(File.Exists(finalPath));
            RestorePathResolver.TryDeleteFile(finalPath);

            Directory.CreateDirectory(Path.Combine(resolver.RestorePath, jobId.ToString("N")));
            resolver.TryCleanupJobDirectory(jobId);
            Assert.False(Directory.Exists(Path.Combine(resolver.RestorePath, jobId.ToString("N"))));
            Directory.CreateDirectory(Path.Combine(resolver.RestorePath, jobId.ToString("N")));
            File.WriteAllText(Path.Combine(resolver.RestorePath, jobId.ToString("N"), "x.part"), "x");
            resolver.TryCleanupJobDirectory(jobId);
            Assert.True(Directory.Exists(Path.Combine(resolver.RestorePath, jobId.ToString("N"))));
            RestorePathResolver.TryDeleteFile(Path.Combine(resolver.RestorePath, jobId.ToString("N"), "x.part"));
            resolver.TryCleanupJobDirectory(jobId);
            Assert.False(Directory.Exists(Path.Combine(resolver.RestorePath, jobId.ToString("N"))));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArchiveJobService_RetryCoversWindowAndPolicyFailures()
    {
        var repo = new FakeArchiveRepository();
        var source = new FakeCandidateSource();
        var policy = new FakePolicyStore(new StoragePolicySnapshot(30, null, null, false, false));
        var disabled = new StorageOptions();
        var jobId = Guid.NewGuid();
        repo.Jobs[jobId] = new ArchiveJobRecord(jobId, ArchiveJobStatus.Failed, "w", null, null, 1, 0, 1, Now, Now, null);
        var disabledService = new ArchiveJobService(repo, source, policy, disabled, new FixedTimeProvider(Now));
        Assert.Equal(ArchiveJobOperationOutcome.SyncDisabled, (await disabledService.RetryAsync(jobId, "actor", CancellationToken.None)).Outcome);

        var enabled = new StorageOptions
        {
            Archive = new StorageArchiveOptions
            {
                Enabled = true,
                RemoteRootPath = Path.GetTempPath(),
                WindowStart = "10:00",
                WindowEnd = "12:00",
                MaxObjectsPerBatch = 10,
                MaxBytesPerBatch = 1000,
                MinObjectAgeDays = 0,
            },
        };
        var outsideService = new ArchiveJobService(repo, source, policy, enabled, new FixedTimeProvider(Now.AddHours(5)));
        Assert.Equal(ArchiveJobOperationOutcome.OutsideWindow, (await outsideService.RetryAsync(jobId, "actor", CancellationToken.None)).Outcome);

        var service = new ArchiveJobService(repo, source, policy, enabled, new FixedTimeProvider(Now));
        repo.ActiveJob = new ArchiveJobRecord(Guid.NewGuid(), ArchiveJobStatus.Running, "w", null, null, 1, 0, 0, Now, null, null);
        Assert.Equal(ArchiveJobOperationOutcome.Conflict, (await service.RetryAsync(jobId, "actor", CancellationToken.None)).Outcome);

        repo.ActiveJob = null;
        Assert.Equal(ArchiveJobOperationOutcome.NoCandidates, (await service.RetryAsync(jobId, "actor", CancellationToken.None)).Outcome);

        source.Facts =
        [
            new ArchiveCandidateFacts(Guid.Empty, "1.2.3", "spool/objects/a.dcm", 1, "A", LocalStorageStatus.Persisted, Old, [TransferJobStatus.Delivered], false),
            new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", "spool/objects/b.dcm", 1, "A", LocalStorageStatus.Deleted, Old, [TransferJobStatus.Delivered], false),
            new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", "spool/objects/c.dcm", 1, "A", LocalStorageStatus.Persisted, Old, [TransferJobStatus.Delivered], true),
            new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", "spool/objects/d.dcm", 1, "A", LocalStorageStatus.Persisted, Old, [TransferJobStatus.Delivered], false, HasActiveAttempt: true),
            new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", "spool/objects/e.dcm", 1, "A", LocalStorageStatus.Persisted, Now.AddHours(1), [TransferJobStatus.Delivered], false),
            new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", "spool/objects/f.dcm", -1, "A", LocalStorageStatus.Persisted, Old, [TransferJobStatus.Delivered], false),
            new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", " ", 1, "A", LocalStorageStatus.Persisted, Old, [TransferJobStatus.Delivered], false),
            new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", "spool/objects/g.dcm", 1, "A", LocalStorageStatus.Persisted, Old, [], false),
            new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", "spool/objects/h.dcm", 1, "A", LocalStorageStatus.Persisted, Old, [TransferJobStatus.Pending], false),
            new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", "spool/objects/i.dcm", 1, "A", LocalStorageStatus.Persisted, Old, [TransferJobStatus.Delivered], false, FailedCopyAttempts: 99),
            new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", "spool/objects/j.dcm", 1, "A", LocalStorageStatus.Persisted, Old, [TransferJobStatus.Delivered], false, FailedCopyAttempts: 1, LastAttemptAt: Now),
        ];
        Assert.Equal(ArchiveJobOperationOutcome.NoCandidates, (await service.RetryAsync(jobId, "actor", CancellationToken.None)).Outcome);
        var valid = new ArchiveCandidateFacts(Guid.NewGuid(), "1.2.3", "spool/objects/k.dcm", 1, "A", LocalStorageStatus.Persisted, Old, [TransferJobStatus.Delivered], false);
        source.Facts = [.. source.Facts, valid, valid];
        var created = await service.RetryAsync(jobId, " ", CancellationToken.None);
        Assert.True(created.Success);
        Assert.Equal(1, created.Job!.TotalObjects);
    }

    [Fact]
    public async Task CleanupWorkersAndDeleter_CoverLoopExceptionAndFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-cleanup-loop-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            Assert.Throws<ArgumentNullException>(() => new CleanupWorker(null!, new StorageOptions()));
            Assert.Throws<ArgumentNullException>(() => new CleanupWorker(new ProtectedCleanupService(
                new StorageOptions(),
                new FakePolicyStore(new StoragePolicySnapshot(1, null, null, false, false)),
                new FakeCleanupStore(),
                p => p,
                new RecordingDeleter([], string.Empty)), null!));

            var deleter = new FileSystemCleanupFileDeleter();
            await Assert.ThrowsAsync<ArgumentException>(() => deleter.DeleteAsync(" ", CancellationToken.None));
            await Assert.ThrowsAsync<FileNotFoundException>(() => deleter.DeleteAsync(Path.Combine(root, "missing"), CancellationToken.None));
            var file = Path.Combine(root, "file.dcm");
            await File.WriteAllTextAsync(file, "x");
            await deleter.DeleteAsync(file, CancellationToken.None);
            Assert.False(File.Exists(file));

            var policy = new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, false));
            var cleanupOptions = new StorageOptions { CleanupEnabled = true, CleanupPollIntervalSeconds = 3600 };
            var service = new ProtectedCleanupService(
                cleanupOptions,
                policy,
                new FakeCleanupStore(),
                p => p,
                new RecordingDeleter([], string.Empty));
            var worker = new CleanupWorker(service, cleanupOptions);
            await worker.StartAsync(CancellationToken.None);
            await Task.Delay(60);
            await worker.StopAsync(CancellationToken.None);
            var beforeFailure = policy.Calls;

            policy.Error = new InvalidOperationException("boom");
            var failing = new CleanupWorker(service, cleanupOptions);
            await failing.StartAsync(CancellationToken.None);
            await Task.Delay(60);
            await failing.StopAsync(CancellationToken.None);
            Assert.True(policy.Calls > beforeFailure);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ProtectedCleanup_CoversBatchLimitsCancellationOutcomesAndFailureKinds()
    {
        var root = Path.Combine(Path.GetTempPath(), $"m5-cleanup-extra-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var first = StrictCandidate("spool/objects/a.dcm", 4, "new-cleanup");
            var second = StrictCandidate("spool/objects/b.dcm", 4, "new-cleanup");
            var duplicate = first;
            var emptyId = first with { ObjectId = Guid.Empty };
            var highRisk = new CleanupExecutionCandidate(
                Guid.NewGuid(), "1.2.9", "highrisk.dcm", 12, LocalStorageStatus.Persisted, Old,
                [TransferJobStatus.Delivered], ArchiveStatus.NotArchived, null, null, null, null, null, null, null, 12, "CHK");
            var store = new FakeCleanupStore { Candidates = [emptyId, first, duplicate, second, highRisk] };
            var deleter = new RecordingDeleter(store.Events, "spool/objects/a.dcm");
            var audit = new FakeAuditWriter();
            var alerts = new FakeAlertStore();
            var options = new StorageOptions
            {
                CleanupMaxObjectsPerBatch = 1,
                CleanupMaxBytesPerBatch = 5,
            };
            var service = new ProtectedCleanupService(
                options,
                new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, true)),
                store,
                path => path,
                deleter,
                new FixedTimeProvider(Now),
                licenseService: new FakeLicenseService(LicenseState.Valid),
                auditWriter: audit,
                alertStore: alerts,
                admissionControl: new FakeAdmissionControl { IsEnabled = true });

            var result = await service.RunOnceAsync(CancellationToken.None);
            Assert.Equal(CleanupRunOutcome.Completed, result.Outcome);
            Assert.Equal(2, result.DeletedCount);
            Assert.Contains(result.Jobs, job => job.Mode == CleanupJobMode.VerifiedCleanup);
            Assert.Contains(result.Jobs, job => job.Mode == CleanupJobMode.HighRiskNoArchive);
            Assert.Contains(audit.Entries, entry => entry.Action == ArchiveAuditActions.CleanupDeleted);
            Assert.Empty(alerts.Requests);

            var failStore = new FakeCleanupStore { Candidates = [StrictCandidate("spool/objects/c.dcm", 4, "new-cleanup"), StrictCandidate("spool/objects/d.dcm", 4, "new-cleanup")] };
            var failDeleter = new RecordingDeleter(failStore.Events, "spool/objects/c.dcm");
            var sequence = 0;
            failDeleter.OnDelete = token =>
            {
                sequence++;
                if (sequence == 2)
                {
                    throw new FileNotFoundException("gone");
                }

                return Task.CompletedTask;
            };
            var partial = new ProtectedCleanupService(
                new StorageOptions(),
                new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, false)),
                failStore,
                path => path,
                failDeleter,
                new FixedTimeProvider(Now),
                auditWriter: new FakeAuditWriter(),
                alertStore: new FakeAlertStore(),
                admissionControl: new FakeAdmissionControl { IsEnabled = true });
            var partialResult = await partial.RunOnceAsync(CancellationToken.None);
            Assert.Equal(CleanupRunOutcome.PartiallyFailed, partialResult.Outcome);
            Assert.Equal(1, partialResult.DeletedCount);
            Assert.Equal(1, partialResult.FailedCount);

            var unauthStore = new FakeCleanupStore { Candidates = [StrictCandidate("spool/objects/u.dcm", 4, "new-cleanup")] };
            var unauthDeleter = new RecordingDeleter(unauthStore.Events, "u.dcm");
            unauthDeleter.OnDelete = _ => throw new UnauthorizedAccessException("denied");
            var unauthService = new ProtectedCleanupService(
                new StorageOptions(),
                new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, false)),
                unauthStore,
                path => path,
                unauthDeleter,
                new FixedTimeProvider(Now),
                auditWriter: new FakeAuditWriter(),
                alertStore: new FakeAlertStore());
            var unauthResult = await unauthService.RunOnceAsync(CancellationToken.None);
            Assert.Equal(CleanupRunOutcome.Failed, unauthResult.Outcome);
            Assert.True(unauthStore.RecordFailed);

            var cancelStore = new FakeCleanupStore { Candidates = [StrictCandidate("spool/objects/cancel.dcm", 4, "new-cleanup")] };
            using var cts = new CancellationTokenSource();
            var cancelDeleter = new RecordingDeleter(cancelStore.Events, "cancel.dcm");
            cancelDeleter.OnDelete = _ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            };
            var cancelService = new ProtectedCleanupService(
                new StorageOptions(),
                new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, false)),
                cancelStore,
                path => path,
                cancelDeleter,
                new FixedTimeProvider(Now),
                auditWriter: new FakeAuditWriter(),
                alertStore: new FakeAlertStore());
            var cancelled = await cancelService.RunOnceAsync(cts.Token);
            Assert.Equal(CleanupRunOutcome.Cancelled, cancelled.Outcome);
            Assert.Equal(CleanupJobStatus.Cancelled, cancelStore.FinalStatuses.Single());

            var resolverService = new ProtectedCleanupService(
                new StorageOptions(),
                new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, false)),
                new FakeCleanupStore { Candidates = [StrictCandidate("spool/objects/e.dcm", 4, "new-cleanup") with { LocalPath = " " }] },
                path => path,
                new RecordingDeleter([], string.Empty),
                new FixedTimeProvider(Now),
                auditWriter: new FakeAuditWriter());
            Assert.Contains(
                (await resolverService.RunOnceAsync(CancellationToken.None)).Skipped,
                item => item.ReasonCode == ProtectedCleanupReasonCodes.LocalPathInvalid);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task LifecycleConstructorsAndSmallBranches_RejectNullAndCoverFallbacks()
    {
        var policy = new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, false));
        var cleanupStore = new FakeCleanupStore();
        var deleter = new RecordingDeleter([], string.Empty);
        Func<string, string> resolver = path => path;
        Assert.Throws<ArgumentNullException>(() => new ProtectedCleanupService(null!, policy, cleanupStore, resolver, deleter));
        Assert.Throws<ArgumentNullException>(() => new ProtectedCleanupService(new StorageOptions(), null!, cleanupStore, resolver, deleter));
        Assert.Throws<ArgumentNullException>(() => new ProtectedCleanupService(new StorageOptions(), policy, null!, resolver, deleter));
        Assert.Throws<ArgumentNullException>(() => new ProtectedCleanupService(new StorageOptions(), policy, cleanupStore, null!, deleter));
        Assert.Throws<ArgumentNullException>(() => new ProtectedCleanupService(new StorageOptions(), policy, cleanupStore, resolver, null!));

        var repo = new FakeArchiveRepository();
        var source = new FakeCandidateSource();
        var options = new StorageOptions();
        var jobService = CreateJobService(repo, source, policy, options);
        var adapter = new ScriptedAdapter { RootPath = Path.GetTempPath() };
        var volume = new StubVolumeStore();
        var completion = new ArchiveCompletionService(repo, adapter);
        Assert.Throws<ArgumentNullException>(() => new StorageSyncWorker(null!, repo, jobService, adapter, volume, completion, resolver, policy));
        Assert.Throws<ArgumentNullException>(() => new StorageSyncWorker(options, null!, jobService, adapter, volume, completion, resolver, policy));
        Assert.Throws<ArgumentNullException>(() => new StorageSyncWorker(options, repo, null!, adapter, volume, completion, resolver, policy));
        Assert.Throws<ArgumentNullException>(() => new StorageSyncWorker(options, repo, jobService, null!, volume, completion, resolver, policy));
        Assert.Throws<ArgumentNullException>(() => new StorageSyncWorker(options, repo, jobService, adapter, null!, completion, resolver, policy));
        Assert.Throws<ArgumentNullException>(() => new StorageSyncWorker(options, repo, jobService, adapter, volume, null!, resolver, policy));
        Assert.Throws<ArgumentNullException>(() => new StorageSyncWorker(options, repo, jobService, adapter, volume, completion, null!, policy));
        Assert.Throws<ArgumentNullException>(() => new StorageSyncWorker(options, repo, jobService, adapter, volume, completion, resolver, null!));

        Assert.Throws<ArgumentNullException>(() => new ArchiveJobService(null!, source, policy, options));
        Assert.Throws<ArgumentNullException>(() => new ArchiveJobService(repo, null!, policy, options));
        Assert.Throws<ArgumentNullException>(() => new ArchiveJobService(repo, source, null!, options));
        Assert.Throws<ArgumentNullException>(() => new ArchiveJobService(repo, source, policy, null!));

        var calculator = new CleanupCandidateCalculator(new FakeFactProvider());
        Assert.Throws<ArgumentNullException>(() => new CleanupDryRunService(null!, policy, new FakeDryRunJobRepository(), new FakeProtectionWriter()));
        Assert.Throws<ArgumentNullException>(() => new CleanupDryRunService(calculator, null!, new FakeDryRunJobRepository(), new FakeProtectionWriter()));
        Assert.Throws<ArgumentNullException>(() => new CleanupDryRunService(calculator, policy, null!, new FakeProtectionWriter()));
        Assert.Throws<ArgumentNullException>(() => new CleanupDryRunService(calculator, policy, new FakeDryRunJobRepository(), null!));
        Assert.Throws<ArgumentNullException>(() => new CleanupCandidateCalculator(null!));

        Assert.Throws<ArgumentNullException>(() => new ArchiveCompletionService(null!, adapter));
        Assert.Throws<ArgumentNullException>(() => new ArchiveCompletionService(repo, null!));

        var nullRoot = new MountedFileSystemRemoteAdapter((string?)null);
        Assert.Equal(string.Empty, nullRoot.RootPath);
        var timed = new MountedFileSystemRemoteAdapter(Path.GetTempPath(), TimeSpan.FromSeconds(1));
        Assert.False(await timed.ExistsAsync("definitely-missing-m5.tmp", CancellationToken.None));

        var invalidWindow = SyncWindow.Evaluate(
            Now,
            new StorageArchiveOptions { WindowStart = "bad", WindowEnd = "10:00" });
        Assert.Equal(SyncWindowReasons.InvalidConfig, invalidWindow.Reason);
        var partialPolicyWindow = SyncWindow.Evaluate(
            Now,
            new StorageArchiveOptions { WindowStart = "10:00", WindowEnd = "12:00" },
            new StoragePolicySnapshot(1, new TimeOnly(10, 0), null, true, false));
        Assert.True(partialPolicyWindow.IsOpen);
        var policyWindow = SyncWindow.Evaluate(
            Now,
            new StorageArchiveOptions { WindowStart = "10:00", WindowEnd = "12:00" },
            new StoragePolicySnapshot(1, new TimeOnly(10, 0), new TimeOnly(12, 0), true, false));
        Assert.True(policyWindow.IsOpen);

        var fact = new ArchiveCandidateFacts(
            Guid.NewGuid(),
            "1.2.3",
            "spool/objects/a.dcm",
            6,
            "A",
            LocalStorageStatus.Persisted,
            Now.AddDays(-2),
            [TransferJobStatus.Delivered],
            false);
        var secondFact = fact with { ObjectId = Guid.NewGuid(), LocalPath = "spool/objects/b.dcm" };
        Assert.Empty(ArchiveCandidateSelector.Select([fact], Now, new StorageArchiveOptions { MaxObjectsPerBatch = 0, MaxBytesPerBatch = 10 }));
        Assert.Empty(ArchiveCandidateSelector.Select([fact], Now, new StorageArchiveOptions { MaxObjectsPerBatch = 10, MaxBytesPerBatch = 0 }));
        Assert.Single(ArchiveCandidateSelector.Select([fact, secondFact], Now, new StorageArchiveOptions
        {
            MaxObjectsPerBatch = 10,
            MaxBytesPerBatch = 10,
            MinObjectAgeDays = 0,
        }));

        Assert.Equal(TimeSpan.Zero, ArchiveRetryPolicy.ComputeDelay(1, new StorageArchiveOptions { RetryBaseDelaySeconds = -1, RetryMaxDelaySeconds = 10 }));

        var root = Path.Combine(Path.GetTempPath(), $"m5-small-branches-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "payload.bin");
            await File.WriteAllBytesAsync(file, "abcd"u8.ToArray());
            Assert.Equal(ArchiveErrorCodes.RestoreChecksumMismatch, (await RestoreIntegrityVerifier.VerifyFileAsync(file, 4, null!, CancellationToken.None)).ErrorCode);
            var verificationAdapter = new ScriptedAdapter { RootPath = root };
            verificationAdapter.Files["payload.bin"] = "abcd"u8.ToArray();
            Assert.Equal(ArchiveAttemptErrorCodes.ChecksumMismatch, (await RemoteIntegrityVerifier.VerifyAsync(file, "payload.bin", 4, null!, verificationAdapter, CancellationToken.None)).ErrorCode);

            adapter.Files["payload.bin"] = "abcd"u8.ToArray();
            repo.CommitResult = new ArchiveCommitResult(ArchiveCommitOutcome.StateConflict, null, null, null);
            var failedCompletion = await completion.CompleteAsync(
                new ArchiveCompletionRequest(Guid.NewGuid(), Guid.NewGuid(), file, "payload.bin", 4, Convert.ToHexString(SHA256.HashData("abcd"u8.ToArray())), 1, Now),
                CancellationToken.None);
            Assert.False(failedCompletion.Verified);
            Assert.Equal(ArchiveAttemptErrorCodes.StateConflict, failedCompletion.ErrorCode);
            repo.CommitResult = new ArchiveCommitResult(ArchiveCommitOutcome.StateConflict, null, "COMMIT_ERR", "explicit");
            var explicitCompletion = await completion.CompleteAsync(
                new ArchiveCompletionRequest(Guid.NewGuid(), Guid.NewGuid(), file, "payload.bin", 4, Convert.ToHexString(SHA256.HashData("abcd"u8.ToArray())), 1, Now),
                CancellationToken.None);
            Assert.False(explicitCompletion.Verified);
            Assert.Equal("COMMIT_ERR", explicitCompletion.ErrorCode);
            Assert.Equal("explicit", explicitCompletion.ErrorMessage);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ProtectedCleanup_RecordsEveryVerificationMismatchReason()
    {
        const string checksum = "CHK";
        var strict = StrictCandidate("spool/objects/base.dcm", 4, checksum);
        var candidates = new CleanupExecutionCandidate[]
        {
            strict with { ObjectId = Guid.NewGuid(), LocalPath = "spool/objects/c1.dcm", CopyStatus = ArchiveCopyStatus.Failed },
            strict with { ObjectId = Guid.NewGuid(), LocalPath = "spool/objects/c2.dcm", CopyVerifiedAt = null },
            strict with { ObjectId = Guid.NewGuid(), LocalPath = "spool/objects/c3.dcm", VerifiedCopyId = null },
            strict with { ObjectId = Guid.NewGuid(), LocalPath = "spool/objects/c4.dcm", ArchiveStatus = ArchiveStatus.Archived, ArchiveVerifiedAt = null },
            strict with { ObjectId = Guid.NewGuid(), LocalPath = "spool/objects/c5.dcm", CopySize = 5 },
            strict with { ObjectId = Guid.NewGuid(), LocalPath = "spool/objects/c6.dcm", VerifiedCopySize = 5 },
            strict with { ObjectId = Guid.NewGuid(), LocalPath = "spool/objects/c7.dcm", StorageSize = 5 },
            strict with { ObjectId = Guid.NewGuid(), LocalPath = "spool/objects/c8.dcm", CopyChecksum = "OTHER" },
            strict with { ObjectId = Guid.NewGuid(), LocalPath = "spool/objects/c9.dcm", StorageChecksum = " " },
        };
        var store = new FakeCleanupStore { Candidates = [.. candidates] };
        var service = new ProtectedCleanupService(
            new StorageOptions { CleanupEnabled = true },
            new FakePolicyStore(new StoragePolicySnapshot(1, null, null, true, true)),
            store,
            path => path,
            new RecordingDeleter(store.Events, string.Empty),
            new FixedTimeProvider(Now),
            licenseService: new FakeLicenseService(LicenseState.Valid),
            admissionControl: new FakeAdmissionControl { IsEnabled = true });

        var result = await service.RunOnceAsync(CancellationToken.None);

        Assert.Equal(CleanupRunOutcome.NothingToClean, result.Outcome);
        Assert.Equal(0, result.DeletedCount);
        Assert.Equal(9, result.Skipped.Count);
        Assert.Contains(result.Skipped, item => item.ReasonCode == ProtectedCleanupReasonCodes.CopyNotVerified);
        Assert.Contains(result.Skipped, item => item.ReasonCode == ProtectedCleanupReasonCodes.ArchiveNotVerified);
        Assert.Contains(result.Skipped, item => item.ReasonCode == ProtectedCleanupReasonCodes.ArchiveSizeMismatch);
        Assert.Contains(result.Skipped, item => item.ReasonCode == ProtectedCleanupReasonCodes.ArchiveChecksumMismatch);
    }

    private static RestoreSourceCandidate Candidate(Guid objectId, string remotePath, string localRelativePath, long size, string checksum)
        => new(
            Guid.NewGuid(),
            objectId,
            "1.2.3",
            "1.2",
            "1.2.1",
            "1.2.840",
            "CT",
            "AET",
            remotePath,
            size,
            checksum,
            localRelativePath);

    private static StorageOptions Options(DateTimeOffset now)
        => new()
        {
            Archive = new StorageArchiveOptions
            {
                Enabled = true,
                RemoteRootPath = Path.GetTempPath(),
                WindowStart = "03:00",
                WindowEnd = "06:00",
                MaxObjectsPerBatch = 10,
                MaxBytesPerBatch = 1000,
            },
        };

    private static CleanupExecutionCandidate StrictCandidate(string localPath, long size, string checksum)
    {
        var copyId = Guid.NewGuid();
        return new CleanupExecutionCandidate(
            Guid.NewGuid(),
            "1.2.3",
            localPath,
            size,
            LocalStorageStatus.Persisted,
            Old,
            [TransferJobStatus.Delivered],
            ArchiveStatus.Verified,
            Old,
            copyId,
            ArchiveCopyStatus.Verified,
            Old,
            size,
            checksum,
            size,
            size,
            checksum);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeArchiveRepository : IArchiveJobRepository
    {
        public Dictionary<Guid, ArchiveJobRecord> Jobs { get; } = [];
        public ArchiveJobRecord? ActiveJob { get; set; }
        public ArchiveVerifiedCopy? LastVerifiedCommit { get; private set; }
        public ArchiveCommitResult CommitResult { get; set; } = new(ArchiveCommitOutcome.Committed, Guid.NewGuid(), null, null);

        public Task<ArchiveJobRecord> CreateJobAsync(ArchiveJobCreate create, CancellationToken cancellationToken)
        {
            var record = new ArchiveJobRecord(Guid.NewGuid(), ArchiveJobStatus.Pending, create.Window, create.WindowStart, create.WindowEnd, create.TotalObjects, 0, 0, Now, null, null);
            Jobs[record.Id] = record;
            return Task.FromResult(record);
        }

        public Task<ArchiveJobRecord?> GetJobAsync(Guid id, CancellationToken cancellationToken)
            => Task.FromResult(Jobs.GetValueOrDefault(id));

        public Task<ArchiveJobRecord?> GetActiveJobAsync(CancellationToken cancellationToken)
            => Task.FromResult(ActiveJob ?? Jobs.Values.FirstOrDefault(job => job.Status == ArchiveJobStatus.Running));

        public Task<bool> TryTransitionJobAsync(Guid id, ArchiveJobStatus expectedStatus, ArchiveJobStatus newStatus, int completedObjects, int failedObjects, DateTimeOffset? startedAt, DateTimeOffset? finishedAt, DateTimeOffset? cancelledAt, CancellationToken cancellationToken)
            => Task.FromResult(true);

        public Task UpdateJobProgressAsync(Guid id, int completedObjects, int failedObjects, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<ArchiveResumeState> GetResumeStateAsync(Guid objectId, Guid volumeId, CancellationToken cancellationToken)
            => Task.FromResult(new ArchiveResumeState(0, 0, false));

        public Task<ArchiveAttemptRecord> StartAttemptAsync(Guid jobId, Guid objectId, long resumeOffset, DateTimeOffset startedAt, CancellationToken cancellationToken)
            => Task.FromResult(new ArchiveAttemptRecord(Guid.NewGuid(), jobId, objectId, startedAt, null, ArchiveAttemptResult.Success, null, null, 0, resumeOffset, null));

        public Task<ArchiveAttemptRecord> FinishAttemptAsync(Guid attemptId, ArchiveAttemptFinish finish, CancellationToken cancellationToken)
            => Task.FromResult(new ArchiveAttemptRecord(attemptId, Guid.Empty, Guid.Empty, Now, finish.EndedAt, finish.Result, finish.ErrorCode, finish.ErrorMessage, finish.BytesTransferred, finish.ResumeOffset, finish.ChecksumRemote));

        public Task RecordCopyFailureAsync(ArchiveCopyFailure failure, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<ArchiveCommitResult> CommitVerifiedCopyAsync(ArchiveVerifiedCopy commit, CancellationToken cancellationToken)
        {
            LastVerifiedCommit = commit;
            return Task.FromResult(CommitResult);
        }
    }

    private sealed class FakeCandidateSource : IArchiveCandidateSource
    {
        public List<ArchiveCandidateFacts> Facts { get; set; } = [];

        public Task<IReadOnlyList<ArchiveCandidateFacts>> GetCandidateFactsAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ArchiveCandidateFacts>>(Facts);
    }

    private sealed class FakePolicyStore(StoragePolicySnapshot policy) : IStoragePolicyStore
    {
        public int Calls { get; private set; }
        public Exception? Error { get; set; }

        public Task<StoragePolicySnapshot> GetOrCreateAsync(CancellationToken cancellationToken)
        {
            Calls++;
            if (Error is not null)
            {
                throw Error;
            }

            return Task.FromResult(policy);
        }

        public Task<StoragePolicyUpdateResult> UpdateAsync(StoragePolicySnapshot value, bool confirmHighRisk, CancellationToken cancellationToken)
            => Task.FromResult(StoragePolicyUpdateResult.Succeeded(value));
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

    private sealed class FakeAlertStore : IAlertEventStore
    {
        public List<AlertEventWriteRequest> Requests { get; } = [];

        public Task<AlertEventRecord?> TryWriteAsync(AlertEventWriteRequest request, TimeSpan cooldown, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult<AlertEventRecord?>(new AlertEventRecord(Guid.NewGuid(), request.AlertType, request.DedupKey, request.Severity, request.Message, "open", request.TriggeredAt));
        }

        public Task<AlertEventQueryResult> QueryAsync(AlertEventQuery query, CancellationToken cancellationToken)
            => Task.FromResult(new AlertEventQueryResult([], 0));
    }

    private sealed class FakeLicenseService(LicenseState state) : ILicenseService
    {
        public LicenseSnapshot GetSnapshot() => new(state, false, null, null, null, [], "TEST");
    }

    private sealed class FakeAdmissionControl : IStorageAdmissionControl
    {
        public long ReservedBytes => 0;
        public bool IsEnabled { get; init; } = true;

        public Task<StorageAdmissionResult> TryBeginAsync(string? sopInstanceUid, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class RecordingAdapter : IRemoteStorageAdapter
    {
        private readonly byte[] _payload;
        private readonly string _root;

        public RecordingAdapter(string root, byte[] payload)
        {
            _root = root;
            _payload = payload;
        }

        public string RootPath => _root;

        public Task<RemoteStorageProbeResult> ProbeAsync(long requiredBytes, CancellationToken cancellationToken)
            => Task.FromResult(new RemoteStorageProbeResult(true, RemoteStorageProbeStatus.Available, null, null, 1000, 900));

        public Task WriteChunkAsync(string remotePath, long offset, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<Stream> ReadAsync(string remotePath, long offset, CancellationToken cancellationToken)
            => Task.FromResult<Stream>(new MemoryStream(_payload));

        public Task<long> GetSizeAsync(string remotePath, CancellationToken cancellationToken)
            => Task.FromResult((long)_payload.Length);

        public Task<bool> ExistsAsync(string remotePath, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task DeleteAsync(string remotePath, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeRestoreSource(IReadOnlyList<RestoreSourceCandidate> candidates) : IRestoreCandidateSource
    {
        public Task<IReadOnlyList<RestoreSourceCandidate>> GetVerifiedCandidatesAsync(string? studyInstanceUid, string? seriesInstanceUid, CancellationToken cancellationToken)
            => Task.FromResult(candidates);
    }

    private sealed class FakeRestoreCommitStore : IRestoreCommitStore
    {
        public RestoreObjectState? State { get; set; }
        public Dictionary<Guid, RestoreObjectState> States { get; } = [];
        public Queue<RestoreCommitResult> CommitResults { get; } = [];
        public RestoreCommitResult Result { get; set; } = new(RestoreCommitOutcome.Committed, 0, null, null);
        public int CommitCount { get; private set; }
        public List<(Guid ObjectId, string Actor, AuditOutcome Outcome, string? ErrorCode)> Audits { get; } = [];
        public List<(Guid ObjectId, string SopInstanceUid, string ErrorCode, string Message)> Alerts { get; } = [];

        public Task<RestoreObjectState?> GetObjectStateAsync(Guid objectId, CancellationToken cancellationToken)
            => Task.FromResult(States.TryGetValue(objectId, out var state) ? state : State?.ObjectId == objectId ? State : null);

        public Task<RestoreCommitResult> CommitRestoreAsync(RestoreCommitRequest request, CancellationToken cancellationToken)
        {
            CommitCount++;
            return Task.FromResult(CommitResults.Count > 0 ? CommitResults.Dequeue() : Result);
        }

        public Task WriteRestoreAuditAsync(Guid objectId, string actor, AuditOutcome outcome, DateTimeOffset occurredAt, string? errorCode, CancellationToken cancellationToken)
        {
            Audits.Add((objectId, actor, outcome, errorCode));
            return Task.CompletedTask;
        }

        public Task WriteRestoreAlertAsync(Guid objectId, string sopInstanceUid, string errorCode, string message, DateTimeOffset occurredAt, CancellationToken cancellationToken)
        {
            Alerts.Add((objectId, sopInstanceUid, errorCode, message));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCleanupStore : ICleanupExecutionStore
    {
        public List<string> Events { get; } = [];
        public IReadOnlyList<CleanupExecutionCandidate> Candidates { get; set; } = [];
        public bool RecordFailed { get; private set; }
        public bool FinalizedWithFailed { get; private set; }
        public List<CleanupJobStatus> FinalStatuses { get; } = [];
        private readonly Guid _jobId = Guid.NewGuid();

        public Task<IReadOnlyList<CleanupExecutionCandidate>> GetCandidatesAsync(CancellationToken cancellationToken)
            => Task.FromResult(Candidates);

        public Task<CleanupJobCreationResult> CreateCleanupJobAsync(CleanupJobMode mode, IReadOnlyList<CleanupPreparedRecord> records, long totalBytes, DateTimeOffset startedAt, CancellationToken cancellationToken)
        {
            Events.Add("create-job");
            var job = new CleanupJobRecord(_jobId, mode, CleanupJobStatus.Running, records.Count, totalBytes, 0, startedAt, null, totalBytes, 0);
            var created = records.Select(record => new CreatedCleanupRecord(Guid.NewGuid(), record.ObjectId)).ToArray();
            return Task.FromResult(new CleanupJobCreationResult(job, created));
        }

        public Task MarkRecordDeletedAsync(Guid recordId, DateTimeOffset deletedAt, CancellationToken cancellationToken)
        {
            Events.Add("record-deleted");
            return Task.CompletedTask;
        }

        public Task MarkRecordFailedAsync(Guid recordId, string errorCode, string errorMessage, DateTimeOffset failedAt, CancellationToken cancellationToken)
        {
            RecordFailed = true;
            Events.Add("record-failed");
            return Task.CompletedTask;
        }

        public Task MarkObjectDeletedAsync(Guid objectId, DateTimeOffset deletedAt, CancellationToken cancellationToken)
        {
            Events.Add("object-deleted");
            return Task.CompletedTask;
        }

        public Task FinalizeCleanupJobAsync(Guid jobId, CleanupJobStatus status, int deletedCount, int failedCount, DateTimeOffset finishedAt, CancellationToken cancellationToken)
        {
            Events.Add("finalize-job");
            FinalStatuses.Add(status);
            FinalizedWithFailed = status == CleanupJobStatus.Failed || failedCount > 0;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingDeleter(List<string> events, string path) : ICleanupFileDeleter
    {
        public string? ThrowFor { get; init; }
        public Func<CancellationToken, Task>? OnDelete { get; set; }

        public async Task DeleteAsync(string fullPath, CancellationToken cancellationToken)
        {
            events.Add("delete:file");
            if (OnDelete is not null)
            {
                await OnDelete(cancellationToken);
            }

            if (ThrowFor is not null)
            {
                throw new IOException("disk full");
            }

            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private sealed class ScriptedAdapter : IRemoteStorageAdapter
    {
        public string RootPath { get; set; } = string.Empty;
        public Dictionary<string, byte[]> Files { get; } = [];
        public Dictionary<string, Exception> RemoteError { get; } = [];
        public RemoteStorageProbeResult ProbeResult { get; set; } = new(true, RemoteStorageProbeStatus.Available, null, null, 1000, 500);
        public Exception? WriteError { get; set; }
        public Exception? SizeError { get; set; }
        public long? SizeOverride { get; set; }
        public Exception? ReadError { get; set; }
        public int? ReadLengthOverride { get; set; }
        public Action<string, long, CancellationToken>? ReadInterceptor { get; set; }

        public Task<RemoteStorageProbeResult> ProbeAsync(long requiredBytes, CancellationToken cancellationToken)
            => Task.FromResult(ProbeResult);

        public Task WriteChunkAsync(string remotePath, long offset, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            if (WriteError is not null)
            {
                throw WriteError;
            }

            var merged = Files.TryGetValue(remotePath, out var existing) ? new List<byte>(existing) : [];
            if (offset == 0)
            {
                merged.Clear();
            }

            while (merged.Count < offset + data.Length)
            {
                merged.Add(0);
            }

            for (var index = 0; index < data.Length; index++)
            {
                merged[checked((int)offset) + index] = data.Span[index];
            }

            Files[remotePath] = [.. merged];
            return Task.CompletedTask;
        }

        public Task<Stream> ReadAsync(string remotePath, long offset, CancellationToken cancellationToken)
        {
            ReadInterceptor?.Invoke(remotePath, offset, cancellationToken);
            if (ReadError is not null)
            {
                throw ReadError;
            }

            if (RemoteError.TryGetValue(remotePath, out var error))
            {
                throw error;
            }

            if (!Files.TryGetValue(remotePath, out var bytes))
            {
                throw new RemoteStorageException(RemoteStorageErrorCodes.NotFound, "missing");
            }

            var sliced = bytes.Skip(checked((int)offset)).ToArray();
            if (ReadLengthOverride.HasValue)
            {
                Array.Resize(ref sliced, Math.Min(sliced.Length, ReadLengthOverride.Value));
            }

            return Task.FromResult<Stream>(new MemoryStream(sliced, writable: false));
        }

        public Task<long> GetSizeAsync(string remotePath, CancellationToken cancellationToken)
        {
            if (SizeError is not null)
            {
                throw SizeError;
            }

            if (SizeOverride.HasValue)
            {
                return Task.FromResult(SizeOverride.Value);
            }

            if (RemoteError.ContainsKey(remotePath) || !Files.TryGetValue(remotePath, out var bytes))
            {
                throw new RemoteStorageException(RemoteStorageErrorCodes.NotFound, "missing");
            }

            return Task.FromResult((long)bytes.Length);
        }

        public Task<bool> ExistsAsync(string remotePath, CancellationToken cancellationToken)
            => Task.FromResult(Files.ContainsKey(remotePath));

        public Task DeleteAsync(string remotePath, CancellationToken cancellationToken)
        {
            Files.Remove(remotePath);
            return Task.CompletedTask;
        }
    }

    private static ArchiveJobService CreateJobService(
        IArchiveJobRepository repository,
        IArchiveCandidateSource source,
        IStoragePolicyStore policy,
        StorageOptions options)
        => new(repository, source, policy, options, new FixedTimeProvider(Now));

    private sealed class StubVolumeStore : IRemoteStorageVolumeStore
    {
        public Task<Guid> EnsureRemoteVolumeAsync(string path, CancellationToken cancellationToken)
            => Task.FromResult(Guid.NewGuid());
    }

    private sealed class FakeFactProvider : ICleanupFactProvider
    {
        public Task<IReadOnlyList<CleanupObjectFacts>> GetFactsAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<CleanupObjectFacts>>([]);
    }

    private sealed class FakeDryRunJobRepository : ICleanupJobRepository
    {
        public Task<CleanupJobRecord> CreateDryRunAsync(int candidateCount, long candidateBytes, DateTimeOffset startedAt, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<CleanupJobRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<CleanupJobQueryResult> QueryAsync(CleanupJobQuery query, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class FakeProtectionWriter : IStorageProtectionEventWriter
    {
        public Task WriteAsync(StorageProtectionEventEntry entry, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
