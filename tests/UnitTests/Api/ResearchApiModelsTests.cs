using System.Security.Claims;
using System.Text.Json;
using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class ResearchApiModelsTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void TryToFilter_MapsAllFields_AndCollectsEnumErrors()
    {
        Assert.True(ResearchApiMapper.TryToFilter(null, out var empty, []));
        Assert.Empty(empty.Modalities!);
        Assert.Empty(empty.SopClassUids!);
        Assert.Empty(empty.BodyPartsExamined!);
        Assert.Empty(empty.SourceAeTitles!);
        Assert.Empty(empty.StudyUids!);
        Assert.Empty(empty.SeriesUids!);
        Assert.Empty(empty.SopInstanceUids!);
        Assert.Empty(empty.RoutingStatuses!);
        Assert.Empty(empty.LocalStorageStatuses!);
        Assert.Empty(empty.ArchiveStatuses!);
        Assert.Null(empty.StudyDateFrom);
        Assert.Null(empty.StudyDateTo);
        Assert.Null(empty.SeriesDateFrom);
        Assert.Null(empty.SeriesDateTo);
        Assert.Null(empty.ReceivedFrom);
        Assert.Null(empty.ReceivedTo);

        var request = new ResearchFilterRequest(
            StudyDateFrom: new DateOnly(2024, 1, 1),
            StudyDateTo: new DateOnly(2024, 1, 31),
            SeriesDateFrom: new DateOnly(2024, 1, 2),
            SeriesDateTo: new DateOnly(2024, 1, 30),
            Modalities: [" CT ", "MR"],
            SopClassUids: [" 1.2.3 "],
            BodyPartsExamined: [" CHEST "],
            SourceAeTitles: [" MOD_AE "],
            StudyUids: [" 1.3 "],
            SeriesUids: [" 1.4 "],
            SopInstanceUids: [" 1.5 "],
            ReceivedFrom: new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero),
            ReceivedTo: new DateTimeOffset(2024, 1, 2, 0, 0, 0, TimeSpan.Zero),
            RoutingStatuses: ["routed", "NoRoute"],
            LocalStorageStatuses: ["persisted"],
            ArchiveStatuses: ["ARCHIVED", " "]);
        var errors = new List<string>();
        Assert.True(ResearchApiMapper.TryToFilter(request, out var filter, errors));
        Assert.Empty(errors);
        Assert.Equal(["CT", "MR"], filter.Modalities);
        Assert.Equal(["1.2.3"], filter.SopClassUids);
        Assert.Equal(["CHEST"], filter.BodyPartsExamined);
        Assert.Equal(["MOD_AE"], filter.SourceAeTitles);
        Assert.Equal(["1.3"], filter.StudyUids);
        Assert.Equal(["1.4"], filter.SeriesUids);
        Assert.Equal(["1.5"], filter.SopInstanceUids);
        Assert.Equal([RoutingStatus.Routed, RoutingStatus.NoRoute], filter.RoutingStatuses);
        Assert.Equal([LocalStorageStatus.Persisted], filter.LocalStorageStatuses);
        Assert.Equal([ArchiveStatus.Archived], filter.ArchiveStatuses);
        Assert.Equal(request.StudyDateFrom, filter.StudyDateFrom);
        Assert.Equal(request.StudyDateTo, filter.StudyDateTo);
        Assert.Equal(request.SeriesDateFrom, filter.SeriesDateFrom);
        Assert.Equal(request.SeriesDateTo, filter.SeriesDateTo);
        Assert.Equal(request.ReceivedFrom, filter.ReceivedFrom);
        Assert.Equal(request.ReceivedTo, filter.ReceivedTo);

        var invalid = new List<string>();
        Assert.False(ResearchApiMapper.TryToFilter(
            new ResearchFilterRequest(
                RoutingStatuses: ["BAD"],
                LocalStorageStatuses: ["BAD"],
                ArchiveStatuses: ["BAD"]),
            out _,
            invalid));
        Assert.Equal(3, invalid.Count);
        Assert.Contains(invalid, error => error.Contains("routingStatuses", StringComparison.Ordinal));
        Assert.Contains(invalid, error => error.Contains("localStorageStatuses", StringComparison.Ordinal));
        Assert.Contains(invalid, error => error.Contains("archiveStatuses", StringComparison.Ordinal));
    }

    [Fact]
    public void Mapper_MapsPreviewOptionsProfileExportAndMappingResponses()
    {
        var preview = ResearchApiMapper.ToPreviewResponse(ResearchPreviewResult.Succeeded(2, 3, 4, 500, new ResearchExclusionCounts(1, 2, 3, 4), ["warn"]));
        Assert.True(preview.Success);
        Assert.Equal(2, preview.StudyCount);
        Assert.Equal(3, preview.SeriesCount);
        Assert.Equal(4, preview.ObjectCount);
        Assert.Equal(500, preview.EstimatedBytes);
        Assert.Equal(10, preview.Exclusions.Total);
        Assert.Equal(1, preview.Exclusions.Quarantined);
        Assert.Equal(2, preview.Exclusions.Missing);
        Assert.Equal(3, preview.Exclusions.NonPersisted);
        Assert.Equal(4, preview.Exclusions.FileMissing);
        Assert.Equal(["warn"], preview.Warnings);
        var previewFailed = ResearchApiMapper.ToPreviewResponse(ResearchPreviewResult.Failed("CODE", "message"));
        Assert.False(previewFailed.Success);
        Assert.Equal("CODE", previewFailed.ErrorCode);
        Assert.Equal("message", previewFailed.ErrorMessage);

        var allOn = new DeidentificationOptionFlags
        {
            RetainSafePrivate = true,
            RetainUiDs = true,
            RetainDeviceIdentity = true,
            RetainInstitutionIdentity = true,
            RetainPatientCharacteristics = true,
            RetainLongitudinalTemporalInformation = true,
            CleanDescriptors = true,
            CleanStructuredContent = true,
        };
        var options = ResearchApiMapper.ToOptionsResponse(allOn);
        Assert.True(options.RetainSafePrivate);
        Assert.True(options.RetainUiDs);
        Assert.True(options.RetainDeviceIdentity);
        Assert.True(options.RetainInstitutionIdentity);
        Assert.True(options.RetainPatientCharacteristics);
        Assert.True(options.RetainLongitudinalTemporalInformation);
        Assert.True(options.CleanDescriptors);
        Assert.True(options.CleanStructuredContent);
        Assert.True(options.AnyEnabled);
        var none = ResearchApiMapper.ToOptionsResponse(new DeidentificationOptionFlags());
        Assert.False(none.AnyEnabled);
        Assert.False(none.RetainSafePrivate);

        var createdAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var profile = new DeidentificationProfileDefinition(
            Guid.NewGuid(),
            "profile-a",
            DeidentificationProfileType.LongitudinalShift,
            "BasicApplicationLevelConfidentialityProfile",
            JsonSerializer.Serialize(new DeidentificationOptionFlags { RetainSafePrivate = true }, Web),
            30,
            "ps315-annex-e.v1",
            "hash",
            2,
            createdAt);
        var profileResponse = ResearchApiMapper.ToProfileResponse(profile);
        Assert.Equal(profile.Id, profileResponse.Id);
        Assert.Equal("profile-a", profileResponse.Name);
        Assert.Equal("LongitudinalShift", profileResponse.ProfileType);
        Assert.Equal("BasicApplicationLevelConfidentialityProfile", profileResponse.BasicProfile);
        Assert.True(profileResponse.Options.RetainSafePrivate);
        Assert.Equal(30, profileResponse.DateShiftDays);
        Assert.Equal("ps315-annex-e.v1", profileResponse.RuleTableVersion);
        Assert.Equal("hash", profileResponse.RuleSnapshotHash);
        Assert.Equal(2, profileResponse.Version);
        Assert.Equal(createdAt, profileResponse.CreatedAt);

        foreach (var flagsJson in new[] { "", "   ", "not-json", "null", "{}" })
        {
            var definition = profile with { OptionFlags = flagsJson };
            var response = ResearchApiMapper.ToProfileResponse(definition);
            Assert.False(response.Options.AnyEnabled);
        }

        var jobId = Guid.NewGuid();
        var summary = new ExportJobSummary(
            jobId,
            Guid.NewGuid(),
            profile.Id,
            "profile-hash",
            ExportJobStatus.PartialFailed,
            "export/jobs/job",
            10,
            8,
            2,
            12345,
            "manifest",
            "package",
            createdAt,
            createdAt.AddMinutes(1),
            createdAt.AddSeconds(5),
            "admin",
            createdAt.AddSeconds(-5),
            "EXPORT_ERROR",
            "error message",
            true);
        var job = ResearchApiMapper.ToJobResponse(summary);
        Assert.Equal(jobId, job.Id);
        Assert.Equal(summary.QueryId, job.QueryId);
        Assert.Equal(profile.Id, job.ProfileId);
        Assert.Equal("profile-hash", job.ProfileSnapshotHash);
        Assert.Equal("PartialFailed", job.Status);
        Assert.Equal("export/jobs/job", job.DestinationPath);
        Assert.Equal(10, job.TotalObjects);
        Assert.Equal(8, job.ExportedObjects);
        Assert.Equal(2, job.FailedObjects);
        Assert.Equal(12345, job.ReservedBytes);
        Assert.Equal("manifest", job.ManifestSha256);
        Assert.Equal("package", job.PackageSha256);
        Assert.Equal(createdAt, job.StartedAt);
        Assert.Equal(createdAt.AddMinutes(1), job.FinishedAt);
        Assert.Equal(createdAt.AddSeconds(5), job.PausedAt);
        Assert.Equal("admin", job.CreatedBy);
        Assert.Equal(createdAt.AddSeconds(-5), job.CreatedAt);
        Assert.Equal("EXPORT_ERROR", job.ErrorCode);
        Assert.Equal("error message", job.ErrorMessage);
        Assert.True(job.BurnedInOverrideApproved);

        var itemSummary = new ExportItemSummary(
            Guid.NewGuid(),
            jobId,
            Guid.NewGuid(),
            "files/a.dcm",
            "2.25.1",
            ExportItemStatus.Blocked,
            "DEID_BURNED_IN_BLOCKED",
            "blocked",
            true,
            "sha");
        var item = ResearchApiMapper.ToItemResponse(itemSummary);
        Assert.Equal(itemSummary.Id, item.Id);
        Assert.Equal(jobId, item.ExportJobId);
        Assert.Equal(itemSummary.ObjectId, item.ObjectId);
        Assert.Equal("files/a.dcm", item.OutputPath);
        Assert.Equal("2.25.1", item.OutputSopInstanceUid);
        Assert.Equal("Blocked", item.Status);
        Assert.Equal("DEID_BURNED_IN_BLOCKED", item.ErrorCode);
        Assert.Equal("blocked", item.ErrorMessage);
        Assert.True(item.BurnedInRisk);
        Assert.Equal("sha", item.Checksum);

        var mapping = ResearchApiMapper.ToMappingResponse(new DeidentMappingView(
            Guid.NewGuid(),
            jobId,
            DeidentEntityType.Sop,
            "source",
            "2.25.2",
            createdAt));
        Assert.Equal(jobId, mapping.ExportJobId);
        Assert.Equal("Sop", mapping.EntityType);
        Assert.Equal("source", mapping.SourceKey);
        Assert.Equal("2.25.2", mapping.TargetValue);
        Assert.Equal(createdAt, mapping.CreatedAt);
    }

    [Fact]
    public void PrincipalHelpers_ResolveActorRolesAndPrimaryRole()
    {
        Assert.Throws<ArgumentNullException>(() => ResearchApiMapper.ResolveActor(null!));
        Assert.Throws<ArgumentNullException>(() => ResearchApiMapper.ResolveRoles(null!));
        Assert.Equal("anonymous", ResearchApiMapper.ResolveActor(new ClaimsPrincipal(new ClaimsIdentity())));
        Assert.Empty(ResearchApiMapper.ResolveRoles(new ClaimsPrincipal(new ClaimsIdentity())));
        Assert.Equal(string.Empty, ResearchApiMapper.ResolvePrimaryRole(new ClaimsPrincipal(new ClaimsIdentity())));

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "Test");
        identity.AddClaim(new Claim(ClaimTypes.Role, "Admin"));
        identity.AddClaim(new Claim(ClaimTypes.Role, "admin"));
        identity.AddClaim(new Claim(ClaimTypes.Role, " "));
        identity.AddClaim(new Claim(ClaimTypes.Role, "research_exporter"));
        var principal = new ClaimsPrincipal(identity);
        Assert.Equal("alice", ResearchApiMapper.ResolveActor(principal));
        Assert.Equal(["Admin", "research_exporter"], ResearchApiMapper.ResolveRoles(principal));
        Assert.Equal("Admin", ResearchApiMapper.ResolvePrimaryRole(principal));
    }

    [Fact]
    public void ApiModels_SerializeRoundTrip_WithoutComplianceClaims()
    {
        var filterRequest = new ResearchFilterRequest(Modalities: ["CT"]);
        var previewRequest = new ResearchPreviewRequest(filterRequest);
        var createExport = new CreateExportRequest(filterRequest, Guid.NewGuid(), "profile", "query");
        var mappingId = Guid.NewGuid();
        var retry = new ExportRetryRequest(false);
        var overrideRequest = new BurnedInOverrideRequest(true);
        var reidentify = new ReidentifyRequest(Guid.NewGuid(), "Patient", "2.25.1");
        var profileRequest = new CreateProfileRequest("p", "StrictSafeHarbor", new ProfileOptionsRequest(true), 1, "table", "basic");
        var profileList = new ProfileListResponse([new DeidentificationProfileResponse(Guid.NewGuid(), "p", "StrictSafeHarbor", "basic", new ProfileOptionsResponse(true, false, false, false, false, false, false, false, true), 1, "table", "hash", 1, DateTimeOffset.UtcNow)]);
        var item = new ExportItemResponse(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "path", "uid", "Exported", null, null, false, "sha");
        var job = new ExportJobResponse(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "hash", "Completed", "export/jobs/id", 1, 1, 0, 10, "m", "p", null, null, null, "admin", DateTimeOffset.UtcNow, null, null, false);
        var details = new ExportJobDetailsResponse(job, [item]);
        var list = new ExportJobListResponse([job]);
        var mapping = new MappingEntryResponse(Guid.NewGuid(), Guid.NewGuid(), "Patient", "src", "dst", DateTimeOffset.UtcNow);
        var mappings = new MappingListResponse(mappingId, [mapping]);
        var reidentifyResponse = new ReidentifyResponse("src");
        var payloads = new object[]
        {
            previewRequest,
            createExport,
            retry,
            overrideRequest,
            reidentify,
            profileRequest,
            profileList,
            details,
            list,
            mappings,
            reidentifyResponse,
        };
        foreach (var payload in payloads)
        {
            var json = JsonSerializer.Serialize(payload, payload.GetType(), Web);
            Assert.DoesNotContain("HIPAA Compliant", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Certified", json, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(JsonSerializer.Deserialize(json, payload.GetType(), Web));
        }

        var filterJson = JsonSerializer.Serialize(filterRequest, Web);
        var parsed = JsonSerializer.Deserialize<ResearchFilterRequest>(filterJson, Web)!;
        Assert.Equal(["CT"], parsed.Modalities);
        Assert.Equal(previewRequest.Filter!.Modalities, parsed.Modalities);
        Assert.NotNull(createExport.Filter);
        Assert.Equal(filterRequest.Modalities, createExport.Filter!.Modalities);
        Assert.Equal("profile", createExport.ProfileName);
        Assert.Equal("query", createExport.QueryName);
        Assert.False(retry.IncludeFailed);
        Assert.True(overrideRequest.Confirm);
        Assert.Equal("Patient", reidentify.EntityType);
        Assert.Equal("p", profileRequest.Name);
        Assert.True(profileRequest.Options!.RetainSafePrivate);
        Assert.Equal("p", profileList.Items[0].Name);
        Assert.Equal("Exported", details.Items[0].Status);
        Assert.Single(list.Items);
        Assert.Equal("src", mappings.Items[0].SourceKey);
        Assert.Equal("src", reidentifyResponse.SourceKey);
    }
}
