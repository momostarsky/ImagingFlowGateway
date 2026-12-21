using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Storage;

namespace ImagingFlow.Gateway.UnitTests.Storage;

public sealed class SpoolStartupScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ifgw-scan-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Constructor_Throws_ForNullArguments()
    {
        var layout = new SpoolLayout(_root);
        var storage = new SpoolStorage(_root);

        Assert.Throws<ArgumentNullException>(() => new SpoolStartupScanner(null!, storage));
        Assert.Throws<ArgumentNullException>(() => new SpoolStartupScanner(layout, null!));
    }

    [Fact]
    public async Task ScanAsync_QuarantinesTempAndIncomingResidue()
    {
        var layout = new SpoolLayout(_root);
        layout.EnsureDirectories();
        var tempFile = Path.Combine(layout.TempPath, "residue.tmp");
        var incomingFile = Path.Combine(layout.IncomingPath, "partial.dcm");
        await File.WriteAllBytesAsync(tempFile, [1, 2, 3]);
        await File.WriteAllBytesAsync(incomingFile, [4, 5]);
        var scanner = new SpoolStartupScanner(layout, new SpoolStorage(_root));

        var report = await scanner.ScanAsync(CancellationToken.None);

        Assert.Equal(layout.SpoolPath, report.SpoolRoot);
        Assert.Equal(2, report.QuarantinedFiles.Count);
        Assert.Equal(1, report.TempFilesQuarantined);
        Assert.Equal(1, report.IncomingFilesQuarantined);
        Assert.Equal(0, report.OrphanFilesQuarantined);
        Assert.Empty(report.MissingObjectFiles);
        Assert.Empty(report.InvalidObjectPaths);
        Assert.False(File.Exists(tempFile));
        Assert.False(File.Exists(incomingFile));
        Assert.Equal(2, Directory.GetFiles(layout.QuarantinePath, "*.dcm").Length);
        Assert.Contains(
            report.QuarantinedFiles,
            item => item.Reason == SpoolScanReasons.TempResidue && item.SizeBytes == 3);
        Assert.Contains(
            report.QuarantinedFiles,
            item => item.Reason == SpoolScanReasons.IncomingResidue && item.SizeBytes == 2);
    }

    [Fact]
    public async Task ScanAsync_QuarantinesOrphanObjectFiles_AndKeepsIndexedFiles()
    {
        var layout = new SpoolLayout(_root);
        layout.EnsureDirectories();
        var storage = new SpoolStorage(_root);
        var knownId = Guid.NewGuid();
        var orphanId = Guid.NewGuid();
        var source = Path.Combine(_root, "source.dcm");
        await File.WriteAllBytesAsync(source, [1, 2, 3]);
        var known = await storage.WriteAsync(source, knownId, "1.2.3", CancellationToken.None);
        var orphan = await storage.WriteAsync(source, orphanId, "1.2.4", CancellationToken.None);
        var index = new FakeObjectIndex([known.RelativePath]);
        var scanner = new SpoolStartupScanner(layout, storage, index);

        var report = await scanner.ScanAsync(CancellationToken.None);

        Assert.Equal(1, report.OrphanFilesQuarantined);
        Assert.True(File.Exists(known.FullPath));
        Assert.False(File.Exists(orphan.FullPath));
        var quarantined = Assert.Single(report.QuarantinedFiles);
        Assert.Equal(SpoolScanReasons.OrphanObject, quarantined.Reason);
        Assert.Equal(orphan.FullPath, quarantined.OriginalPath);
        Assert.True(File.Exists(quarantined.QuarantinePath));
    }

    [Fact]
    public async Task ScanAsync_ReportsMissingIndexedFiles_AndInvalidIndexedPaths()
    {
        var layout = new SpoolLayout(_root);
        layout.EnsureDirectories();
        var missingRelative = SpoolLayout.GetObjectRelativePath(Guid.NewGuid());
        var index = new FakeObjectIndex([missingRelative, "../outside.dcm"]);
        var scanner = new SpoolStartupScanner(layout, new SpoolStorage(_root), index);

        var report = await scanner.ScanAsync(CancellationToken.None);

        Assert.Equal([missingRelative], report.MissingObjectFiles);
        Assert.Equal(["../outside.dcm"], report.InvalidObjectPaths);
        Assert.Empty(report.QuarantinedFiles);
    }

    [Fact]
    public async Task ScanAsync_WithoutObjectIndex_QuarantinesAllObjectFiles()
    {
        var layout = new SpoolLayout(_root);
        layout.EnsureDirectories();
        var storage = new SpoolStorage(_root);
        var source = Path.Combine(_root, "source.dcm");
        await File.WriteAllBytesAsync(source, [1]);
        var written = await storage.WriteAsync(source, Guid.NewGuid(), "1.2.3", CancellationToken.None);
        var scanner = new SpoolStartupScanner(layout, storage);

        var report = await scanner.ScanAsync(CancellationToken.None);

        Assert.Equal(1, report.OrphanFilesQuarantined);
        Assert.False(File.Exists(written.FullPath));
    }

    [Fact]
    public async Task ScanAsync_SkipsSymbolicLinks()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var layout = new SpoolLayout(_root);
        layout.EnsureDirectories();
        var target = Path.Combine(_root, "target.dcm");
        await File.WriteAllBytesAsync(target, [1, 2, 3]);
        var link = Path.Combine(layout.TempPath, "link.tmp");
        File.CreateSymbolicLink(link, target);
        var scanner = new SpoolStartupScanner(layout, new SpoolStorage(_root));

        var report = await scanner.ScanAsync(CancellationToken.None);

        Assert.Empty(report.QuarantinedFiles);
        Assert.True(File.Exists(target));
        Assert.True(File.Exists(link));
    }

    [Fact]
    public async Task ScanAsync_RecordsEmptyQuarantinePath_WhenStorageReturnsNull()
    {
        var layout = new SpoolLayout(_root);
        layout.EnsureDirectories();
        var tempFile = Path.Combine(layout.TempPath, "residue.tmp");
        await File.WriteAllBytesAsync(tempFile, [1]);
        var scanner = new SpoolStartupScanner(layout, new NullQuarantineStorage());

        var report = await scanner.ScanAsync(CancellationToken.None);

        var quarantined = Assert.Single(report.QuarantinedFiles);
        Assert.Equal(string.Empty, quarantined.QuarantinePath);
    }

    [Fact]
    public async Task ScanAsync_HandlesMissingDirectories()
    {
        var layout = new SpoolLayout(_root);
        var scanner = new SpoolStartupScanner(layout, new SpoolStorage(_root));

        var report = await scanner.ScanAsync(CancellationToken.None);

        Assert.Empty(report.QuarantinedFiles);
        Assert.True(Directory.Exists(layout.TempPath));
    }

    private sealed class FakeObjectIndex(IReadOnlyList<string> paths) : ISpoolObjectIndex
    {
        public Task<IReadOnlyList<string>> GetKnownObjectPathsAsync(CancellationToken cancellationToken)
            => Task.FromResult(paths);
    }

    private sealed class NullQuarantineStorage : ISpoolStorage
    {
        public Task<SpoolWriteResult> WriteAsync(string sourcePath, Guid objectId, string sopInstanceUid, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task QuarantineAsync(string sourcePath, string reason, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<string?> QuarantineWithResultAsync(string sourcePath, string reason, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);

        public string ResolvePath(string relativePath) => relativePath;
    }
}
