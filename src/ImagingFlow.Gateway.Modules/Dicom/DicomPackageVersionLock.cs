using FellowOakDicom;
using FellowOakDicom.Imaging.NativeCodec;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Locks the fo-dicom and fo-dicom.Codecs versions used by the gateway.
/// </summary>
public static class DicomPackageVersionLock
{
    public const string FoDicomVersion = "5.2.6";
    public const string FoDicomCodecsVersion = "6.1.3";

    public static IReadOnlyList<string> ValidateLoadedAssemblies()
        => ValidateVersions(
            typeof(DicomFile).Assembly.GetName().Version,
            typeof(NativeTranscoderManager).Assembly.GetName().Version);

    public static IReadOnlyList<string> ValidateVersions(Version? foDicomVersion, Version? codecsVersion)
    {
        var errors = new List<string>();

        if (!Matches(foDicomVersion, 5, 2, 6))
        {
            errors.Add($"Expected fo-dicom {FoDicomVersion}, loaded {foDicomVersion}.");
        }

        if (!Matches(codecsVersion, 6, 1, 3))
        {
            errors.Add($"Expected fo-dicom.Codecs {FoDicomCodecsVersion}, loaded {codecsVersion}.");
        }

        return errors;
    }

    private static bool Matches(Version? version, int major, int minor, int build) =>
        version is not null
        && version.Major == major
        && version.Minor == minor
        && version.Build == build;
}
