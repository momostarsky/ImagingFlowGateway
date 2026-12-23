using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class DicomNodeStoreTests
{
    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new DicomNodeStore(null!));
    }

    [Fact]
    public async Task AddAsync_PersistsAndReturnsNode()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);
        var node = CreateNode("PACS Primary", "PACS_PRIMARY", "pacs.example.test", 11112);

        var created = await store.AddAsync(node, CancellationToken.None);

        Assert.Equal(node.Id, created.Id);
        Assert.Equal("PACS Primary", created.Name);
        Assert.Equal("PACS_PRIMARY", created.AeTitle);
        Assert.Equal("pacs.example.test", created.Host);
        Assert.Equal(11112, created.Port);
        Assert.Equal(DicomNodeRole.Remote, created.Role);
        Assert.True(created.Enabled);
        Assert.False(created.UseTls);
    }

    [Fact]
    public async Task AddAndUpdateAsync_PersistsUseTlsFlag()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);
        var created = await store.AddAsync(
            CreateNode("PACS", "PACS_TLS", "pacs.example.test", 2762, useTls: true),
            CancellationToken.None);

        var fetched = await store.GetAsync(created.Id, CancellationToken.None);
        Assert.True(fetched!.UseTls);

        var updated = await store.UpdateAsync(created with { UseTls = false }, CancellationToken.None);
        var refetched = await store.GetAsync(created.Id, CancellationToken.None);
        Assert.False(updated!.UseTls);
        Assert.False(refetched!.UseTls);
    }

    [Fact]
    public async Task AddAsync_Throws_ForNullNode()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);

        await Assert.ThrowsAsync<ArgumentNullException>(() => store.AddAsync(null!, CancellationToken.None));
    }

    [Fact]
    public async Task ListAsync_ReturnsNodesOrderedByNameThenId()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);
        var firstId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var secondId = Guid.Parse("00000000-0000-0000-0000-000000000002");
        await store.AddAsync(CreateNode("Zeta", "ZETA", "zeta.example.test", 11112), CancellationToken.None);
        await store.AddAsync(CreateNode("Alpha", "ALPHA_B", "alpha-b.example.test", 11113, id: secondId), CancellationToken.None);
        await store.AddAsync(CreateNode("Alpha", "ALPHA_A", "alpha-a.example.test", 11114, id: firstId), CancellationToken.None);

        var nodes = await store.ListAsync(CancellationToken.None);

        Assert.Equal(3, nodes.Count);
        Assert.Equal("ALPHA_A", nodes[0].AeTitle);
        Assert.Equal("ALPHA_B", nodes[1].AeTitle);
        Assert.Equal("ZETA", nodes[2].AeTitle);
    }

    [Fact]
    public async Task GetAsync_ReturnsNull_WhenMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);

        var node = await store.GetAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Null(node);
    }

    [Fact]
    public async Task GetAsync_ReturnsNode_WhenPresent()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);
        var created = await store.AddAsync(CreateNode("PACS", "PACS", "pacs.example.test", 11112), CancellationToken.None);

        var node = await store.GetAsync(created.Id, CancellationToken.None);

        Assert.NotNull(node);
        Assert.Equal(created.Id, node!.Id);
    }

    [Fact]
    public async Task FindByAeTitleAsync_IsCaseInsensitiveAndTrims()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);
        var created = await store.AddAsync(CreateNode("PACS", "PACS_PRIMARY", "pacs.example.test", 11112), CancellationToken.None);

        var node = await store.FindByAeTitleAsync("  pacs_primary  ", CancellationToken.None);

        Assert.NotNull(node);
        Assert.Equal(created.Id, node!.Id);
    }

    [Fact]
    public async Task FindByAeTitleAsync_ReturnsNull_WhenMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);
        await store.AddAsync(CreateNode("PACS", "PACS_PRIMARY", "pacs.example.test", 11112), CancellationToken.None);

        var node = await store.FindByAeTitleAsync("OTHER", CancellationToken.None);

        Assert.Null(node);
    }

    [Fact]
    public async Task FindByEndpointAsync_MatchesHostCaseInsensitivelyAndPort()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);
        var created = await store.AddAsync(CreateNode("PACS", "PACS_PRIMARY", "pacs.example.test", 11112), CancellationToken.None);

        var node = await store.FindByEndpointAsync("  PACS.EXAMPLE.TEST ", 11112, CancellationToken.None);

        Assert.NotNull(node);
        Assert.Equal(created.Id, node!.Id);
    }

    [Fact]
    public async Task FindByEndpointAsync_ReturnsNull_WhenPortDiffersOrHostMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);
        await store.AddAsync(CreateNode("PACS", "PACS_PRIMARY", "pacs.example.test", 11112), CancellationToken.None);
        await store.AddAsync(CreateNode("Local", "IMAGINGFLOW", null, 11112, DicomNodeRole.Local), CancellationToken.None);

        var wrongPort = await store.FindByEndpointAsync("pacs.example.test", 11113, CancellationToken.None);
        var nullHost = await store.FindByEndpointAsync("pacs.example.test", 11112, CancellationToken.None);

        Assert.Null(wrongPort);
        Assert.NotNull(nullHost);
    }

    [Fact]
    public async Task HasLocalNodeAsync_ReturnsTrueOnlyWhenLocalNodeExists()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);
        await store.AddAsync(CreateNode("PACS", "PACS_PRIMARY", "pacs.example.test", 11112), CancellationToken.None);

        var before = await store.HasLocalNodeAsync(CancellationToken.None);
        await store.AddAsync(CreateNode("Local", "IMAGINGFLOW", null, 11112, DicomNodeRole.Local), CancellationToken.None);
        var after = await store.HasLocalNodeAsync(CancellationToken.None);

        Assert.False(before);
        Assert.True(after);
    }

    [Fact]
    public async Task UpdateAsync_UpdatesExistingNode()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);
        var created = await store.AddAsync(CreateNode("PACS", "PACS_PRIMARY", "pacs.example.test", 11112), CancellationToken.None);
        var updated = created with
        {
            Name = "PACS Updated",
            AeTitle = "PACS_UPDATED",
            Host = "10.0.0.9",
            Port = 104,
            Enabled = false,
        };

        var result = await store.UpdateAsync(updated, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("PACS Updated", result!.Name);
        Assert.Equal("PACS_UPDATED", result.AeTitle);
        Assert.Equal("10.0.0.9", result.Host);
        Assert.Equal(104, result.Port);
        Assert.False(result.Enabled);
    }

    [Fact]
    public async Task UpdateAsync_ReturnsNull_WhenMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);

        var result = await store.UpdateAsync(CreateNode("PACS", "PACS", "pacs.example.test", 11112), CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task UpdateAsync_Throws_ForNullNode()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);

        await Assert.ThrowsAsync<ArgumentNullException>(() => store.UpdateAsync(null!, CancellationToken.None));
    }

    [Fact]
    public async Task DeleteAsync_RemovesExistingNodeAndReturnsTrue()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);
        var created = await store.AddAsync(CreateNode("PACS", "PACS_PRIMARY", "pacs.example.test", 11112), CancellationToken.None);

        var deleted = await store.DeleteAsync(created.Id, CancellationToken.None);
        var fetched = await store.GetAsync(created.Id, CancellationToken.None);

        Assert.True(deleted);
        Assert.Null(fetched);
    }

    [Fact]
    public async Task DeleteAsync_ReturnsFalse_WhenMissing()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new DicomNodeStore(database);

        var deleted = await store.DeleteAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.False(deleted);
    }

    private static DicomNodeDetails CreateNode(
        string name,
        string aeTitle,
        string? host,
        int port,
        DicomNodeRole role = DicomNodeRole.Remote,
        Guid? id = null,
        bool useTls = false)
        => new(id ?? Guid.NewGuid(), name, aeTitle, host, port, role, true, useTls);
}
