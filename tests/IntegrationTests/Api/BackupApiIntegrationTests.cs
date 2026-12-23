using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

/// <summary>
/// 验证 M4-T5 API 集成：备份恢复真实 pg_dump/pg_restore 流程、一致性报告、权限矩阵与配置导入导出。
/// </summary>
public sealed class BackupApiIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task BackupRestoreAndConfigEndpoints_EnforceAdminPolicyAndValidateConfigImport()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("backup-rbac");
        var backupRoot = Path.Combine(Path.GetTempPath(), $"ifgw-backup-rbac-{Guid.NewGuid():N}");
        var (process, listenUrl) = await StartApiAsync("backup-rbac", dataRoot, backupRoot);
        await using var apiProcess = process;

        try
        {
            using var anonymous = new HttpClient { BaseAddress = new Uri(listenUrl) };
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await anonymous.GetAsync("/api/v1/config/export")).StatusCode);
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await anonymous.PostAsync("/api/v1/backup", content: null)).StatusCode);

            using var admin = await AuthIntegrationHelper.LoginAsync(listenUrl);
            var suffix = Guid.NewGuid().ToString("N")[..8];
            const string password = "Role!Pass123";
            var readerName = $"backup-reader-{suffix}";
            await CreateUserAsync(admin, readerName, password, "readonly");
            using var reader = await AuthIntegrationHelper.LoginAsync(listenUrl, readerName, password);

            Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/v1/config/export")).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await reader.PostAsJsonAsync("/api/v1/backup", new { })).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await reader.PostAsJsonAsync("/api/v1/restore", new { backupPath = "x", force = false })).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await reader.PostAsJsonAsync("/api/v1/config/import", new { })).StatusCode);

            var exportResponse = await admin.GetAsync("/api/v1/config/export");
            Assert.Equal(HttpStatusCode.OK, exportResponse.StatusCode);
            var exportJson = await exportResponse.Content.ReadAsStringAsync();
            using (var document = JsonDocument.Parse(exportJson))
            {
                var root = document.RootElement;
                Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
                Assert.True(Uri.TryCreate(root.GetProperty("apiListenUrl").GetString(), UriKind.Absolute, out _));
                Assert.True(root.TryGetProperty("backup", out _));
                Assert.True(root.TryGetProperty("environmentVariables", out var variables));
                Assert.Equal(JsonValueKind.Array, variables.ValueKind);
                Assert.All(variables.EnumerateArray(), item =>
                {
                    var names = item.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
                    Assert.Contains("name", names);
                    Assert.Contains("isSet", names);
                });
                Assert.False(root.TryGetProperty("database", out _));
                Assert.False(root.TryGetProperty("connectionString", out _));
            }

            Assert.DoesNotContain("PGPASSWORD", exportJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(AuthIntegrationHelper.AdminPassword, exportJson, StringComparison.Ordinal);
            Assert.DoesNotContain(fixture.ConnectionString, exportJson, StringComparison.OrdinalIgnoreCase);

            var importResponse = await admin.PostAsync(
                "/api/v1/config/import",
                new StringContent(exportJson, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, importResponse.StatusCode);
            var importJson = await importResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.True(importJson.GetProperty("valid").GetBoolean());
            Assert.Empty(importJson.GetProperty("errors").EnumerateArray());
            Assert.Equal(1, importJson.GetProperty("snapshot").GetProperty("schemaVersion").GetInt32());

            var invalidImport = await admin.PostAsync(
                "/api/v1/config/import",
                new StringContent("{\"schemaVersion\":99}", Encoding.UTF8, "application/json"));
            await AssertErrorAsync(invalidImport, HttpStatusCode.BadRequest, "CONFIG_INVALID");

            var missingPath = await admin.PostAsJsonAsync("/api/v1/restore", new { });
            await AssertErrorAsync(missingPath, HttpStatusCode.BadRequest, "VALIDATION_FAILED");

            var notFound = await admin.PostAsJsonAsync(
                "/api/v1/restore",
                new { backupPath = Path.Combine(backupRoot, "does-not-exist"), force = false });
            await AssertErrorAsync(notFound, HttpStatusCode.NotFound, "RESTORE_BACKUP_NOT_FOUND");
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
            TryDeleteDirectory(backupRoot);
        }
    }

    [Fact]
    public async Task RealBackupAndRestore_RestoresDatabaseAndReportsSpoolConsistency()
    {
        var dataRoot = AuthIntegrationHelper.CreateDataRoot("backup-real");
        var backupRoot = Path.Combine(Path.GetTempPath(), $"ifgw-backup-real-{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupRoot);
        var objectsDirectory = Path.Combine(dataRoot, "spool", "objects", "ab", "cd");
        Directory.CreateDirectory(objectsDirectory);
        const string relativeObjectPath = "spool/objects/ab/cd/object.dcm";
        var objectPath = Path.Combine(dataRoot, relativeObjectPath);
        await File.WriteAllBytesAsync(objectPath, Encoding.UTF8.GetBytes("dicom-object-content"));
        var checksum = ProcessHelpers.ComputeSha256(objectPath).ToLowerInvariant();

        var scripts = CreatePgWrapperScripts(Path.Combine(backupRoot, ".bin"), fixture.ContainerId);
        var (process, listenUrl) = await StartApiAsync("backup-real", dataRoot, backupRoot, scripts);
        await using var apiProcess = process;

        var objectId = Guid.NewGuid();
        await using (var context = CreateContext())
        {
            context.DicomObjects.Add(new DicomObject
            {
                Id = objectId,
                SopInstanceUid = "1.2.826.0.1.3680043.8.498.1001",
                SopClassUid = "1.2.840.10008.5.1.4.1.1.7",
                StudyUid = "1.2.826.0.1.3680043.8.498.2001",
                SeriesUid = "1.2.826.0.1.3680043.8.498.3001",
                Modality = "CT",
                FilePath = relativeObjectPath,
                Size = new FileInfo(objectPath).Length,
                Checksum = checksum,
                ReceivedAt = DateTimeOffset.UtcNow,
                RoutingStatus = RoutingStatus.Pending,
            });
            await context.SaveChangesAsync();
        }

        try
        {
            using var admin = await AuthIntegrationHelper.LoginAsync(listenUrl);

            var backupResponse = await admin.PostAsync("/api/v1/backup", content: null);
            Assert.Equal(HttpStatusCode.OK, backupResponse.StatusCode);
            var backupJson = await backupResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            var backupId = backupJson.GetProperty("backupId").GetString();
            var backupPath = backupJson.GetProperty("backupPath").GetString();
            Assert.False(string.IsNullOrWhiteSpace(backupId));
            Assert.False(string.IsNullOrWhiteSpace(backupPath));
            Assert.True(Directory.Exists(backupPath));
            Assert.True(File.Exists(Path.Combine(backupPath!, "database.dump")));
            Assert.True(File.Exists(Path.Combine(backupPath!, "config.json")));
            Assert.True(File.Exists(Path.Combine(backupPath!, "manifest.json")));
            Assert.True(new FileInfo(Path.Combine(backupPath!, "database.dump")).Length > 0);
            Assert.False(string.IsNullOrWhiteSpace(backupJson.GetProperty("migrationVersion").GetString()));

            var files = backupJson.GetProperty("files").EnumerateArray().ToArray();
            Assert.Equal(2, files.Length);
            Assert.Contains(files, file => file.GetProperty("fileName").GetString() == "database.dump");
            Assert.Contains(files, file => file.GetProperty("fileName").GetString() == "config.json");
            Assert.All(files, file => Assert.Equal(64, file.GetProperty("sha256").GetString()!.Length));

            var excluded = backupJson.GetProperty("excludedItems").EnumerateArray()
                .Select(item => item.GetString())
                .ToArray();
            Assert.Contains("dataprotection_key_ring", excluded);
            Assert.Contains("deident_mapping_data", excluded);

            var backupConfig = await File.ReadAllTextAsync(Path.Combine(backupPath!, "config.json"));
            Assert.DoesNotContain("PGPASSWORD", backupConfig, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(AuthIntegrationHelper.AdminPassword, backupConfig, StringComparison.Ordinal);
            Assert.DoesNotContain(fixture.ConnectionString, backupConfig, StringComparison.OrdinalIgnoreCase);

            await using (var context = CreateContext())
            {
                context.DicomObjects.RemoveRange(await context.DicomObjects.ToListAsync());
                await context.SaveChangesAsync();
                Assert.Equal(0, await context.DicomObjects.CountAsync());
            }

            var nonEmptyReject = await admin.PostAsJsonAsync(
                "/api/v1/restore",
                new { backupPath, force = false });
            await AssertErrorAsync(nonEmptyReject, HttpStatusCode.Conflict, "RESTORE_TARGET_NOT_EMPTY");

            var restoreResponse = await admin.PostAsJsonAsync(
                "/api/v1/restore",
                new { backupPath, force = true });
            Assert.Equal(HttpStatusCode.OK, restoreResponse.StatusCode);
            var restoreJson = await restoreResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal(backupId, restoreJson.GetProperty("backupId").GetString());
            Assert.True(restoreJson.GetProperty("force").GetBoolean());
            Assert.Empty(restoreJson.GetProperty("missingFiles").EnumerateArray());
            Assert.Empty(restoreJson.GetProperty("extraFiles").EnumerateArray());
            Assert.Empty(restoreJson.GetProperty("checksumMismatches").EnumerateArray());

            await using (var context = CreateContext())
            {
                var restored = await context.DicomObjects.SingleOrDefaultAsync(item => item.Id == objectId);
                Assert.NotNull(restored);
                Assert.Equal(relativeObjectPath, restored!.FilePath);
                Assert.Equal(checksum, restored.Checksum, ignoreCase: true);
            }

            Assert.True(File.Exists(objectPath));

            var orphanPath = Path.Combine(dataRoot, "spool", "objects", "ff", "ee", "orphan.dcm");
            Directory.CreateDirectory(Path.GetDirectoryName(orphanPath)!);
            await File.WriteAllTextAsync(orphanPath, "orphan");
            var secondRestore = await admin.PostAsJsonAsync(
                "/api/v1/restore",
                new { backupPath, force = true });
            Assert.Equal(HttpStatusCode.OK, secondRestore.StatusCode);
            var secondJson = await secondRestore.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            var extraFiles = secondJson.GetProperty("extraFiles").EnumerateArray()
                .Select(item => item.GetString())
                .ToArray();
            Assert.Contains("spool/objects/ff/ee/orphan.dcm", extraFiles);
            Assert.True(File.Exists(orphanPath));

            var tamperedPath = Path.Combine(backupRoot, "tampered");
            CopyDirectory(backupPath!, tamperedPath);
            var tamperedDump = Path.Combine(tamperedPath, "database.dump");
            await File.AppendAllTextAsync(tamperedDump, "tamper");
            var tamperedRestore = await admin.PostAsJsonAsync(
                "/api/v1/restore",
                new { backupPath = tamperedPath, force = true });
            await AssertErrorAsync(tamperedRestore, HttpStatusCode.BadRequest, "RESTORE_INTEGRITY_FAILED");

            var incompatiblePath = Path.Combine(backupRoot, "incompatible");
            CopyDirectory(backupPath!, incompatiblePath);
            var manifestPath = Path.Combine(incompatiblePath, "manifest.json");
            var manifestNode = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath))!.AsObject();
            manifestNode["migrationVersion"] = "0";
            await File.WriteAllTextAsync(manifestPath, manifestNode.ToJsonString());
            var incompatibleRestore = await admin.PostAsJsonAsync(
                "/api/v1/restore",
                new { backupPath = incompatiblePath, force = true });
            await AssertErrorAsync(
                incompatibleRestore,
                HttpStatusCode.Conflict,
                "RESTORE_MIGRATION_INCOMPATIBLE");
        }
        finally
        {
            TryDeleteDirectory(dataRoot);
            TryDeleteDirectory(backupRoot);
        }
    }

    private async Task<(BackgroundProcess Process, string ListenUrl)> StartApiAsync(
        string instanceName,
        string dataRoot,
        string backupRoot,
        (string Dump, string Restore)? scripts = null)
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
            ["Backup__BackupRootPath"] = backupRoot,
            ["Backup__ProcessTimeoutSeconds"] = "120",
        };
        if (scripts is not null)
        {
            environment["Backup__PgDumpExecutablePath"] = scripts.Value.Dump;
            environment["Backup__PgRestoreExecutablePath"] = scripts.Value.Restore;
        }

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

    private static (string Dump, string Restore) CreatePgWrapperScripts(string directory, string containerId)
    {
        Directory.CreateDirectory(directory);
        var dumpScript = Path.Combine(directory, "pg_dump");
        var restoreScript = Path.Combine(directory, "pg_restore");
        File.WriteAllText(
            dumpScript,
            $$"""
            #!/usr/bin/env bash
            set -euo pipefail
            out=""
            args=()
            while [ "$#" -gt 0 ]; do
              case "$1" in
                --file)
                  out="$2"
                  shift 2
                  ;;
                *)
                  args+=("$1")
                  shift
                  ;;
              esac
            done
            export PGHOST=/var/run/postgresql
            export PGPORT=5432
            exec docker exec -e PGHOST -e PGPORT -e PGDATABASE -e PGUSER -e PGPASSWORD -e PGCONNECT_TIMEOUT {{containerId}} pg_dump "${args[@]}" > "$out"
            """);
        File.WriteAllText(
            restoreScript,
            $$"""
            #!/usr/bin/env bash
            set -euo pipefail
            dump=""
            args=()
            for arg in "$@"; do
              if [ -f "$arg" ]; then
                dump="$arg"
              else
                args+=("$arg")
              fi
            done
            export PGHOST=/var/run/postgresql
            export PGPORT=5432
            exec docker exec -i -e PGHOST -e PGPORT -e PGDATABASE -e PGUSER -e PGPASSWORD -e PGCONNECT_TIMEOUT {{containerId}} pg_restore "${args[@]}" < "$dump"
            """);
        foreach (var script in new[] { dumpScript, restoreScript })
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    script,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        return (dumpScript, restoreScript);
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

    private static async Task AssertErrorAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(expectedStatus, response.StatusCode);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal(expectedCode, root.GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.String, root.GetProperty("message").ValueKind);
        Assert.Equal(JsonValueKind.Array, root.GetProperty("details").ValueKind);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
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
