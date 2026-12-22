using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

public sealed class NodeApiIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task NodeApi_ValidatesPersistsQueriesUpdatesAndDeletesNodes()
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

        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var apiPort = ProcessHelpers.GetFreePort();
        var listenUrl = $"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}";
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway API Test",
            ["Gateway__EnvironmentName"] = "Test",
        };
        AuthIntegrationHelper.AddAuthEnvironment(
            environment,
            AuthIntegrationHelper.CreateDataRoot("node-api"));

        await using var api = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);
        await WaitForHealthAsync(listenUrl, TimeSpan.FromSeconds(30));

        using var client = await AuthIntegrationHelper.LoginAsync(listenUrl);

        // Invalid AE title, port and host are rejected with 400 and no persistence.
        var invalidResponse = await client.PostAsJsonAsync(
            "/api/v1/nodes",
            new
            {
                name = "Invalid Node",
                aeTitle = "BAD/AE",
                host = "http://bad host",
                port = 70000,
                role = "Remote",
                enabled = true,
            });
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        var invalidBody = await invalidResponse.Content.ReadAsStringAsync();
        Assert.Contains("VALIDATION_FAILED", invalidBody, StringComparison.Ordinal);
        Assert.Contains("AeTitle", invalidBody, StringComparison.Ordinal);
        Assert.Contains("Port", invalidBody, StringComparison.Ordinal);
        Assert.Contains("Host", invalidBody, StringComparison.Ordinal);

        // Valid remote node is created and persisted.
        var createResponse = await client.PostAsJsonAsync(
            "/api/v1/nodes",
            new
            {
                name = "PACS Primary",
                aeTitle = "PACS_PRIMARY",
                host = "pacs.example.test",
                port = 11112,
                role = "Remote",
                enabled = true,
            });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<NodeResponseDto>(JsonOptions);
        Assert.NotNull(created);
        Assert.NotEqual(Guid.Empty, created!.Id);
        Assert.Equal("PACS_PRIMARY", created.AeTitle);
        Assert.Equal("Remote", created.Role);

        await using (var context = CreateContext())
        {
            var persisted = await context.DicomNodes
                .AsNoTracking()
                .SingleOrDefaultAsync(node => node.Id == created.Id);
            Assert.NotNull(persisted);
            Assert.Equal("PACS_PRIMARY", persisted!.AeTitle);
            Assert.Equal("pacs.example.test", persisted.Host);
            Assert.Equal(11112, persisted.Port);
        }

        // Duplicate AE title is rejected with 409.
        var duplicateResponse = await client.PostAsJsonAsync(
            "/api/v1/nodes",
            new
            {
                name = "PACS Duplicate",
                aeTitle = "pacs_primary",
                host = "other.example.test",
                port = 11113,
                role = "Remote",
                enabled = true,
            });
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
        var duplicateBody = await duplicateResponse.Content.ReadAsStringAsync();
        Assert.Contains("DUPLICATE_AE_TITLE", duplicateBody, StringComparison.Ordinal);

        // List and get return the persisted node.
        var list = await client.GetFromJsonAsync<NodeListResponse>("/api/v1/nodes", JsonOptions);
        Assert.NotNull(list);
        Assert.Equal(1, list!.Total);
        Assert.Equal(1, list.Page);
        Assert.Equal(50, list.PageSize);
        Assert.Contains(list.Items, node => node.Id == created.Id);

        var fetched = await client.GetFromJsonAsync<NodeResponseDto>(
            $"/api/v1/nodes/{created.Id:D}",
            JsonOptions);
        Assert.NotNull(fetched);
        Assert.Equal("PACS Primary", fetched!.Name);

        // Patch updates the node.
        var patchResponse = await client.PatchAsJsonAsync(
            $"/api/v1/nodes/{created.Id:D}",
            new
            {
                name = "PACS Updated",
                aeTitle = "PACS_UPDATED",
                host = "10.0.0.8",
                port = 104,
                role = "Remote",
                enabled = false,
            });
        Assert.Equal(HttpStatusCode.OK, patchResponse.StatusCode);
        var updated = await patchResponse.Content.ReadFromJsonAsync<NodeResponseDto>(JsonOptions);
        Assert.NotNull(updated);
        Assert.Equal("PACS_UPDATED", updated!.AeTitle);
        Assert.Equal(104, updated.Port);
        Assert.False(updated.Enabled);

        // Delete removes the node; subsequent get returns 404.
        var deleteResponse = await client.DeleteAsync($"/api/v1/nodes/{created.Id:D}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        var missingResponse = await client.GetAsync($"/api/v1/nodes/{created.Id:D}");
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);

        await using (var context = CreateContext())
        {
            Assert.False(await context.DicomNodes.AnyAsync(node => node.Id == created.Id));
        }
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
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

    private sealed record NodeListResponse(
        NodeResponseDto[] Items,
        int Page,
        int PageSize,
        int Total);

    private sealed record NodeResponseDto(
        Guid Id,
        string Name,
        string AeTitle,
        string? Host,
        int Port,
        string Role,
        bool Enabled);
}
