using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FellowOakDicom;
using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Core.Security;
using ImagingFlow.Gateway.IntegrationTests.EndToEnd;
using ImagingFlow.Gateway.IntegrationTests.Persistence;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using ImagingFlow.Gateway.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.IntegrationTests.Api;

/// <summary>
/// M6 科研筛选、匿名化导出、烧录放行、映射审计与 RBAC 端到端集成（真实 PostgreSQL + ApiHost）。
/// </summary>
public sealed class M6ResearchExportIntegrationTests(PostgresContainerFixture fixture)
    : IClassFixture<PostgresContainerFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly string[] Modalities = ["CT", "US"];

    private static readonly string[] InvalidRoutingStatuses = ["BOGUS"];

    [Fact]
    public async Task ResearchExportFlow_CoversFilterExportOverrideMappingsAuditAndRbac()
    {
        await ResetResearchDataAsync();
        var workRoot = Path.Combine(Path.GetTempPath(), $"ifgw-m6-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(workRoot, "data");
        Directory.CreateDirectory(dataRoot);
        try
        {
            var keyPath = Path.Combine(dataRoot, "keys", "mapping.key");
            MappingEncryption.WriteKeyFile(keyPath, MappingEncryption.GenerateKey());
            var aeTitle = "M6" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
            var studyUid = "1.2.826.0.1.3680043.8.498.1001";
            var seeded = new List<SeededObject>();
            seeded.Add(await SeedObjectAsync(dataRoot, "ct.dcm", "CT", "NO", aeTitle, studyUid, "1.2.826.0.1.3680043.8.498.2001"));
            seeded.Add(await SeedObjectAsync(dataRoot, "us.dcm", "US", "NO", aeTitle, studyUid, "1.2.826.0.1.3680043.8.498.2002"));

            var (process, listenUrl) = await StartApiAsync(dataRoot);
            await using var apiProcess = process;

            using var anonymous = new HttpClient { BaseAddress = new Uri(listenUrl) };
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/research/exports")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/v1/research/query", new { filter = new { sourceAeTitles = new[] { aeTitle } } })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/deidentification/mappings?exportJobId={Guid.NewGuid():D}")).StatusCode);

            using var admin = await AuthIntegrationHelper.LoginAsync(listenUrl);

            var previewResponse = await admin.PostAsJsonAsync("/api/v1/research/query", new
            {
                filter = new { sourceAeTitles = new[] { aeTitle }, modalities = Modalities },
            });
            Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
            using (var previewJson = JsonDocument.Parse(await previewResponse.Content.ReadAsStringAsync()))
            {
                Assert.True(previewJson.RootElement.GetProperty("success").GetBoolean());
                Assert.Equal(1, previewJson.RootElement.GetProperty("studyCount").GetInt32());
                Assert.Equal(2, previewJson.RootElement.GetProperty("seriesCount").GetInt32());
                Assert.Equal(2, previewJson.RootElement.GetProperty("objectCount").GetInt32());
                Assert.True(previewJson.RootElement.GetProperty("estimatedBytes").GetInt64() > 0);
                Assert.Equal(0, previewJson.RootElement.GetProperty("exclusions").GetProperty("total").GetInt32());
            }

            var invalidFilter = await admin.PostAsJsonAsync("/api/v1/research/query", new
            {
                filter = new { sourceAeTitles = new[] { aeTitle }, routingStatuses = InvalidRoutingStatuses },
            });
            Assert.Equal(HttpStatusCode.BadRequest, invalidFilter.StatusCode);
            Assert.Contains("RESEARCH_FILTER_INVALID", await invalidFilter.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var profilesResponse = await admin.GetAsync("/api/v1/deidentification/profiles");
            Assert.Equal(HttpStatusCode.OK, profilesResponse.StatusCode);
            var profilesJson = await profilesResponse.Content.ReadAsStringAsync();
            Assert.Contains("default-strict-safe-harbor", profilesJson, StringComparison.Ordinal);
            Assert.Contains("StrictSafeHarbor", profilesJson, StringComparison.Ordinal);
            Assert.DoesNotContain("HIPAA Compliant", profilesJson, StringComparison.OrdinalIgnoreCase);

            var invalidProfile = await admin.PostAsJsonAsync("/api/v1/deidentification/profiles", new
            {
                name = "bad-strict",
                profileType = "StrictSafeHarbor",
                dateShiftDays = 30,
            });
            Assert.Equal(HttpStatusCode.BadRequest, invalidProfile.StatusCode);
            Assert.Contains("PROFILE_INVALID_DATE_SHIFT", await invalidProfile.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var createProfile = await admin.PostAsJsonAsync("/api/v1/deidentification/profiles", new
            {
                name = "m6-longitudinal",
                profileType = "LongitudinalShift",
                dateShiftDays = 30,
            });
            Assert.Equal(HttpStatusCode.Created, createProfile.StatusCode);
            Guid profileId;
            using (var profileJson = JsonDocument.Parse(await createProfile.Content.ReadAsStringAsync()))
            {
                profileId = profileJson.RootElement.GetProperty("id").GetGuid();
                Assert.Equal("LongitudinalShift", profileJson.RootElement.GetProperty("profileType").GetString());
                Assert.Equal(30, profileJson.RootElement.GetProperty("dateShiftDays").GetInt32());
                Assert.Equal("ps315-annex-e.v1", profileJson.RootElement.GetProperty("ruleTableVersion").GetString());
            }

            var unknownProfile = await admin.PostAsJsonAsync("/api/v1/research/exports", new
            {
                filter = new { sourceAeTitles = new[] { aeTitle } },
                profileId = Guid.NewGuid(),
            });
            Assert.Equal(HttpStatusCode.NotFound, unknownProfile.StatusCode);
            Assert.Contains("EXPORT_PROFILE_NOT_FOUND", await unknownProfile.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var createExport = await admin.PostAsJsonAsync("/api/v1/research/exports", new
            {
                filter = new { sourceAeTitles = new[] { aeTitle } },
                profileId,
                queryName = "m6 cohort",
            });
            Assert.Equal(HttpStatusCode.Created, createExport.StatusCode);
            var createExportBody = await createExport.Content.ReadAsStringAsync();
            Guid jobId;
            using (var jobJson = JsonDocument.Parse(createExportBody))
            {
                var job = jobJson.RootElement;
                jobId = job.GetProperty("id").GetGuid();
                Assert.Equal("PartialFailed", job.GetProperty("status").GetString());
                Assert.Equal(2, job.GetProperty("totalObjects").GetInt32());
                Assert.Equal(1, job.GetProperty("exportedObjects").GetInt32());
                Assert.Equal(1, job.GetProperty("failedObjects").GetInt32());
                Assert.False(job.GetProperty("burnedInOverrideApproved").GetBoolean());
                Assert.Equal("admin", job.GetProperty("createdBy").GetString());
            }

            var detailsResponse = await admin.GetAsync($"/api/v1/research/exports/{jobId:D}");
            Assert.Equal(HttpStatusCode.OK, detailsResponse.StatusCode);
            using (var details = JsonDocument.Parse(await detailsResponse.Content.ReadAsStringAsync()))
            {
                var items = details.RootElement.GetProperty("items").EnumerateArray().ToArray();
                Assert.Equal(2, items.Length);
                Assert.Contains(items, item => item.GetProperty("status").GetString() == "Exported");
                var blocked = Assert.Single(items, item => item.GetProperty("status").GetString() == "Blocked");
                Assert.True(blocked.GetProperty("burnedInRisk").GetBoolean());
                Assert.Equal("DEID_BURNED_IN_BLOCKED", blocked.GetProperty("errorCode").GetString());
            }

            var manifestResponse = await admin.GetAsync($"/api/v1/research/exports/{jobId:D}/manifest");
            Assert.Equal(HttpStatusCode.OK, manifestResponse.StatusCode);
            var manifestText = await manifestResponse.Content.ReadAsStringAsync();
            Assert.Contains("anon_patient_key,anon_study_uid,anon_series_uid,anon_sop_uid,modality,body_part,shifted_study_date,relative_path,file_size_bytes,sha256", manifestText, StringComparison.Ordinal);
            Assert.Equal(2, manifestText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
            Assert.DoesNotContain("DOE^JOHN", manifestText, StringComparison.Ordinal);
            Assert.DoesNotContain("MRN-12345678", manifestText, StringComparison.Ordinal);

            var reportResponse = await admin.GetAsync($"/api/v1/research/exports/{jobId:D}/report");
            Assert.Equal(HttpStatusCode.OK, reportResponse.StatusCode);
            var reportText = await reportResponse.Content.ReadAsStringAsync();
            using (var report = JsonDocument.Parse(reportText))
            {
                var root = report.RootElement;
                Assert.Equal(jobId, root.GetProperty("export_job_id").GetGuid());
                Assert.Equal("LongitudinalShift", root.GetProperty("profile_mode").GetString());
                Assert.Equal("m6-longitudinal", root.GetProperty("profile_name").GetString());
                Assert.Equal("ps315-annex-e.v1", root.GetProperty("rule_table_version").GetString());
                Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("rule_snapshot_hash").GetString()));
                Assert.Equal(2, root.GetProperty("total_count").GetInt32());
                Assert.Equal(1, root.GetProperty("exported_count").GetInt32());
                Assert.Equal(1, root.GetProperty("failed_count").GetInt32());
                Assert.Equal(1, root.GetProperty("burned_in_risk_items").GetArrayLength());
                Assert.Equal(1, root.GetProperty("failed_items").GetArrayLength());
                Assert.Equal(JsonValueKind.Null, root.GetProperty("burned_in_override").ValueKind);
                Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("manifest_sha256").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("package_sha256").GetString()));
                Assert.Contains("DEID_BURNED_IN_BLOCKED", root.GetProperty("error_summary").GetRawText(), StringComparison.Ordinal);
            }

            Assert.DoesNotContain("DOE^JOHN", reportText, StringComparison.Ordinal);
            Assert.DoesNotContain("MRN-12345678", reportText, StringComparison.Ordinal);

            var packageResponse = await admin.GetAsync($"/api/v1/research/exports/{jobId:D}/package");
            Assert.Equal(HttpStatusCode.OK, packageResponse.StatusCode);
            Assert.Equal("application/zip", packageResponse.Content.Headers.ContentType?.MediaType);
            var packageBytes = await packageResponse.Content.ReadAsByteArrayAsync();
            using (var archive = new ZipArchive(new MemoryStream(packageBytes), ZipArchiveMode.Read))
            {
                var names = archive.Entries.Select(entry => entry.FullName).ToArray();
                Assert.Contains("manifest.csv", names);
                Assert.Contains("deidentification-report.json", names);
                Assert.Equal(3, names.Length);
                var dcmName = names.Single(name => name.EndsWith(".dcm", StringComparison.Ordinal));
                using var dcmStream = archive.GetEntry(dcmName)!.Open();
                var dcmFile = DicomFile.Open(dcmStream, FileReadOption.ReadAll);
                Assert.Equal("YES", dcmFile.Dataset.GetSingleValue<string>(DicomTag.PatientIdentityRemoved));
                Assert.StartsWith("2.25.", dcmFile.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID), StringComparison.Ordinal);
                Assert.False(dcmFile.Dataset.Contains(DicomTag.PatientName));
                Assert.Equal(20240214, int.Parse(dcmFile.Dataset.GetSingleValue<string>(DicomTag.StudyDate), CultureInfo.InvariantCulture));
            }

            var mappingsResponse = await admin.GetAsync($"/api/v1/deidentification/mappings?exportJobId={jobId:D}");
            Assert.Equal(HttpStatusCode.OK, mappingsResponse.StatusCode);
            var mappingsText = await mappingsResponse.Content.ReadAsStringAsync();
            using (var mappings = JsonDocument.Parse(mappingsText))
            {
                var mappingsItems = mappings.RootElement.GetProperty("items").EnumerateArray().ToArray();
                Assert.NotEmpty(mappingsItems);
                Assert.Contains(mappingsItems, item => item.GetProperty("entityType").GetString() == "Study");
                Assert.Contains(mappingsItems, item => item.GetProperty("entityType").GetString() == "Series");
                Assert.Contains(mappingsItems, item => item.GetProperty("entityType").GetString() == "Sop");
                Assert.DoesNotContain("DOE^JOHN", mappingsText, StringComparison.Ordinal);
                Assert.DoesNotContain("MRN-12345678", mappingsText, StringComparison.Ordinal);
            }

            var reidentifyDenied = await admin.PostAsJsonAsync("/api/v1/deidentification/reidentify", new
            {
                exportJobId = jobId,
                entityType = "Patient",
                targetValue = "2.25.123",
            });
            Assert.Equal(HttpStatusCode.Forbidden, reidentifyDenied.StatusCode);
            Assert.Contains("REIDENTIFY_DISABLED", await reidentifyDenied.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var badOverride = await admin.PostAsJsonAsync($"/api/v1/research/exports/{jobId:D}/burned-in/override", new { confirm = false });
            Assert.Equal(HttpStatusCode.Forbidden, badOverride.StatusCode);
            Assert.Contains("EXPORT_BURNED_IN_OVERRIDE_NOT_ALLOWED", await badOverride.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var overrideResponse = await admin.PostAsJsonAsync($"/api/v1/research/exports/{jobId:D}/burned-in/override", new { confirm = true });
            Assert.Equal(HttpStatusCode.OK, overrideResponse.StatusCode);
            using (var overrideJson = JsonDocument.Parse(await overrideResponse.Content.ReadAsStringAsync()))
            {
                Assert.Equal("Completed", overrideJson.RootElement.GetProperty("status").GetString());
                Assert.Equal(2, overrideJson.RootElement.GetProperty("exportedObjects").GetInt32());
                Assert.True(overrideJson.RootElement.GetProperty("burnedInOverrideApproved").GetBoolean());
            }

            var finalReportResponse = await admin.GetAsync($"/api/v1/research/exports/{jobId:D}/report");
            Assert.Equal(HttpStatusCode.OK, finalReportResponse.StatusCode);
            using (var finalReport = JsonDocument.Parse(await finalReportResponse.Content.ReadAsStringAsync()))
            {
                var overrideInfo = finalReport.RootElement.GetProperty("burned_in_override");
                Assert.Equal("admin", overrideInfo.GetProperty("actor").GetString());
                Assert.Equal("admin", overrideInfo.GetProperty("role").GetString());
                Assert.Equal(2, finalReport.RootElement.GetProperty("exported_count").GetInt32());
                Assert.Equal(0, finalReport.RootElement.GetProperty("failed_count").GetInt32());
            }

            var finalPackage = await admin.GetAsync($"/api/v1/research/exports/{jobId:D}/package");
            Assert.Equal(HttpStatusCode.OK, finalPackage.StatusCode);
            using (var finalArchive = new ZipArchive(new MemoryStream(await finalPackage.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read))
            {
                Assert.Equal(2, finalArchive.Entries.Count(entry => entry.FullName.EndsWith(".dcm", StringComparison.Ordinal)));
                Assert.Equal(4, finalArchive.Entries.Count);
            }

            var secondOverride = await admin.PostAsJsonAsync($"/api/v1/research/exports/{jobId:D}/burned-in/override", new { confirm = true });
            Assert.Equal(HttpStatusCode.Conflict, secondOverride.StatusCode);
            Assert.Contains("EXPORT_BURNED_IN_OVERRIDE_NOT_NEEDED", await secondOverride.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            var missingJob = await admin.GetAsync($"/api/v1/research/exports/{Guid.NewGuid():D}/manifest");
            Assert.Equal(HttpStatusCode.NotFound, missingJob.StatusCode);

            var suffix = Guid.NewGuid().ToString("N")[..8];
            const string exporterName = "exporter";
            const string password = "Research!Pass2026";
            var createExporter = await admin.PostAsJsonAsync("/api/v1/auth/users", new
            {
                userName = exporterName,
                password,
                role = GatewayRoles.ResearchExporter,
                mustChangePassword = false,
            });
            Assert.Equal(HttpStatusCode.Created, createExporter.StatusCode);
            var readonlyName = "ro" + suffix;
            Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/auth/users", new
            {
                userName = readonlyName,
                password,
                role = GatewayRoles.ReadOnly,
                mustChangePassword = false,
            })).StatusCode);
            var operatorName = "op" + suffix;
            Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/auth/users", new
            {
                userName = operatorName,
                password,
                role = GatewayRoles.Operator,
                mustChangePassword = false,
            })).StatusCode);

            using var exporter = await AuthIntegrationHelper.LoginAsync(listenUrl, exporterName, password);
            Assert.Equal(HttpStatusCode.OK, (await exporter.GetAsync("/api/v1/research/exports")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await exporter.PostAsJsonAsync("/api/v1/research/query", new { filter = new { sourceAeTitles = new[] { aeTitle } } })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await exporter.GetAsync("/api/v1/deidentification/profiles")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await exporter.PostAsJsonAsync("/api/v1/deidentification/profiles", new
            {
                name = "exporter-cannot-create",
                profileType = "StrictSafeHarbor",
            })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await exporter.PostAsJsonAsync($"/api/v1/research/exports/{jobId:D}/burned-in/override", new { confirm = true })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await exporter.GetAsync($"/api/v1/deidentification/mappings?exportJobId={jobId:D}")).StatusCode);
            var exporterResearchPage = await exporter.GetAsync("/Research");
            Assert.Equal(HttpStatusCode.OK, exporterResearchPage.StatusCode);
            Assert.Contains("id=\"research-ae\"", await exporterResearchPage.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            using var readonlyUser = await AuthIntegrationHelper.LoginAsync(listenUrl, readonlyName, password);
            Assert.Equal(HttpStatusCode.Forbidden, (await readonlyUser.PostAsJsonAsync("/api/v1/research/query", new { filter = new { sourceAeTitles = new[] { aeTitle } } })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await readonlyUser.GetAsync("/api/v1/research/exports")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await readonlyUser.GetAsync($"/api/v1/deidentification/mappings?exportJobId={jobId:D}")).StatusCode);
            var readonlyResearchPage = await readonlyUser.GetAsync("/Research");
            Assert.True(readonlyResearchPage.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect,
                $"/Research for readonly returned {(int)readonlyResearchPage.StatusCode}");

            using var operatorUser = await AuthIntegrationHelper.LoginAsync(listenUrl, operatorName, password);
            Assert.Equal(HttpStatusCode.Forbidden, (await operatorUser.GetAsync($"/api/v1/research/exports/{jobId:D}/manifest")).StatusCode);

            using (var context = CreateContext())
            {
                var stored = await context.DeidentMappings.AsNoTracking().Where(row => row.ExportJobId == jobId).ToListAsync();
                Assert.NotEmpty(stored);
                Assert.DoesNotContain(stored, row => row.SourceKey.Contains("DOE^JOHN", StringComparison.Ordinal));
                Assert.DoesNotContain(stored, row => row.SourceKeyHash == "DOE^JOHN");
                Assert.All(stored, row => Assert.StartsWith("v1:", row.SourceKey, StringComparison.Ordinal));
                Assert.All(stored, row => Assert.StartsWith("v1:", row.TargetValue, StringComparison.Ordinal));

                var audits = await context.AuditEvents.AsNoTracking()
                    .Where(row => row.Action == "DEIDENT_MAPPING_ACCESS"
                        || row.Action == "REIDENTIFY_REQUESTED"
                        || row.Action == "DEID_BURNED_IN_OVERRIDE"
                        || row.Action == "EXPORT_CREATED"
                        || row.Action == "EXPORT_COMPLETED"
                        || row.Action == "EXPORT_MANIFEST_DOWNLOADED"
                        || row.Action == "EXPORT_REPORT_DOWNLOADED"
                        || row.Action == "EXPORT_PACKAGE_DOWNLOADED")
                    .ToListAsync();
                Assert.Contains(audits, row => row.Action == "DEIDENT_MAPPING_ACCESS" && row.Outcome == AuditOutcome.Success);
                Assert.Contains(audits, row => row.Action == "DEIDENT_MAPPING_ACCESS" && row.Outcome == AuditOutcome.Denied);
                Assert.Contains(audits, row => row.Action == "REIDENTIFY_REQUESTED" && row.Outcome == AuditOutcome.Denied);
                Assert.Contains(audits, row => row.Action == "DEID_BURNED_IN_OVERRIDE" && row.Outcome == AuditOutcome.Success);
                Assert.Contains(audits, row => row.Action == "DEID_BURNED_IN_OVERRIDE" && row.Outcome == AuditOutcome.Denied);
                Assert.Contains(audits, row => row.Action == "EXPORT_CREATED" && row.Outcome == AuditOutcome.Success);
                Assert.Contains(audits, row => row.Action == "EXPORT_MANIFEST_DOWNLOADED" && row.Outcome == AuditOutcome.Success);
                Assert.Contains(audits, row => row.Action == "EXPORT_REPORT_DOWNLOADED" && row.Outcome == AuditOutcome.Success);
                Assert.Contains(audits, row => row.Action == "EXPORT_PACKAGE_DOWNLOADED" && row.Outcome == AuditOutcome.Success);
            }

            var researchPage = await admin.GetAsync("/Research");
            Assert.Equal(HttpStatusCode.OK, researchPage.StatusCode);
            var researchHtml = await researchPage.Content.ReadAsStringAsync();
            Assert.Contains("id=\"research-ae\"", researchHtml, StringComparison.Ordinal);
            Assert.Contains("/Research", (await (await admin.GetAsync("/")).Content.ReadAsStringAsync()), StringComparison.Ordinal);
            Assert.Contains("default-strict-safe-harbor", researchHtml, StringComparison.Ordinal);
            var filterPost = await PostResearchFormAsync(admin, "/Research", "Preview", new Dictionary<string, string>
            {
                ["SourceAeTitle"] = aeTitle,
            });
            Assert.Equal(HttpStatusCode.OK, filterPost.StatusCode);
            var filterHtml = await filterPost.Content.ReadAsStringAsync();
            Assert.Contains("2", filterHtml, StringComparison.Ordinal);
            Assert.DoesNotContain("DOE^JOHN", filterHtml, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(workRoot);
        }
    }

    private async Task<(BackgroundProcess Process, string ListenUrl)> StartApiAsync(string dataRoot)
    {
        var apiDll = ProcessHelpers.ResolveHostDll("ImagingFlow.Gateway.ApiHost");
        var apiPort = ProcessHelpers.GetFreePort();
        var listenUrl = $"http://127.0.0.1:{apiPort.ToString(CultureInfo.InvariantCulture)}";
        var environment = new Dictionary<string, string?>
        {
            ["Database__ConnectionString"] = fixture.ConnectionString,
            ["Api__ListenUrl"] = listenUrl,
            ["Gateway__InstanceName"] = "m6-research-api",
            ["Gateway__EnvironmentName"] = "Test",
            ["Gateway__DataRootPath"] = dataRoot,
            ["Research__MappingKeyPath"] = "keys/mapping.key",
            ["Research__ExportRelativePath"] = "export",
            ["Research__ReidentificationEnabled"] = "false",
            ["Research__BurnedInOverrideEnabled"] = "true",
        };
        AuthIntegrationHelper.AddAuthEnvironment(environment, dataRoot);
        var process = BackgroundProcess.Start("dotnet", [apiDll], Path.GetDirectoryName(apiDll), environment);
        await ProcessHelpers.WaitForHttpHealthAsync(listenUrl, TimeSpan.FromSeconds(30));
        return (process, listenUrl);
    }

    private async Task ResetResearchDataAsync()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
        await context.Database.ExecuteSqlRawAsync(
            "TRUNCATE TABLE audit_event, api_token, app_user, deident_mapping, deidentification_profile, "
            + "dicom_object, export_cleanup_record, export_item, export_job, research_query, storage_object RESTART IDENTITY CASCADE");
    }

    private async Task<SeededObject> SeedObjectAsync(
        string dataRoot,
        string fileName,
        string modality,
        string burnedIn,
        string aeTitle,
        string studyUid,
        string seriesUid)
    {
        var objectId = Guid.NewGuid();
        var relativePath = Path.Combine("objects", $"{objectId:D}.dcm");
        var fullPath = Path.Combine(dataRoot, relativePath);
        var file = SyntheticPhiDatasetFactory.CreateDefault(modality, burnedIn);
        file.Dataset.AddOrUpdate(DicomTag.StudyInstanceUID, studyUid);
        file.Dataset.AddOrUpdate(DicomTag.SeriesInstanceUID, seriesUid);
        file.Dataset.AddOrUpdate(DicomTag.SOPInstanceUID, "1.2.826.0.1.3680043.8.498.3." + Math.Abs(objectId.GetHashCode()).ToString(CultureInfo.InvariantCulture));
        file.Dataset.AddOrUpdate(DicomTag.StudyDate, "20240115");
        file.Dataset.AddOrUpdate(DicomTag.SeriesDate, "20240115");
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        file.Save(fullPath);
        var payload = await File.ReadAllBytesAsync(fullPath);
        var checksum = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
        var sopUid = file.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID);
        var receivedAt = new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
        await using (var context = CreateContext())
        {
            context.DicomObjects.Add(new DicomObject
            {
                Id = objectId,
                SopInstanceUid = sopUid,
                SopClassUid = file.Dataset.GetSingleValue<string>(DicomTag.SOPClassUID),
                StudyUid = studyUid,
                SeriesUid = seriesUid,
                Modality = modality,
                StudyDate = new DateOnly(2024, 1, 15),
                SeriesDate = new DateOnly(2024, 1, 15),
                BodyPartExamined = "CHEST",
                FilePath = relativePath,
                Size = payload.Length,
                Checksum = checksum,
                SourceAeTitle = aeTitle,
                ReceivedAt = receivedAt,
                RoutingStatus = RoutingStatus.Routed,
            });
            context.StorageObjects.Add(new StorageObject
            {
                ObjectId = objectId,
                LocalPath = relativePath,
                LocalSize = payload.Length,
                ChecksumAlgorithm = "SHA-256",
                ChecksumValue = checksum,
                LocalStorageStatus = LocalStorageStatus.Persisted,
                ArchiveStatus = ArchiveStatus.NotArchived,
                LocalCreatedAt = receivedAt,
            });
            await context.SaveChangesAsync();
        }

        return new SeededObject(objectId, relativePath);
    }

    private static async Task<HttpResponseMessage> PostResearchFormAsync(
        HttpClient client,
        string path,
        string handler,
        IReadOnlyDictionary<string, string> fields)
    {
        var page = await client.GetAsync(path);
        var html = await page.Content.ReadAsStringAsync();
        var match = System.Text.RegularExpressions.Regex.Match(
            html,
            "<meta name=\"csrf-token\" content=\"([^\"]+)\"",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        Assert.True(match.Success, "CSRF token meta tag not found.");
        var form = new Dictionary<string, string>(fields, StringComparer.Ordinal)
        {
            ["__RequestVerificationToken"] = match.Groups[1].Value,
        };
        var request = new HttpRequestMessage(HttpMethod.Post, $"{path}?handler={handler}")
        {
            Content = new FormUrlEncodedContent(form),
        };
        request.Headers.Add("RequestVerificationToken", match.Groups[1].Value);
        return await client.SendAsync(request);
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
    }

    private sealed record SeededObject(Guid ObjectId, string RelativePath);
}
