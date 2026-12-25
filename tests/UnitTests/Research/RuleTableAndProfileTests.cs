using FellowOakDicom;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Research.Deidentification;

namespace ImagingFlow.Gateway.UnitTests.Research;

public sealed class RuleTableAndProfileTests
{
    private static string ValidJson(string rules) => $$"""
        {
          "version": "test.v1",
          "name": "Test Table",
          "description": "desc",
          "safeHarborDeclared": true,
          "rules": {{rules}}
        }
        """;

    [Fact]
    public void Registry_LoadsEmbeddedTables_WithDeterministicCanonicalHash()
    {
        var registry = new RuleTableRegistry();
        Assert.Equal(2, registry.Versions.Count);
        foreach (var version in registry.Versions)
        {
            var table = registry.GetTable(version);
            Assert.Equal(version, table.Version);
            Assert.True(table.Rules.Count > 10);
            var hash = registry.GetSnapshotHash(version);
            Assert.Equal(64, hash.Length);
            Assert.Equal(hash, registry.GetSnapshotHash(version));
            Assert.Equal(hash, RuleSnapshotHasher.ComputeCanonicalHash(table));
        }

        var ps315 = registry.GetTable(RuleTableVersions.Ps315AnnexE);
        Assert.Equal("70b2f4be57f3257c87753ba832fb804a0cc1febff432831eb0539112aac9cc0a", registry.GetSnapshotHash(RuleTableVersions.Ps315AnnexE));
        Assert.Equal("eeaef448ab5028a712bdb8234bb62d1f89591df0b2aba508f44bbbe095cf57f4", registry.GetSnapshotHash(RuleTableVersions.HipaaSafeHarbor18));
        var required = new[]
        {
            "0010,0010", "0010,0020", "0010,0030", "0010,1000", "0010,1010",
            "0008,0020", "0008,0030", "0020,000D", "0020,000E", "0008,0018",
        };
        foreach (var tag in required)
        {
            Assert.Contains(ps315.Rules, rule => string.Equals(rule.Tag, tag, StringComparison.OrdinalIgnoreCase));
        }

        var reordered = """
            {"rules":[{"action":"KEEP","tag":"0008,0050"}],"name":"N","version":"v1","safeHarborDeclared":true,"description":"d"}
            """;
        var canonical = """
            {"description":"d","name":"N","rules":[{"action":"KEEP","tag":"0008,0050"}],"safeHarborDeclared":true,"version":"v1"}
            """;
        Assert.Equal(
            RuleSnapshotHasher.ComputeCanonicalHash(reordered),
            RuleSnapshotHasher.ComputeCanonicalHash(canonical));
    }

    [Theory]
    [InlineData("[{\"tag\":\"BAD\",\"action\":\"REMOVE\"}]")]
    [InlineData("[{\"tag\":\"0010,0010\",\"action\":\"DROP\"}]")]
    [InlineData("[{\"tag\":\"0010,0010\",\"vr\":[\"ZZ\"],\"action\":\"REMOVE\"}]")]
    [InlineData("[{\"tag\":\"0010,0010\",\"appliesTo\":[\"bogus\"],\"action\":\"REMOVE\"}]")]
    [InlineData("[{\"tag\":\"0008,0016\",\"action\":\"UID_REMAP\"}]")]
    [InlineData("[{\"tag\":\"0002,0002\",\"action\":\"UID_REMAP\"}]")]
    public void Loader_RejectsInvalidRuleTables(string rules)
    {
        Assert.Throws<RuleTableValidationException>(() => RuleTableLoader.ParseAndValidate(ValidJson(rules)));
    }

    [Fact]
    public void Loader_ValidatesVersionAndMissingResource()
    {
        Assert.Throws<RuleTableValidationException>(() => RuleTableLoader.ParseAndValidate(ValidJson("[{\"tag\":\"0010,0010\",\"action\":\"REMOVE\"}]"), "other.v1"));
        Assert.Throws<RuleTableValidationException>(() => RuleTableLoader.Load("missing.v9"));
        Assert.Throws<RuleTableValidationException>(() => RuleTableLoader.ParseAndValidate("""{"version":"v1","name":"n","rules":[]}"""));
        Assert.Throws<RuleTableValidationException>(() => RuleTableLoader.ParseAndValidate("not json"));
        Assert.Throws<RuleTableValidationException>(() => RuleTableLoader.ParseAndValidate("null"));
        Assert.Throws<RuleTableValidationException>(() => RuleTableLoader.ParseAndValidate("""{"version":"v1","name":"n","rules":[{"tag":"0010,0010"}]}"""));
    }

