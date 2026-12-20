using System.Security.Cryptography;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.IO.Buffer;

namespace ImagingFlow.Gateway.Dicom;

/// <summary>
/// Parameters for a deterministic synthetic DICOM fixture. All values are synthetic and contain no PHI.
/// </summary>
public sealed class SyntheticDicomFixtureSpec
{
    public string FixtureKey { get; init; } = SyntheticDicomFixtureGenerator.DefaultFixtureKey;

    public ushort Width { get; init; } = 64;

    public ushort Height { get; init; } = 64;

    public DicomTransferSyntax TransferSyntax { get; init; } = DicomTransferSyntax.ExplicitVRLittleEndian;
}

/// <summary>
/// Generates deterministic synthetic DICOM datasets and files for tests and local verification.
/// </summary>
public static class SyntheticDicomFixtureGenerator
{
    public const string DefaultFixtureKey = "synthetic-secondary-capture-64x64";
    public const string SyntheticUidRootPrefix = "2.25.";
    public const string SyntheticPatientName = "SYNTHETIC^TEST";
    public const string SyntheticPatientId = "SYN-0001";
    public const string SyntheticAccessionNumber = "SYN-ACC-0001";
    public const string SyntheticSourceApplicationEntityTitle = "SYNTHETIC_SCU";
    public const string SyntheticImplementationVersionName = "IFGW_SYNTH_1";

    public static DicomDataset CreateDataset(SyntheticDicomFixtureSpec? spec = null)
    {
        spec ??= new SyntheticDicomFixtureSpec();
        ValidateSpec(spec);

        var uids = CreateUids(spec.FixtureKey);
        var dataset = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian);
        dataset.Add(DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage);
        dataset.Add(DicomTag.SOPInstanceUID, uids.Instance);
        dataset.Add(DicomTag.StudyInstanceUID, uids.Study);
        dataset.Add(DicomTag.SeriesInstanceUID, uids.Series);
        dataset.Add(DicomTag.PatientName, SyntheticPatientName);
        dataset.Add(DicomTag.PatientID, SyntheticPatientId);
        dataset.Add(DicomTag.PatientBirthDate, "19700101");
        dataset.Add(DicomTag.PatientSex, "O");
        dataset.Add(DicomTag.StudyDate, "20260101");
        dataset.Add(DicomTag.StudyTime, "120000");
        dataset.Add(DicomTag.AccessionNumber, SyntheticAccessionNumber);
        dataset.Add(DicomTag.Modality, "OT");
        dataset.Add(DicomTag.Manufacturer, "ImagingFlow Synthetic");
        dataset.Add(DicomTag.StudyDescription, "Synthetic Fixture");
        dataset.Add(DicomTag.SeriesDescription, "Synthetic Fixture");
        dataset.Add(DicomTag.SeriesNumber, 1);
        dataset.Add(DicomTag.InstanceNumber, 1);
        dataset.Add(DicomTag.Rows, spec.Height);
        dataset.Add(DicomTag.Columns, spec.Width);
        dataset.Add(DicomTag.BitsAllocated, (ushort)8);
        dataset.Add(DicomTag.BitsStored, (ushort)8);
        dataset.Add(DicomTag.HighBit, (ushort)7);
        dataset.Add(DicomTag.PixelRepresentation, (ushort)0);
        dataset.Add(DicomTag.SamplesPerPixel, (ushort)1);
        dataset.Add(DicomTag.PhotometricInterpretation, "MONOCHROME2");

        var pixelData = CreatePixelData(spec.Width, spec.Height);
        DicomPixelData.Create(dataset, true).AddFrame(new MemoryByteBuffer(pixelData));

        return dataset;
    }

    public static DicomFile CreateFile(SyntheticDicomFixtureSpec? spec = null)
    {
        spec ??= new SyntheticDicomFixtureSpec();
        ValidateSpec(spec);

        DicomRuntime.EnsureInitialized();

        var dataset = CreateDataset(spec);
        var file = new DicomFile(dataset);
        if (spec.TransferSyntax != DicomTransferSyntax.ExplicitVRLittleEndian)
        {
            file = file.Clone(spec.TransferSyntax);
        }

        ApplyFileMeta(file, spec);
        return file;
    }

    public static void Save(SyntheticDicomFixtureSpec? spec, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var file = CreateFile(spec);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        file.Save(path);
    }

    public static byte[] CreatePixelData(ushort width, ushort height)
    {
        if (width == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be greater than zero.");
        }

        if (height == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "Height must be greater than zero.");
        }

        var length = checked((int)width * height);
        var pixels = new byte[length];
        for (var index = 0; index < pixels.Length; index++)
        {
            pixels[index] = (byte)((index * 37 + 11) % 256);
        }

        return pixels;
    }

    public static string CreateRoot(string fixtureKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixtureKey);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(fixtureKey));
        var value = 0UL;
        for (var index = 0; index < 8; index++)
        {
            value = (value << 8) | hash[index];
        }

        return $"{SyntheticUidRootPrefix}{value}";
    }

    public static (string Study, string Series, string Instance) CreateUids(string fixtureKey)
    {
        var root = CreateRoot(fixtureKey);
        var study = $"{root}.1";
        var series = $"{study}.1";
        var instance = $"{series}.1";
        return (study, series, instance);
    }

    private static void ApplyFileMeta(DicomFile file, SyntheticDicomFixtureSpec spec)
    {
        var root = CreateRoot(spec.FixtureKey);
        var meta = file.FileMetaInfo;
        meta.MediaStorageSOPClassUID = DicomUID.SecondaryCaptureImageStorage;
        meta.MediaStorageSOPInstanceUID = DicomUID.Parse(
            file.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID));
        meta.TransferSyntax = spec.TransferSyntax;
        meta.ImplementationClassUID = DicomUID.Parse($"{root}.0");
        meta.ImplementationVersionName = SyntheticImplementationVersionName;
        meta.SourceApplicationEntityTitle = SyntheticSourceApplicationEntityTitle;
    }

    private static void ValidateSpec(SyntheticDicomFixtureSpec spec)
    {
        if (string.IsNullOrWhiteSpace(spec.FixtureKey))
        {
            throw new ArgumentException("FixtureKey must not be empty.", nameof(spec));
        }

        if (spec.Width == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Width must be greater than zero.");
        }

        if (spec.Height == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Height must be greater than zero.");
        }
    }
}
