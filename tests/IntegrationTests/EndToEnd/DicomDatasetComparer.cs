using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using FellowOakDicom;

namespace ImagingFlow.Gateway.IntegrationTests.EndToEnd;

/// <summary>
/// Compares DICOM dataset content (excluding File Meta Group 0002) and computes a canonical dataset hash.
/// </summary>
internal static class DicomDatasetComparer
{
    public static string ComputeCanonicalHash(DicomFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendDataset(hash, file.Dataset);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static IReadOnlyList<string> Compare(DicomFile expected, DicomFile actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        var differences = new List<string>();
        CompareDatasets(expected.Dataset, actual.Dataset, "Dataset", differences);
        return differences;
    }

    private static void AppendDataset(IncrementalHash hash, DicomDataset dataset)
    {
        var items = dataset
            .OrderBy(item => item.Tag.Group)
            .ThenBy(item => item.Tag.Element)
            .ToList();

        AppendUInt16(hash, (ushort)items.Count);
        foreach (var item in items)
        {
            AppendUInt16(hash, item.Tag.Group);
            AppendUInt16(hash, item.Tag.Element);
            AppendAscii(hash, item.ValueRepresentation.Code);
            AppendItemValue(hash, item);
        }
    }

    private static void AppendItemValue(IncrementalHash hash, DicomItem item)
    {
        switch (item)
        {
            case DicomElement element:
                AppendBytes(hash, element.Buffer.Data);
                break;
            case DicomSequence sequence:
                AppendUInt16(hash, (ushort)sequence.Items.Count);
                foreach (var dataset in sequence.Items)
                {
                    AppendDataset(hash, dataset);
                }

                break;
            case DicomFragmentSequence fragments:
                AppendUInt16(hash, (ushort)fragments.OffsetTable.Count);
                foreach (var offset in fragments.OffsetTable)
                {
                    AppendUInt32(hash, offset);
                }

                AppendUInt16(hash, (ushort)fragments.Fragments.Count);
                foreach (var fragment in fragments.Fragments)
                {
                    AppendBytes(hash, fragment.Data);
                }

                break;
            default:
                throw new NotSupportedException($"Unsupported DICOM item type: {item.GetType().FullName}");
        }
    }

    private static void CompareDatasets(
        DicomDataset expected,
        DicomDataset actual,
        string path,
        List<string> differences)
    {
        var expectedItems = expected
            .OrderBy(item => item.Tag.Group)
            .ThenBy(item => item.Tag.Element)
            .ToList();
        var actualItems = actual
            .OrderBy(item => item.Tag.Group)
            .ThenBy(item => item.Tag.Element)
            .ToList();

        if (expectedItems.Count != actualItems.Count)
        {
            differences.Add($"{path}: item count differs (expected {expectedItems.Count}, actual {actualItems.Count}).");
        }

        var actualByTag = actualItems.ToDictionary(item => item.Tag);
        foreach (var expectedItem in expectedItems)
        {
            if (!actualByTag.TryGetValue(expectedItem.Tag, out var actualItem))
            {
                differences.Add($"{path}: missing tag {expectedItem.Tag}.");
                continue;
            }

            if (!string.Equals(
                    expectedItem.ValueRepresentation.Code,
                    actualItem.ValueRepresentation.Code,
                    StringComparison.Ordinal))
            {
                differences.Add(
                    $"{path}: tag {expectedItem.Tag} VR differs (expected {expectedItem.ValueRepresentation.Code}, actual {actualItem.ValueRepresentation.Code}).");
                continue;
            }

            CompareItemValues(expectedItem, actualItem, $"{path}/{expectedItem.Tag}", differences);
        }
    }

    private static void CompareItemValues(
        DicomItem expected,
        DicomItem actual,
        string path,
        List<string> differences)
    {
        switch (expected)
        {
            case DicomElement expectedElement when actual is DicomElement actualElement:
                if (!expectedElement.Buffer.Data.AsSpan().SequenceEqual(actualElement.Buffer.Data))
                {
                    differences.Add(
                        $"{path}: value bytes differ (expected {expectedElement.Buffer.Data.Length} bytes, actual {actualElement.Buffer.Data.Length} bytes).");
                }

                break;
            case DicomSequence expectedSequence when actual is DicomSequence actualSequence:
                if (expectedSequence.Items.Count != actualSequence.Items.Count)
                {
                    differences.Add(
                        $"{path}: sequence item count differs (expected {expectedSequence.Items.Count}, actual {actualSequence.Items.Count}).");
                    break;
                }

                for (var index = 0; index < expectedSequence.Items.Count; index++)
                {
                    CompareDatasets(
                        expectedSequence.Items[index],
                        actualSequence.Items[index],
                        $"{path}[{index}]",
                        differences);
                }

                break;
            case DicomFragmentSequence expectedFragments when actual is DicomFragmentSequence actualFragments:
                if (!expectedFragments.OffsetTable.SequenceEqual(actualFragments.OffsetTable))
                {
                    differences.Add($"{path}: fragment offset table differs.");
                }

                if (expectedFragments.Fragments.Count != actualFragments.Fragments.Count)
                {
                    differences.Add(
                        $"{path}: fragment count differs (expected {expectedFragments.Fragments.Count}, actual {actualFragments.Fragments.Count}).");
                    break;
                }

                for (var index = 0; index < expectedFragments.Fragments.Count; index++)
                {
                    if (!expectedFragments.Fragments[index].Data.AsSpan().SequenceEqual(actualFragments.Fragments[index].Data))
                    {
                        differences.Add($"{path}: fragment {index} bytes differ.");
                    }
                }

                break;
            default:
                differences.Add(
                    $"{path}: item type differs (expected {expected.GetType().Name}, actual {actual.GetType().Name}).");
                break;
        }
    }

    private static void AppendUInt16(IncrementalHash hash, ushort value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
        hash.AppendData(buffer);
    }

    private static void AppendUInt32(IncrementalHash hash, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        hash.AppendData(buffer);
    }

    private static void AppendAscii(IncrementalHash hash, string value)
    {
        hash.AppendData(Encoding.ASCII.GetBytes(value));
    }

    private static void AppendBytes(IncrementalHash hash, byte[] value)
    {
        hash.AppendData(value);
    }
}
