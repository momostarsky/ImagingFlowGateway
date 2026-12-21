using System.Text.Json;
using ImagingFlow.Gateway.Routing;

namespace ImagingFlow.Gateway.UnitTests.Routing;

public sealed class RouteRuleConditionTests
{
    [Fact]
    public void Parse_ReturnsEmptyCondition_ForBlankJson()
    {
        var condition = RouteRuleCondition.Parse(" ");

        Assert.Null(condition.SourceAeTitle);
        Assert.Null(condition.SopClassUid);
        Assert.Null(condition.Modality);
        Assert.Null(condition.StudyDescription);
        Assert.False(condition.IsDefault);
    }

    [Fact]
    public void Parse_ReadsAllSupportedFields()
    {
        var condition = RouteRuleCondition.Parse(
            "{\"sourceAeTitle\":\"SCU\",\"sopClassUid\":\"1.2.3\",\"modality\":\"CT\",\"studyDescription\":\"Head\",\"default\":true}");

        Assert.Equal("SCU", condition.SourceAeTitle);
        Assert.Equal("1.2.3", condition.SopClassUid);
        Assert.Equal("CT", condition.Modality);
        Assert.Equal("Head", condition.StudyDescription);
        Assert.True(condition.IsDefault);
    }

    [Fact]
    public void Parse_HandlesNullAndNonStringValues()
    {
        var condition = RouteRuleCondition.Parse(
            "{\"sourceAeTitle\":null,\"modality\":42,\"default\":\"true\"}");

        Assert.Null(condition.SourceAeTitle);
        Assert.Equal("42", condition.Modality);
        Assert.True(condition.IsDefault);
    }

    [Fact]
    public void Parse_HandlesFalseDefaultValues()
    {
        var condition = RouteRuleCondition.Parse("{\"default\":false}");

        Assert.False(condition.IsDefault);
    }

    [Fact]
    public void Parse_HandlesNonBooleanDefaultValues()
    {
        Assert.False(RouteRuleCondition.Parse("{\"default\":123}").IsDefault);
        Assert.False(RouteRuleCondition.Parse("{\"default\":\"not-a-bool\"}").IsDefault);
        Assert.False(RouteRuleCondition.Parse("{\"default\":null}").IsDefault);
    }

    [Fact]
    public void Parse_DefaultsToFalse_WhenDefaultPropertyMissing()
    {
        var condition = RouteRuleCondition.Parse("{\"modality\":\"CT\"}");

        Assert.False(condition.IsDefault);
        Assert.Equal("CT", condition.Modality);
    }

    [Fact]
    public void Parse_Throws_ForNonObjectJson()
    {
        Assert.Throws<JsonException>(() => RouteRuleCondition.Parse("[1,2]"));
    }
}
