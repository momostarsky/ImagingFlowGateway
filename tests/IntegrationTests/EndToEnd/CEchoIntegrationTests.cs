using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

public sealed class CEchoIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task DcmtkEchoscu_ToGateway_ReturnsSuccess()
    {
        var repoRoot = ProcessHelpers.FindRepoRoot();
        var configuration = ProcessHelpers.GetBuildConfiguration();
        var workerDll = Path.Combine(
            repoRoot,
            "src",
            "ImagingFlow.Gateway.WorkerHost",
            "bin",
            configuration,
            "net10.0",
            "ImagingFlow.Gateway.WorkerHost.dll");
        Assert.True(File.Exists(workerDll), $"WorkerHost assembly not found at '{workerDll}'.");

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-echo-scp-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        Directory.CreateDirectory(dataRoot);
        var gatewayPort = ProcessHelpers.GetFreePort();

        try
        {
            await using (var database = CreateContext())
            {
                await database.Database.MigrateAsync();
            }

            var workerEnvironment = new Dictionary<string, string?>
            {
                ["Database__ConnectionString"] = fixture.ConnectionString,
                ["Gateway__InstanceName"] = "ImagingFlow Gateway E2E",
                ["Gateway__EnvironmentName"] = "Test",
                ["Gateway__DataRootPath"] = dataRoot,
                ["Dicom__ListenIpAddress"] = "127.0.0.1",
                ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
                ["Dicom__AeTitle"] = "IMAGINGFLOW",
                ["Dicom__DeliveryPollIntervalSeconds"] = "1",
                ["Dicom__DeliveryMaxAttempts"] = "3",
                ["Dicom__DeliveryRequestTimeoutSeconds"] = "10",
            };
            await using var worker = BackgroundProcess.Start(
                "dotnet",
                [workerDll],
                Path.GetDirectoryName(workerDll),
                workerEnvironment);
            await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));

            // Gateway as C-ECHO SCP: DCMTK echoscu succeeds.
            var echo = await ProcessHelpers.RunAsync(
                "echoscu",
                ["-aet", "TEST_SCU", "-aec", "IMAGINGFLOW", "127.0.0.1", gatewayPort.ToString(CultureInfo.InvariantCulture)],
                TimeSpan.FromSeconds(30));
            Assert.True(echo.ExitCode == 0, $"echoscu failed with exit code {echo.ExitCode}. Output: {echo.Output}");

            // Wrong Called AE is rejected by the Gateway SCP (no false success).
            var rejected = await ProcessHelpers.RunAsync(
                "echoscu",
                ["-aet", "TEST_SCU", "-aec", "WRONG_AE", "127.0.0.1", gatewayPort.ToString(CultureInfo.InvariantCulture)],
                TimeSpan.FromSeconds(30));
            Assert.NotEqual(0, rejected.ExitCode);
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task NodeEchoApi_GatewayAsScu_AgainstDcmtkStorescp_ReportsSuccessRejectionAndTimeout()
    {
        var repoRoot = ProcessHelpers.FindRepoRoot();
        var configuration = ProcessHelpers.GetBuildConfiguration();
        var apiDll = Path.Combine(
            repoRoot,
            "src",
            "ImagingFlow.Gateway.ApiHost",
            "bin",
            configuration,
            "net10.0",
            "ImagingFlow.Gateway.ApiHost.dll");
        Assert.True(File.Exists(apiDll), $"ApiHost assembly not found at '{apiDll}'.");

        await using (var database = CreateContext())
        {
            await database.Database.MigrateAsync();
        }

        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-echo-scu-{Guid.NewGuid():N}");
        var destinationOutput = Path.Combine(workRoot, "destination");
        var rejectOutput = Path.Combine(workRoot, "reject");
        Directory.CreateDirectory(destinationOutput);
        Directory.CreateDirectory(rejectOutput);
        var destinationPort = ProcessHelpers.GetFreePort();
        var rejectPort = GetDistinctPort(destinationPort);
        var apiPort = GetDistinctPort(destinationPort, rejectPort);
        var listenUrl = $"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}";

        using var hangingListener = new TcpListener(IPAddress.Loopback, 0);
        hangingListener.Start();
        var hangingPort = ((IPEndPoint)hangingListener.LocalEndpoint).Port;
        using var hangingCts = new CancellationTokenSource();
        var hangingSockets = new List<Socket>();
        var hangingAccept = Task.Run(async () =>
        {
            try
            {
                while (!hangingCts.IsCancellationRequested)
                {
                    var socket = await hangingListener.AcceptSocketAsync(hangingCts.Token);
                    lock (hangingSockets)
                    {
                        hangingSockets.Add(socket);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown.
            }
            catch (SocketException)
            {
                // Listener stopped.
            }
        });

        try
        {
            await using var storescp = BackgroundProcess.Start(
                "storescp",
                ["-od", destinationOutput, "-aet", "DEST_SCP", destinationPort.ToString(CultureInfo.InvariantCulture)]);
            await ProcessHelpers.WaitForDicomEchoAsync(destinationPort, "DEST_SCP", TimeSpan.FromSeconds(15));

            await using var rejectStorescp = BackgroundProcess.Start(
                "storescp",
                ["--refuse", "-aet", "REFUSE_SCP", rejectPort.ToString(CultureInfo.InvariantCulture)]);
            await WaitForTcpAsync(rejectPort, TimeSpan.FromSeconds(15));

            var environment = new Dictionary<string, string?>
            {
                ["Database__ConnectionString"] = fixture.ConnectionString,
                ["Api__ListenUrl"] = listenUrl,
                ["Gateway__InstanceName"] = "ImagingFlow Gateway API Test",
                ["Gateway__EnvironmentName"] = "Test",
                ["Dicom__AeTitle"] = "IMAGINGFLOW",
                ["Dicom__DeliveryRequestTimeoutSeconds"] = "2",
            };
            AuthIntegrationHelper.AddAuthEnvironment(
                environment,
                AuthIntegrationHelper.CreateDataRoot("echo-api"));
            await using var api = BackgroundProcess.Start(
                "dotnet",
                [apiDll],
                Path.GetDirectoryName(apiDll),
                environment);
            await WaitForHealthAsync(listenUrl, TimeSpan.FromSeconds(30));

            using var client = await AuthIntegrationHelper.LoginAsync(listenUrl);

            var reachableId = await CreateNodeAsync(client, "DCMTK Destination", "DEST_SCP", "127.0.0.1", destinationPort);
            var refusingId = await CreateNodeAsync(client, "Refusing Peer", "REFUSE_SCP", "127.0.0.1", rejectPort);
            var hangingId = await CreateNodeAsync(client, "Hanging Peer", "HANGING_AE", "127.0.0.1", hangingPort);
            var localId = await CreateNodeAsync(client, "Local Node", "LOCAL_AE", null, 11112, "Local");

            // Gateway as C-ECHO SCU against DCMTK storescp (responds to C-ECHO).
            var successResponse = await client.PostAsync($"/api/v1/nodes/{reachableId:D}/echo", content: null);
            Assert.Equal(HttpStatusCode.OK, successResponse.StatusCode);
            var success = await successResponse.Content.ReadFromJsonAsync<NodeEchoResponseDto>(JsonOptions);
            Assert.NotNull(success);
            Assert.True(success!.Success);
            Assert.Equal(reachableId, success.NodeId);
            Assert.Equal("DEST_SCP", success.AeTitle);
            Assert.Equal("127.0.0.1", success.Host);
            Assert.Equal(destinationPort, success.Port);
            Assert.Equal((ushort)0x0000, success.StatusCode);
            Assert.Null(success.ErrorCode);

            // Association rejected by the destination (storescp --refuse) is reported as failure.
            var rejectedResponse = await client.PostAsync($"/api/v1/nodes/{refusingId:D}/echo", content: null);
            Assert.Equal(HttpStatusCode.BadGateway, rejectedResponse.StatusCode);
            var rejectedBody = await rejectedResponse.Content.ReadAsStringAsync();
            Assert.Contains("ASSOCIATION_REJECTED", rejectedBody, StringComparison.Ordinal);

            // Peer that accepts TCP but never answers the association request times out.
            var timeoutResponse = await client.PostAsync($"/api/v1/nodes/{hangingId:D}/echo", content: null);
            Assert.Equal(HttpStatusCode.BadGateway, timeoutResponse.StatusCode);
            var timeoutBody = await timeoutResponse.Content.ReadAsStringAsync();
            Assert.True(timeoutBody.Contains("ECHO_TIMEOUT", StringComparison.Ordinal), $"Unexpected timeout body: {timeoutBody}");

            // Local node cannot be used for C-ECHO.
            var localResponse = await client.PostAsync($"/api/v1/nodes/{localId:D}/echo", content: null);
            Assert.Equal(HttpStatusCode.BadRequest, localResponse.StatusCode);
            var localBody = await localResponse.Content.ReadAsStringAsync();
            Assert.Contains("VALIDATION_FAILED", localBody, StringComparison.Ordinal);

            // Unknown node returns 404.
            var missingResponse = await client.PostAsync($"/api/v1/nodes/{Guid.NewGuid():D}/echo", content: null);
            Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
            var missingBody = await missingResponse.Content.ReadAsStringAsync();
            Assert.Contains("NODE_NOT_FOUND", missingBody, StringComparison.Ordinal);
        }
        finally
        {
            await hangingCts.CancelAsync();
            hangingListener.Stop();
            lock (hangingSockets)
            {
                foreach (var socket in hangingSockets)
                {
                    socket.Dispose();
                }
            }

            try
            {
                await hangingAccept;
            }
            catch (OperationCanceledException)
            {
                // Expected.
            }

            TryDeleteDirectory(workRoot);
        }
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static async Task<Guid> CreateNodeAsync(
        HttpClient client,
        string name,
        string aeTitle,
        string? host,
        int port,
        string role = "Remote")
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/nodes",
            new
            {
                name,
                aeTitle,
                host,
                port,
                role,
                enabled = true,
            });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<NodeResponseDto>(JsonOptions);
        Assert.NotNull(created);
        return created!.Id;
    }

    private static async Task WaitForHealthAsync(string listenUrl, TimeSpan timeout)
    {
        using var client = new HttpClient { BaseAddress = new Uri(listenUrl) };
        var deadline = DateTime.UtcNow + timeout;
        Exception? lastError = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var response = await client.GetAsync("/health/live");
                if (response.IsSuccessStatusCode)
                {
                    return;
                }

                lastError = new InvalidOperationException(
                    $"Health endpoint returned {(int)response.StatusCode}.");
            }
            catch (HttpRequestException exception)
            {
                lastError = exception;
            }

            await Task.Delay(200);
        }

        throw new TimeoutException($"API host did not become healthy within {timeout}.", lastError);
    }

    private static async Task WaitForTcpAsync(int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, port);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(100);
            }
        }

        throw new TimeoutException($"TCP listener on port {port} did not become reachable within {timeout}.");
    }

    private static int GetDistinctPort(params int[] usedPorts)
    {
        while (true)
        {
            var port = ProcessHelpers.GetFreePort();
            if (!usedPorts.Contains(port))
            {
                return port;
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }

    private sealed record NodeResponseDto(Guid Id, string Name, string AeTitle, string? Host, int Port, string Role, bool Enabled);

    private sealed record NodeEchoResponseDto(
        Guid NodeId,
        string AeTitle,
        string Host,
        int Port,
        bool Success,
        ushort? StatusCode,
        string? ErrorCode,
        string? ErrorMessage);
}
