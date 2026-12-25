using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

/// <summary>
/// 验证 M4-T2 API 契约：统一分页/排序/错误体、审计查询 RBAC 与 OpenAPI 文档。
/// </summary>
public sealed class ApiContractIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ListEndpoints_SharePaginationSortAndErrorContract_AndAuditEventRbacIsEnforced()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("api-contract");
        var (process, listenUrl) = await StartApiAsync("api-contract", dataRoot);
        await using var apiProcess = process;

        try
        {
            await SeedAuditEventsAsync();

            using var anonymous = new HttpClient { BaseAddress = new Uri(listenUrl) };
            var anonymousAudit = await anonymous.GetAsync("/api/v1/audit-events");
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousAudit.StatusCode);

            using var admin = await AuthIntegrationHelper.LoginAsync(listenUrl);

            var suffix = Guid.NewGuid().ToString("N")[..8];
            const string password = "Role!Pass123";
            var readerName = $"reader-{suffix}";
            var operatorName = $"operator-{suffix}";
            var auditorName = $"auditor-{suffix}";
            await CreateUserAsync(admin, readerName, password, "readonly");
            await CreateUserAsync(admin, operatorName, password, "operator");
            await CreateUserAsync(admin, auditorName, password, "auditor");

            using var reader = await AuthIntegrationHelper.LoginAsync(listenUrl, readerName, password);
            using var operatorClient = await AuthIntegrationHelper.LoginAsync(listenUrl, operatorName, password);
            using var auditor = await AuthIntegrationHelper.LoginAsync(listenUrl, auditorName, password);

            Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/v1/audit-events")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/v1/audit-events")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync("/api/v1/audit-events")).StatusCode);

            // 审计查询分页、排序、过滤与元数据字段契约。
            var auditPageOne = await GetJsonAsync(
                auditor,
                "/api/v1/audit-events?action=m4t2.seed&page=1&pageSize=2&sort=timestamp:desc");
            AssertPagedShape(auditPageOne, expectedPage: 1, expectedPageSize: 2, expectedTotal: 3, expectedItems: 2);
            var items = auditPageOne.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(["gamma", "beta"], items.Select(item => item.GetProperty("actor").GetString()!).ToArray());
            Assert.Equal(["Denied", "Failure"], items.Select(item => item.GetProperty("outcome").GetString()!).ToArray());
            AssertItemFieldNames(
                items[0],
                "id",
                "actor",
                "action",
                "resource",
                "timestamp",
                "outcome");

            var auditPageTwo = await GetJsonAsync(
                auditor,
                "/api/v1/audit-events?action=m4t2.seed&page=2&pageSize=2&sort=timestamp:desc");
            AssertPagedShape(auditPageTwo, expectedPage: 2, expectedPageSize: 2, expectedTotal: 3, expectedItems: 1);
            Assert.Equal(
                "alpha",
                auditPageTwo.GetProperty("items")[0].GetProperty("actor").GetString());

            var auditSortedByActor = await GetJsonAsync(
                auditor,
                "/api/v1/audit-events?action=m4t2.seed&pageSize=10&sort=actor:asc");
            AssertPagedShape(auditSortedByActor, expectedPage: 1, expectedPageSize: 10, expectedTotal: 3, expectedItems: 3);
            Assert.Equal(
                ["alpha", "beta", "gamma"],
                auditSortedByActor.GetProperty("items").EnumerateArray()
                    .Select(item => item.GetProperty("actor").GetString()!)
                    .ToArray());

            var auditFiltered = await GetJsonAsync(
                auditor,
                "/api/v1/audit-events?actor=alpha&resource=res%3A1&outcome=Success&from=2026-12-22T09%3A59%3A00Z&to=2026-12-22T10%3A01%3A00Z");
            AssertPagedShape(auditFiltered, expectedPage: 1, expectedPageSize: 50, expectedTotal: 1, expectedItems: 1);
            Assert.Equal(
                "alpha",
                auditFiltered.GetProperty("items")[0].GetProperty("actor").GetString());

            // 列表端点统一返回 { items, page, pageSize, total }。
            string[] validLists =
            [
                "/api/v1/nodes?page=1&pageSize=2&sort=name:desc",
                "/api/v1/routes?page=1&pageSize=2&sort=priority:desc",
                "/api/v1/objects?page=1&pageSize=2&sort=sizeBytes:asc&routingStatus=NoRoute",
                "/api/v1/jobs?page=1&pageSize=2&sort=statusChangedAt:desc",
                "/api/v1/storage/events?page=1&pageSize=2&sort=eventType:asc",
                "/api/v1/cleanup/jobs?page=1&pageSize=2&sort=id:asc",
                "/api/v1/archive/jobs?page=1&pageSize=2&sort=id:asc",
                "/api/v1/auth/users?page=1&pageSize=2&sort=userName:asc",
                "/api/v1/auth/tokens?page=1&pageSize=1&sort=createdAt:desc",
            ];
            foreach (var url in validLists)
            {
                var document = await GetJsonAsync(admin, url);
                var expectedPageSize = url.Contains("pageSize=1&", StringComparison.Ordinal) ? 1 : 2;
                AssertPagedShape(document, expectedPage: 1, expectedPageSize: expectedPageSize);
            }

            // pageSize 上限与未知排序在全部列表端点返回 400 统一错误体。
            (string Url, string Code)[] invalidQueries =
            [
                ("/api/v1/nodes?pageSize=201", "QUERY_INVALID"),
                ("/api/v1/nodes?sort=unknown", "QUERY_INVALID"),
                ("/api/v1/routes?pageSize=0", "QUERY_INVALID"),
                ("/api/v1/routes?sort=unknown", "QUERY_INVALID"),
                ("/api/v1/objects?pageSize=201", "OBJECT_QUERY_INVALID"),
                ("/api/v1/objects?routingStatus=UnknownStatus", "OBJECT_QUERY_INVALID"),
                ("/api/v1/objects?sort=unknown", "OBJECT_QUERY_INVALID"),
                ("/api/v1/jobs?pageSize=201", "JOB_QUERY_INVALID"),
                ("/api/v1/jobs?status=UnknownStatus", "JOB_QUERY_INVALID"),
                ("/api/v1/jobs?sort=unknown", "JOB_QUERY_INVALID"),
                ("/api/v1/storage/events?pageSize=201", "STORAGE_VALIDATION_FAILED"),
                ("/api/v1/storage/events?eventType=UnknownEvent", "STORAGE_VALIDATION_FAILED"),
                ("/api/v1/storage/events?from=not-a-date", "STORAGE_VALIDATION_FAILED"),
                ("/api/v1/storage/events?sort=unknown", "STORAGE_VALIDATION_FAILED"),
                ("/api/v1/cleanup/jobs?pageSize=201", "STORAGE_VALIDATION_FAILED"),
                ("/api/v1/cleanup/jobs?sort=unknown", "STORAGE_VALIDATION_FAILED"),
                ("/api/v1/auth/users?pageSize=201", "AUTH_VALIDATION_FAILED"),
                ("/api/v1/auth/users?sort=unknown", "AUTH_VALIDATION_FAILED"),
                ("/api/v1/auth/tokens?pageSize=201", "AUTH_VALIDATION_FAILED"),
                ("/api/v1/auth/tokens?sort=unknown", "AUTH_VALIDATION_FAILED"),
                ("/api/v1/audit-events?pageSize=201", "AUDIT_QUERY_INVALID"),
                ("/api/v1/audit-events?outcome=UnknownOutcome", "AUDIT_QUERY_INVALID"),
                (
                    "/api/v1/audit-events?from=2026-12-23T00%3A00%3A00Z&to=2026-12-22T00%3A00%3A00Z",
                    "AUDIT_QUERY_INVALID"),
                ("/api/v1/audit-events?sort=unknown", "AUDIT_QUERY_INVALID"),
                ("/api/v1/archive/jobs?pageSize=201", "ARCHIVE_QUERY_INVALID"),
                ("/api/v1/archive/jobs?status=UnknownStatus", "ARCHIVE_QUERY_INVALID"),
                ("/api/v1/archive/jobs?sort=unknown", "ARCHIVE_QUERY_INVALID"),
            ];
            foreach (var (url, expectedCode) in invalidQueries)
            {
                var response = await admin.GetAsync(url);
                await AssertErrorBodyAsync(response, HttpStatusCode.BadRequest, expectedCode);
            }

            // M5 归档/恢复/清理记录端点契约与 RBAC。
            var missingJobId = Guid.NewGuid();
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/archive/jobs")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/v1/archive/jobs?page=1&pageSize=10&sort=startedAt:desc")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/api/v1/cleanup/jobs/{Guid.NewGuid()}/records")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"/api/v1/archive/jobs/{missingJobId}/retry", new { })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/v1/archive/restore", new { studyInstanceUid = "1.2.826.0.1.3680043.8.498.1" })).StatusCode);
            await AssertErrorBodyAsync(
                await admin.GetAsync("/api/v1/archive/jobs?pageSize=201"),
                HttpStatusCode.BadRequest,
                "ARCHIVE_QUERY_INVALID");
            await AssertErrorBodyAsync(
                await admin.GetAsync($"/api/v1/archive/jobs/{missingJobId}"),
                HttpStatusCode.NotFound,
                "ARCHIVE_JOB_NOT_FOUND",
                requireDetails: false);
            await AssertErrorBodyAsync(
                await admin.GetAsync("/api/v1/archive/copies/%20"),
                HttpStatusCode.BadRequest,
                "ARCHIVE_VALIDATION_FAILED",
                requireDetails: false);
            await AssertErrorBodyAsync(
                await admin.GetAsync("/api/v1/archive/copies/1.2.826.0.1.3680043.8.498.99999"),
                HttpStatusCode.NotFound,
                "ARCHIVE_COPY_NOT_FOUND",
                requireDetails: false);
            await AssertErrorBodyAsync(
                await operatorClient.PostAsJsonAsync($"/api/v1/archive/jobs/{missingJobId}/retry", new { }),
                HttpStatusCode.NotFound,
                "ARCHIVE_JOB_NOT_FOUND",
                requireDetails: false);
            await AssertErrorBodyAsync(
                await operatorClient.PostAsJsonAsync("/api/v1/archive/restore", new { }),
                HttpStatusCode.BadRequest,
                "ARCHIVE_RESTORE_REQUEST_INVALID",
                requireDetails: false);
            var missingRestore = await operatorClient.PostAsJsonAsync(
                "/api/v1/archive/restore",
                new { studyInstanceUid = "1.2.826.0.1.3680043.8.498.12345" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, missingRestore.StatusCode);
            await AssertErrorBodyAsync(
                missingRestore,
                HttpStatusCode.ServiceUnavailable,
                "ARCHIVE_VALIDATION_FAILED",
                requireDetails: false);
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    [Fact]
    public async Task OpenApiDocument_IsAvailableAnonymously_AndContainsAllEndpoints()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("openapi");
        var (process, listenUrl) = await StartApiAsync("openapi", dataRoot);
        await using var apiProcess = process;

        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(listenUrl) };
            var response = await client.GetAsync("/openapi/v1.json");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var document = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("3.1.1", document.GetProperty("openapi").GetString());
            var paths = document.GetProperty("paths").EnumerateObject()
                .Select(path => path.Name)
                .ToHashSet(StringComparer.Ordinal);

            string[] expectedPaths =
            [
                "/api/v1/auth/me",
                "/api/v1/auth/users",
                "/api/v1/auth/users/{userName}/role",
                "/api/v1/auth/users/{userName}/enabled",
                "/api/v1/auth/users/{userName}/password",
                "/api/v1/auth/tokens",
                "/api/v1/auth/tokens/{id}",
                "/api/v1/storage/status",
                "/api/v1/storage/events",
                "/api/v1/storage/policies",
                "/api/v1/cleanup/jobs",
                "/api/v1/cleanup/jobs/{id}/records",
                "/api/v1/cleanup/dry-run",
                "/api/v1/archive/jobs",
                "/api/v1/archive/jobs/{id}",
                "/api/v1/archive/jobs/{id}/retry",
                "/api/v1/archive/copies/{sopInstanceUid}",
                "/api/v1/archive/restore",
                "/api/v1/nodes",
                "/api/v1/nodes/{id}",
                "/api/v1/nodes/{id}/echo",
                "/api/v1/routes",
                "/api/v1/routes/{id}",
                "/api/v1/objects",
                "/api/v1/objects/{id}",
                "/api/v1/jobs",
                "/api/v1/jobs/{id}",
                "/api/v1/jobs/{id}/retry",
                "/api/v1/jobs/{id}/cancel",
                "/api/v1/jobs/{id}/pause",
                "/api/v1/jobs/{id}/resume",
                "/api/v1/audit-events",
                "/api/v1/metrics",
                "/api/v1/alerts",
                "/api/v1/backup",
                "/api/v1/restore",
                "/api/v1/config/export",
                "/api/v1/config/import",
            ];
            foreach (var expectedPath in expectedPaths)
            {
                Assert.Contains(expectedPath, paths);
            }
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
        }
    }

    private async Task SeedAuditEventsAsync()
    {
        await using var context = CreateContext();
        context.AuditEvents.AddRange(
            new AuditEvent
            {
                Id = Guid.NewGuid(),
                Actor = "alpha",
                Action = "m4t2.seed",
                Resource = "res:1",
                Timestamp = BaseTime.AddMinutes(1),
                Outcome = AuditOutcome.Success,
            },
            new AuditEvent
            {
                Id = Guid.NewGuid(),
                Actor = "beta",
                Action = "m4t2.seed",
                Resource = "res:2",
                Timestamp = BaseTime.AddMinutes(2),
                Outcome = AuditOutcome.Failure,
            },
            new AuditEvent
            {
                Id = Guid.NewGuid(),
                Actor = "gamma",
                Action = "m4t2.seed",
                Resource = "res:3",
                Timestamp = BaseTime.AddMinutes(3),
                Outcome = AuditOutcome.Denied,
            });
        await context.SaveChangesAsync();
    }

    private static async Task CreateUserAsync(
        HttpClient admin,
        string userName,
        string password,
        string role)
    {
        var response = await admin.PostAsJsonAsync(
            "/api/v1/auth/users",
            new { userName, password, role, mustChangePassword = false });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
    }

    private static void AssertPagedShape(
        JsonElement root,
        int expectedPage,
        int expectedPageSize,
        int? expectedTotal = null,
        int? expectedItems = null)
    {
        AssertItemFieldNames(root, "items", "page", "pageSize", "total");
        Assert.Equal(JsonValueKind.Array, root.GetProperty("items").ValueKind);
        Assert.Equal(expectedPage, root.GetProperty("page").GetInt32());
        Assert.Equal(expectedPageSize, root.GetProperty("pageSize").GetInt32());
        var total = root.GetProperty("total").GetInt32();
        Assert.True(total >= 0);
        if (expectedTotal.HasValue)
        {
            Assert.Equal(expectedTotal.Value, total);
        }

        var itemsLength = root.GetProperty("items").GetArrayLength();
        Assert.True(itemsLength <= expectedPageSize);
        if (expectedItems.HasValue)
        {
            Assert.Equal(expectedItems.Value, itemsLength);
        }
    }

    private static void AssertItemFieldNames(JsonElement element, params string[] expectedNames)
    {
        var actual = element.EnumerateObject().Select(property => property.Name).ToArray();
        Assert.Equal(expectedNames.Length, actual.Length);
        Assert.All(expectedNames, name => Assert.Contains(name, actual));
    }

    private static async Task AssertErrorBodyAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedCode,
        bool requireDetails = true)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(expectedStatus, response.StatusCode);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        AssertItemFieldNames(root, "code", "message", "details");
        Assert.Equal(expectedCode, root.GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.String, root.GetProperty("message").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("message").GetString()));
        Assert.Equal(JsonValueKind.Array, root.GetProperty("details").ValueKind);
        if (requireDetails)
        {
            Assert.True(root.GetProperty("details").GetArrayLength() > 0);
        }
    }

    private async Task<(BackgroundProcess Process, string ListenUrl)> StartApiAsync(
        string instanceName,
        string dataRoot)
    {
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
            ["Gateway__InstanceName"] = $"ImagingFlow Gateway {instanceName}",
            ["Gateway__EnvironmentName"] = "Test",
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);
        var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);
        try
        {
            await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
            return (process, listenUrl);
        }
        catch (Exception exception)
        {
            await process.DisposeAsync();
            throw new InvalidOperationException(
                $"API host failed to start: {exception.Message}{Environment.NewLine}{process.Output}",
                exception);
        }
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
