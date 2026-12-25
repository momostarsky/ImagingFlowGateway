using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ImagingFlow.Gateway.UnitTests.Research;

internal sealed class TestAuditWriter : IAuditEventWriter
{
    private readonly object _sync = new();
    private readonly List<AuditEntry> _entries = [];

    public IReadOnlyList<AuditEntry> Entries
    {
        get
        {
            lock (_sync)
            {
                return _entries.ToArray();
            }
        }
    }

    public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _entries.Add(entry);
        }

        return Task.CompletedTask;
    }
}

internal sealed class StaticMappingKeyProvider(byte[] key) : IMappingKeyProvider
{
    public byte[] GetMappingKey() => key;
}

internal sealed class MutableCapacityProvider : IExportAreaCapacityProvider
{
    public ExportAreaCapacitySnapshot Snapshot { get; set; } = new(ExportCapacityState.Normal, 10_000_000_000, 5_000_000_000);

    public Queue<ExportAreaCapacitySnapshot> Queue { get; } = new();

    public int SampleCount { get; private set; }

    public ExportAreaCapacitySnapshot Sample()
    {
        SampleCount++;
        return Queue.Count > 0 ? Queue.Dequeue() : Snapshot;
    }
}

internal sealed class ListPhiScanner : IPhiContentScanner
{
    public List<(string Name, string Content)> Scanned { get; } = [];

    public string? TriggerText { get; set; }

    public IReadOnlyList<string> Scan(string contentName, string content)
    {
        Scanned.Add((contentName, content));
        if (TriggerText is not null && content.Contains(TriggerText, StringComparison.Ordinal))
        {
            return ["PHI_CANARY"];
        }

        return [];
    }
}

internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ifg-m6-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结果。
        }
    }
}


internal sealed class ResearchInMemoryDatabase : IDbContextFactory<GatewayDbContext>, IAsyncDisposable
{
    private readonly string _databaseName = $"research-tests-{Guid.NewGuid():N}";

    public GatewayDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new GatewayDbContext(options);
    }

    public Task<GatewayDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(CreateDbContext());

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
