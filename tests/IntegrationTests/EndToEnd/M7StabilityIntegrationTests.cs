using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FellowOakDicom;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

/// <summary>
/// M7-T2 accelerated sustained-load stability test. Duration can be raised for long soaks via
/// M7_STABILITY_DURATION_SECONDS (default 15 seconds for CI-friendly verification).
/// </summary>
public sealed class M7StabilityIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new() { WriteIndented = true };

    [Fact]
    public async Task SustainedSyntheticLoad_DeliversAllObjectsWithoutFalseSuccess()
    {
        DicomRuntime.EnsureInitialized();
        var durationSeconds = ReadDurationSeconds();
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m7-stability-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        var destinationOutput = Path.Combine(workRoot, "destination");
        var sourceRoot = Path.Combine(workRoot, "source");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(destinationOutput);
        Directory.CreateDirectory(sourceRoot);

        var destinationPort = ProcessHelpers.GetFreePort();
        var gatewayPort = ProcessHelpers.GetFreePort();
        try
        {
            await ResetDatabaseAsync();
            await AddDefaultRouteAsync("Stability Destination", "DEST_SCP", destinationPort);

            await using var storescp = BackgroundProcess.Start(
                "storescp",
                ["-od", destinationOutput, "-aet", "DEST_SCP", destinationPort.ToString(CultureInfo.InvariantCulture)]);
            await ProcessHelpers.WaitForDicomEchoAsync(destinationPort, "DEST_SCP", TimeSpan.FromSeconds(15));

            await using var worker = await StartWorkerAsync(dataRoot, gatewayPort);
            var baselineWorkingSet = worker.WorkingSetBytes;

            var sent = 0;
            var failures = 0;
            var failureMessages = new List<string>();
            var latencies = new List<double>();
            var memorySamples = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["elapsedSeconds"] = 0.0,
                    ["workingSetBytes"] = baselineWorkingSet,
                },
            };
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.Elapsed < TimeSpan.FromSeconds(durationSeconds))
            {
                var index = sent;
                var sourcePath = Path.Combine(sourceRoot, $"object-{index:D5}.dcm");
                SyntheticDicomFixtureGenerator.Save(
                    new SyntheticDicomFixtureSpec { FixtureKey = $"m7-stability-{index:D5}" },
                    sourcePath);

                var sendStopwatch = Stopwatch.StartNew();
                var result = await ProcessHelpers.RunAsync(
                    "storescu",
                    [
                        "-aet",
                        "STABILITY_SCU",
                        "-aec",
                        "IMAGINGFLOW",
                        "127.0.0.1",
                        gatewayPort.ToString(CultureInfo.InvariantCulture),
                        sourcePath,
                    ],
                    TimeSpan.FromSeconds(20));
                sendStopwatch.Stop();
                sent++;
                latencies.Add(sendStopwatch.Elapsed.TotalMilliseconds);
                if (result.ExitCode != 0)
                {
                    failures++;
                    failureMessages.Add($"object-{index}: exit={result.ExitCode} {result.Output}");
                }

                if (sent % 5 == 0)
                {
                    memorySamples.Add(new Dictionary<string, object?>
                    {
                        ["elapsedSeconds"] = Math.Round(stopwatch.Elapsed.TotalSeconds, 2),
                        ["workingSetBytes"] = worker.WorkingSetBytes,
                    });
                }
            }

            stopwatch.Stop();
            Assert.False(worker.HasExited, $"Worker host exited during stability load. Output: {worker.Output}");
            Assert.Empty(failureMessages);

            await WaitForAllDeliveredAsync(sent, TimeSpan.FromSeconds(60));
            var destinationFiles = Directory.GetFiles(destinationOutput);
            await using var context = CreateContext();
            var objectCount = await context.DicomObjects.AsNoTracking().CountAsync();
            var jobs = await context.TransferJobs.AsNoTracking().ToListAsync();
            var deliveredCount = jobs.Count(job => job.Status == TransferJobStatus.Delivered);
            if (destinationFiles.Length != sent || deliveredCount != sent || objectCount != sent)
            {
                var statusSummary = string.Join(
                    ", ",
                    jobs.GroupBy(job => job.Status).Select(group => $"{group.Key}={group.Count()}"));
                var lastJobs = string.Join(
                    " | ",
                    jobs.OrderByDescending(job => job.CreatedAt).Take(3).Select(job =>
                        $"{job.Id}:{job.Status}:{job.LastErrorCode}:{job.Attempts}"));
                var workerLines = worker.Output.Split('\n');
                var interesting = string.Join(
                    "\n",
                    workerLines.Where(line =>
                        line.Contains("fail", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("warn", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("error", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("exception", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("Queue", StringComparison.OrdinalIgnoreCase))
                        .TakeLast(80));
                var workerTail = interesting + "\n---tail---\n" + string.Join("\n", workerLines.TakeLast(60));
                Assert.Fail(
                    $"sent={sent}, destinationFiles={destinationFiles.Length}, objects={objectCount}, delivered={deliveredCount}, " +
                    $"storescpExited={storescp.HasExited}, workerExited={worker.HasExited}, statuses=[{statusSummary}], " +
                    $"lastJobs=[{lastJobs}]\nworkerTail:\n{workerTail}");
            }

            Assert.False(storescp.HasExited, $"storescp exited: {storescp.Output}");

            memorySamples.Add(new Dictionary<string, object?>
            {
                ["elapsedSeconds"] = Math.Round(stopwatch.Elapsed.TotalSeconds, 2),
                ["workingSetBytes"] = worker.WorkingSetBytes,
            });
            var peakWorkingSet = memorySamples.Max(sample => Convert.ToInt64(sample["workingSetBytes"], CultureInfo.InvariantCulture));
            var finalWorkingSet = worker.WorkingSetBytes;

            var successAttempts = await context.TransferAttempts
                .AsNoTracking()
                .CountAsync(attempt => attempt.Result == TransferAttemptResult.Success);
            var successAudits = await context.AuditEvents
                .AsNoTracking()
                .CountAsync(audit => audit.Outcome == AuditOutcome.Success);
            var failedJobs = jobs.Count(job => job.Status != TransferJobStatus.Delivered);

            Assert.Equal(sent, objectCount);
            Assert.Equal(sent, jobs.Count);
            Assert.Equal(sent, deliveredCount);
            Assert.Equal(sent, successAttempts);
            Assert.Equal(0, failedJobs);
            Assert.True(peakWorkingSet < 2L * 1024 * 1024 * 1024, $"Peak working set too high: {peakWorkingSet} bytes.");
            Assert.True(
                finalWorkingSet < baselineWorkingSet + 512L * 1024 * 1024,
                $"Working set grew unexpectedly: baseline={baselineWorkingSet}, final={finalWorkingSet}.");

            var sortedLatencies = latencies.OrderBy(value => value).ToList();
            var p50 = Percentile(sortedLatencies, 0.50);
            var p95 = Percentile(sortedLatencies, 0.95);
            var payload = new Dictionary<string, object?>
            {
                ["suite"] = "m7-stability-load",
                ["timestampUtc"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                ["durationSecondsRequested"] = durationSeconds,
                ["durationSecondsActual"] = Math.Round(stopwatch.Elapsed.TotalSeconds, 2),
                ["objectsSent"] = sent,
                ["objectsPersisted"] = objectCount,
                ["jobsDelivered"] = deliveredCount,
                ["jobsFailed"] = failedJobs,
                ["sendFailures"] = failures,
                ["throughputObjectsPerSecond"] = Math.Round(sent / Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001), 2),
                ["latencyMs"] = new Dictionary<string, object?>
                {
                    ["p50"] = Math.Round(p50, 1),
                    ["p95"] = Math.Round(p95, 1),
                    ["max"] = Math.Round(sortedLatencies.Count == 0 ? 0 : sortedLatencies[^1], 1),
                },
                ["workerMemory"] = new Dictionary<string, object?>
                {
                    ["baselineWorkingSetBytes"] = baselineWorkingSet,
                    ["peakWorkingSetBytes"] = peakWorkingSet,
                    ["finalWorkingSetBytes"] = finalWorkingSet,
                    ["samples"] = memorySamples,
                },
                ["successAuditEvents"] = successAudits,
                ["destinationFiles"] = destinationFiles.Length,
                ["workerExited"] = worker.HasExited,
            };
            await WriteEvidenceAsync("m7-t2-stability-load.json", payload);
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private static int ReadDurationSeconds()
    {
        var raw = Environment.GetEnvironmentVariable("M7_STABILITY_DURATION_SECONDS");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 15;
        }

        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? seconds
            : 15;
    }

    private static double Percentile(List<double> sorted, double percentile)
    {
        if (sorted.Count == 0)
        {
            return 0;
        }

        var index = (int)Math.Ceiling(percentile * sorted.Count) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
    }

    private async Task ResetDatabaseAsync()
    {
        await using var context = CreateContext();
        await context.Database.EnsureDeletedAsync();
        await context.Database.MigrateAsync();
    }

    private async Task AddDefaultRouteAsync(string name, string aeTitle, int port)
    {
        await using var context = CreateContext();
        var node = new DicomNode
        {
            Name = name,
            AeTitle = aeTitle,
            Host = "127.0.0.1",
            Port = port,
            Role = DicomNodeRole.Remote,
            Enabled = true,
        };
        var rule = new RouteRule
        {
            Priority = 1,
            Conditions = "{\"default\":true}",
            DestinationIds = [node.Id],
            Enabled = true,
        };
        context.DicomNodes.Add(node);
        context.RouteRules.Add(rule);
        await context.SaveChangesAsync();
    }

    private async Task<BackgroundProcess> StartWorkerAsync(string dataRoot, int gatewayPort)
    {
        var workerDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.WorkerHost");
        var workerEnvironment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Gateway__InstanceName"] = "ImagingFlow Gateway M7 Stability",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Dicom__ListenIpAddress"] = "127.0.0.1",
            ["Dicom__ListenPort"] = gatewayPort.ToString(CultureInfo.InvariantCulture),
            ["Dicom__AeTitle"] = "IMAGINGFLOW",
            ["Dicom__DeliveryPollIntervalSeconds"] = "1",
            ["Dicom__DeliveryMaxAttempts"] = "3",
            ["Dicom__DeliveryRequestTimeoutSeconds"] = "10",
        };
        var worker = BackgroundProcess.Start(
            "dotnet",
            [workerDll],
            Path.GetDirectoryName(workerDll),
            workerEnvironment);
        try
        {
            await ProcessHelpers.WaitForDicomEchoAsync(gatewayPort, "IMAGINGFLOW", TimeSpan.FromSeconds(30));
            return worker;
        }
        catch
        {
            await worker.DisposeAsync();
            throw;
        }
    }

    private async Task WaitForAllDeliveredAsync(int expected, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var context = CreateContext();
            var delivered = await context.TransferJobs
                .AsNoTracking()
                .CountAsync(job => job.Status == TransferJobStatus.Delivered);
            var objects = await context.DicomObjects.AsNoTracking().CountAsync();
            if (delivered == expected && objects == expected)
            {
                return;
            }

            await Task.Delay(250);
        }
    }

    private GatewayDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseGatewayPostgres(fixture.ConnectionString)
            .Options;
        return new GatewayDbContext(options);
    }

    private static async Task WriteEvidenceAsync(string fileName, Dictionary<string, object?> payload)
    {
        var repoRoot = ProcessHelpers.FindRepoRoot();
        var path = Path.Combine(repoRoot, "artifacts", "verification", fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(payload, ReportJsonOptions));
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
            // Best-effort cleanup.
        }
    }
}
