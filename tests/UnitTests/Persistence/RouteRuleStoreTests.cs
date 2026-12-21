using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class RouteRuleStoreTests
{
    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new RouteRuleStore(null!));
    }

    [Fact]
    public async Task GetEnabledRulesAsync_ReturnsEnabledRulesOrderedByPriority()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var destination = Guid.NewGuid();
        await using (var context = database.CreateDbContext())
        {
            context.RouteRules.AddRange(
                new RouteRule { Id = Guid.NewGuid(), Priority = 20, Conditions = "{\"modality\":\"CT\"}", DestinationIds = [destination], Enabled = true },
                new RouteRule { Id = Guid.NewGuid(), Priority = 10, Conditions = "{\"default\":true}", DestinationIds = [destination], Enabled = true },
                new RouteRule { Id = Guid.NewGuid(), Priority = 1, Conditions = "{\"modality\":\"MR\"}", DestinationIds = [destination], Enabled = false });
            await context.SaveChangesAsync();
        }

        var store = new RouteRuleStore(database);
        var rules = await store.GetEnabledRulesAsync(CancellationToken.None);

        Assert.Equal(2, rules.Count);
        Assert.Equal(10, rules[0].Priority);
        Assert.Equal(20, rules[1].Priority);
        Assert.All(rules, rule => Assert.True(rule.Enabled));
        Assert.Equal([destination], rules[0].DestinationIds);
    }

    [Fact]
    public async Task GetEnabledNodesAsync_ReturnsOnlyEnabledNodes()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var enabledId = Guid.NewGuid();
        await using (var context = database.CreateDbContext())
        {
            context.DicomNodes.AddRange(
                new DicomNode { Id = enabledId, Name = "Enabled", AeTitle = "ENABLED", Host = "127.0.0.1", Port = 11112, Role = DicomNodeRole.Remote, Enabled = true },
                new DicomNode { Id = Guid.NewGuid(), Name = "Disabled", AeTitle = "DISABLED", Host = "127.0.0.1", Port = 11113, Role = DicomNodeRole.Remote, Enabled = false });
            await context.SaveChangesAsync();
        }

        var store = new RouteRuleStore(database);
        var nodes = await store.GetEnabledNodesAsync(CancellationToken.None);

        var node = Assert.Single(nodes);
        Assert.Equal(enabledId, node.Id);
        Assert.Equal("ENABLED", node.AeTitle);
        Assert.Equal("127.0.0.1", node.Host);
        Assert.Equal(11112, node.Port);
        Assert.True(node.Enabled);
    }
}
