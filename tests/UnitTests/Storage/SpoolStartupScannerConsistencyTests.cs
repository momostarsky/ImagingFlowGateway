using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Storage;

namespace ImagingFlow.Gateway.UnitTests.Storage;

public sealed class SpoolStartupScannerConsistencyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ifgw-scan-consistency-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_MarksMissingIndexedFiles_AndWritesOrphanEvents()
    {
        var layout = new SpoolLayout(_root);
        layout.EnsureDirectories();
        var storage = new SpoolStorage(_root);
        var source = Path.Combine(_root, "source.dcm");
        await File.WriteAllBytesAsync(source, [1, 2, 3]);
        var orphan = await storage.WriteAsync(source, Guid.NewGuid(), "1.2.3", CancellationToken.None);
        var missingRelative = SpoolLayout.GetObjectRelativePath(Guid.NewGuid());
        var index = new FakeConsistencyIndex([missingRelative]);
        var events = new FakeEventWriter();
        var scanner = new SpoolStartupScanner(layout, storage, index, index, events);

        var report = await scanner.ScanAsync(CancellationToken.None);

        Assert.Equal([missingRelative], report.MissingObjectFiles);
        Assert.Equal([missingRelative], index.MarkedMissing);
        Assert.Equal(report.ScannedAt, index.MarkMissingTimestamp);
        var quarantined = Assert.Single(report.QuarantinedFiles);
        Assert.Equal(SpoolScanReasons.OrphanObject, quarantined.Reason);
        var entry = Assert.Single(events.Entries);
        Assert.Equal(StorageProtectionEventType.StartupConsistency, entry.EventType);
        Assert.Equal(SpoolScanReasons.OrphanObject, entry.ReasonCode);
        Assert.Contains(orphan.RelativePath, entry.ReasonMessage, StringComparison.Ordinal);
        Assert.Null(entry.VolumeId);
    }

    [Fact]
    public async Task ScanAsync_DoesNotMarkMissing_WhenConsistencyStoreAbsent()
    {
        var layout = new SpoolLayout(_root);
        layout.EnsureDirectories();
        var missingRelative = SpoolLayout.GetObjectRelativePath(Guid.NewGuid());
        var index = new FakeObjectIndexOnly([missingRelative]);
        var scanner = new SpoolStartupScanner(layout, new SpoolStorage(_root), index);

        var report = await scanner.ScanAsync(CancellationToken.None);

        Assert.Equal([missingRelative], report.MissingObjectFiles);
    }

    private sealed class FakeConsistencyIndex : ISpoolObjectIndex, ISpoolConsistencyStore
    {
        private readonly IReadOnlyList<string> _paths;

        public FakeConsistencyIndex(IReadOnlyList<string> paths)
        {
            _paths = paths;
        }

        public List<string> MarkedMissing { get; } = [];

        public DateTimeOffset? MarkMissingTimestamp { get; private set; }

        public Task<IReadOnlyList<string>> GetKnownObjectPathsAsync(CancellationToken cancellationToken)
            => Task.FromResult(_paths);

        public Task<IReadOnlyList<SpoolMissingObjectResult>> MarkMissingAsync(
            IReadOnlyList<string> relativePaths,
            DateTimeOffset detectedAt,
            CancellationToken cancellationToken)
        {
            MarkedMissing.AddRange(relativePaths);
            MarkMissingTimestamp = detectedAt;
            return Task.FromResult<IReadOnlyList<SpoolMissingObjectResult>>(
                relativePaths.Select(_ => new SpoolMissingObjectResult(Guid.NewGuid(), "1.2.3")).ToArray());
        }
    }

    private sealed class FakeObjectIndexOnly : ISpoolObjectIndex
    {
        private readonly IReadOnlyList<string> _paths;

        public FakeObjectIndexOnly(IReadOnlyList<string> paths)
        {
            _paths = paths;
        }

        public Task<IReadOnlyList<string>> GetKnownObjectPathsAsync(CancellationToken cancellationToken)
            => Task.FromResult(_paths);
    }

    private sealed class FakeEventWriter : IStorageProtectionEventWriter
    {
        public List<StorageProtectionEventEntry> Entries { get; } = [];

        public Task WriteAsync(StorageProtectionEventEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
