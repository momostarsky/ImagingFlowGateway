using ImagingFlow.Gateway.Storage;

namespace ImagingFlow.Gateway.UnitTests.Storage;

public sealed class SpoolLayoutTests
{
    [Fact]
    public void Constructor_Throws_WhenDataRootBlank()
    {
        Assert.Throws<ArgumentException>(() => new SpoolLayout(" "));
    }

    [Fact]
    public void Constructor_BuildsExpectedDirectories()
    {
        var root = Path.Combine(Path.GetTempPath(), "ifgw-layout-" + Guid.NewGuid().ToString("N"));
        var layout = new SpoolLayout(root);

        Assert.Equal(Path.GetFullPath(root), layout.RootPath);
        Assert.Equal(Path.Combine(layout.RootPath, "spool"), layout.SpoolPath);
        Assert.Equal(Path.Combine(layout.SpoolPath, "incoming"), layout.IncomingPath);
        Assert.Equal(Path.Combine(layout.SpoolPath, "objects"), layout.ObjectsPath);
        Assert.Equal(Path.Combine(layout.SpoolPath, "quarantine"), layout.QuarantinePath);
        Assert.Equal(Path.Combine(layout.SpoolPath, "temp"), layout.TempPath);
        Assert.Equal(Path.Combine(layout.SpoolPath, "restore"), layout.RestorePath);
    }

    [Fact]
    public void EnsureDirectories_CreatesAllDirectories()
    {
        var root = Path.Combine(Path.GetTempPath(), "ifgw-layout-" + Guid.NewGuid().ToString("N"));
        try
        {
            var layout = new SpoolLayout(root);
            layout.EnsureDirectories();

            Assert.True(Directory.Exists(layout.IncomingPath));
            Assert.True(Directory.Exists(layout.ObjectsPath));
            Assert.True(Directory.Exists(layout.QuarantinePath));
            Assert.True(Directory.Exists(layout.TempPath));
            Assert.True(Directory.Exists(layout.RestorePath));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void GetObjectRelativePath_ShardsByObjectIdPrefix()
    {
        var objectId = Guid.Parse("abcdef12-3456-7890-abcd-ef1234567890");

        var relativePath = SpoolLayout.GetObjectRelativePath(objectId);

        Assert.Equal(Path.Combine("spool", "objects", "ab", "cd", $"{objectId:D}.dcm"), relativePath);
    }

    [Fact]
    public void ResolvePath_ReturnsFullPathUnderRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "ifgw-layout-" + Guid.NewGuid().ToString("N"));
        var layout = new SpoolLayout(root);

        var resolved = layout.ResolvePath("spool/objects/ab/cd/file.dcm");

        Assert.Equal(Path.Combine(layout.RootPath, "spool", "objects", "ab", "cd", "file.dcm"), resolved);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("/etc/passwd")]
    [InlineData("../outside.dcm")]
    [InlineData("spool/../../outside.dcm")]
    [InlineData("spool/./objects/file.dcm")]
    [InlineData("\\")]
    public void ResolvePath_Throws_ForInvalidOrTraversalPaths(string relativePath)
    {
        var root = Path.Combine(Path.GetTempPath(), "ifgw-layout-" + Guid.NewGuid().ToString("N"));
        var layout = new SpoolLayout(root);

        Assert.Throws<ArgumentException>(() => layout.ResolvePath(relativePath));
    }

    [Fact]
    public void ResolvePath_Throws_WhenPathEscapesRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "ifgw-layout-" + Guid.NewGuid().ToString("N"));
        var layout = new SpoolLayout(root);

        var exception = Assert.Throws<ArgumentException>(() => layout.ResolvePath("../outside.dcm"));

        Assert.Contains("outside the data root", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolvePath_Throws_WhenTraversalStaysInsideRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "ifgw-layout-" + Guid.NewGuid().ToString("N"));
        var layout = new SpoolLayout(root);

        var exception = Assert.Throws<ArgumentException>(() => layout.ResolvePath("spool/objects/../temp/file.dcm"));

        Assert.Contains("traversal segments", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolvePath_NormalizesBackslashSeparators()
    {
        var root = Path.Combine(Path.GetTempPath(), "ifgw-layout-" + Guid.NewGuid().ToString("N"));
        var layout = new SpoolLayout(root);

        var resolved = layout.ResolvePath("spool\\objects\\ab\\cd\\file.dcm");

        Assert.Equal(Path.Combine(layout.RootPath, "spool", "objects", "ab", "cd", "file.dcm"), resolved);
    }
}
