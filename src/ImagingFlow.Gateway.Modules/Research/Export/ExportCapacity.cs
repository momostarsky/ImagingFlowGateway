using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;

namespace ImagingFlow.Gateway.Research.Export;

/// <summary>基于 IDiskCapacityProbe 对导出区卷采样；与 Spool 卷阈值一致但路径独立。</summary>
public sealed class DiskExportAreaCapacityProvider : IExportAreaCapacityProvider
{
    private readonly IDiskCapacityProbe _probe;
    private readonly StorageOptions _storageOptions;
    private readonly string _exportRootPath;

    public DiskExportAreaCapacityProvider(
        IDiskCapacityProbe probe,
        GatewayOptions gatewayOptions,
        StorageOptions storageOptions,
        ResearchOptions researchOptions)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        ArgumentNullException.ThrowIfNull(gatewayOptions);
        _storageOptions = storageOptions ?? throw new ArgumentNullException(nameof(storageOptions));
        ArgumentNullException.ThrowIfNull(researchOptions);
        _exportRootPath = Path.GetFullPath(
            Path.Combine(gatewayOptions.DataRootPath, researchOptions.ExportRelativePath));
    }

    public ExportAreaCapacitySnapshot Sample()
    {
        try
        {
            Directory.CreateDirectory(_exportRootPath);
        }
        catch (IOException)
        {
            return new ExportAreaCapacitySnapshot(ExportCapacityState.Unavailable, 0, 0, "导出区目录不可用。");
        }
        catch (UnauthorizedAccessException)
        {
            return new ExportAreaCapacitySnapshot(ExportCapacityState.Unavailable, 0, 0, "导出区目录无访问权限。");
        }

        var sample = _probe.Sample(_exportRootPath);
        if (!sample.Available || sample.CapacityBytes <= 0)
        {
            return new ExportAreaCapacitySnapshot(
                ExportCapacityState.Unavailable,
                0,
                0,
                sample.ErrorCode ?? "导出区容量采样失败。");
        }

        var freePercent = (double)sample.FreeBytes / sample.CapacityBytes * 100d;
        var belowMinimum = _storageOptions.MinimumFreeSpaceBytes > 0
            && sample.FreeBytes < _storageOptions.MinimumFreeSpaceBytes;
        if (freePercent <= _storageOptions.CriticalFreePercent || belowMinimum)
        {
            return new ExportAreaCapacitySnapshot(
                ExportCapacityState.Critical,
                sample.CapacityBytes,
                sample.FreeBytes,
                "导出区剩余容量低于关键阈值。");
        }

        if (freePercent <= _storageOptions.WarningFreePercent)
        {
            return new ExportAreaCapacitySnapshot(
                ExportCapacityState.Warning,
                sample.CapacityBytes,
                sample.FreeBytes,
                "导出区剩余容量低于告警阈值。");
        }

        return new ExportAreaCapacitySnapshot(
            ExportCapacityState.Normal,
            sample.CapacityBytes,
            sample.FreeBytes);
    }
}

/// <summary>导出区预留协调器：创建/运行导出前原子预留，失败/取消释放。</summary>
public sealed class InMemoryExportReservationCoordinator : IExportReservationCoordinator
{
    private readonly object _sync = new();
    private readonly Dictionary<Guid, long> _reservations = [];

    public long ReservedBytes
    {
        get
        {
            lock (_sync)
            {
                return _reservations.Values.Sum();
            }
        }
    }

    public bool TryReserve(Guid jobId, long bytes, ExportAreaCapacitySnapshot snapshot, out string? errorCode)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.State is ExportCapacityState.Critical or ExportCapacityState.Unavailable)
        {
            errorCode = ExportErrorCodes.StorageCritical;
            return false;
        }

        lock (_sync)
        {
            var existing = _reservations.TryGetValue(jobId, out var current) ? current : 0;
            var available = snapshot.FreeBytes - (_reservations.Values.Sum() - existing);
            if (bytes > available)
            {
                errorCode = ExportErrorCodes.CapacityInsufficient;
                return false;
            }

            _reservations[jobId] = Math.Max(0, bytes);
            errorCode = null;
            return true;
        }
    }

    public void Release(Guid jobId)
    {
        lock (_sync)
        {
            _reservations.Remove(jobId);
        }
    }

    public bool IsReserved(Guid jobId)
    {
        lock (_sync)
        {
            return _reservations.ContainsKey(jobId);
        }
    }
}

/// <summary>记录正在下载与仍在使用的导出任务，供清理保护判断。</summary>
public sealed class ExportDownloadTracker : IExportDownloadTracker
{
    private readonly object _sync = new();
    private readonly Dictionary<Guid, int> _activeDownloads = [];
    private readonly HashSet<Guid> _referenced = [];

    public IDisposable BeginDownload(Guid jobId)
    {
        lock (_sync)
        {
            _activeDownloads[jobId] = _activeDownloads.TryGetValue(jobId, out var count) ? count + 1 : 1;
        }

        return new DownloadScope(this, jobId);
    }

    public bool IsDownloadActive(Guid jobId)
    {
        lock (_sync)
        {
            return _activeDownloads.TryGetValue(jobId, out var count) && count > 0;
        }
    }

    public bool IsReferenced(Guid jobId)
    {
        lock (_sync)
        {
            return _referenced.Contains(jobId);
        }
    }

    public void MarkReferenced(Guid jobId)
    {
        lock (_sync)
        {
            _referenced.Add(jobId);
        }
    }

    private void EndDownload(Guid jobId)
    {
        lock (_sync)
        {
            if (_activeDownloads.TryGetValue(jobId, out var count))
            {
                if (count <= 1)
                {
                    _activeDownloads.Remove(jobId);
                }
                else
                {
                    _activeDownloads[jobId] = count - 1;
                }
            }
        }
    }

    private sealed class DownloadScope : IDisposable
    {
        private readonly ExportDownloadTracker _owner;
        private readonly Guid _jobId;
        private bool _disposed;

        public DownloadScope(ExportDownloadTracker owner, Guid jobId)
        {
            _owner = owner;
            _jobId = jobId;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _owner.EndDownload(_jobId);
        }
    }
}
