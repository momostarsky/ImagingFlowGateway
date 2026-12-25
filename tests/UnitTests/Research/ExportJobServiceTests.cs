using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FellowOakDicom;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Security;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Research.Deidentification;
using ImagingFlow.Gateway.Research.Export;
using ImagingFlow.Gateway.Research.Filter;
using ImagingFlow.Gateway.Research.OverridePolicy;
using ImagingFlow.Gateway.TestSupport;

namespace ImagingFlow.Gateway.UnitTests.Research;

public sealed class ExportJobServiceTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ExportLifecycle_CompletesStrictItems_BlocksRiskyItem_AndOverrideRetryReprocesses()
    {
        await using var fixture = await ExportFixture.CreateAsync();
        var ct = fixture.Catalog.Add("ct.dcm", modality: "CT", burnedIn: "NO");
        var us = fixture.Catalog.Add("us.dcm", modality: "US", burnedIn: "NO");

        var create = await fixture.Service.CreateAsync(new ExportCreateRequest(new ResearchFilter(), null, null, "cohort-a"), "exporter", CancellationToken.None);
        Assert.True(create.Success);
        var job = create.Job!;
        Assert.Equal(ExportJobStatus.PartialFailed, job.Status);
        Assert.Equal(2, job.TotalObjects);
        Assert.EndsWith(Path.Combine("export", "jobs", job.Id.ToString("D")), fixture.ResolvePath(job.DestinationPath), StringComparison.Ordinal);
        Assert.Contains(fixture.Audit.Entries, entry => entry.Action == ExportAuditActions.ExportCreated && entry.Outcome == AuditOutcome.Success);
        var rerun = await fixture.Service.RunAsync(job.Id, "exporter", CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.Success, rerun.Outcome);
        var afterRun = (await fixture.Service.GetAsync(job.Id, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.PartialFailed, afterRun.Status);
        Assert.Equal(1, afterRun.ExportedObjects);
        Assert.Equal(1, afterRun.FailedObjects);
        Assert.False(afterRun.BurnedInOverrideApproved);
        Assert.NotNull(afterRun.FinishedAt);
        Assert.False(fixture.Reservations.IsReserved(job.Id));
        var items = await fixture.Service.ListItemsAsync(job.Id, CancellationToken.None);
        var ctItem = items.Single(item => item.ObjectId == ct.ObjectId);
        var usItem = items.Single(item => item.ObjectId == us.ObjectId);
        Assert.Equal(ExportItemStatus.Exported, ctItem.Status);
        Assert.False(ctItem.BurnedInRisk);
        Assert.StartsWith("2.25.", ctItem.OutputSopInstanceUid, StringComparison.Ordinal);
        Assert.EndsWith(".dcm", ctItem.OutputPath, StringComparison.Ordinal);
        Assert.Equal(ExportItemStatus.Blocked, usItem.Status);
        Assert.True(usItem.BurnedInRisk);
        Assert.Equal(DeidentificationValidationErrorCodes.BurnedInBlocked, usItem.ErrorCode);

        var manifest = await fixture.Service.GetManifestAsync(job.Id, CancellationToken.None);
        Assert.NotNull(manifest);
        var manifestText = Encoding.UTF8.GetString(manifest!.Content);
        Assert.Contains("relative_path", manifestText, StringComparison.Ordinal);
        Assert.Contains(ctItem.OutputPath, manifestText, StringComparison.Ordinal);
        Assert.Equal(2, manifestText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(manifestText.Length, manifest.Content.Length);

        var report = await fixture.Service.GetReportAsync(job.Id, CancellationToken.None);
        Assert.NotNull(report);
        using var reportJson = JsonDocument.Parse(report!.Content);
        Assert.True(reportJson.RootElement.TryGetProperty("burned_in_risk_items", out var riskItems));
        Assert.Equal(1, riskItems.GetArrayLength());
        Assert.True(reportJson.RootElement.TryGetProperty("manifest_sha256", out var manifestHash));
        Assert.False(string.IsNullOrWhiteSpace(manifestHash.GetString()));

        var package = await fixture.Service.GetPackageAsync(job.Id, CancellationToken.None);
        Assert.NotNull(package);
        Assert.Equal("application/zip", package!.ContentType);
        using (var archive = new ZipArchive(new MemoryStream(package.Content), ZipArchiveMode.Read, leaveOpen: false))
        {
            var names = archive.Entries.Select(entry => entry.FullName).ToArray();
            Assert.Contains("manifest.csv", names);
            Assert.Contains(ExportPackageBuilder.ReportFileName, names);
            Assert.Contains(ctItem.OutputPath, names);
            Assert.DoesNotContain(names, name => name.EndsWith(us.ObjectId.ToString("D") + ".dcm", StringComparison.Ordinal));
            Assert.Equal(names.OrderBy(name => name, StringComparer.Ordinal).ToArray(), names);
            Assert.Equal(package.Content, ExportPackageBuilder.BuildPackageZip(
                Path.Combine(fixture.DataRoot, afterRun.DestinationPath, "package"),
                [ctItem.OutputPath]));
        }

        var deniedConfirm = await fixture.Service.ApproveBurnedInOverrideAsync(job.Id, "admin-user", "admin", false, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.InvalidState, deniedConfirm.Outcome);
        Assert.Equal(ExportErrorCodes.BurnedInOverrideNotAllowed, deniedConfirm.ErrorCode);
        var deniedRole = await fixture.Service.ApproveBurnedInOverrideAsync(job.Id, "exporter-user", "research_exporter", true, CancellationToken.None);
        Assert.Equal(ExportErrorCodes.BurnedInOverrideNotAllowed, deniedRole.ErrorCode);
        Assert.True(fixture.Audit.Entries.Count(entry => entry.Action == ExportAuditActions.BurnedInOverrideApproved && entry.Outcome == AuditOutcome.Denied) >= 2);

        var approved = await fixture.Service.ApproveBurnedInOverrideAsync(job.Id, "admin-user", "admin", true, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.Success, approved.Outcome);
        var afterOverride = (await fixture.Service.GetAsync(job.Id, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Completed, afterOverride.Status);
        Assert.True(afterOverride.BurnedInOverrideApproved);
        Assert.Equal(2, afterOverride.ExportedObjects);
        Assert.Equal(0, afterOverride.FailedObjects);
        Assert.NotNull(afterOverride.PackageSha256);
        Assert.NotNull(afterOverride.ManifestSha256);
        Assert.Contains(fixture.Audit.Entries, entry => entry.Action == ExportAuditActions.BurnedInOverrideApproved && entry.Outcome == AuditOutcome.Success);

        var completedItems = await fixture.Service.ListItemsAsync(job.Id, CancellationToken.None);
        var usDone = completedItems.Single(item => item.ObjectId == us.ObjectId);
        Assert.Equal(ExportItemStatus.Exported, usDone.Status);
        Assert.True(usDone.BurnedInRisk);
        var finalReport = await fixture.Service.GetReportAsync(job.Id, CancellationToken.None);
        using var finalJson = JsonDocument.Parse(finalReport!.Content);
        Assert.True(finalJson.RootElement.TryGetProperty("burned_in_override", out var overrideInfo));
        Assert.Equal("admin-user", overrideInfo.GetProperty("actor").GetString());
        Assert.DoesNotContain(finalJson.RootElement.GetProperty("burned_in_risk_items").EnumerateArray(), element => element.GetProperty("status").GetString() != "Exported");
        Assert.DoesNotContain(finalJson.RootElement.GetProperty("failed_items").EnumerateArray(), _ => true);
        Assert.Equal(2, finalJson.RootElement.GetProperty("exported_count").GetInt32());
        Assert.Equal(0, finalJson.RootElement.GetProperty("failed_count").GetInt32());

        var packageAgain = await fixture.Service.GetPackageAsync(job.Id, CancellationToken.None);
        using var archiveAgain = new ZipArchive(new MemoryStream(packageAgain!.Content), ZipArchiveMode.Read);
        Assert.Contains(usDone.OutputPath, archiveAgain.Entries.Select(entry => entry.FullName));

        var retryCompleted = await fixture.Service.RetryAsync(job.Id, "exporter", true, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.InvalidState, retryCompleted.Outcome);
        var approveCompleted = await fixture.Service.ApproveBurnedInOverrideAsync(job.Id, "admin-user", "admin", true, CancellationToken.None);
        Assert.Equal(ExportErrorCodes.BurnedInOverrideNotNeeded, approveCompleted.ErrorCode);
        var unknown = await fixture.Service.ApproveBurnedInOverrideAsync(Guid.NewGuid(), "admin-user", "admin", true, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.NotFound, unknown.Outcome);
    }

    [Fact]
    public async Task Create_RejectsWhenCapacityCritical_AndRunPausesThenResumesAfterRecovery()
    {
        await using var fixture = await ExportFixture.CreateAsync();
        fixture.Catalog.Add("ct.dcm", modality: "CT", burnedIn: "NO");
        fixture.Catalog.Add("ct2.dcm", modality: "CT", burnedIn: "NO");
        fixture.Capacity.Snapshot = new ExportAreaCapacitySnapshot(ExportCapacityState.Critical, 1000, 10);
        var rejected = await fixture.Service.CreateAsync(new ExportCreateRequest(new ResearchFilter(), null, null), "exporter", CancellationToken.None);
        Assert.False(rejected.Success);
        Assert.Equal(ExportErrorCodes.StorageCritical, rejected.ErrorCode);
        Assert.NotNull(rejected.Job);
        Assert.Equal(ExportJobStatus.Rejected, rejected.Job!.Status);
        var rejectedJob = await fixture.Service.GetAsync(rejected.Job.Id, CancellationToken.None);
        Assert.NotNull(rejectedJob);
        Assert.Equal(ExportJobStatus.Rejected, rejectedJob!.Status);
        Assert.Contains(fixture.Audit.Entries, entry => entry.Action == ExportAuditActions.ExportCreated && entry.Outcome == AuditOutcome.Denied);
        Assert.False(fixture.Reservations.IsReserved(rejected.Job.Id));

        var insufficient = await fixture.Service.CreateAsync(new ExportCreateRequest(new ResearchFilter(), Guid.NewGuid(), null), "exporter", CancellationToken.None);
        Assert.Equal(ExportErrorCodes.ProfileNotFound, insufficient.ErrorCode);
        var noQuery = await fixture.Service.CreateAsync(new ExportCreateRequest(new ResearchFilter { Modalities = ["MR"] }, null, null), "exporter", CancellationToken.None);
        Assert.Equal(ResearchErrorCodes.QueryEmpty, noQuery.ErrorCode);

        fixture.Capacity.Snapshot = new ExportAreaCapacitySnapshot(ExportCapacityState.Normal, 10_000_000, 5_000_000);
        fixture.Capacity.Queue.Enqueue(new ExportAreaCapacitySnapshot(ExportCapacityState.Normal, 10_000_000, 5_000_000));
        fixture.Capacity.Queue.Enqueue(new ExportAreaCapacitySnapshot(ExportCapacityState.Normal, 10_000_000, 5_000_000));
        fixture.Capacity.Queue.Enqueue(new ExportAreaCapacitySnapshot(ExportCapacityState.Unavailable, 10_000_000, 0, "disk offline"));
        var created = await fixture.Service.CreateAsync(new ExportCreateRequest(new ResearchFilter(), null, null), "exporter", CancellationToken.None);
        Assert.True(created.Success);
        var job = created.Job!;
        Assert.True(fixture.Reservations.IsReserved(job.Id));
        Assert.Equal(fixture.Catalog.TotalBytes, fixture.Reservations.ReservedBytes);
        var paused = (await fixture.Service.GetAsync(job.Id, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.PausedByStorageProtection, paused.Status);
        Assert.Equal(ExportErrorCodes.PausedByStorageProtection, paused.ErrorCode);
        Assert.NotNull(paused.PausedAt);
        Assert.Equal(2, (await fixture.Service.ListItemsAsync(job.Id, CancellationToken.None)).Count(item => item.Status == ExportItemStatus.Pending));
        Assert.Null(await fixture.Service.GetManifestAsync(job.Id, CancellationToken.None));

        fixture.Capacity.Snapshot = new ExportAreaCapacitySnapshot(ExportCapacityState.Normal, 10_000_000, 5_000_000);
        var resumedRun = await fixture.Service.RunAsync(job.Id, "exporter", CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.Success, resumedRun.Outcome);
        var completed = (await fixture.Service.GetAsync(job.Id, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Completed, completed.Status);
        Assert.Equal(2, completed.ExportedObjects);
        Assert.False(fixture.Reservations.IsReserved(job.Id));
        Assert.Equal(0, fixture.Reservations.ReservedBytes);

        var cancelDone = await fixture.Service.CancelAsync(job.Id, "exporter", CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.InvalidState, cancelDone.Outcome);
        var cancelUnknown = await fixture.Service.CancelAsync(Guid.NewGuid(), "exporter", CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.NotFound, cancelUnknown.Outcome);

        fixture.Capacity.Queue.Enqueue(new ExportAreaCapacitySnapshot(ExportCapacityState.Normal, 10_000_000, 5_000_000));
        fixture.Capacity.Queue.Enqueue(new ExportAreaCapacitySnapshot(ExportCapacityState.Normal, 10_000_000, 5_000_000));
        fixture.Capacity.Queue.Enqueue(new ExportAreaCapacitySnapshot(ExportCapacityState.Critical, 10_000_000, 100));
        var second = await fixture.Service.CreateAsync(new ExportCreateRequest(new ResearchFilter(), null, null), "exporter", CancellationToken.None);
        Assert.True(second.Success);
        Assert.Equal(ExportJobStatus.PausedByStorageProtection, second.Job!.Status);
        var cancelled = await fixture.Service.CancelAsync(second.Job.Id, "exporter", CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.Success, cancelled.Outcome);
        Assert.Equal(ExportJobStatus.Cancelled, cancelled.Job!.Status);
        Assert.False(fixture.Reservations.IsReserved(second.Job.Id));
        var runCancelled = await fixture.Service.RunAsync(second.Job.Id, "exporter", CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.InvalidState, runCancelled.Outcome);
        var retryCancelled = await fixture.Service.RetryAsync(second.Job.Id, "exporter", true, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.InvalidState, retryCancelled.Outcome);
        var runUnknown = await fixture.Service.RunAsync(Guid.NewGuid(), "exporter", CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.NotFound, runUnknown.Outcome);
        var retryUnknown = await fixture.Service.RetryAsync(Guid.NewGuid(), "exporter", true, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.NotFound, retryUnknown.Outcome);
    }

    [Fact]
    public async Task PhiScanFailure_FailsJobAndRemovesDeliveryFiles_AndRetryCanReprocess()
    {
        await using var fixture = await ExportFixture.CreateAsync();
        fixture.Catalog.Add("ct.dcm", modality: "CT", burnedIn: "NO");
        fixture.Scanner.TriggerText = "relative_path";
        var created = await fixture.Service.CreateAsync(new ExportCreateRequest(new ResearchFilter(), null, null), "exporter", CancellationToken.None);
        Assert.True(created.Success);
        var job = created.Job!;
        var failed = (await fixture.Service.GetAsync(job.Id, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Failed, failed.Status);
        Assert.Equal(ExportErrorCodes.PhiScanFailed, failed.ErrorCode);
        var packageDir = Path.Combine(fixture.DataRoot, failed.DestinationPath, "package");
        Assert.False(File.Exists(Path.Combine(packageDir, ExportPackageBuilder.ManifestFileName)));
        Assert.False(File.Exists(Path.Combine(packageDir, ExportPackageBuilder.ReportFileName)));
        Assert.Null(await fixture.Service.GetManifestAsync(job.Id, CancellationToken.None));
        var failedItems = await fixture.Service.ListItemsAsync(job.Id, CancellationToken.None);
        Assert.All(failedItems, item => Assert.Equal(ExportItemStatus.Failed, item.Status));
        Assert.Contains(fixture.Scanner.Scanned, scan => scan.Name.Contains("manifest", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(fixture.Scanner.Scanned, scan => scan.Name.Contains("report", StringComparison.OrdinalIgnoreCase));

        fixture.Scanner.TriggerText = null;
        var retry = await fixture.Service.RetryAsync(job.Id, "exporter", true, CancellationToken.None);
        Assert.Equal(ExportOperationOutcome.Success, retry.Outcome);
        var recovered = (await fixture.Service.GetAsync(job.Id, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.Completed, recovered.Status);
        Assert.Equal(1, recovered.ExportedObjects);
        Assert.NotNull(await fixture.Service.GetManifestAsync(job.Id, CancellationToken.None));

        Assert.Null(await fixture.Service.GetPackageAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.NotNull(await fixture.Service.GetAsync(job.Id, CancellationToken.None));
        Assert.NotEmpty(await fixture.Service.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task MissingSourceFile_FailsItem_AndCleanupRemovesExpiredJobsWithAudit()
    {
        await using var fixture = await ExportFixture.CreateAsync();
        var good = fixture.Catalog.Add("good.dcm", modality: "CT", burnedIn: "NO");
        var gone = fixture.Catalog.Add("gone.dcm", modality: "CT", burnedIn: "NO");
        File.Delete(fixture.ResolvePath(gone.FilePath));
        var created = await fixture.Service.CreateAsync(new ExportCreateRequest(new ResearchFilter(), null, null), "exporter", CancellationToken.None);
        Assert.True(created.Success);
        var job = created.Job!;
        var partial = (await fixture.Service.GetAsync(job.Id, CancellationToken.None))!;
        Assert.Equal(ExportJobStatus.PartialFailed, partial.Status);
        var items = await fixture.Service.ListItemsAsync(job.Id, CancellationToken.None);
        Assert.Equal(ExportItemStatus.Exported, items.Single(item => item.ObjectId == good.ObjectId).Status);
        var missingItem = items.Single(item => item.ObjectId == gone.ObjectId);
        Assert.Equal(ExportItemStatus.Failed, missingItem.Status);
        Assert.Equal(ExportErrorCodes.SourceFileMissing, missingItem.ErrorCode);
        Assert.Contains(fixture.Scanner.Scanned, scan => scan.Name == ExportPackageBuilder.ManifestFileName);
        Assert.Contains(fixture.Scanner.Scanned, scan => scan.Name == ExportPackageBuilder.ReportFileName);
        var report = await fixture.Service.GetReportAsync(job.Id, CancellationToken.None);
        using var reportJson = JsonDocument.Parse(report!.Content);
        Assert.Single(reportJson.RootElement.GetProperty("failed_items").EnumerateArray());

        var jobDir = fixture.ResolvePath(partial.DestinationPath);
        Assert.True(Directory.Exists(jobDir));
        var cleanupDisabled = new ExportCleanupService(
            fixture.JobStore,
            fixture.Downloads,
            fixture.Audit,
            fixture.GatewayOptions,
            new ResearchOptions { ExportRelativePath = "export", ExportCleanupRetentionDays = 30, ExportCleanupEnabled = false });
        var noop = await cleanupDisabled.RunAsync(BaseTime.AddDays(60), CancellationToken.None);
        Assert.Equal(0, noop.CleanedJobs);
        Assert.True(Directory.Exists(jobDir));

        var cleanupOptions = new ResearchOptions { ExportRelativePath = "export", ExportCleanupRetentionDays = 30, ExportCleanupEnabled = true };
        var cleanup = new ExportCleanupService(fixture.JobStore, fixture.Downloads, fixture.Audit, fixture.GatewayOptions, cleanupOptions);
        fixture.Downloads.ActiveJobId = job.Id;
        var protectedRun = await cleanup.RunAsync(BaseTime.AddDays(60), CancellationToken.None);
        Assert.Equal(0, protectedRun.CleanedJobs);
        Assert.Equal(1, protectedRun.SkippedJobs);
        Assert.True(Directory.Exists(jobDir));
        fixture.Downloads.ActiveJobId = null;
        fixture.Downloads.ReferencedJobId = job.Id;
        var referencedRun = await cleanup.RunAsync(BaseTime.AddDays(60), CancellationToken.None);
        Assert.Equal(0, referencedRun.CleanedJobs);
        fixture.Downloads.ReferencedJobId = null;

        var early = await cleanup.RunAsync(BaseTime.AddDays(1), CancellationToken.None);
        Assert.Equal(0, early.CleanedJobs);

        var cleaned = await cleanup.RunAsync(BaseTime.AddDays(60), CancellationToken.None);
        Assert.Equal(1, cleaned.CleanedJobs);
        Assert.Equal(1, cleaned.ScannedJobs);
        Assert.Contains(job.Id, cleaned.CleanedJobIds);
        Assert.True(cleaned.DeletedBytes > 0);
        Assert.False(Directory.Exists(jobDir));
        var cleanedJob = (await fixture.Service.GetAsync(job.Id, CancellationToken.None))!;
        Assert.NotNull(cleanedJob);
        var record = await fixture.JobStore.GetJobAsync(job.Id, CancellationToken.None);
        Assert.NotNull(record);
        Assert.Equal(ExportJobStatus.PartialFailed, record!.Status);
        using var db = fixture.Database.CreateDbContext();
        var cleanupRecords = db.ExportCleanupRecords.Where(row => row.ExportJobId == job.Id).ToArray();
        Assert.Single(cleanupRecords);
        Assert.Equal(CleanupRecordOutcome.Deleted, cleanupRecords[0].Outcome);
        Assert.True(cleanupRecords[0].DeletedBytes > 0);
        Assert.NotNull(cleanupRecords[0].DeletedAt);
        Assert.Equal("ExportRetentionExpired", cleanupRecords[0].Reason);
        Assert.Equal(ExportJobStatus.PartialFailed, cleanedJob.Status);
        var cleanedRecord = await fixture.JobStore.GetJobAsync(job.Id, CancellationToken.None);
        Assert.NotNull(cleanedRecord);
        Assert.NotNull(cleanedRecord!.CleanedAt);
        Assert.Contains(fixture.Audit.Entries, entry => entry.Action == ExportAuditActions.ExportCleanupExecuted && entry.Outcome == AuditOutcome.Success);

        var secondRun = await cleanup.RunAsync(BaseTime.AddDays(60), CancellationToken.None);
        Assert.Equal(0, secondRun.CleanedJobs);
    }
}

internal sealed class TrackingDownloadTracker : IExportDownloadTracker
{
    public Guid? ActiveJobId { get; set; }

    public Guid? ReferencedJobId { get; set; }

    public IDisposable BeginDownload(Guid jobId)
    {
        ActiveJobId = jobId;
        return new NoopDisposable();
    }

    public bool IsDownloadActive(Guid jobId) => ActiveJobId == jobId;

    public bool IsReferenced(Guid jobId) => ReferencedJobId == jobId;

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

internal sealed class MutableExportCatalog : IResearchObjectCatalog
{
    public static readonly DateTimeOffset BaseTime = new(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);

    private readonly List<(ResearchObjectFact Fact, string AbsolutePath)> _facts = [];

    public long TotalBytes => _facts.Sum(item => item.Fact.SizeBytes);

    public ResearchObjectFact Add(string fileName, string modality = "CT", string burnedIn = "NO")
    {
        Directory.CreateDirectory(Path.Combine(_root, "objects"));
        var absolutePath = SyntheticPhiDatasetFactory.SaveDefault(Path.Combine(_root, "objects"), fileName, modality, burnedIn);
        var info = new FileInfo(absolutePath);
        var fact = new ResearchObjectFact(
            Guid.NewGuid(),
            "1.3.6.1.4.1.55555.99999." + _facts.Count,
            SyntheticPhiDatasetFactory.SafeSopClassUid,
            "1.3.6.1.4.1.55555.88888." + _facts.Count,
            "1.3.6.1.4.1.55555.77777." + _facts.Count,
            modality,
            "CHEST",
            new DateOnly(2024, 1, 15),
            new DateOnly(2024, 1, 15),
            "ORIGINAL_AE",
            BaseTime.AddDays(-1),
            RoutingStatus.Routed,
            LocalStorageStatus.Persisted,
            ArchiveStatus.NotArchived,
            info.Length,
            "sha-" + _facts.Count,
            true,
            Path.Combine("objects", fileName));
        _facts.Add((fact, absolutePath));
        return fact;
    }

    private readonly string _root;

    public MutableExportCatalog(string root)
    {
        _root = root;
    }

    public Task<IReadOnlyList<ResearchObjectFact>> LoadAllAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ResearchObjectFact>>(_facts.Select(item => item.Fact).ToArray());
}

internal sealed class ExportFixture : IAsyncDisposable
{
    private ExportFixture(string dataRoot, ResearchInMemoryDatabase database)
    {
        DataRoot = dataRoot;
        Database = database;
    }

    public string DataRoot { get; }

    public ResearchInMemoryDatabase Database { get; }

    public GatewayOptions GatewayOptions { get; private set; } = null!;

    public ResearchOptions Options { get; private set; } = null!;

    public MutableExportCatalog Catalog { get; private set; } = null!;

    public TestAuditWriter Audit { get; } = new();

    public MutableCapacityProvider Capacity { get; } = new();

    public InMemoryExportReservationCoordinator Reservations { get; } = new();

    public ListPhiScanner Scanner { get; } = new();

    public TrackingDownloadTracker Downloads { get; } = new();

    public ExportJobStore JobStore { get; private set; } = null!;

    public ExportJobService Service { get; private set; } = null!;

    public static Task<ExportFixture> CreateAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "ifg-m6-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var database = new ResearchInMemoryDatabase();
        var fixture = new ExportFixture(root, database);
        var gatewayOptions = new GatewayOptions { DataRootPath = root };
        var options = new ResearchOptions { ExportRelativePath = "export" };
        var catalog = new MutableExportCatalog(root);
        var registry = new RuleTableRegistry();
        var profileStore = new DeidentificationProfileStore(database);
        var profileService = new DeidentificationProfileService(profileStore, registry);
        var queryStore = new ResearchQueryStore(database);
        var queryService = new ResearchQueryService(catalog, queryStore, options, new FixedTimeProvider(MutableExportCatalog.BaseTime));
        var key = MappingEncryption.GenerateKey();
        var keyProvider = new StaticMappingKeyProvider(key);
        var mappingStore = new MappingStore(database, keyProvider);
        var pipeline = new DeidentificationPipeline(mappingStore);
        var validator = new DeidentificationValidator(registry, mappingStore);
        var jobStore = new ExportJobStore(database);
        var overrideService = new BurnedInAnnotationOverrideService(jobStore, options, fixture.Audit, new FixedTimeProvider(MutableExportCatalog.BaseTime));
        fixture.GatewayOptions = gatewayOptions;
        fixture.Options = options;
        fixture.Catalog = catalog;
        fixture.JobStore = jobStore;
        fixture.Service = new ExportJobService(
            queryService,
            queryStore,
            profileService,
            jobStore,
            mappingStore,
            keyProvider,
            catalog,
            registry,
            pipeline,
            validator,
            overrideService,
            fixture.Capacity,
            fixture.Reservations,
            fixture.Scanner,
            fixture.Audit,
            options,
            gatewayOptions,
            new FixedTimeProvider(MutableExportCatalog.BaseTime));
        return Task.FromResult(fixture);
    }

    public string ResolvePath(string relativePath) => Path.Combine(DataRoot, relativePath);

    public ValueTask DisposeAsync()
    {
        try
        {
            if (Directory.Exists(DataRoot))
            {
                Directory.Delete(DataRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }

        return ValueTask.CompletedTask;
    }
}
