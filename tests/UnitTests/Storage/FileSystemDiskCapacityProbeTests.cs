using ImagingFlow.Gateway.Storage;

namespace ImagingFlow.Gateway.UnitTests.Storage;

public sealed class FileSystemDiskCapacityProbeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ifgw-probe-" + Guid.NewGuid().ToString("N"));

    public FileSystemDiskCapacityProbeTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "nested"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Sample_ReturnsAvailableDriveCapacity_AndSpoolUsedBytes()
    {
        File.WriteAllBytes(Path.Combine(_root, "a.bin"), new byte[10]);
        File.WriteAllBytes(Path.Combine(_root, "nested", "b.bin"), new byte[20]);
        var probe = new FileSystemDiskCapacityProbe();

        var sample = probe.Sample(_root);

        Assert.True(sample.Available);
        Assert.True(sample.CapacityBytes > 0);
        Assert.True(sample.FreeBytes > 0);
        Assert.Equal(30, sample.SpoolUsedBytes);
        Assert.Null(sample.ErrorCode);
    }

    [Fact]
    public void Sample_ReturnsZeroUsed_WhenDirectoryDoesNotExist()
    {
        var probe = new FileSystemDiskCapacityProbe();
        var missing = Path.Combine(_root, "absent");

        var sample = probe.Sample(missing);

        Assert.True(sample.Available);
        Assert.Equal(0, sample.SpoolUsedBytes);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData(null)]
    public void Sample_ReturnsUnavailable_ForEmptyPath(string? path)
    {
        var probe = new FileSystemDiskCapacityProbe();

        var sample = probe.Sample(path!);

        Assert.False(sample.Available);
        Assert.Equal(FileSystemDiskCapacityProbe.ProbeFailedErrorCode, sample.ErrorCode);
    }
}
