using ImagingFlow.Gateway.Storage;

namespace ImagingFlow.Gateway.UnitTests.Storage;

public sealed class SpoolFileSystemTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ifgw-fs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void SyncDirectory_DoesNotThrow_ForExistingDirectory()
    {
        Directory.CreateDirectory(_root);

        SpoolFileSystem.SyncDirectory(_root);
    }

    [Fact]
    public void SyncDirectory_DoesNotThrow_ForMissingDirectory()
    {
        SpoolFileSystem.SyncDirectory(Path.Combine(_root, "missing"));
    }
}
