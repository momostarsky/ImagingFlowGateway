using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

/// <summary>
/// 验证 M3-T5 路由规则 CRUD API、优先级校验、对象查询 API 与 NO_ROUTE 对象可查询语义。
/// </summary>
public sealed class RouteApiIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    [Fact]
    public async Task RouteApi_ManagesRulesAndObjects_WithExpectedValidationAndErrors()
    {
        var (process, client) = await StartApiAsync();
        await using var api = process;
        using var http = client;

        var destination = Guid.NewGuid();
        var createResponse = await SendJsonAsync(
            http,
            HttpMethod.Post,
            "/api/v1/routes",
            new { priority = 5, conditions = "{\"modality\":\"CT\"}", destinationIds = new[] { destination } });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await ReadJsonAsync(createResponse);
        var ruleAId = created.GetProperty("id").GetGuid();
        Assert.Equal(5, created.GetProperty("priority").GetInt32());
        Assert.Equal("{\"modality\":\"CT\"}", created.GetProperty("conditions").GetString());
        Assert.Equal(destination, created.GetProperty("destinationIds")[0].GetGuid());
        Assert.True(created.GetProperty("enabled").GetBoolean());

        var createSecondResponse = await SendJsonAsync(
            http,
            HttpMethod.Post,
            "/api/v1/routes",
            new { priority = 6, conditions = "{\"modality\":\"MR\"}", destinationIds = new[] { destination } });
        Assert.Equal(HttpStatusCode.Created, createSecondResponse.StatusCode);
        var ruleBId = (await ReadJsonAsync(createSecondResponse)).GetProperty("id").GetGuid();

        var conflict = await SendJsonAsync(
            http,
            HttpMethod.Post,
            "/api/v1/routes",
            new { priority = 5, conditions = "{\"modality\":\"OT\"}", destinationIds = new[] { destination } });
        await AssertErrorAsync(conflict, HttpStatusCode.Conflict, "ROUTE_PRIORITY_CONFLICT");

        var missingDestinations = await SendJsonAsync(
            http,
            HttpMethod.Post,
            "/api/v1/routes",
            new { priority = 7, conditions = "{\"modality\":\"OT\"}" });
        await AssertErrorAsync(missingDestinations, HttpStatusCode.BadRequest, "VALIDATION_FAILED");

        var invalidConditions = await SendJsonAsync(
            http,
            HttpMethod.Post,
            "/api/v1/routes",
            new { priority = 7, conditions = "{}", destinationIds = new[] { destination } });
        await AssertErrorAsync(invalidConditions, HttpStatusCode.BadRequest, "VALIDATION_FAILED");

        var negativePriority = await SendJsonAsync(
            http,
            HttpMethod.Post,
            "/api/v1/routes",
            new { priority = -1, conditions = "{\"modality\":\"OT\"}", destinationIds = new[] { destination } });
        await AssertErrorAsync(negativePriority, HttpStatusCode.BadRequest, "VALIDATION_FAILED");

        var listBeforeUpdate = await ReadJsonAsync(await http.GetAsync("/api/v1/routes"));
        Assert.Equal(1, listBeforeUpdate.GetProperty("page").GetInt32());
        Assert.Equal(50, listBeforeUpdate.GetProperty("pageSize").GetInt32());
        Assert.Equal(2, listBeforeUpdate.GetProperty("total").GetInt32());
        var routeItems = listBeforeUpdate.GetProperty("items");
        Assert.Equal(2, routeItems.GetArrayLength());
        Assert.Equal(ruleAId, routeItems[0].GetProperty("id").GetGuid());
        Assert.Equal(ruleBId, routeItems[1].GetProperty("id").GetGuid());

        var patchConflict = await SendJsonAsync(
            http,
            HttpMethod.Patch,
            $"/api/v1/routes/{ruleBId:D}",
            new { priority = 5 });
        await AssertErrorAsync(patchConflict, HttpStatusCode.Conflict, "ROUTE_PRIORITY_CONFLICT");

        var patchDisabled = await SendJsonAsync(
            http,
            HttpMethod.Patch,
            $"/api/v1/routes/{ruleBId:D}",
            new { enabled = false });
        Assert.Equal(HttpStatusCode.OK, patchDisabled.StatusCode);
        var disabled = await ReadJsonAsync(patchDisabled);
        Assert.False(disabled.GetProperty("enabled").GetBoolean());
        Assert.Equal(6, disabled.GetProperty("priority").GetInt32());
        Assert.Equal("{\"modality\":\"MR\"}", disabled.GetProperty("conditions").GetString());

        var patchNormalized = await SendJsonAsync(
            http,
            HttpMethod.Patch,
            $"/api/v1/routes/{ruleAId:D}",
            new { priority = 2, conditions = "{\"default\":true}" });
        Assert.Equal(HttpStatusCode.OK, patchNormalized.StatusCode);
        var normalized = await ReadJsonAsync(patchNormalized);
        Assert.Equal(2, normalized.GetProperty("priority").GetInt32());
        Assert.Equal("{\"default\":true}", normalized.GetProperty("conditions").GetString());

        var patchMissing = await SendJsonAsync(
            http,
            HttpMethod.Patch,
            $"/api/v1/routes/{Guid.NewGuid():D}",
            new { enabled = false });
        await AssertErrorAsync(patchMissing, HttpStatusCode.NotFound, "ROUTE_NOT_FOUND");

        var deleteResponse = await http.DeleteAsync($"/api/v1/routes/{ruleBId:D}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
        var deleteMissing = await http.DeleteAsync($"/api/v1/routes/{ruleBId:D}");
        await AssertErrorAsync(deleteMissing, HttpStatusCode.NotFound, "ROUTE_NOT_FOUND");
        await AssertErrorAsync(
            await http.GetAsync($"/api/v1/routes/{ruleBId:D}"),
            HttpStatusCode.NotFound,
            "ROUTE_NOT_FOUND");

        var getRule = await http.GetAsync($"/api/v1/routes/{ruleAId:D}");
        Assert.Equal(HttpStatusCode.OK, getRule.StatusCode);
        Assert.Equal(
            "{\"default\":true}",
            (await ReadJsonAsync(getRule)).GetProperty("conditions").GetString());

        var routedObjectId = Guid.NewGuid();
        var noRouteObjectId = Guid.NewGuid();
        var routedRuleId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await SeedObjectsAsync(routedObjectId, noRouteObjectId, routedRuleId, now);

        var routedQuery = await http.GetAsync("/api/v1/objects?routingStatus=Routed&page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, routedQuery.StatusCode);
        var routed = await ReadJsonAsync(routedQuery);
        Assert.Equal(1, routed.GetProperty("total").GetInt32());
        Assert.Equal(1, routed.GetProperty("page").GetInt32());
        Assert.Equal(10, routed.GetProperty("pageSize").GetInt32());
        var routedItem = routed.GetProperty("items")[0];
        Assert.Equal(routedObjectId, routedItem.GetProperty("id").GetGuid());
        Assert.Equal("Routed", routedItem.GetProperty("routingStatus").GetString());
        Assert.Equal(routedRuleId, routedItem.GetProperty("routeRuleId").GetGuid());
        Assert.Equal("Persisted", routedItem.GetProperty("localStorageStatus").GetString());
        Assert.Equal("Archived", routedItem.GetProperty("archiveStatus").GetString());
        Assert.Equal(1, routedItem.GetProperty("jobCount").GetInt32());
        Assert.Equal("CT", routedItem.GetProperty("modality").GetString());
        Assert.Equal("SCU", routedItem.GetProperty("sourceAeTitle").GetString());
        Assert.Equal(1024, routedItem.GetProperty("sizeBytes").GetInt64());
        Assert.Equal("ABCDEF", routedItem.GetProperty("sha256").GetString());
        Assert.Equal("SOP-ROUTED", routedItem.GetProperty("sopInstanceUid").GetString());

        var noRouteQuery = await http.GetAsync("/api/v1/objects?routingStatus=noroute");
        Assert.Equal(HttpStatusCode.OK, noRouteQuery.StatusCode);
        var noRoute = await ReadJsonAsync(noRouteQuery);
        Assert.Equal(1, noRoute.GetProperty("total").GetInt32());
        var noRouteItem = noRoute.GetProperty("items")[0];
        Assert.Equal(noRouteObjectId, noRouteItem.GetProperty("id").GetGuid());
        Assert.Equal("NoRoute", noRouteItem.GetProperty("routingStatus").GetString());
        Assert.Equal(JsonValueKind.Null, noRouteItem.GetProperty("routeRuleId").ValueKind);
        Assert.Equal(0, noRouteItem.GetProperty("jobCount").GetInt32());

        var emptyPage = await ReadJsonAsync(await http.GetAsync("/api/v1/objects?routingStatus=NoRoute&page=2&pageSize=1"));
        Assert.Equal(1, emptyPage.GetProperty("total").GetInt32());
        Assert.Equal(2, emptyPage.GetProperty("page").GetInt32());
        Assert.Equal(1, emptyPage.GetProperty("pageSize").GetInt32());
        Assert.Equal(0, emptyPage.GetProperty("items").GetArrayLength());

        var allObjects = await ReadJsonAsync(await http.GetAsync("/api/v1/objects"));
        Assert.Equal(2, allObjects.GetProperty("total").GetInt32());
        Assert.Equal(noRouteObjectId, allObjects.GetProperty("items")[0].GetProperty("id").GetGuid());

        var noRouteDetails = await http.GetAsync($"/api/v1/objects/{noRouteObjectId:D}");
        Assert.Equal(HttpStatusCode.OK, noRouteDetails.StatusCode);
        Assert.Equal(
            "NoRoute",
            (await ReadJsonAsync(noRouteDetails)).GetProperty("routingStatus").GetString());

        await AssertErrorAsync(
            await http.GetAsync($"/api/v1/objects/{Guid.NewGuid():D}"),
            HttpStatusCode.NotFound,
            "OBJECT_NOT_FOUND");
        await AssertErrorAsync(
            await http.GetAsync("/api/v1/objects?routingStatus=Bogus"),
            HttpStatusCode.BadRequest,
            "OBJECT_QUERY_INVALID");
        await AssertErrorAsync(
            await http.GetAsync("/api/v1/objects?pageSize=0"),
            HttpStatusCode.BadRequest,
            "OBJECT_QUERY_INVALID");
    }

    private async Task SeedObjectsAsync(Guid routedObjectId, Guid noRouteObjectId, Guid routedRuleId, DateTimeOffset now)
    {
        var nodeId = Guid.NewGuid();
        await using var database = CreateContext();
        database.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = "Route API Destination",
            AeTitle = "ROUTE_API_DEST",
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        database.DicomObjects.AddRange(
            CreateObject(routedObjectId, "SOP-ROUTED", now.AddMinutes(-1), RoutingStatus.Routed, routedRuleId),
            CreateObject(noRouteObjectId, "SOP-NOROUTE", now, RoutingStatus.NoRoute, null));
        database.StorageObjects.AddRange(
            CreateStorage(routedObjectId, LocalStorageStatus.Persisted, ArchiveStatus.Archived, now),
            CreateStorage(noRouteObjectId, LocalStorageStatus.Persisted, ArchiveStatus.NotArchived, now));
        database.TransferJobs.Add(new TransferJob
        {
            Id = Guid.NewGuid(),
            ObjectId = routedObjectId,
            DestinationId = nodeId,
            Status = TransferJobStatus.Pending,
            CreatedAt = now,
            StatusChangedAt = now,
            RouteRuleId = routedRuleId,
            RouteSnapshotHash = new string('A', 64),
        });
        await database.SaveChangesAsync();
    }

    private static DicomObject CreateObject(
        Guid id,
        string sopInstanceUid,
        DateTimeOffset receivedAt,
        RoutingStatus routingStatus,
        Guid? routeRuleId) => new()
        {
            Id = id,
            SopInstanceUid = sopInstanceUid,
            SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
            StudyUid = "2.25.100",
            SeriesUid = "2.25.101",
            Modality = "CT",
            FilePath = $"spool/objects/{id:N}.dcm",
            Size = 1024,
            Checksum = "ABCDEF",
            SourceAeTitle = "SCU",
            ReceivedAt = receivedAt,
            RoutingStatus = routingStatus,
            RouteRuleId = routeRuleId,
        };

    private static StorageObject CreateStorage(
        Guid objectId,
        LocalStorageStatus localStorageStatus,
        ArchiveStatus archiveStatus,
        DateTimeOffset now) => new()
        {
            Id = Guid.NewGuid(),
            ObjectId = objectId,
            LocalPath = $"spool/objects/{objectId:N}.dcm",
            LocalSize = 1024,
            ChecksumValue = "ABCDEF",
            LocalStorageStatus = localStorageStatus,
            ArchiveStatus = archiveStatus,
            LocalCreatedAt = now,
        };

    private async Task<(BackgroundProcess Process, HttpClient Client)> StartApiAsync()
    {
        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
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
            ["Gateway__InstanceName"] = "ImagingFlow Gateway Route API Test",
            ["Gateway__EnvironmentName"] = "Test",
        };
        AuthIntegrationHelper.AddAuthEnvironment(
            environment,
            AuthIntegrationHelper.CreateDataRoot("route-api"));
        var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);
        await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
        var client = await AuthIntegrationHelper.LoginAsync(listenUrl);
        return (process, client);
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object payload)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        return client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static async Task AssertErrorAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedErrorCode)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(expectedStatus == response.StatusCode, $"Expected {(int)expectedStatus}, got {(int)response.StatusCode}: {text}");
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        Assert.Equal(expectedErrorCode, root.GetProperty("code").GetString());
        Assert.True(root.TryGetProperty("message", out _));
        Assert.Equal(JsonValueKind.Array, root.GetProperty("details").ValueKind);
    }
}
