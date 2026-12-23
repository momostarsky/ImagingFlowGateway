using System.ComponentModel;
using ImagingFlow.Gateway.Backup;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.UnitTests.Backup;

public sealed class BackupProcessRunnerTests
{
    private readonly BackupProcessRunner _runner = new();

    [Fact]
    public async Task RunAsync_Throws_WhenRequestNull()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => _runner.RunAsync(null!, TimeSpan.FromSeconds(1), CancellationToken.None));
    }

    [Fact]
    public async Task RunAsync_Throws_WhenExecutableBlank()
    {
        var request = new BackupProcessRequest(" ", [], new Dictionary<string, string?>());

        var exception = await Assert.ThrowsAsync<ArgumentException>(
            () => _runner.RunAsync(request, TimeSpan.FromSeconds(1), CancellationToken.None));

        Assert.Equal("request", exception.ParamName);
    }

    [Fact]
    public async Task RunAsync_Throws_WhenTimeoutNotPositive()
    {
        var request = new BackupProcessRequest("/bin/true", [], new Dictionary<string, string?>());

        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => _runner.RunAsync(request, TimeSpan.Zero, CancellationToken.None));

        Assert.Equal("timeout", exception.ParamName);
    }

    [Fact]
    public async Task RunAsync_CapturesOutputAndEnvironmentOverrides()
    {
        const string removedVariable = "IMAGINGFLOW_BACKUP_TEST_REMOVE";
        Environment.SetEnvironmentVariable(removedVariable, "inherited");
        try
        {
            var arguments = new List<string>
            {
                "-c",
                "printf 'out'; printf 'err' >&2; printf '%s' \"$IFGW_TEST_VALUE\"; "
                + "if [ -z \"${IMAGINGFLOW_BACKUP_TEST_REMOVE+x}\" ]; then printf 'removed-env'; fi; exit 3",
            };
            var environment = new Dictionary<string, string?>
            {
                ["IFGW_TEST_VALUE"] = "configured",
                [removedVariable] = null,
            };
            var request = new BackupProcessRequest("/bin/sh", arguments, environment);

            var result = await _runner.RunAsync(request, TimeSpan.FromSeconds(10), CancellationToken.None);

            Assert.Equal(3, result.ExitCode);
            Assert.Equal("outconfiguredremoved-env", result.StandardOutput);
            Assert.Equal("err", result.StandardError);
        }
        finally
        {
            Environment.SetEnvironmentVariable(removedVariable, null);
        }
    }

    [Fact]
    public async Task RunAsync_ThrowsTimeout_WhenProcessDoesNotExit()
    {
        var request = new BackupProcessRequest(
            "/bin/sh",
            ["-c", "sleep 5"],
            new Dictionary<string, string?>());

        var exception = await Assert.ThrowsAsync<TimeoutException>(
            () => _runner.RunAsync(request, TimeSpan.FromMilliseconds(100), CancellationToken.None));

        Assert.Contains("/bin/sh", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_ThrowsOperationCanceled_WhenCancellationRequested()
    {
        var request = new BackupProcessRequest(
            "/bin/sh",
            ["-c", "sleep 5"],
            new Dictionary<string, string?>());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _runner.RunAsync(request, TimeSpan.FromSeconds(10), cancellation.Token));
    }

    [Fact]
    public async Task RunAsync_Throws_WhenExecutableMissing()
    {
        var request = new BackupProcessRequest(
            "/nonexistent/imagingflow-pg-tool",
            [],
            new Dictionary<string, string?>());

        await Assert.ThrowsAsync<Win32Exception>(
            () => _runner.RunAsync(request, TimeSpan.FromSeconds(1), CancellationToken.None));
    }
}
