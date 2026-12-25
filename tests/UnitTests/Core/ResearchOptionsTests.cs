using ImagingFlow.Gateway.Core.Configuration;

namespace ImagingFlow.Gateway.UnitTests.Core;

public sealed class ResearchOptionsTests
{
    [Fact]
    public void Validate_AcceptsDefaultsAndRejectsEveryInvalidField()
    {
        Assert.Empty(ResearchOptionsValidator.Validate(new ResearchOptions()));
        Assert.Throws<ArgumentNullException>(() => ResearchOptionsValidator.Validate(null!));

        var invalid = new ResearchOptions
        {
            MaxQueryObjects = 0,
            MaxQueryBytes = 0,
            ExportCleanupRetentionDays = 0,
            ExportRelativePath = "/abs/export",
            MappingAccessRoles = [],
        };
        var errors = ResearchOptionsValidator.Validate(invalid);
        Assert.Equal(5, errors.Count);
        Assert.Contains(errors, error => error.Contains("MaxQueryObjects", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("MaxQueryBytes", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("ExportCleanupRetentionDays", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("ExportRelativePath", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("MappingAccessRoles", StringComparison.Ordinal));

        Assert.Contains(
            ResearchOptionsValidator.Validate(new ResearchOptions { ExportRelativePath = " " }),
            error => error.Contains("ExportRelativePath", StringComparison.Ordinal));
        Assert.Contains(
            ResearchOptionsValidator.Validate(new ResearchOptions { ExportRelativePath = "export/../escape" }),
            error => error.Contains("ExportRelativePath", StringComparison.Ordinal));
    }

    [Fact]
    public void Defaults_ReflectFailClosedConfiguration()
    {
        var options = new ResearchOptions();
        Assert.Equal("", options.MappingKeyPath);
        Assert.Equal("export", options.ExportRelativePath);
        Assert.False(options.ExportCleanupEnabled);
        Assert.False(options.ReidentificationEnabled);
        Assert.True(options.BurnedInOverrideEnabled);
        Assert.Equal(["admin"], options.MappingAccessRoles);
    }
}
