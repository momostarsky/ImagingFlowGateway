using System.Security.Cryptography;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Storage;

namespace ImagingFlow.Gateway.UnitTests.Storage;

public sealed class SpoolStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ifgw-spool-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Constructor_Throws_ForNullOptions()
    {
        Assert.Throws<ArgumentNullException>(() => new SpoolStorage((GatewayOptions)null!));
    }

    [Fact]
    public void Constructor_WithOptions_UsesDataRootPath()
    {
        var storage = new SpoolStorage(new GatewayOptions { DataRootPath = _root });

        Assert.Equal(Path.GetFullPath(_root), storage.Layout.RootPath);
    }

    [Fact]
    public async Task WriteAsync_CleansUpTempFile_WhenMoveFails()
    {
        var storage = new SpoolStorage(_root);
        var source = CreateSourceFile([1, 2, 3]);
        var objectId = Guid.NewGuid();
        var targetPath = storage.Layout.ResolvePath(SpoolLayout.GetObjectRelativePath(objectId));
        Directory.CreateDirectory(targetPath);

        await Assert.ThrowsAnyAsync<IOException>(
            () => storage.WriteAsync(source, objectId, "1.2.3", CancellationToken.None));

        Assert.Empty(Directory.GetFiles(storage.Layout.TempPath));
    }

    [Fact]
    public async Task QuarantineAsync_HandlesNullReason()
    {
        var storage = new SpoolStorage(_root);
        var source = CreateSourceFile([1, 2, 3]);

        await storage.QuarantineAsync(source, null!, CancellationToken.None);

        var quarantined = Assert.Single(Directory.GetFiles(storage.Layout.QuarantinePath, "*.dcm"));
        Assert.Equal(string.Empty, await File.ReadAllTextAsync(quarantined + ".reason.txt"));
    }

    [Fact]
    public async Task WriteAsync_CopiesFile_ComputesHash_AndPlacesInShardedPath()
    {
        var storage = new SpoolStorage(_root);
        var source = CreateSourceFile([1, 2, 3, 4, 5]);
        var objectId = Guid.NewGuid();

        var result = await storage.WriteAsync(source, objectId, "1.2.3", CancellationToken.None);

        Assert.Equal(objectId, result.ObjectId);
        Assert.Equal(5, result.SizeBytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData([1, 2, 3, 4, 5])), result.Sha256);
        Assert.Equal(SpoolLayout.GetObjectRelativePath(objectId), result.RelativePath);
        Assert.True(File.Exists(result.FullPath));
        Assert.Equal([1, 2, 3, 4, 5], await File.ReadAllBytesAsync(result.FullPath));
        Assert.Empty(Directory.GetFiles(storage.Layout.TempPath));
    }

    [Fact]
    public async Task WriteAsync_Throws_WhenSourceMissing()
    {
        var storage = new SpoolStorage(_root);

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => storage.WriteAsync(Path.Combine(_root, "missing.dcm"), Guid.NewGuid(), "1.2.3", CancellationToken.None));
    }

    [Fact]
    public async Task WriteAsync_Throws_WhenArgumentsBlank()
    {
        var storage = new SpoolStorage(_root);

        await Assert.ThrowsAsync<ArgumentException>(
            () => storage.WriteAsync(" ", Guid.NewGuid(), "1.2.3", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(
            () => storage.WriteAsync(CreateSourceFile([1]), Guid.NewGuid(), " ", CancellationToken.None));
    }

    [Fact]
    public async Task WriteAsync_OverwritesExistingTarget_ForSameObjectId()
    {
        var storage = new SpoolStorage(_root);
        var objectId = Guid.NewGuid();
        var first = CreateSourceFile([1, 2]);
        var second = CreateSourceFile([9, 8, 7]);

        await storage.WriteAsync(first, objectId, "1.2.3", CancellationToken.None);
        var result = await storage.WriteAsync(second, objectId, "1.2.3", CancellationToken.None);

        Assert.Equal(3, result.SizeBytes);
        Assert.Equal([9, 8, 7], await File.ReadAllBytesAsync(result.FullPath));
    }

    [Fact]
    public async Task WriteAsync_WithLease_ReportsWrittenBytesIncrementally()
    {
        var storage = new SpoolStorage(_root);
        var source = CreateSourceFile([1, 2, 3, 4, 5, 6]);
        var lease = new FakeLease { AllowAll = true };

        var result = await storage.WriteAsync(source, Guid.NewGuid(), "1.2.3", lease, CancellationToken.None);

        Assert.Equal(6, result.SizeBytes);
        Assert.Contains(6, lease.RequestedBytes);
        Assert.True(File.Exists(result.FullPath));
        Assert.Empty(Directory.GetFiles(storage.Layout.TempPath));
    }

    [Fact]
    public async Task WriteAsync_WhenLeaseRejects_CleansTempFileAndThrowsCapacityException()
    {
        var storage = new SpoolStorage(_root);
        var source = CreateSourceFile([1, 2, 3, 4, 5]);
        var objectId = Guid.NewGuid();
        var lease = new FakeLease { AllowAll = false };

        var exception = await Assert.ThrowsAsync<ImagingFlow.Gateway.Core.Contracts.StorageCapacityException>(
            () => storage.WriteAsync(source, objectId, "1.2.3", lease, CancellationToken.None));

        Assert.Equal("CAPACITY_EXHAUSTED", exception.ErrorCode);
        Assert.Empty(Directory.GetFiles(storage.Layout.TempPath));
        var targetPath = storage.Layout.ResolvePath(SpoolLayout.GetObjectRelativePath(objectId));
        Assert.False(File.Exists(targetPath));
    }

    [Fact]
    public async Task QuarantineAsync_MovesFile_AndWritesReason()
    {
        var storage = new SpoolStorage(_root);
        var source = CreateSourceFile([1, 2, 3]);

        await storage.QuarantineAsync(source, "NO_ROUTE", CancellationToken.None);

        Assert.False(File.Exists(source));
        var quarantined = Assert.Single(Directory.GetFiles(storage.Layout.QuarantinePath, "*.dcm"));
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(quarantined));
        Assert.Equal("NO_ROUTE", await File.ReadAllTextAsync(quarantined + ".reason.txt"));
    }

    [Fact]
    public async Task QuarantineAsync_DoesNothing_WhenSourceMissing()
    {
        var storage = new SpoolStorage(_root);

        await storage.QuarantineAsync(Path.Combine(_root, "missing.dcm"), "reason", CancellationToken.None);

        Assert.False(Directory.Exists(storage.Layout.QuarantinePath));
    }

    [Fact]
    public async Task QuarantineAsync_Throws_WhenSourceBlank()
    {
        var storage = new SpoolStorage(_root);

        await Assert.ThrowsAsync<ArgumentException>(
            () => storage.QuarantineAsync(" ", "reason", CancellationToken.None));
    }

    [Fact]
    public void ResolvePath_DelegatesToLayout()
    {
        var storage = new SpoolStorage(_root);

        var resolved = storage.ResolvePath("spool/objects/ab/cd/file.dcm");

        Assert.Equal(Path.Combine(storage.Layout.RootPath, "spool", "objects", "ab", "cd", "file.dcm"), resolved);
    }

    private string CreateSourceFile(byte[] content)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "source-" + Guid.NewGuid().ToString("N") + ".dcm");
        File.WriteAllBytes(path, content);
        return path;
    }

    private sealed class FakeLease : IStorageReservationLease
    {
        public bool AllowAll { get; init; } = true;

        public List<long> RequestedBytes { get; } = [];

        public Guid LeaseId { get; } = Guid.NewGuid();

        public long ReservedBytes => 0;

        public long WrittenBytes => 0;

        public bool IsActive => true;

        public Task<bool> EnsureCapacityAsync(long totalWrittenBytes, CancellationToken cancellationToken)
        {
            RequestedBytes.Add(totalWrittenBytes);
            return Task.FromResult(AllowAll);
        }

        public void Commit(long actualBytes)
        {
        }

        public void Release()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
