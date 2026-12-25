using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

/// <summary>
/// M8-T1 OpenAPI 契约快照比对：任何端点/结构变更必须同步契约快照与 docs/api-changelog.md。
/// 更新方式：UPDATE_CONTRACT_SNAPSHOT=1 dotnet test ... --filter ApiContractSnapshotIntegrationTests。
/// </summary>
public sealed class ApiContractSnapshotIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private const string SnapshotEnvironmentVariable = "UPDATE_CONTRACT_SNAPSHOT";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Regex LoopbackAuthorityPattern = new(
        @"^http://(?:127\.0\.0\.1|localhost):\d+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public async Task OpenApiDocument_ShouldMatchFrozenContractSnapshot()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("contract-snapshot");
        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync();
        }

        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        var apiPort = ProcessHelpers.GetFreePort();
        var listenUrl = $"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}";
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway contract-snapshot",
            ["Gateway__EnvironmentName"] = "Test",
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);

        await using var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);

        try
        {
            await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
            using var client = new HttpClient { BaseAddress = new Uri(listenUrl) };
            var response = await client.GetAsync("/openapi/v1.json");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var document = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            var canonical = Canonicalize(NormalizeRuntimeValues(document)) + "\n";
            var snapshotPath = Path.Combine(FindRepositoryRoot(), "contracts", "openapi-v1.snapshot.json");

            if (string.Equals(
                    Environment.GetEnvironmentVariable(SnapshotEnvironmentVariable),
                    "1",
                    StringComparison.Ordinal))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(snapshotPath)!);
                await File.WriteAllTextAsync(snapshotPath, canonical, new UTF8Encoding(false));
                return;
            }

            Assert.True(
                File.Exists(snapshotPath),
                $"Missing OpenAPI contract snapshot: {snapshotPath}. Add contracts/openapi-v1.snapshot.json to the repository.");
            var expected = await File.ReadAllTextAsync(snapshotPath);
            Assert.True(
                string.Equals(expected, canonical, StringComparison.Ordinal),
                "OpenAPI contract snapshot mismatch. Review docs/api-changelog.md, then regenerate with "
                + $"{SnapshotEnvironmentVariable}=1 dotnet test tests/IntegrationTests/ImagingFlow.Gateway.IntegrationTests.csproj "
                + "--filter ApiContractSnapshotIntegrationTests and commit the updated snapshot.");
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    private static JsonElement NormalizeRuntimeValues(JsonElement document)
    {
        // 快照启动端口为动态空闲端口，规范化 loopback 授权机构避免与运行环境端口耦合。
        var node = JsonNode.Parse(document.GetRawText());
        if (node is JsonObject root && root["servers"] is JsonArray servers)
        {
            foreach (var server in servers.OfType<JsonObject>())
            {
                if (server["url"] is JsonValue value && value.TryGetValue<string>(out var url))
                {
                    server["url"] = LoopbackAuthorityPattern.Replace(url, "http://127.0.0.1:5080");
                }
            }
        }

        using var normalized = JsonDocument.Parse(node?.ToJsonString() ?? "{}");
        return normalized.RootElement.Clone();
    }

    private static string Canonicalize(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            WriteCanonical(writer, element);
        }

        return Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonical(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ImagingFlowGateway.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root containing ImagingFlowGateway.sln.");
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