    [Fact]
    public void Matcher_ResolvesOptionsPrivateTagsAndVrFallbacks()
    {
        var registry = new RuleTableRegistry();
        var table = registry.GetTable(RuleTableVersions.Ps315AnnexE);
        var defaults = new DeidentificationOptionFlags();

        Assert.Equal(TagAction.Remove, RuleTableMatcher.Resolve(table, DicomTag.PatientName, "PN", defaults, "dataset").ParsedAction);
        Assert.Equal(TagAction.Remove, RuleTableMatcher.Resolve(table, DictTag("0010,1020"), "LO", defaults, "dataset").ParsedAction);
        Assert.Equal(TagAction.Keep, RuleTableMatcher.Resolve(table, DictTag("0010,1020"), "LO", new DeidentificationOptionFlags { RetainPatientCharacteristics = true }, "dataset").ParsedAction);
        Assert.Equal(TagAction.Keep, RuleTableMatcher.Resolve(table, DicomTag.Manufacturer, "LO", new DeidentificationOptionFlags { RetainDeviceIdentity = true }, "dataset").ParsedAction);
        Assert.Equal(TagAction.Keep, RuleTableMatcher.Resolve(table, DicomTag.InstitutionName, "LO", new DeidentificationOptionFlags { RetainInstitutionIdentity = true }, "dataset").ParsedAction);
        Assert.Equal(TagAction.Remove, RuleTableMatcher.Resolve(table, new DicomTag(0x0011, 0x1001), "LO", defaults, "dataset").ParsedAction);
        Assert.Equal(TagAction.Remove, RuleTableMatcher.Resolve(table, new DicomTag(0x0011, 0x1001), "LO", new DeidentificationOptionFlags { RetainSafePrivate = true }, "dataset").ParsedAction);

        var privateRules = RuleTableLoader.ParseAndValidate(
            ValidJson("[{\"tag\":\"0011,1001\",\"action\":\"KEEP\",\"option\":\"RetainSafePrivate\"}]"));
        Assert.Equal(TagAction.Keep, RuleTableMatcher.Resolve(privateRules, new DicomTag(0x0011, 0x1001), "LO", new DeidentificationOptionFlags { RetainSafePrivate = true }, "dataset").ParsedAction);
        Assert.Equal(TagAction.Remove, RuleTableMatcher.Resolve(privateRules, new DicomTag(0x0011, 0x1002), "LO", new DeidentificationOptionFlags { RetainSafePrivate = true }, "dataset").ParsedAction);

        Assert.Equal(TagAction.UidRemap, RuleTableMatcher.Resolve(table, DicomTag.SOPInstanceUID, "UI", defaults, "dataset").ParsedAction);
        Assert.Equal(TagAction.DateShift, RuleTableMatcher.Resolve(table, DicomTag.StudyDate, "DA", defaults, "dataset").ParsedAction);
        Assert.Equal(TagAction.AgeGeneralize, RuleTableMatcher.Resolve(table, DicomTag.PatientAge, "AS", defaults, "dataset").ParsedAction);
        Assert.Equal(TagAction.Remove, RuleTableMatcher.Resolve(table, DicomTag.OtherPatientIDsSequence, "SQ", defaults, "dataset").ParsedAction);
        Assert.Equal(TagAction.Keep, RuleTableMatcher.Resolve(table, DicomTag.ReferencedStudySequence, "SQ", defaults, "dataset").ParsedAction);
        Assert.Equal(TagAction.Remove, RuleTableMatcher.Resolve(table, new DicomTag(0x7777, 0x0010), "LO", defaults, "dataset").ParsedAction);
        Assert.Equal("0010,0010", RuleTableMatcher.FormatTag(DicomTag.PatientName));
        Assert.True(RuleTableMatcher.OptionEnabled("CleanDescriptors", new DeidentificationOptionFlags { CleanDescriptors = true }));
        Assert.False(RuleTableMatcher.OptionEnabled("UnknownOption", defaults));
    }

