using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Core;

public sealed class NodeValidationRulesTests
{
    private static DicomNodeRegistration ValidRegistration() => new()
    {
        Name = "PACS Primary",
        AeTitle = "PACS_PRIMARY",
        Host = "pacs.example.test",
        Port = 11112,
        Role = DicomNodeRole.Remote,
        Enabled = true,
    };

    [Fact]
    public void Validate_ReturnsNoErrors_ForValidRemoteNode()
    {
        var errors = NodeValidationRules.Validate(ValidRegistration());

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_ReturnsNoErrors_ForValidLocalNodeWithoutHost()
    {
        var registration = ValidRegistration() with
        {
            Name = "Local Gateway",
            AeTitle = "IMAGINGFLOW",
            Host = null,
            Port = 11112,
            Role = DicomNodeRole.Local,
        };

        var errors = NodeValidationRules.Validate(registration);

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_ThrowsForNullRegistration()
    {
        Assert.Throws<ArgumentNullException>(() => NodeValidationRules.Validate((DicomNodeRegistration)null!));
        Assert.Throws<ArgumentNullException>(() => NodeValidationRules.Validate((DicomNodeUpdate)null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_RejectsBlankName(string? name)
    {
        var errors = NodeValidationRules.Validate(ValidRegistration() with { Name = name! });

        Assert.Contains(errors, error => error.Contains("Name", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RejectsNameLongerThan200Characters()
    {
        var errors = NodeValidationRules.Validate(ValidRegistration() with { Name = new string('a', 201) });

        Assert.Contains(errors, error => error.Contains("200", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_RejectsBlankAeTitle(string? aeTitle)
    {
        var errors = NodeValidationRules.Validate(ValidRegistration() with { AeTitle = aeTitle! });

        Assert.Contains(errors, error => error.Contains("AeTitle", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RejectsAeTitleLongerThan16Characters()
    {
        var errors = NodeValidationRules.Validate(ValidRegistration() with { AeTitle = "SEVENTEEN_CHARS_!" });

        Assert.Contains(errors, error => error.Contains("16", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("BAD/AE")]
    [InlineData("BAD@AE")]
    [InlineData("BAD#AE")]
    [InlineData("BAD\tAE")]
    public void Validate_RejectsAeTitleWithInvalidCharacters(string aeTitle)
    {
        var errors = NodeValidationRules.Validate(ValidRegistration() with { AeTitle = aeTitle });

        Assert.Contains(errors, error => error.Contains("invalid characters", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void Validate_RejectsPortOutOfRange(int port)
    {
        var errors = NodeValidationRules.Validate(ValidRegistration() with { Port = port });

        Assert.Contains(errors, error => error.Contains("Port", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(65535)]
    public void Validate_AcceptsBoundaryPorts(int port)
    {
        var errors = NodeValidationRules.Validate(ValidRegistration() with { Port = port });

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_RejectsRemoteNodeWithoutHost()
    {
        var errors = NodeValidationRules.Validate(ValidRegistration() with { Host = null });

        Assert.Contains(errors, error => error.Contains("Host is required", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://pacs.example.test")]
    [InlineData("pacs.example.test/path")]
    [InlineData("pacs example")]
    [InlineData("-bad.example.test")]
    [InlineData("bad-.example.test")]
    [InlineData(".bad.example.test")]
    [InlineData("bad..example.test")]
    public void Validate_RejectsInvalidHost(string host)
    {
        var errors = NodeValidationRules.Validate(ValidRegistration() with { Host = host });

        Assert.Contains(errors, error => error.Contains("Host", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("pacs-01.example.test")]
    [InlineData("localhost")]
    public void Validate_AcceptsValidHosts(string host)
    {
        var errors = NodeValidationRules.Validate(ValidRegistration() with { Host = host });

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_RejectsHostLongerThan255Characters()
    {
        var host = string.Join('.', Enumerable.Repeat("a", 130));

        var errors = NodeValidationRules.Validate(ValidRegistration() with { Host = host });

        Assert.Contains(errors, error => error.Contains("255", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RejectsUndefinedRole()
    {
        var errors = NodeValidationRules.Validate(ValidRegistration() with { Role = (DicomNodeRole)99 });

        Assert.Contains(errors, error => error.Contains("Role", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Update_ReturnsNoErrors_ForValidUpdate()
    {
        var update = new DicomNodeUpdate
        {
            Name = "Updated",
            AeTitle = "UPDATED_AE",
            Host = "10.0.0.5",
            Port = 104,
            Role = DicomNodeRole.Remote,
            Enabled = false,
        };

        var errors = NodeValidationRules.Validate(update);

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_Update_ReportsAllErrors()
    {
        var update = new DicomNodeUpdate
        {
            Name = " ",
            AeTitle = " ",
            Host = "bad host",
            Port = 0,
            Role = (DicomNodeRole)42,
        };

        var errors = NodeValidationRules.Validate(update);

        Assert.Equal(5, errors.Count);
    }

    [Theory]
    [InlineData("IMAGINGFLOW")]
    [InlineData("PACS_01")]
    [InlineData("AE-TITLE.1")]
    [InlineData("A")]
    public void IsValidAeTitle_AcceptsValidValues(string aeTitle)
    {
        Assert.True(NodeValidationRules.IsValidAeTitle(aeTitle));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("SEVENTEEN_CHARS_!")]
    [InlineData("BAD/AE")]
    public void IsValidAeTitle_RejectsInvalidValues(string? aeTitle)
    {
        Assert.False(NodeValidationRules.IsValidAeTitle(aeTitle));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://host")]
    [InlineData("host/path")]
    [InlineData("host\\path")]
    [InlineData("host name")]
    [InlineData("host..name")]
    [InlineData("-host")]
    [InlineData("host-")]
    public void IsValidHost_RejectsInvalidValues(string? host)
    {
        Assert.False(NodeValidationRules.IsValidHost(host));
    }
}
