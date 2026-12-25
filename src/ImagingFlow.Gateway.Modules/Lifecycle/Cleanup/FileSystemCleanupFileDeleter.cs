using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Lifecycle;

public sealed class FileSystemCleanupFileDeleter : ICleanupFileDeleter
{
    public Task DeleteAsync(string fullPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Local object file was not found.", fullPath);
        }

        File.Delete(fullPath);
        return Task.CompletedTask;
    }
}
