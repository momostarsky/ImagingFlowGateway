using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ImagingFlow.Gateway.Security.Tls;

/// <summary>
/// 通过 FileSystemWatcher 与周期校验触发热加载证书轮换。
/// </summary>
public sealed partial class TlsCertificateRotationService : BackgroundService
{
    private readonly TlsCertificateProvider _provider;
    private readonly TlsOptions _options;
    private readonly ILogger<TlsCertificateRotationService> _logger;
    private readonly List<FileSystemWatcher> _watchers = [];
    private CancellationToken _stoppingToken;

    public TlsCertificateRotationService(
        TlsCertificateProvider provider,
        TlsOptions options,
        ILogger<TlsCertificateRotationService> logger)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            return;
        }

        _stoppingToken = stoppingToken;
        StartWatchers();
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(_options.CertificateRotationCheckIntervalSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await _provider.ReloadAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 主机停止时正常退出轮询循环。
        }
        finally
        {
            StopWatchers();
        }
    }

    private void StartWatchers()
    {
        AddWatcher(_options.CertificatePath);
        AddWatcher(_options.TrustedCaPath);
    }

    private void AddWatcher(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var fullPath = Path.GetFullPath(path.Trim());
        var directory = Path.GetDirectoryName(fullPath);
        var fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName))
        {
            return;
        }

        var watcher = new FileSystemWatcher(directory, fileName)
        {
            NotifyFilter = NotifyFilters.LastWrite
                | NotifyFilters.FileName
                | NotifyFilters.Size
                | NotifyFilters.CreationTime,
        };
        watcher.Changed += (_, _) => OnFileChanged();
        watcher.Created += (_, _) => OnFileChanged();
        watcher.Renamed += (_, _) => OnFileChanged();
        watcher.Deleted += (_, _) => OnFileChanged();
        watcher.EnableRaisingEvents = true;
        _watchers.Add(watcher);
    }

    private void OnFileChanged()
    {
        _ = ReloadFromWatcherAsync();
    }

    private async Task ReloadFromWatcherAsync()
    {
        try
        {
            await _provider.ReloadAsync(_stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 主机停止时忽略未完成的轮换触发。
        }
        catch (ObjectDisposedException)
        {
            // 服务释放后忽略迟到的文件事件。
        }
    }

    private void StopWatchers()
    {
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        _watchers.Clear();
        LogWatcherStopped(_logger);
    }

    [LoggerMessage(
        EventId = 5421,
        Level = LogLevel.Information,
        Message = "TLS certificate rotation watcher stopped.")]
    private static partial void LogWatcherStopped(ILogger logger);
}
