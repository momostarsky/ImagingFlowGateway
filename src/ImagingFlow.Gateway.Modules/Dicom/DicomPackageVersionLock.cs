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
    {
        var errors = new List<string>();

        var foDicomVersion = typeof(DicomFile).Assembly.GetName().Version;
        if (!Matches(foDicomVersion, 5, 2, 6))
        {
            errors.Add($"Expected fo-dicom {FoDicomVersion}, loaded {foDicomVersion}.");
        }

        var codecsVersion = typeof(NativeTranscoderManager).Assembly.GetName().Version;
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
