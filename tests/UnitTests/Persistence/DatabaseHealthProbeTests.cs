using ImagingFlow.Gateway.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class DatabaseHealthProbeTests
{
    [Fact]
    public async Task CheckAsync_ReturnsInvalid_WhenContextProbeThrows()
    {
        var probe = new DatabaseHealthProbe(
            new DelegateContextFactory(() => throw new InvalidOperationException("probe failed")));

        var result = await probe.CheckAsync(CancellationToken.None);

        Assert.False(result.CanConnect);
        Assert.False(result.MigrationsUpToDate);
        Assert.Equal("DATABASE_UNREACHABLE", result.ErrorCode);
    }

    [Fact]
    public async Task CheckAsync_RethrowsOperationCanceled_WhenCancellationRequested()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var probe = new DatabaseHealthProbe(
            new DelegateContextFactory(() => throw new OperationCanceledException(cancellation.Token)));

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => probe.CheckAsync(cancellation.Token));
    }

    [Fact]
    public async Task CheckAsync_UsesContextFactory_ForProbe()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var factory = new DelegateContextFactory(() => Task.FromResult(new GatewayDbContext(options)));
        var probe = new DatabaseHealthProbe(factory);

        var result = await probe.CheckAsync(CancellationToken.None);

        Assert.Equal(1, factory.CreateCount);
        Assert.False(result.CanConnect);
        Assert.Equal("DATABASE_UNREACHABLE", result.ErrorCode);
    }

    [Fact]
    public void Constructor_RejectsNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new DatabaseHealthProbe(null!));
    }

    private sealed class DelegateContextFactory(Func<Task<GatewayDbContext>> create)
        : IDbContextFactory<GatewayDbContext>
    {
        public int CreateCount { get; private set; }

        public GatewayDbContext CreateDbContext() => Create().GetAwaiter().GetResult();

        public Task<GatewayDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            CreateCount++;
            return create();
        }

        private Task<GatewayDbContext> Create()
        {
            CreateCount++;
            return create();
        }
    }
}
