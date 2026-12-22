using System.Globalization;
using System.Net;
using System.Text.Json;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

/// <summary>
/// 验证 M3-T4 任务查询与人工操作 API 的状态前置条件、错误码与审计记录。
/// </summary>
public sealed class JobApiIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    [Fact]
    public async Task JobApi_QueriesFilterPaginateValidateAndReturnDetails()
    {
        var (process, client) = await StartApiAsync();
        await using var api = process;
        using var http = client;

        var seed = await SeedJobsAsync("QUERY");
        var destinationQuery = $"destinationId={seed.NodeId:D}";

        // 默认列表按创建时间倒序返回全部任务，并标记暂停状态。
        var listResponse = await http.GetAsync($"/api/v1/jobs?{destinationQuery}");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var list = await ReadJsonAsync(listResponse);
        Assert.Equal(5, list.GetProperty("total").GetInt32());
        Assert.Equal(1, list.GetProperty("page").GetInt32());
        Assert.Equal(TransferJobOperationLimits.DefaultListLimit, list.GetProperty("pageSize").GetInt32());
        var items = list.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(
            new[] { seed.PendingJobId, seed.FailedJobId, seed.UnknownJobId, seed.PausedJobId, seed.DeliveredJobId },
            items.Select(item => item.GetProperty("id").GetGuid()).ToArray());
        Assert.True(items.Single(item => item.GetProperty("id").GetGuid() == seed.PausedJobId).GetProperty("paused").GetBoolean());
        Assert.False(items.Single(item => item.GetProperty("id").GetGuid() == seed.PendingJobId).GetProperty("paused").GetBoolean());
        var pausedItem = items.Single(item => item.GetProperty("id").GetGuid() == seed.PausedJobId);
        Assert.Equal("Pending", pausedItem.GetProperty("status").GetString());
        Assert.Equal(1, pausedItem.GetProperty("attempts").GetInt32());
        Assert.Equal("DELIVERY_TIMEOUT", pausedItem.GetProperty("lastErrorCode").GetString());

        // 状态过滤不区分大小写。
        var pendingResponse = await http.GetAsync($"/api/v1/jobs?{destinationQuery}&status=pending");
        Assert.Equal(HttpStatusCode.OK, pendingResponse.StatusCode);
        var pendingList = await ReadJsonAsync(pendingResponse);
        Assert.Equal(2, pendingList.GetProperty("total").GetInt32());
        Assert.Equal(
            new[] { seed.PendingJobId, seed.PausedJobId },
            pendingList.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToArray());

        var failedResponse = await http.GetAsync($"/api/v1/jobs?{destinationQuery}&status=Failed");
        Assert.Equal(HttpStatusCode.OK, failedResponse.StatusCode);
        var failedList = await ReadJsonAsync(failedResponse);
        Assert.Equal(seed.FailedJobId, Assert.Single(failedList.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        // 对象过滤与分页。
        var objectResponse = await http.GetAsync($"/api/v1/jobs?{destinationQuery}&objectId={seed.ObjectAId:D}");
        Assert.Equal(HttpStatusCode.OK, objectResponse.StatusCode);
        Assert.Equal(4, (await ReadJsonAsync(objectResponse)).GetProperty("total").GetInt32());

        var pagedResponse = await http.GetAsync($"/api/v1/jobs?{destinationQuery}&page=2&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, pagedResponse.StatusCode);
        var paged = await ReadJsonAsync(pagedResponse);
        Assert.Equal(5, paged.GetProperty("total").GetInt32());
        Assert.Equal(2, paged.GetProperty("page").GetInt32());
        Assert.Equal(1, paged.GetProperty("pageSize").GetInt32());
        Assert.Equal(
            [seed.FailedJobId],
            paged.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToArray());

        // 非法查询参数返回 400 JOB_QUERY_INVALID。
        string[] invalidQueries =
        [
            $"{destinationQuery}&status=1",
            $"{destinationQuery}&status=NotAStatus",
            "destinationId=not-a-guid",
            "objectId=not-a-guid",
            $"{destinationQuery}&page=0",
            $"{destinationQuery}&pageSize=0",
            $"{destinationQuery}&pageSize=201",
            $"{destinationQuery}&pageSize=abc",
            $"{destinationQuery}&sort=unknown",
        ];
        foreach (var query in invalidQueries)
        {
            var response = await http.GetAsync($"/api/v1/jobs?{query}");
            await AssertErrorAsync(response, HttpStatusCode.BadRequest, TransferJobOperationErrorCodes.InvalidQuery);
        }

        // 详情返回对象、目标、路由决策摘要与按开始时间升序的尝试历史。
        var detailsResponse = await http.GetAsync($"/api/v1/jobs/{seed.FailedJobId:D}");
        Assert.Equal(HttpStatusCode.OK, detailsResponse.StatusCode);
        var details = await ReadJsonAsync(detailsResponse);
        Assert.Equal("Failed", details.GetProperty("status").GetString());
        Assert.Equal(2, details.GetProperty("attempts").GetInt32());
        Assert.Equal("ASSOCIATION_REJECTED", details.GetProperty("lastErrorCode").GetString());
        Assert.Equal(seed.ObjectAId, details.GetProperty("dicomObject").GetProperty("id").GetGuid());
        Assert.Equal("2.25." + seed.ObjectAId.ToString("N"), details.GetProperty("dicomObject").GetProperty("sopInstanceUid").GetString());
        Assert.Equal(seed.NodeId, details.GetProperty("destination").GetProperty("id").GetGuid());
        Assert.Equal(seed.DestinationAeTitle, details.GetProperty("destination").GetProperty("aeTitle").GetString());
        Assert.Equal("snapshot-hash-a", details.GetProperty("routing").GetProperty("routeSnapshotHash").GetString());
        var attempts = details.GetProperty("attemptHistory").EnumerateArray().ToList();
        Assert.Equal(2, attempts.Count);
        Assert.Equal("ASSOCIATION_REJECTED", attempts[0].GetProperty("errorCode").GetString());
        Assert.Equal("DELIVERY_TIMEOUT", attempts[1].GetProperty("errorCode").GetString());

        var pausedDetailsResponse = await http.GetAsync($"/api/v1/jobs/{seed.PausedJobId:D}");
        Assert.Equal(HttpStatusCode.OK, pausedDetailsResponse.StatusCode);
        Assert.True((await ReadJsonAsync(pausedDetailsResponse)).GetProperty("paused").GetBoolean());

        // 缺失任务返回 404 JOB_NOT_FOUND。
        var missingResponse = await http.GetAsync($"/api/v1/jobs/{Guid.NewGuid():D}");
        await AssertErrorAsync(missingResponse, HttpStatusCode.NotFound, TransferJobOperationErrorCodes.NotFound);
    }

    [Fact]
    public async Task JobApi_OperationsEnforceStateAndAuditActorAndClearPause()
    {
        var (process, client) = await StartApiAsync();
        await using var api = process;
        using var http = client;

        var seed = await SeedJobsAsync("OPS");

        // Failed 任务人工重试 -> Pending，保留既有尝试计数并记录 API 审计。
        var retryResponse = await http.PostAsync($"/api/v1/jobs/{seed.FailedJobId:D}/retry", null);
        Assert.Equal(HttpStatusCode.OK, retryResponse.StatusCode);
        var retried = await ReadJsonAsync(retryResponse);
        Assert.Equal("Success", retried.GetProperty("outcome").GetString());
        Assert.Equal("Pending", retried.GetProperty("job").GetProperty("status").GetString());
        Assert.Equal(2, retried.GetProperty("job").GetProperty("attempts").GetInt32());

        var invalidRetry = await http.PostAsync($"/api/v1/jobs/{seed.FailedJobId:D}/retry", null);
        await AssertErrorAsync(invalidRetry, HttpStatusCode.Conflict, TransferJobOperationErrorCodes.InvalidState);

        // Unknown 任务人工重试 -> RetryWait。
        var retryUnknownResponse = await http.PostAsync($"/api/v1/jobs/{seed.UnknownJobId:D}/retry", null);
        Assert.Equal(HttpStatusCode.OK, retryUnknownResponse.StatusCode);
        var retriedUnknown = await ReadJsonAsync(retryUnknownResponse);
        Assert.Equal("Success", retriedUnknown.GetProperty("outcome").GetString());
        Assert.Equal("RetryWait", retriedUnknown.GetProperty("job").GetProperty("status").GetString());

        // 暂停与恢复：首次成功写审计，重复调用幂等且不重复审计，恢复清理暂停键。
        var pauseResponse = await http.PostAsync($"/api/v1/jobs/{seed.PendingJobId:D}/pause", null);
        Assert.Equal(HttpStatusCode.OK, pauseResponse.StatusCode);
        var paused = await ReadJsonAsync(pauseResponse);
        Assert.Equal("Success", paused.GetProperty("outcome").GetString());
        Assert.True(paused.GetProperty("job").GetProperty("paused").GetBoolean());

        await using (var verification = CreateContext())
        {
            var setting = await verification.SystemSettings
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.Key == TransferJobPauseKeys.ForJob(seed.PendingJobId));
            Assert.NotNull(setting);
            Assert.Equal(TransferJobPauseKeys.PausedValue, setting!.Value);
        }

        var pauseAgainResponse = await http.PostAsync($"/api/v1/jobs/{seed.PendingJobId:D}/pause", null);
        Assert.Equal(HttpStatusCode.OK, pauseAgainResponse.StatusCode);
        Assert.Equal("Idempotent", (await ReadJsonAsync(pauseAgainResponse)).GetProperty("outcome").GetString());

        var resumeResponse = await http.PostAsync($"/api/v1/jobs/{seed.PendingJobId:D}/resume", null);
        Assert.Equal(HttpStatusCode.OK, resumeResponse.StatusCode);
        var resumed = await ReadJsonAsync(resumeResponse);
        Assert.Equal("Success", resumed.GetProperty("outcome").GetString());
        Assert.False(resumed.GetProperty("job").GetProperty("paused").GetBoolean());

        await using (var verification = CreateContext())
        {
            Assert.False(await verification.SystemSettings
                .AsNoTracking()
                .AnyAsync(item => item.Key == TransferJobPauseKeys.ForJob(seed.PendingJobId)));
        }

        var resumeAgainResponse = await http.PostAsync($"/api/v1/jobs/{seed.PendingJobId:D}/resume", null);
        Assert.Equal(HttpStatusCode.OK, resumeAgainResponse.StatusCode);
        Assert.Equal("Idempotent", (await ReadJsonAsync(resumeAgainResponse)).GetProperty("outcome").GetString());

        // 暂停后取消：迁移到 Cancelled 并清理暂停键；再次取消非法。
        var secondPauseResponse = await http.PostAsync($"/api/v1/jobs/{seed.PendingJobId:D}/pause", null);
        Assert.Equal(HttpStatusCode.OK, secondPauseResponse.StatusCode);
        Assert.Equal("Success", (await ReadJsonAsync(secondPauseResponse)).GetProperty("outcome").GetString());

        var cancelResponse = await http.PostAsync($"/api/v1/jobs/{seed.PendingJobId:D}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResponse.StatusCode);
        var cancelled = await ReadJsonAsync(cancelResponse);
        Assert.Equal("Success", cancelled.GetProperty("outcome").GetString());
        Assert.Equal("Cancelled", cancelled.GetProperty("job").GetProperty("status").GetString());
        Assert.False(cancelled.GetProperty("job").GetProperty("paused").GetBoolean());

        var cancelAgainResponse = await http.PostAsync($"/api/v1/jobs/{seed.PendingJobId:D}/cancel", null);
        await AssertErrorAsync(cancelAgainResponse, HttpStatusCode.Conflict, TransferJobOperationErrorCodes.InvalidState);

        await using (var verification = CreateContext())
        {
            Assert.False(await verification.SystemSettings
                .AsNoTracking()
                .AnyAsync(item => item.Key == TransferJobPauseKeys.ForJob(seed.PendingJobId)));

            var audits = await verification.AuditEvents
                .AsNoTracking()
                .Where(audit => audit.Resource == $"transfer_job:{seed.PendingJobId:D}")
                .ToListAsync();
            Assert.Equal(2, audits.Count(audit => audit.Action == TransferJobOperationAuditActions.Paused && audit.Actor == AuthIntegrationHelper.AdminUserName));
            Assert.Single(audits, audit => audit.Action == TransferJobOperationAuditActions.Resumed && audit.Actor == AuthIntegrationHelper.AdminUserName);
            Assert.Single(audits, audit => audit.Action == TransferJobAuditActions.Cancelled && audit.Actor == AuthIntegrationHelper.AdminUserName);

            var retryAudits = await verification.AuditEvents
                .AsNoTracking()
                .Where(audit => audit.Resource == $"transfer_job:{seed.FailedJobId:D}")
                .ToListAsync();
            Assert.Single(retryAudits, audit => audit.Action == TransferJobAuditActions.Retried && audit.Actor == AuthIntegrationHelper.AdminUserName);

            var failedJob = await verification.TransferJobs
                .AsNoTracking()
                .SingleAsync(job => job.Id == seed.FailedJobId);
            Assert.Equal(TransferJobStatus.Pending, failedJob.Status);
            Assert.Null(failedJob.NextRetryAt);
            Assert.Null(failedJob.LeaseOwner);
        }

        // 终态任务暂停/恢复/取消返回 409 JOB_INVALID_STATE。
        await AssertErrorAsync(
            await http.PostAsync($"/api/v1/jobs/{seed.DeliveredJobId:D}/pause", null),
            HttpStatusCode.Conflict,
            TransferJobOperationErrorCodes.InvalidState);
        await AssertErrorAsync(
            await http.PostAsync($"/api/v1/jobs/{seed.DeliveredJobId:D}/resume", null),
            HttpStatusCode.Conflict,
            TransferJobOperationErrorCodes.InvalidState);
        await AssertErrorAsync(
            await http.PostAsync($"/api/v1/jobs/{seed.DeliveredJobId:D}/cancel", null),
            HttpStatusCode.Conflict,
            TransferJobOperationErrorCodes.InvalidState);

        // 缺失任务的所有操作均返回 404 JOB_NOT_FOUND。
        var missingId = Guid.NewGuid();
        foreach (var operation in new[] { "retry", "cancel", "pause", "resume" })
        {
            await AssertErrorAsync(
                await http.PostAsync($"/api/v1/jobs/{missingId:D}/{operation}", null),
                HttpStatusCode.NotFound,
                TransferJobOperationErrorCodes.NotFound);
        }
    }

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
            ["Gateway__InstanceName"] = "ImagingFlow Gateway Job API Test",
            ["Gateway__EnvironmentName"] = "Test",
        };
        AuthIntegrationHelper.AddAuthEnvironment(
            environment,
            AuthIntegrationHelper.CreateDataRoot("job-api"));
        var process = BackgroundProcess.Start(
            "dotnet",
            [apiDll],
            Path.GetDirectoryName(apiDll),
            environment);
        await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
        var client = await AuthIntegrationHelper.LoginAsync(listenUrl);
        return (process, client);
    }

    private async Task<SeededJobs> SeedJobsAsync(string aeSuffix)
    {
        var now = DateTimeOffset.UtcNow;
        var nodeId = Guid.NewGuid();
        var objectAId = Guid.NewGuid();
        var objectBId = Guid.NewGuid();
        var pausedJobId = Guid.NewGuid();
        var failedJobId = Guid.NewGuid();
        var pendingJobId = Guid.NewGuid();
        var deliveredJobId = Guid.NewGuid();
        var unknownJobId = Guid.NewGuid();
        var destinationAeTitle = $"DEST_{aeSuffix}";

        await using var database = CreateContext();
        await database.Database.MigrateAsync();
        database.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = $"Job API Destination {aeSuffix}",
            AeTitle = destinationAeTitle,
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        database.DicomObjects.AddRange(
            CreateObject(objectAId, now.AddMinutes(-20)),
            CreateObject(objectBId, now.AddMinutes(-21)));
        database.TransferJobs.AddRange(
            new TransferJob
            {
                Id = pausedJobId,
                ObjectId = objectAId,
                DestinationId = nodeId,
                Status = TransferJobStatus.Pending,
                Attempts = 1,
                LastErrorCode = "DELIVERY_TIMEOUT",
                LastErrorMessage = "timeout",
                StatusChangedAt = now.AddMinutes(-5),
                CreatedAt = now.AddMinutes(-5),
                RouteRuleId = Guid.NewGuid(),
                RouteSnapshotHash = "snapshot-hash-a",
            },
            new TransferJob
            {
                Id = failedJobId,
                ObjectId = objectAId,
                DestinationId = nodeId,
                Status = TransferJobStatus.Failed,
                Attempts = 2,
                LastErrorCode = "ASSOCIATION_REJECTED",
                LastErrorMessage = "rejected",
                StatusChangedAt = now.AddMinutes(-2),
                CreatedAt = now.AddMinutes(-2),
                RouteRuleId = Guid.NewGuid(),
                RouteSnapshotHash = "snapshot-hash-a",
            },
            new TransferJob
            {
                Id = pendingJobId,
                ObjectId = objectAId,
                DestinationId = nodeId,
                Status = TransferJobStatus.Pending,
                Attempts = 0,
                StatusChangedAt = now.AddMinutes(-1),
                CreatedAt = now.AddMinutes(-1),
            },
            new TransferJob
            {
                Id = deliveredJobId,
                ObjectId = objectBId,
                DestinationId = nodeId,
                Status = TransferJobStatus.Delivered,
                Attempts = 1,
                StatusChangedAt = now.AddMinutes(-10),
                CreatedAt = now.AddMinutes(-10),
            },
            new TransferJob
            {
                Id = unknownJobId,
                ObjectId = objectAId,
                DestinationId = nodeId,
                Status = TransferJobStatus.Unknown,
                Attempts = 1,
                LastErrorCode = "NO_RESPONSE",
                StatusChangedAt = now.AddMinutes(-3),
                CreatedAt = now.AddMinutes(-3),
            });
        database.TransferAttempts.AddRange(
            new TransferAttempt
            {
                Id = Guid.NewGuid(),
                JobId = failedJobId,
                StartedAt = now.AddMinutes(-4),
                EndedAt = now.AddMinutes(-4).AddSeconds(5),
                Result = TransferAttemptResult.Failure,
                ErrorCode = "ASSOCIATION_REJECTED",
                ErrorMessage = "rejected",
            },
            new TransferAttempt
            {
                Id = Guid.NewGuid(),
                JobId = failedJobId,
                StartedAt = now.AddMinutes(-3),
                EndedAt = now.AddMinutes(-3).AddSeconds(5),
                Result = TransferAttemptResult.Failure,
                ErrorCode = "DELIVERY_TIMEOUT",
                ErrorMessage = "timeout",
            });
        database.SystemSettings.Add(new SystemSetting
        {
            Key = TransferJobPauseKeys.ForJob(pausedJobId),
            Value = TransferJobPauseKeys.PausedValue,
            UpdatedAt = now.AddMinutes(-1),
        });
        await database.SaveChangesAsync();

        return new SeededJobs(
            nodeId,
            objectAId,
            objectBId,
            pausedJobId,
            failedJobId,
            pendingJobId,
            deliveredJobId,
            unknownJobId,
            destinationAeTitle);
    }

    private static DicomObject CreateObject(Guid objectId, DateTimeOffset receivedAt) => new()
    {
        Id = objectId,
        SopInstanceUid = "2.25." + objectId.ToString("N"),
        SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
        StudyUid = "2.25.1",
        SeriesUid = "2.25.2",
        Modality = "OT",
        FilePath = $"objects/{objectId:N}.dcm",
        Size = 128,
        Checksum = "00",
        SourceAeTitle = "TEST_SCU",
        ReceivedAt = receivedAt,
    };

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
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

    private sealed record SeededJobs(
        Guid NodeId,
        Guid ObjectAId,
        Guid ObjectBId,
        Guid PausedJobId,
        Guid FailedJobId,
        Guid PendingJobId,
        Guid DeliveredJobId,
        Guid UnknownJobId,
        string DestinationAeTitle);
}
