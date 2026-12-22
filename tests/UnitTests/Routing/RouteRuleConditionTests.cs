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

    [Fact]
    public void TryValidate_NormalizesAndTrimsSupportedFields()
    {
        var valid = RouteRuleCondition.TryValidate(
            "{\"sourceAeTitle\":\" SCU \",\"sopClassUid\":\" 1.2.3 \",\"modality\":\" CT \",\"studyDescription\":\" Head \",\"default\":false}",
            out var condition,
            out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal("SCU", condition.SourceAeTitle);
        Assert.Equal("1.2.3", condition.SopClassUid);
        Assert.Equal("CT", condition.Modality);
        Assert.Equal("Head", condition.StudyDescription);
        Assert.False(condition.IsDefault);
    }

    [Fact]
    public void TryValidate_AllowsDefaultOnlyRule()
    {
        var valid = RouteRuleCondition.TryValidate("{\"default\":true}", out var condition, out var errors);

        Assert.True(valid);
        Assert.Empty(errors);
        Assert.True(condition.IsDefault);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("not-json")]
    [InlineData("[1,2]")]
    [InlineData("{}")]
    [InlineData("{\"unknown\":\"x\"}")]
    [InlineData("{\"modality\":42}")]
    [InlineData("{\"default\":\"true\"}")]
    [InlineData("{\"modality\":\"CT\",\"default\":true}")]
    [InlineData("{\"modality\":\"   \"}")]
    public void TryValidate_RejectsInvalidConditions(string? json)
    {
        var valid = RouteRuleCondition.TryValidate(json, out _, out var errors);

        Assert.False(valid);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void ToCanonicalJson_OrdersFieldsAndOmitsNulls()
    {
        var condition = new RouteRuleCondition("SCU", null, "CT", null, false);

        Assert.Equal("{\"modality\":\"CT\",\"sourceAeTitle\":\"SCU\"}", condition.ToCanonicalJson());

        var defaultCondition = new RouteRuleCondition(null, null, null, null, true);
        Assert.Equal("{\"default\":true}", defaultCondition.ToCanonicalJson());
    }

    [Fact]
    public void ComputeSnapshotHash_IsStableAcrossFieldOrderAndWhitespace()
    {
        Assert.True(RouteRuleCondition.TryValidate(
            "{\"sourceAeTitle\":\"SCU\",\"modality\":\"CT\"}",
            out var first,
            out _));
        Assert.True(RouteRuleCondition.TryValidate(
            "{ \"modality\" : \" CT \" , \"sourceAeTitle\" : \"SCU\" }",
            out var second,
            out _));
        Assert.True(RouteRuleCondition.TryValidate("{\"modality\":\"MR\"}", out var different, out _));

        var firstHash = first.ComputeSnapshotHash();
        Assert.Equal(firstHash, second.ComputeSnapshotHash());
        Assert.Equal(64, firstHash.Length);
        Assert.NotEqual(firstHash, different.ComputeSnapshotHash());
    }
}
