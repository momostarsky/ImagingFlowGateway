using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Routing;

namespace ImagingFlow.Gateway.UnitTests.Routing;

public sealed class RouteMatcherTests
{
    private static readonly CStoreMetadata Metadata = new(
        "1.2.3.4",
        "1.2.840.10008.5.1.4.1.1.7",
        "1.2.3",
        "1.2.3.1",
        "CT",
        "Head",
        "1.2.840.10008.1.2.1",
        "SCU");

    [Fact]
    public void Matches_ReturnsTrue_ForDefaultRule()
    {
        var condition = new RouteRuleCondition(null, null, null, null, true);

        Assert.True(RouteMatcher.Matches(condition, Metadata));
    }

    [Fact]
    public void Matches_ReturnsFalse_WhenNoConditionsSet()
    {
        var condition = new RouteRuleCondition(null, null, null, null, false);

        Assert.False(RouteMatcher.Matches(condition, Metadata));
    }

    [Fact]
    public void Matches_IsCaseInsensitive_ForSourceAeTitleAndModality()
    {
        var condition = new RouteRuleCondition("scu", null, "ct", null, false);

        Assert.True(RouteMatcher.Matches(condition, Metadata));
    }

    [Fact]
    public void Matches_RequiresExactSopClassUid()
    {
        var matching = new RouteRuleCondition(null, "1.2.840.10008.5.1.4.1.1.7", null, null, false);
        var nonMatching = new RouteRuleCondition(null, "1.2.840.10008.5.1.4.1.1.2", null, null, false);

        Assert.True(RouteMatcher.Matches(matching, Metadata));
        Assert.False(RouteMatcher.Matches(nonMatching, Metadata));
    }

    [Fact]
    public void Matches_ReturnsFalse_WhenAnyConditionDiffers()
    {
        var condition = new RouteRuleCondition("SCU", null, "MR", null, false);

        Assert.False(RouteMatcher.Matches(condition, Metadata));
    }

    [Fact]
    public void Matches_ReturnsFalse_WhenStudyDescriptionMissingOnMetadata()
    {
        var condition = new RouteRuleCondition(null, null, null, "Head", false);
        var metadata = Metadata with { StudyDescription = null };

        Assert.False(RouteMatcher.Matches(condition, metadata));
    }

    [Fact]
    public void Matches_ReturnsFalse_WhenSourceAeTitleDiffers()
    {
        var condition = new RouteRuleCondition("OTHER_SCU", null, null, null, false);

        Assert.False(RouteMatcher.Matches(condition, Metadata));
    }

    [Fact]
    public void Matches_ReturnsFalse_WhenMetadataSourceAeTitleMissing()
    {
        var condition = new RouteRuleCondition("SCU", null, null, null, false);
        var metadata = Metadata with { SourceAeTitle = null };

        Assert.False(RouteMatcher.Matches(condition, metadata));
    }

    [Fact]
    public void Matches_ReturnsFalse_WhenMetadataModalityMissing()
    {
        var condition = new RouteRuleCondition(null, null, "CT", null, false);
        var metadata = Metadata with { Modality = null };

        Assert.False(RouteMatcher.Matches(condition, metadata));
    }

    [Fact]
    public void Matches_ReturnsTrue_WhenStudyDescriptionMatches()
    {
        var condition = new RouteRuleCondition(null, null, null, "head", false);

        Assert.True(RouteMatcher.Matches(condition, Metadata));
    }

    [Fact]
    public void Matches_ReturnsFalse_WhenStudyDescriptionDiffers()
    {
        var condition = new RouteRuleCondition(null, null, null, "Chest", false);

        Assert.False(RouteMatcher.Matches(condition, Metadata));
    }

    [Fact]
    public void Matches_RequiresSopClassUidToBeCaseInsensitive()
    {
        var condition = new RouteRuleCondition(null, "1.2.840.10008.5.1.4.1.1.7", null, null, false);
        var metadata = Metadata with { SopClassUid = " 1.2.840.10008.5.1.4.1.1.7 " };

        Assert.True(RouteMatcher.Matches(condition, metadata));
    }

    [Fact]
    public void Matches_CombinesAllConditions()
    {
        var condition = new RouteRuleCondition("scu", "1.2.840.10008.5.1.4.1.1.7", "ct", "head", false);

        Assert.True(RouteMatcher.Matches(condition, Metadata));
    }

    [Fact]
    public void Matches_IgnoresFieldsNotDeclaredInCondition()
    {
        var condition = new RouteRuleCondition(null, null, "CT", null, false);
        var metadata = Metadata with { SourceAeTitle = null, StudyDescription = null };

        Assert.True(RouteMatcher.Matches(condition, metadata));
    }

    [Fact]
    public void Matches_ReturnsFalse_WhenSopClassUidMissingOnMetadata()
    {
        var condition = new RouteRuleCondition(null, "1.2.840.10008.5.1.4.1.1.7", null, null, false);
        var metadata = Metadata with { SopClassUid = null! };

        Assert.False(RouteMatcher.Matches(condition, metadata));
    }

    [Fact]
    public void Matches_Throws_ForNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => RouteMatcher.Matches(null!, Metadata));
        Assert.Throws<ArgumentNullException>(() => RouteMatcher.Matches(new RouteRuleCondition(null, null, null, null, true), null!));
    }
}
