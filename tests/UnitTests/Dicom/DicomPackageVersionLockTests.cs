using System.Xml.Linq;
using ImagingFlow.Gateway.Dicom;
using ImagingFlow.Gateway.UnitTests.Architecture;

namespace ImagingFlow.Gateway.UnitTests.Dicom;

public sealed class DicomPackageVersionLockTests
{
    [Fact]
    public void ValidateLoadedAssemblies_ReturnsNoErrors()
    {
        var errors = DicomPackageVersionLock.ValidateLoadedAssemblies();

        Assert.Empty(errors);
    }

    [Fact]
    public void ValidateVersions_ReturnsNoErrors_ForExpectedVersions()
    {
        var errors = DicomPackageVersionLock.ValidateVersions(new Version(5, 2, 6), new Version(6, 1, 3));

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("5.2.5", "6.1.3")]
    [InlineData("5.3.6", "6.1.3")]
    [InlineData("5.2.7", "6.1.3")]
    [InlineData("5.2.6", "6.1.2")]
    [InlineData("5.2.6", "6.2.3")]
    [InlineData("5.2.6", "6.1.4")]
    public void ValidateVersions_ReportsMismatches(string? foDicomVersion, string? codecsVersion)
    {
        var errors = DicomPackageVersionLock.ValidateVersions(
            foDicomVersion is null ? null : Version.Parse(foDicomVersion),
            codecsVersion is null ? null : Version.Parse(codecsVersion));

        Assert.NotEmpty(errors);
        if (foDicomVersion != "5.2.6")
        {
            Assert.Contains(errors, error => error.Contains("fo-dicom 5.2.6", StringComparison.Ordinal));
        }

        if (codecsVersion != "6.1.3")
        {
            Assert.Contains(errors, error => error.Contains("fo-dicom.Codecs 6.1.3", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void PackageVersions_MatchCentralPackageManagement()
    {
        var packagesPath = Path.Combine(RepositoryLayout.Root, "Directory.Packages.props");
        var document = XDocument.Load(packagesPath);
        var versions = document
            .Descendants("PackageVersion")
            .Where(element => element.Attribute("Include") is not null)
            .ToDictionary(
                element => element.Attribute("Include")!.Value,
                element => element.Attribute("Version")?.Value,
                StringComparer.Ordinal);

        Assert.Equal(DicomPackageVersionLock.FoDicomVersion, versions["fo-dicom"]);
        Assert.Equal(DicomPackageVersionLock.FoDicomCodecsVersion, versions["fo-dicom.Codecs"]);
    }

    [Fact]
    public void DicomModule_ReferencesLockedPackages()
    {
        var projectPath = RepositoryLayout.ModuleProjectPath("Dicom");
        var document = XDocument.Load(projectPath);
        var packageReferences = document
            .Descendants("PackageReference")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("fo-dicom", packageReferences);
        Assert.Contains("fo-dicom.Codecs", packageReferences);
    }
}
