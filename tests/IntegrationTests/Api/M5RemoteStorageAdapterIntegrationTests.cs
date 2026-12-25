using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Lifecycle;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

/// <summary>
/// M5-T3 远端适配器在真实本地目录（模拟 SMB/NFS 挂载点）上的读写、路径防护、容量与只读目录验证。
/// </summary>
public sealed class M5RemoteStorageAdapterIntegrationTests
{
    [Fact]
    public async Task MountedAdapter_RealDirectory_ProbesWritesReadsDeletesAndRejectsInvalidPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ifgw-m5-remote-{Guid.NewGuid():N}");
        var readonlyRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m5-remote-ro-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(readonlyRoot);
        var readonlyMode = false;
        try
        {
            var adapter = new MountedFileSystemRemoteAdapter(root, TimeSpan.FromSeconds(5));
            var initialProbe = await adapter.ProbeAsync(1, CancellationToken.None);
            Assert.True(initialProbe.Available);
            Assert.Equal(RemoteStorageProbeStatus.Available, initialProbe.Status);
            Assert.True(initialProbe.CapacityBytes > 0);
            Assert.True(initialProbe.FreeBytes >= 0);

            await adapter.WriteChunkAsync("nested/object.dcm", 0, "abcd"u8.ToArray(), CancellationToken.None);
            await adapter.WriteChunkAsync("nested/object.dcm", 2, "XY"u8.ToArray(), CancellationToken.None);
            Assert.True(await adapter.ExistsAsync("nested/object.dcm", CancellationToken.None));
            Assert.Equal(4, await adapter.GetSizeAsync("nested/object.dcm", CancellationToken.None));
            await using (var all = await adapter.ReadAsync("nested/object.dcm", 0, CancellationToken.None))
            using (var reader = new StreamReader(all))
            {
                Assert.Equal("abXY", await reader.ReadToEndAsync(CancellationToken.None));
            }

            await using (var tail = await adapter.ReadAsync("nested/object.dcm", 1, CancellationToken.None))
            using (var reader = new StreamReader(tail))
            {
                Assert.Equal("bXY", await reader.ReadToEndAsync(CancellationToken.None));
            }

            await adapter.DeleteAsync("nested/object.dcm", CancellationToken.None);
            Assert.False(await adapter.ExistsAsync("nested/object.dcm", CancellationToken.None));

            var capacityProbe = await adapter.ProbeAsync(long.MaxValue, CancellationToken.None);
            Assert.False(capacityProbe.Available);
            Assert.Equal(RemoteStorageProbeStatus.InsufficientCapacity, capacityProbe.Status);
            Assert.Equal(RemoteStorageErrorCodes.CapacityInsufficient, capacityProbe.ErrorCode);

            var traversal = await Assert.ThrowsAsync<RemoteStorageException>(
                () => adapter.WriteChunkAsync("../escape.dcm", 0, "x"u8.ToArray(), CancellationToken.None));
            Assert.Equal(RemoteStorageErrorCodes.InvalidPath, traversal.ErrorCode);
            var absolute = await Assert.ThrowsAsync<RemoteStorageException>(
                () => adapter.WriteChunkAsync("/absolute.dcm", 0, "x"u8.ToArray(), CancellationToken.None));
            Assert.Equal(RemoteStorageErrorCodes.InvalidPath, absolute.ErrorCode);

            var missingRootProbe = await new MountedFileSystemRemoteAdapter(
                Path.Combine(root, "not-mounted"),
                TimeSpan.FromSeconds(5)).ProbeAsync(1, CancellationToken.None);
            Assert.False(missingRootProbe.Available);
            Assert.Equal(RemoteStorageProbeStatus.Unreachable, missingRootProbe.Status);
            Assert.Equal(RemoteStorageErrorCodes.Unreachable, missingRootProbe.ErrorCode);

            if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
            {
                var readOnlyPermissions =
                    UnixFileMode.UserRead | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
                File.SetUnixFileMode(readonlyRoot, readOnlyPermissions);
                readonlyMode = true;
                var readonlyAdapter = new MountedFileSystemRemoteAdapter(readonlyRoot, TimeSpan.FromSeconds(5));
                var readonlyProbe = await readonlyAdapter.ProbeAsync(1, CancellationToken.None);
                Assert.False(readonlyProbe.Available);
                Assert.Equal(RemoteStorageProbeStatus.PermissionDenied, readonlyProbe.Status);
                Assert.Equal(RemoteStorageErrorCodes.PermissionDenied, readonlyProbe.ErrorCode);
            }
        }
        finally
        {
            if (readonlyMode && !OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    readonlyRoot,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            Directory.Delete(root, recursive: true);
            Directory.Delete(readonlyRoot, recursive: true);
        }
    }
}
