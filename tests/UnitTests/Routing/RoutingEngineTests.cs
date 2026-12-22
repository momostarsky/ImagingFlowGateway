using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Routing;

namespace ImagingFlow.Gateway.UnitTests.Routing;

public sealed class RoutingEngineTests
{
    private static readonly CStoreMetadata Metadata = new(
        "1.2.3.4",
        "1.2.840.10008.5.1.4.1.1.7",
        "1.2.3",
        "1.2.3.1",
        "CT",
        "Head",
        "1.2.840.10008.1.2.1",
        "SCU");

    [Fact]
    public void Constructor_Throws_ForNullStore()
    {
        Assert.Throws<ArgumentNullException>(() => new RoutingEngine(null!));
    }

    [Fact]
    public async Task RouteAsync_ReturnsNoRoute_WhenNoRules()
    {
        var engine = new RoutingEngine(new FakeStore([], []));

        var decision = await engine.RouteAsync(Metadata, CancellationToken.None);

        Assert.False(decision.Matched);
        Assert.Equal("NO_ROUTE_RULES", decision.Reason);
    }

    [Fact]
    public async Task RouteAsync_SelectsHighestPriorityMatchingRule()
    {
        var nodeA = Guid.NewGuid();
        var nodeB = Guid.NewGuid();
        var lowPriority = new RouteRuleData(Guid.NewGuid(), 20, "{\"modality\":\"CT\"}", [nodeA], true);
        var highPriority = new RouteRuleData(Guid.NewGuid(), 10, "{\"modality\":\"CT\"}", [nodeB], true);
        var engine = new RoutingEngine(new FakeStore([lowPriority, highPriority], [Node(nodeA), Node(nodeB)]));

        var decision = await engine.RouteAsync(Metadata, CancellationToken.None);

        Assert.True(decision.Matched);
        Assert.Equal(highPriority.Id, decision.RuleId);
        Assert.Equal([nodeB], decision.DestinationIds);
    }

    [Fact]
    public async Task RouteAsync_FiltersDisabledNodes_AndSkipsRuleWhenNoEnabledDestination()
    {
        var disabledNode = Guid.NewGuid();
        var enabledNode = Guid.NewGuid();
        var rule = new RouteRuleData(Guid.NewGuid(), 1, "{\"modality\":\"CT\"}", [disabledNode, enabledNode], true);
        var engine = new RoutingEngine(new FakeStore([rule], [Node(enabledNode)]));

        var decision = await engine.RouteAsync(Metadata, CancellationToken.None);

        Assert.True(decision.Matched);
        Assert.Equal([enabledNode], decision.DestinationIds);
    }

    [Fact]
    public async Task RouteAsync_SkipsRule_WhenAllDestinationsDisabled()
    {
        var disabledNode = Guid.NewGuid();
        var rule = new RouteRuleData(Guid.NewGuid(), 1, "{\"modality\":\"CT\"}", [disabledNode], true);
        var engine = new RoutingEngine(new FakeStore([rule], []));

        var decision = await engine.RouteAsync(Metadata, CancellationToken.None);

        Assert.False(decision.Matched);
        Assert.Equal("NO_MATCHING_RULE", decision.Reason);
    }

    [Fact]
    public async Task RouteAsync_SkipsRuleWithInvalidJson()
    {
        var node = Guid.NewGuid();
        var invalid = new RouteRuleData(Guid.NewGuid(), 1, "not-json", [node], true);
        var valid = new RouteRuleData(Guid.NewGuid(), 2, "{\"default\":true}", [node], true);
        var engine = new RoutingEngine(new FakeStore([invalid, valid], [Node(node)]));

        var decision = await engine.RouteAsync(Metadata, CancellationToken.None);

        Assert.True(decision.Matched);
        Assert.Equal(valid.Id, decision.RuleId);
    }

    [Fact]
    public async Task RouteAsync_DeduplicatesDestinations()
    {
        var node = Guid.NewGuid();
        var rule = new RouteRuleData(Guid.NewGuid(), 1, "{\"default\":true}", [node, node], true);
        var engine = new RoutingEngine(new FakeStore([rule], [Node(node)]));

        var decision = await engine.RouteAsync(Metadata, CancellationToken.None);

        Assert.Equal([node], decision.DestinationIds);
    }

