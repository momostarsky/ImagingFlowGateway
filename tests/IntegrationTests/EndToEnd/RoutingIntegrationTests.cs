using System.Text;
using FellowOakDicom;
using FellowOakDicom.Imaging.NativeCodec;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.Ingestion;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.Routing;
using ImagingFlow.Gateway.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

/// <summary>
/// 验证 M3-T5 路由验收用例 ROUTE-001~003：fo-dicom 发送经路由引擎落库、优先级决策快照与 NO_ROUTE 保留。
/// </summary>
public sealed class RoutingIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    [Fact]
    public async Task Route001_SingleRule_RoutesObjectAndCreatesJobForConfiguredDestination()
    {
        await PrepareDatabaseAsync();
        var workRoot = CreateWorkRoot();
        var dataRoot = Path.Combine(workRoot, "data");
        Directory.CreateDirectory(dataRoot);
        var spool = new SpoolStorage(dataRoot);
        var factory = new TestDbContextFactory(fixture.ConnectionString);
        var routeStore = new RouteRuleStore(factory);
        var service = new RouteRuleService(routeStore);
        var nodeId = await SeedNodeAsync("ROUTE001_DEST");
        var ruleResult = await service.CreateAsync(
            new RouteRuleRegistration
            {
                Priority = 10,
                Conditions = "{\"modality\":\"OT\"}",
                DestinationIds = [nodeId],
                Enabled = true,
            },
            CancellationToken.None);
        Assert.True(ruleResult.Success, ruleResult.ErrorMessage);
        var ruleId = ruleResult.Rule!.Id;

        var ingestion = new CStoreIngestionService(spool, new RoutingEngine(routeStore), new CStorePersistence(factory));
        var (sourcePath, instanceUid) = CreateSyntheticFile($"route-001-{Guid.NewGuid():N}");
        await using var server = await InProcessScp.StartAsync(ingestion, spool);
        try
        {
            var status = await SendAsync(server.Port, sourcePath, "ROUTE_SCU");

            Assert.Equal(DicomStatus.Success.Code, status.Code);
            await using var database = CreateContext();
            var stored = await database.DicomObjects.SingleAsync(item => item.SopInstanceUid == instanceUid);
            Assert.Equal(RoutingStatus.Routed, stored.RoutingStatus);
            Assert.Equal(ruleId, stored.RouteRuleId);

            var storage = await database.StorageObjects.SingleAsync(item => item.ObjectId == stored.Id);
            Assert.Equal(LocalStorageStatus.Persisted, storage.LocalStorageStatus);

            var job = await database.TransferJobs.SingleAsync(item => item.ObjectId == stored.Id);
            Assert.Equal(nodeId, job.DestinationId);
            Assert.Equal(ruleId, job.RouteRuleId);
            Assert.NotNull(job.RouteSnapshotHash);
            Assert.Equal(64, job.RouteSnapshotHash!.Length);
            Assert.Equal(ExpectedSnapshotHash("{\"modality\":\"OT\"}"), job.RouteSnapshotHash);

            var query = new DicomObjectQueryStore(factory);
            var summary = await query.GetAsync(stored.Id, CancellationToken.None);
            Assert.NotNull(summary);
            Assert.Equal(RoutingStatus.Routed, summary!.RoutingStatus);
            Assert.Equal(ruleId, summary.RouteRuleId);
            Assert.Equal(1, summary.JobCount);
            Assert.Equal(LocalStorageStatus.Persisted, summary.LocalStorageStatus);
        }
        finally
        {
            File.Delete(sourcePath);
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task Route002_MultipleMatchingRules_SelectsHighestPriorityAndKeepsSnapshotAfterRuleChange()
    {
        await PrepareDatabaseAsync();
        var workRoot = CreateWorkRoot();
        var dataRoot = Path.Combine(workRoot, "data");
        Directory.CreateDirectory(dataRoot);
        var spool = new SpoolStorage(dataRoot);
        var factory = new TestDbContextFactory(fixture.ConnectionString);
        var routeStore = new RouteRuleStore(factory);
        var service = new RouteRuleService(routeStore);
        var preferredNode = await SeedNodeAsync("ROUTE002_PREFERRED");
        var fallbackNode = await SeedNodeAsync("ROUTE002_FALLBACK");
        var preferredRule = await CreateRuleAsync(service, 150, "{\"modality\":\"OT\"}", preferredNode);
        var fallbackRule = await CreateRuleAsync(service, 200, "{\"modality\":\"OT\"}", fallbackNode);

        var ingestion = new CStoreIngestionService(spool, new RoutingEngine(routeStore), new CStorePersistence(factory));
        var (sourcePath, instanceUid) = CreateSyntheticFile($"route-002-{Guid.NewGuid():N}");
        await using var server = await InProcessScp.StartAsync(ingestion, spool);
        try
        {
            var status = await SendAsync(server.Port, sourcePath, "ROUTE_SCU");

            Assert.Equal(DicomStatus.Success.Code, status.Code);
            Guid objectId;
            string snapshotHash;
            await using (var database = CreateContext())
            {
                var stored = await database.DicomObjects.SingleAsync(item => item.SopInstanceUid == instanceUid);
                objectId = stored.Id;
                Assert.Equal(RoutingStatus.Routed, stored.RoutingStatus);
                Assert.Equal(preferredRule.Id, stored.RouteRuleId);

                var jobs = await database.TransferJobs.Where(item => item.ObjectId == objectId).ToListAsync();
                var job = Assert.Single(jobs);
                Assert.NotEqual(fallbackRule.Id, job.RouteRuleId);
                Assert.Equal(preferredRule.Id, job.RouteRuleId);
                Assert.Equal(preferredNode, job.DestinationId);
                snapshotHash = job.RouteSnapshotHash!;
                Assert.Equal(ExpectedSnapshotHash("{\"modality\":\"OT\"}"), snapshotHash);
            }

            var update = await service.UpdateAsync(
                preferredRule.Id,
                new RouteRuleUpdate { Conditions = "{\"modality\":\"MR\"}" },
                CancellationToken.None);
            Assert.True(update.Success, update.ErrorMessage);
            Assert.Equal("{\"modality\":\"MR\"}", update.Rule!.Conditions);

            await using (var database = CreateContext())
            {
                var stored = await database.DicomObjects.SingleAsync(item => item.Id == objectId);
                Assert.Equal(preferredRule.Id, stored.RouteRuleId);
                var job = await database.TransferJobs.SingleAsync(item => item.ObjectId == objectId);
                Assert.Equal(preferredRule.Id, job.RouteRuleId);
                Assert.Equal(snapshotHash, job.RouteSnapshotHash);
                Assert.Equal(preferredNode, job.DestinationId);
            }
        }
        finally
        {
            File.Delete(sourcePath);
            TryDeleteDirectory(workRoot);
        }
    }

    [Fact]
    public async Task Route003_NoMatchingRule_ReturnsSuccessAndRetainsNoRouteObject()
    {
        await PrepareDatabaseAsync();
        var workRoot = CreateWorkRoot();
        var dataRoot = Path.Combine(workRoot, "data");
        Directory.CreateDirectory(dataRoot);
        var spool = new SpoolStorage(dataRoot);
        var factory = new TestDbContextFactory(fixture.ConnectionString);
        var routeStore = new RouteRuleStore(factory);
        var service = new RouteRuleService(routeStore);
        var nodeId = await SeedNodeAsync("ROUTE003_DEST");
        await CreateRuleAsync(service, 5, "{\"modality\":\"MR\"}", nodeId);

        var ingestion = new CStoreIngestionService(spool, new RoutingEngine(routeStore), new CStorePersistence(factory));
        var (sourcePath, instanceUid) = CreateSyntheticFile($"route-003-{Guid.NewGuid():N}");
        await using var server = await InProcessScp.StartAsync(ingestion, spool);
        try
        {
            var status = await SendAsync(server.Port, sourcePath, "ROUTE_SCU");

            Assert.Equal(DicomStatus.Success.Code, status.Code);
            await using var database = CreateContext();
            var stored = await database.DicomObjects.SingleAsync(item => item.SopInstanceUid == instanceUid);
            Assert.Equal(RoutingStatus.NoRoute, stored.RoutingStatus);
            Assert.Null(stored.RouteRuleId);

            var storage = await database.StorageObjects.SingleAsync(item => item.ObjectId == stored.Id);
            Assert.Equal(LocalStorageStatus.Persisted, storage.LocalStorageStatus);
            Assert.Equal(0, await database.TransferJobs.CountAsync(item => item.ObjectId == stored.Id));

            var audits = await database.AuditEvents
                .Where(item => item.Resource == $"dicom_object:{stored.Id:D}" && item.Action == "C_STORE_RECEIVED")
                .ToListAsync();
            var audit = Assert.Single(audits);
            Assert.Equal(AuditOutcome.Success, audit.Outcome);

            var query = new DicomObjectQueryStore(factory);
            var summary = await query.GetAsync(stored.Id, CancellationToken.None);
            Assert.NotNull(summary);
            Assert.Equal(RoutingStatus.NoRoute, summary!.RoutingStatus);
            Assert.Null(summary.RouteRuleId);
            Assert.Equal(0, summary.JobCount);

            var listed = await query.QueryAsync(
                new DicomObjectQuery(RoutingStatus.NoRoute, 200, 0),
                CancellationToken.None);
            Assert.Contains(listed.Items, item => item.Id == stored.Id);

            Assert.NotEmpty(Directory.GetFiles(spool.Layout.ObjectsPath, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(spool.Layout.QuarantinePath));
        }
        finally
        {
            File.Delete(sourcePath);
            TryDeleteDirectory(workRoot);
        }
    }

    private async Task PrepareDatabaseAsync()
    {
        await using var database = CreateContext();
        await database.Database.MigrateAsync();
        await database.TransferJobs.ExecuteDeleteAsync();
        await database.RouteRules.ExecuteDeleteAsync();
    }

    private async Task<Guid> SeedNodeAsync(string aeTitle)
    {
        var nodeId = Guid.NewGuid();
        await using var database = CreateContext();
        database.DicomNodes.Add(new DicomNode
        {
            Id = nodeId,
            Name = $"Routing {aeTitle}",
            AeTitle = aeTitle,
            Host = "127.0.0.1",
            Port = 11112,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        });
        await database.SaveChangesAsync();
        return nodeId;
    }

    private static async Task<RouteRuleDetails> CreateRuleAsync(
        RouteRuleService service,
        int priority,
        string conditions,
        Guid destinationId)
    {
        var result = await service.CreateAsync(
            new RouteRuleRegistration
            {
                Priority = priority,
                Conditions = conditions,
                DestinationIds = [destinationId],
                Enabled = true,
            },
            CancellationToken.None);
        Assert.True(result.Success, result.ErrorMessage);
        return result.Rule!;
    }

    private static string ExpectedSnapshotHash(string conditions)
    {
        Assert.True(RouteRuleCondition.TryValidate(conditions, out var condition, out _));
        return condition.ComputeSnapshotHash();
    }

    private static (string Path, string InstanceUid) CreateSyntheticFile(string fixtureKey)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-route-{Guid.NewGuid():N}.dcm");
        SyntheticDicomFixtureGenerator.Save(new SyntheticDicomFixtureSpec { FixtureKey = fixtureKey }, path);
        var uids = SyntheticDicomFixtureGenerator.CreateUids(fixtureKey);
        return (path, uids.Instance);
    }

    private static async Task<DicomStatus> SendAsync(int port, string sourcePath, string callingAeTitle)
    {
        DicomRuntime.EnsureInitialized();
        var client = DicomClientFactory.Create(
            "127.0.0.1",
            port,
            false,
            callingAeTitle,
            "IMAGINGFLOW");
        client.NegotiateAsyncOps();
        DicomStatus? status = null;
        var request = new DicomCStoreRequest(DicomFile.Open(sourcePath));
        request.OnResponseReceived = (_, response) => status = response.Status;
        await client.AddRequestAsync(request);
        await client.SendAsync();
        return status ?? DicomStatus.ProcessingFailure;
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static string CreateWorkRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ifgw-route-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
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

    private sealed class TestDbContextFactory(string connectionString) : IDbContextFactory<GatewayDbContext>
    {
        public GatewayDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<GatewayDbContext>()
                .UseGatewayPostgres(connectionString)
                .Options;
            return new GatewayDbContext(options);
        }
    }

    private sealed class InProcessScp : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly GatewayCStoreScpServer _server;
        private readonly Task _listenTask;

        private InProcessScp(ServiceProvider provider, GatewayCStoreScpServer server, Task listenTask, int port)
        {
            _provider = provider;
            _server = server;
            _listenTask = listenTask;
            Port = port;
        }

        public int Port { get; }

        public static async Task<InProcessScp> StartAsync(ICStoreIngestionService ingestion, ISpoolStorage spool)
        {
            DicomRuntime.EnsureInitialized();
            var services = new ServiceCollection();
            services.AddFellowOakDicom().AddTranscoderManager<NativeTranscoderManager>();
            var provider = services.BuildServiceProvider();
            var scope = provider.CreateScope();
            var dependencies = scope.ServiceProvider.GetRequiredService<DicomServerDependencies>();
            var server = new GatewayCStoreScpServer(
                dependencies,
                ingestion,
                spool,
                new DicomOptions { AeTitle = "IMAGINGFLOW" })
            {
                ServiceScope = scope,
            };

            var port = ProcessHelpers.GetFreePort();
            var listenTask = server.StartAsync(
                "127.0.0.1",
                port,
                null,
                Encoding.ASCII,
                new DicomServiceOptions(),
                null,
                new DicomServerOptions { MaxClientsAllowed = 4 });

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!server.IsListening && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }

            if (!server.IsListening)
            {
                server.Dispose();
                provider.Dispose();
                throw new InvalidOperationException("The in-process DICOM SCP did not start listening.");
            }

            return new InProcessScp(provider, server, listenTask, port);
        }

        public async ValueTask DisposeAsync()
        {
            _server.Dispose();
            try
            {
                await _listenTask.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Listener shutdown exceptions are expected during test cleanup.
            }

            _provider.Dispose();
        }
    }
}
