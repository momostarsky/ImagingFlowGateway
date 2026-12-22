using System.Security.Cryptography;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Storage;

/// <summary>
/// Writes received DICOM objects into the durable spool using temp-file + fsync + atomic rename.
/// </summary>
public sealed class SpoolStorage : ISpoolStorage
{
    private const int BufferSize = 81920;

    public SpoolStorage(string dataRootPath)
    {
        Layout = new SpoolLayout(dataRootPath);
    }

    public SpoolStorage(GatewayOptions options)
        : this(options?.DataRootPath ?? throw new ArgumentNullException(nameof(options)))
    {
    }

    public SpoolLayout Layout { get; }

    public Task<SpoolWriteResult> WriteAsync(
        string sourcePath,
        Guid objectId,
        string sopInstanceUid,
        CancellationToken cancellationToken)
        => WriteAsync(sourcePath, objectId, sopInstanceUid, reservationLease: null, cancellationToken);

    public async Task<SpoolWriteResult> WriteAsync(
        string sourcePath,
        Guid objectId,
        string sopInstanceUid,
        IStorageReservationLease? reservationLease,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(sopInstanceUid);

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Source DICOM file was not found.", sourcePath);
        }

        Layout.EnsureDirectories();

        var relativePath = SpoolLayout.GetObjectRelativePath(objectId);
        var targetPath = Layout.ResolvePath(relativePath);
        var targetDirectory = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(targetDirectory);

        var tempPath = Path.Combine(Layout.TempPath, $"{objectId:N}.{Guid.NewGuid():N}.tmp");
        long sizeBytes;
        string sha256;

        try
        {
            (sizeBytes, sha256) = await CopyAndHashAsync(sourcePath, tempPath, reservationLease, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);
            SpoolFileSystem.SyncDirectory(targetDirectory);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }

        return new SpoolWriteResult(objectId, relativePath, targetPath, sizeBytes, sha256);
    }

    public Task QuarantineAsync(string sourcePath, string reason, CancellationToken cancellationToken)
        => QuarantineWithResultAsync(sourcePath, reason, cancellationToken);

    public Task<string?> QuarantineWithResultAsync(string sourcePath, string reason, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(sourcePath))
        {
            return Task.FromResult<string?>(null);
        }

        Layout.EnsureDirectories();

        var fileName = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.dcm";
        var destinationPath = Path.Combine(Layout.QuarantinePath, fileName);
        File.Move(sourcePath, destinationPath, overwrite: true);

        var reasonPath = destinationPath + ".reason.txt";
        File.WriteAllText(reasonPath, reason ?? string.Empty);
        SpoolFileSystem.SyncDirectory(Layout.QuarantinePath);

        return Task.FromResult<string?>(destinationPath);
    }

    public string ResolvePath(string relativePath) => Layout.ResolvePath(relativePath);

    private static async Task<(long SizeBytes, string Sha256)> CopyAndHashAsync(
        string sourcePath,
        string tempPath,
        IStorageReservationLease? reservationLease,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long total = 0;

        await using (var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var destination = new FileStream(
            tempPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            BufferSize,
            FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                hash.AppendData(buffer, 0, read);
                total += read;
                if (reservationLease is not null
                    && !await reservationLease.EnsureCapacityAsync(total, cancellationToken).ConfigureAwait(false))
                {
                    throw new StorageCapacityException(
                        "CAPACITY_EXHAUSTED",
                        "Storage capacity reservation was exhausted while writing the spool object.");
                }
            }

            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            destination.Flush(flushToDisk: true);
        }

        var digest = hash.GetHashAndReset();
        return (total, Convert.ToHexString(digest));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of a temp file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of a temp file.
        }
    }
}