    [Fact]
    public async Task RouteAsync_PrefersNonDefaultRule_EvenWhenDefaultHasHigherPriority()
    {
        var defaultNode = Guid.NewGuid();
        var modalityNode = Guid.NewGuid();
        var defaultRule = new RouteRuleData(Guid.NewGuid(), 1, "{\"default\":true}", [defaultNode], true);
        var modalityRule = new RouteRuleData(Guid.NewGuid(), 50, "{\"modality\":\"CT\"}", [modalityNode], true);
        var engine = new RoutingEngine(new FakeStore(
            [defaultRule, modalityRule],
            [Node(defaultNode), Node(modalityNode)]));

        var decision = await engine.RouteAsync(Metadata, CancellationToken.None);

        Assert.True(decision.Matched);
        Assert.Equal(modalityRule.Id, decision.RuleId);
        Assert.Equal([modalityNode], decision.DestinationIds);
    }

    [Fact]
    public async Task RouteAsync_FallsBackToDefaultRule_WhenNoOtherRuleMatches()
    {
        var defaultNode = Guid.NewGuid();
        var defaultRule = new RouteRuleData(Guid.NewGuid(), 99, "{\"default\":true}", [defaultNode], true);
        var modalityRule = new RouteRuleData(Guid.NewGuid(), 1, "{\"modality\":\"MR\"}", [defaultNode], true);
        var engine = new RoutingEngine(new FakeStore([modalityRule, defaultRule], [Node(defaultNode)]));

        var decision = await engine.RouteAsync(Metadata, CancellationToken.None);

        Assert.True(decision.Matched);
        Assert.Equal(defaultRule.Id, decision.RuleId);
        Assert.Equal([defaultNode], decision.DestinationIds);
    }

    [Fact]
    public async Task RouteAsync_TieBreaksSamePriorityByRuleId()
    {
        var firstId = new Guid("00000000-0000-0000-0000-000000000001");
        var secondId = new Guid("00000000-0000-0000-0000-000000000002");
        var node = Guid.NewGuid();
        var second = new RouteRuleData(secondId, 10, "{\"modality\":\"CT\"}", [node], true);
        var first = new RouteRuleData(firstId, 10, "{\"modality\":\"CT\"}", [node], true);
        var engine = new RoutingEngine(new FakeStore([second, first], [Node(node)]));

        var decision = await engine.RouteAsync(Metadata, CancellationToken.None);

        Assert.True(decision.Matched);
        Assert.Equal(firstId, decision.RuleId);
    }

    [Fact]
    public async Task RouteAsync_IncludesStableSnapshotHash_ForMatchedRule()
    {
        var node = Guid.NewGuid();
        var rule = new RouteRuleData(Guid.NewGuid(), 1, "{\"sourceAeTitle\":\"SCU\",\"modality\":\"CT\"}", [node], true);
        var engine = new RoutingEngine(new FakeStore([rule], [Node(node)]));

        var first = await engine.RouteAsync(Metadata, CancellationToken.None);
        var second = await engine.RouteAsync(Metadata, CancellationToken.None);

        Assert.NotNull(first.RouteSnapshotHash);
        Assert.Equal(64, first.RouteSnapshotHash!.Length);
        Assert.Equal(first.RouteSnapshotHash, second.RouteSnapshotHash);
    }

    [Fact]
    public async Task RouteAsync_SkipsRuleFailingValidation()
    {
        var node = Guid.NewGuid();
        var invalid = new RouteRuleData(Guid.NewGuid(), 1, "{\"modality\":\"CT\",\"default\":true}", [node], true);
        var empty = new RouteRuleData(Guid.NewGuid(), 2, "{}", [node], true);
        var valid = new RouteRuleData(Guid.NewGuid(), 3, "{\"modality\":\"CT\"}", [node], true);
        var engine = new RoutingEngine(new FakeStore([invalid, empty, valid], [Node(node)]));

        var decision = await engine.RouteAsync(Metadata, CancellationToken.None);

        Assert.True(decision.Matched);
        Assert.Equal(valid.Id, decision.RuleId);
    }

    [Fact]
    public async Task RouteAsync_Throws_ForNullMetadata()
    {
        var engine = new RoutingEngine(new FakeStore([], []));

        await Assert.ThrowsAsync<ArgumentNullException>(() => engine.RouteAsync(null!, CancellationToken.None));
    }

    private static DicomNodeData Node(Guid id) => new(id, "Node", "NODE", "127.0.0.1", 11112, true);

    private sealed class FakeStore(IReadOnlyList<RouteRuleData> rules, IReadOnlyList<DicomNodeData> nodes) : IRouteRuleStore
    {
        public Task<IReadOnlyList<RouteRuleData>> GetEnabledRulesAsync(CancellationToken cancellationToken)
            => Task.FromResult(rules);

        public Task<IReadOnlyList<DicomNodeData>> GetEnabledNodesAsync(CancellationToken cancellationToken)
            => Task.FromResult(nodes);
    }
}
