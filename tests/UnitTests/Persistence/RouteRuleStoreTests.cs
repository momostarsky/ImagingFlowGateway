using ImagingFlow.Gateway.Core.Contracts;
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

    [Fact]
    public async Task ListAsync_OrdersByPriorityThenId()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var firstId = new Guid("00000000-0000-0000-0000-000000000001");
        var secondId = new Guid("00000000-0000-0000-0000-000000000002");
        await using (var context = database.CreateDbContext())
        {
            context.RouteRules.AddRange(
                new RouteRule { Id = secondId, Priority = 5, Conditions = "{\"modality\":\"CT\"}", DestinationIds = [Guid.NewGuid()], Enabled = true },
                new RouteRule { Id = firstId, Priority = 5, Conditions = "{\"modality\":\"MR\"}", DestinationIds = [Guid.NewGuid()], Enabled = true },
                new RouteRule { Id = Guid.NewGuid(), Priority = 1, Conditions = "{\"default\":true}", DestinationIds = [Guid.NewGuid()], Enabled = false });
            await context.SaveChangesAsync();
        }

        var store = new RouteRuleStore(database);
        var rules = await store.ListAsync(CancellationToken.None);

        Assert.Equal(3, rules.Count);
        Assert.Equal(1, rules[0].Priority);
        Assert.False(rules[0].Enabled);
        Assert.Equal(5, rules[1].Priority);
        Assert.Equal(firstId, rules[1].Id);
        Assert.Equal(secondId, rules[2].Id);
    }

    [Fact]
    public async Task AddGetUpdateFindByPriorityAndDelete_RoundTrip()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new RouteRuleStore(database);
        var id = Guid.NewGuid();
        var destinationA = Guid.NewGuid();
        var destinationB = Guid.NewGuid();
        var created = await store.AddAsync(
            new RouteRuleDetails(id, 10, "{\"modality\":\"CT\"}", [destinationA], true),
            CancellationToken.None);

        Assert.Equal(id, created.Id);
        Assert.Equal(id, (await store.GetAsync(id, CancellationToken.None))!.Id);
        Assert.Equal(id, (await store.FindByPriorityAsync(10, CancellationToken.None))!.Id);
        Assert.Null(await store.FindByPriorityAsync(11, CancellationToken.None));

        var updated = await store.UpdateAsync(
            new RouteRuleDetails(id, 20, "{\"modality\":\"MR\"}", [destinationA, destinationB], false),
            CancellationToken.None);
        Assert.NotNull(updated);
        Assert.Equal(20, updated!.Priority);
        Assert.Equal("{\"modality\":\"MR\"}", updated.Conditions);
        Assert.Equal([destinationA, destinationB], updated.DestinationIds);
        Assert.False(updated.Enabled);
        Assert.Null(await store.UpdateAsync(
            new RouteRuleDetails(Guid.NewGuid(), 1, "{\"default\":true}", [destinationA], true),
            CancellationToken.None));

        Assert.True(await store.DeleteAsync(id, CancellationToken.None));
        Assert.False(await store.DeleteAsync(id, CancellationToken.None));
        Assert.Null(await store.GetAsync(id, CancellationToken.None));
    }

    [Fact]
    public async Task AddAsync_Throws_ForNullRule()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var store = new RouteRuleStore(database);

        await Assert.ThrowsAsync<ArgumentNullException>(() => store.AddAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.UpdateAsync(null!, CancellationToken.None));
    }
}