    [Fact]
    public async Task ProfileService_CreatesDefaultVersionsAndValidatesModes()
    {
        var store = new FakeProfileStore();
        var service = new DeidentificationProfileService(store, new RuleTableRegistry());

        var defaultProfile = await service.EnsureDefaultProfileAsync(CancellationToken.None);
        Assert.Equal(DeidentificationProfileService.DefaultProfileName, defaultProfile.Name);
        Assert.Equal(DeidentificationProfileType.StrictSafeHarbor, defaultProfile.ProfileType);
        Assert.Equal(1, defaultProfile.Version);
        Assert.Equal(RuleTableVersions.Ps315AnnexE, defaultProfile.RuleTableVersion);
        Assert.Equal(new RuleTableRegistry().GetSnapshotHash(RuleTableVersions.Ps315AnnexE), defaultProfile.RuleSnapshotHash);
        var again = await service.EnsureDefaultProfileAsync(CancellationToken.None);
        Assert.Equal(defaultProfile.Id, again.Id);

        Assert.Equal(ProfileErrorCodes.ValidationFailed, (await service.CreateAsync(new DeidentificationProfileInput(" ", DeidentificationProfileType.Custom), CancellationToken.None)).ErrorCode);
        Assert.Equal(ProfileErrorCodes.ValidationFailed, (await service.CreateAsync(new DeidentificationProfileInput(new string('a', 33), DeidentificationProfileType.Custom), CancellationToken.None)).ErrorCode);
        Assert.Equal(ProfileErrorCodes.InvalidOptions, (await service.CreateAsync(new DeidentificationProfileInput("strict-opt", DeidentificationProfileType.StrictSafeHarbor, new DeidentificationOptionFlags { RetainSafePrivate = true }), CancellationToken.None)).ErrorCode);
        Assert.Equal(ProfileErrorCodes.InvalidOptions, (await service.CreateAsync(new DeidentificationProfileInput("long-opt", DeidentificationProfileType.LongitudinalShift, new DeidentificationOptionFlags { CleanDescriptors = true }), CancellationToken.None)).ErrorCode);
        Assert.Equal(ProfileErrorCodes.InvalidDateShift, (await service.CreateAsync(new DeidentificationProfileInput("strict-days", DeidentificationProfileType.StrictSafeHarbor, DateShiftDays: 5), CancellationToken.None)).ErrorCode);
        Assert.Equal(ProfileErrorCodes.InvalidDateShift, (await service.CreateAsync(new DeidentificationProfileInput("zero", DeidentificationProfileType.LongitudinalShift, DateShiftDays: 0), CancellationToken.None)).ErrorCode);
        Assert.Equal(ProfileErrorCodes.InvalidDateShift, (await service.CreateAsync(new DeidentificationProfileInput("huge", DeidentificationProfileType.Custom, DateShiftDays: 40000), CancellationToken.None)).ErrorCode);
        Assert.Equal(ProfileErrorCodes.UnknownRuleTable, (await service.CreateAsync(new DeidentificationProfileInput("bad-table", DeidentificationProfileType.Custom, RuleTableVersion: "nope.v1"), CancellationToken.None)).ErrorCode);

        var custom = await service.CreateAsync(
            new DeidentificationProfileInput(
                " custom-one ",
                DeidentificationProfileType.Custom,
                new DeidentificationOptionFlags { RetainLongitudinalTemporalInformation = true, CleanDescriptors = true },
                7,
                RuleTableVersions.HipaaSafeHarbor18),
            CancellationToken.None);
        Assert.True(custom.Success);
        Assert.Equal("custom-one", custom.Profile!.Name);
        Assert.Equal(DeidentificationProfileType.Custom, custom.Profile.ProfileType);
        Assert.Equal(RuleTableVersions.HipaaSafeHarbor18, custom.Profile.RuleTableVersion);
        Assert.Equal(new RuleTableRegistry().GetSnapshotHash(RuleTableVersions.HipaaSafeHarbor18), custom.Profile.RuleSnapshotHash);
        Assert.True(DeidentificationProfileService.DeserializeOptions(custom.Profile.OptionFlags).CleanDescriptors);
        Assert.Equal("CustomProfile", custom.Profile.BasicProfile);

        var versioned = await service.CreateAsync(new DeidentificationProfileInput("custom-one", DeidentificationProfileType.Custom), CancellationToken.None);
        Assert.True(versioned.Success);
        Assert.Equal(2, versioned.Profile!.Version);

        var longitudinal = await service.CreateAsync(new DeidentificationProfileInput("long", DeidentificationProfileType.LongitudinalShift), CancellationToken.None);
        Assert.True(longitudinal.Success);
        Assert.Equal("LongitudinalTemporalInformationModified", longitudinal.Profile!.BasicProfile);

        var explicitBasic = await service.CreateAsync(new DeidentificationProfileInput("explicit", DeidentificationProfileType.Custom, BasicProfile: " MyBasic "), CancellationToken.None);
        Assert.Equal("MyBasic", explicitBasic.Profile!.BasicProfile);
        Assert.Equal(5, (await service.ListAsync(CancellationToken.None)).Count);
        Assert.NotNull(await service.GetAsync(defaultProfile.Id, CancellationToken.None));
        Assert.False(DeidentificationProfileService.DeserializeOptions("{bad json").AnyEnabled());
        Assert.False(DeidentificationProfileService.DeserializeOptions("").AnyEnabled());

        var registry = new RuleTableRegistry();
        var resolved = DeidentificationProfileResolver.Resolve(defaultProfile, registry);
        Assert.False(resolved.IsLongitudinal);
        Assert.Contains(DeidentificationProfileService.DefaultProfileName, resolved.MethodDescription, StringComparison.Ordinal);
        Assert.Contains("v1", resolved.MethodDescription, StringComparison.Ordinal);
        var longitudinalDef = new DeidentificationProfileDefinition(
            Guid.NewGuid(),
            "long-resolved",
            DeidentificationProfileType.LongitudinalShift,
            "LongitudinalTemporalInformationModified",
            "{}",
            7,
            RuleTableVersions.Default,
            registry.GetSnapshotHash(RuleTableVersions.Default),
            1,
            DateTimeOffset.UtcNow);
        Assert.True(DeidentificationProfileResolver.Resolve(longitudinalDef, registry).IsLongitudinal);
        var tampered = defaultProfile with { RuleSnapshotHash = new string('0', 64) };
        Assert.Throws<RuleTableValidationException>(() => DeidentificationProfileResolver.Resolve(tampered, registry));
    }

