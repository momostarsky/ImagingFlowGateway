using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Nodes;

namespace ImagingFlow.Gateway.UnitTests.Nodes;

public sealed class NodeRegistryTests
{
    [Fact]
    public void Constructor_ThrowsForNullStore()
    {
        Assert.Throws<ArgumentNullException>(() => new NodeRegistry(null!));
    }

    [Fact]
    public async Task CreateAsync_ReturnsValidationFailure_ForInvalidRegistration()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);

        var result = await registry.CreateAsync(
            new DicomNodeRegistration { Name = " ", AeTitle = "BAD/AE", Host = null, Port = 0 },
            CancellationToken.None);

        Assert.Equal(NodeOperationStatus.ValidationFailed, result.Status);
        Assert.Equal("VALIDATION_FAILED", result.ErrorCode);
        Assert.NotEmpty(result.Errors);
        Assert.Empty(store.Nodes);
    }

    [Fact]
    public async Task CreateAsync_ThrowsForNullRegistration()
    {
        var registry = new NodeRegistry(new FakeNodeStore());

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => registry.CreateAsync(null!, CancellationToken.None));
    }

    [Fact]
    public async Task CreateAsync_PersistsNormalizedNode()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);

        var result = await registry.CreateAsync(
            new DicomNodeRegistration
            {
                Name = "  PACS Primary  ",
                AeTitle = "  PACS_PRIMARY  ",
                Host = "  pacs.example.test  ",
                Port = 11112,
                Role = DicomNodeRole.Remote,
                Enabled = true,
                UseTls = true,
            },
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.Node);
        Assert.Equal("PACS Primary", result.Node!.Name);
        Assert.Equal("PACS_PRIMARY", result.Node.AeTitle);
        Assert.Equal("pacs.example.test", result.Node.Host);
        Assert.Equal(11112, result.Node.Port);
        Assert.Equal(DicomNodeRole.Remote, result.Node.Role);
        Assert.True(result.Node.UseTls);
        Assert.Single(store.Nodes);
    }

    [Fact]
    public async Task CreateAsync_RejectsDuplicateAeTitle_CaseInsensitive()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);
        await registry.CreateAsync(ValidRegistration("PACS_PRIMARY", "pacs.example.test", 11112), CancellationToken.None);

        var result = await registry.CreateAsync(
            ValidRegistration("pacs_primary", "other.example.test", 11113),
            CancellationToken.None);

        Assert.Equal(NodeOperationStatus.Conflict, result.Status);
        Assert.Equal("DUPLICATE_AE_TITLE", result.ErrorCode);
        Assert.Single(store.Nodes);
    }

    [Fact]
    public async Task CreateAsync_RejectsDuplicateRemoteEndpoint()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);
        await registry.CreateAsync(ValidRegistration("PACS_A", "pacs.example.test", 11112), CancellationToken.None);

        var result = await registry.CreateAsync(
            ValidRegistration("PACS_B", "PACS.EXAMPLE.TEST", 11112),
            CancellationToken.None);

        Assert.Equal(NodeOperationStatus.Conflict, result.Status);
        Assert.Equal("DUPLICATE_ENDPOINT", result.ErrorCode);
    }

    [Fact]
    public async Task CreateAsync_RejectsSecondLocalNode()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);
        var local = ValidRegistration("IMAGINGFLOW", null, 11112) with { Role = DicomNodeRole.Local };
        await registry.CreateAsync(local, CancellationToken.None);

        var result = await registry.CreateAsync(
            ValidRegistration("IMAGINGFLOW_2", null, 11113) with { Role = DicomNodeRole.Local },
            CancellationToken.None);

        Assert.Equal(NodeOperationStatus.Conflict, result.Status);
        Assert.Equal("LOCAL_NODE_EXISTS", result.ErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_ReturnsNotFound_ForMissingNode()
    {
        var registry = new NodeRegistry(new FakeNodeStore());

        var result = await registry.UpdateAsync(
            Guid.NewGuid(),
            new DicomNodeUpdate { Name = "Updated", AeTitle = "UPDATED", Host = "127.0.0.1", Port = 11112 },
            CancellationToken.None);

        Assert.Equal(NodeOperationStatus.NotFound, result.Status);
        Assert.Equal("NODE_NOT_FOUND", result.ErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_ReturnsValidationFailure_ForInvalidUpdate()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);
        var created = await registry.CreateAsync(ValidRegistration("PACS_A", "pacs.example.test", 11112), CancellationToken.None);

        var result = await registry.UpdateAsync(
            created.Node!.Id,
            new DicomNodeUpdate { Name = " ", AeTitle = " ", Host = null, Port = 70000 },
            CancellationToken.None);

        Assert.Equal(NodeOperationStatus.ValidationFailed, result.Status);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public async Task UpdateAsync_UpdatesExistingNode()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);
        var created = await registry.CreateAsync(ValidRegistration("PACS_A", "pacs.example.test", 11112), CancellationToken.None);

        var result = await registry.UpdateAsync(
            created.Node!.Id,
            new DicomNodeUpdate
            {
                Name = "PACS Updated",
                AeTitle = "PACS_UPDATED",
                Host = "10.0.0.8",
                Port = 104,
                Role = DicomNodeRole.Remote,
                Enabled = false,
                UseTls = true,
            },
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("PACS Updated", result.Node!.Name);
        Assert.Equal("PACS_UPDATED", result.Node.AeTitle);
        Assert.Equal("10.0.0.8", result.Node.Host);
        Assert.Equal(104, result.Node.Port);
        Assert.False(result.Node.Enabled);
        Assert.True(result.Node.UseTls);
    }

    [Fact]
    public async Task UpdateAsync_RejectsAeTitleConflictWithAnotherNode()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);
        await registry.CreateAsync(ValidRegistration("PACS_A", "pacs-a.example.test", 11112), CancellationToken.None);
        var second = await registry.CreateAsync(ValidRegistration("PACS_B", "pacs-b.example.test", 11113), CancellationToken.None);

        var result = await registry.UpdateAsync(
            second.Node!.Id,
            new DicomNodeUpdate
            {
                Name = "PACS B",
                AeTitle = "PACS_A",
                Host = "pacs-b.example.test",
                Port = 11113,
                Role = DicomNodeRole.Remote,
            },
            CancellationToken.None);

        Assert.Equal(NodeOperationStatus.Conflict, result.Status);
        Assert.Equal("DUPLICATE_AE_TITLE", result.ErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_RejectsEndpointConflictWithAnotherNode()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);
        await registry.CreateAsync(ValidRegistration("PACS_A", "pacs.example.test", 11112), CancellationToken.None);
        var second = await registry.CreateAsync(ValidRegistration("PACS_B", "pacs-b.example.test", 11113), CancellationToken.None);

        var result = await registry.UpdateAsync(
            second.Node!.Id,
            new DicomNodeUpdate
            {
                Name = "PACS B",
                AeTitle = "PACS_B",
                Host = "pacs.example.test",
                Port = 11112,
                Role = DicomNodeRole.Remote,
            },
            CancellationToken.None);

        Assert.Equal(NodeOperationStatus.Conflict, result.Status);
        Assert.Equal("DUPLICATE_ENDPOINT", result.ErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_RejectsConvertingRemoteToLocal_WhenLocalExists()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);
        await registry.CreateAsync(
            ValidRegistration("IMAGINGFLOW", null, 11112) with { Role = DicomNodeRole.Local },
            CancellationToken.None);
        var remote = await registry.CreateAsync(ValidRegistration("PACS_A", "pacs.example.test", 11112), CancellationToken.None);

        var result = await registry.UpdateAsync(
            remote.Node!.Id,
            new DicomNodeUpdate
            {
                Name = "PACS A",
                AeTitle = "PACS_A",
                Host = null,
                Port = 11112,
                Role = DicomNodeRole.Local,
            },
            CancellationToken.None);

        Assert.Equal(NodeOperationStatus.Conflict, result.Status);
        Assert.Equal("LOCAL_NODE_EXISTS", result.ErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_AllowsUpdatingExistingLocalNode()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);
        var local = await registry.CreateAsync(
            ValidRegistration("IMAGINGFLOW", null, 11112) with { Role = DicomNodeRole.Local },
            CancellationToken.None);

        var result = await registry.UpdateAsync(
            local.Node!.Id,
            new DicomNodeUpdate
            {
                Name = "IMAGINGFLOW Local",
                AeTitle = "IMAGINGFLOW",
                Host = null,
                Port = 11112,
                Role = DicomNodeRole.Local,
            },
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("IMAGINGFLOW Local", result.Node!.Name);
    }

    [Fact]
    public async Task ListGetAndDelete_DelegateToStore()
    {
        var store = new FakeNodeStore();
        var registry = new NodeRegistry(store);
        var created = await registry.CreateAsync(ValidRegistration("PACS_A", "pacs.example.test", 11112), CancellationToken.None);

        var list = await registry.ListAsync(CancellationToken.None);
        var fetched = await registry.GetAsync(created.Node!.Id, CancellationToken.None);
        var deleted = await registry.DeleteAsync(created.Node.Id, CancellationToken.None);
        var missing = await registry.GetAsync(created.Node.Id, CancellationToken.None);

        Assert.Single(list);
        Assert.NotNull(fetched);
        Assert.True(deleted);
        Assert.Null(missing);
    }

    private static DicomNodeRegistration ValidRegistration(string aeTitle, string? host, int port) => new()
    {
        Name = $"Node {aeTitle}",
        AeTitle = aeTitle,
        Host = host,
        Port = port,
        Role = DicomNodeRole.Remote,
        Enabled = true,
    };

    private sealed class FakeNodeStore : INodeStore
    {
        public List<DicomNodeDetails> Nodes { get; } = [];

        public Task<IReadOnlyList<DicomNodeDetails>> ListAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<DicomNodeDetails>>(Nodes.ToArray());

        public Task<DicomNodeDetails?> GetAsync(Guid id, CancellationToken cancellationToken)
            => Task.FromResult(Nodes.FirstOrDefault(node => node.Id == id));

        public Task<DicomNodeDetails?> FindByAeTitleAsync(string aeTitle, CancellationToken cancellationToken)
            => Task.FromResult(Nodes.FirstOrDefault(
                node => string.Equals(node.AeTitle, aeTitle, StringComparison.OrdinalIgnoreCase)));

        public Task<DicomNodeDetails?> FindByEndpointAsync(string host, int port, CancellationToken cancellationToken)
            => Task.FromResult(Nodes.FirstOrDefault(
                node => node.Port == port
                    && node.Host is not null
                    && string.Equals(node.Host, host, StringComparison.OrdinalIgnoreCase)));

        public Task<bool> HasLocalNodeAsync(CancellationToken cancellationToken)
            => Task.FromResult(Nodes.Any(node => node.Role == DicomNodeRole.Local));

        public Task<DicomNodeDetails> AddAsync(DicomNodeDetails node, CancellationToken cancellationToken)
        {
            Nodes.Add(node);
            return Task.FromResult(node);
        }

        public Task<DicomNodeDetails?> UpdateAsync(DicomNodeDetails node, CancellationToken cancellationToken)
        {
            var index = Nodes.FindIndex(candidate => candidate.Id == node.Id);
            if (index < 0)
            {
                return Task.FromResult<DicomNodeDetails?>(null);
            }

            Nodes[index] = node;
            return Task.FromResult<DicomNodeDetails?>(node);
        }

        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
            => Task.FromResult(Nodes.RemoveAll(node => node.Id == id) > 0);
    }
}