    private static DicomTag DictTag(string formatted)
    {
        var parts = formatted.Split(',');
        return new DicomTag(
            Convert.ToUInt16(parts[0], 16),
            Convert.ToUInt16(parts[1], 16));
    }
}

internal sealed class FakeProfileStore : IDeidentificationProfileStore
{
    private readonly List<DeidentificationProfileDefinition> _items = [];

    public Task<IReadOnlyList<DeidentificationProfileDefinition>> ListAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<DeidentificationProfileDefinition>>(
            _items.OrderByDescending(item => item.CreatedAt).ToArray());

    public Task<DeidentificationProfileDefinition?> GetAsync(Guid id, CancellationToken cancellationToken)
        => Task.FromResult(_items.FirstOrDefault(item => item.Id == id));

    public Task<DeidentificationProfileDefinition?> GetLatestByNameAsync(string name, CancellationToken cancellationToken)
        => Task.FromResult(_items
            .Where(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(item => item.Version)
            .FirstOrDefault());

    public Task<DeidentificationProfileDefinition> CreateVersionAsync(
        DeidentificationProfileDraft draft,
        CancellationToken cancellationToken)
    {
        var version = _items
            .Where(item => string.Equals(item.Name, draft.Name, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Version)
            .DefaultIfEmpty(0)
            .Max() + 1;
        var entity = new DeidentificationProfileDefinition(
            Guid.NewGuid(),
            draft.Name,
            draft.ProfileType,
            draft.BasicProfile,
            draft.OptionFlags,
            draft.DateShiftDays,
            draft.RuleTableVersion,
            draft.RuleSnapshotHash,
            version,
            DateTimeOffset.UtcNow);
        _items.Add(entity);
        return Task.FromResult(entity);
    }
}
