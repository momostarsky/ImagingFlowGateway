using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Routing;

namespace ImagingFlow.Gateway.UnitTests.Routing;

public sealed class RouteRuleServiceTests
{
    [Fact]
    public void Constructor_Throws_ForNullRepository()
    {
        Assert.Throws<ArgumentNullException>(() => new RouteRuleService(null!));
    }

    [Fact]
    public async Task CreateAsync_NormalizesConditionsAndDestinations()
    {
        var repository = new FakeRepository();
        var service = new RouteRuleService(repository);
        var destination = Guid.NewGuid();

        var result = await service.CreateAsync(
            new RouteRuleRegistration
            {
                Priority = 5,
                Conditions = "{ \"modality\" : \" CT \", \"sourceAeTitle\" : \"SCU\" }",
                DestinationIds = [destination, destination],
                Enabled = true,
            },
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.Rule);
        Assert.Equal(5, result.Rule!.Priority);
        Assert.Equal("{\"modality\":\"CT\",\"sourceAeTitle\":\"SCU\"}", result.Rule.Conditions);
        Assert.Equal([destination], result.Rule.DestinationIds);
        Assert.True(result.Rule.Enabled);
        Assert.Single(repository.Rules);
    }

    [Fact]
    public async Task CreateAsync_ReturnsValidationFailed_ForInvalidInput()
    {
        var repository = new FakeRepository();
        var service = new RouteRuleService(repository);

        var negativePriority = await service.CreateAsync(
            new RouteRuleRegistration { Priority = -1, Conditions = "{\"modality\":\"CT\"}", DestinationIds = [Guid.NewGuid()] },
            CancellationToken.None);
        Assert.Equal(RouteRuleOperationStatus.ValidationFailed, negativePriority.Status);
        Assert.Equal("VALIDATION_FAILED", negativePriority.ErrorCode);
        Assert.NotEmpty(negativePriority.Errors);

        var invalidConditions = await service.CreateAsync(
            new RouteRuleRegistration { Priority = 1, Conditions = "{}", DestinationIds = [Guid.NewGuid()] },
            CancellationToken.None);
        Assert.Equal(RouteRuleOperationStatus.ValidationFailed, invalidConditions.Status);

        var missingDestinations = await service.CreateAsync(
            new RouteRuleRegistration { Priority = 1, Conditions = "{\"modality\":\"CT\"}", DestinationIds = [] },
            CancellationToken.None);
        Assert.Equal(RouteRuleOperationStatus.ValidationFailed, missingDestinations.Status);

        var emptyDestination = await service.CreateAsync(
            new RouteRuleRegistration { Priority = 1, Conditions = "{\"modality\":\"CT\"}", DestinationIds = [Guid.Empty] },
            CancellationToken.None);
        Assert.Equal(RouteRuleOperationStatus.ValidationFailed, emptyDestination.Status);
        Assert.Empty(repository.Rules);
    }

    [Fact]
    public async Task CreateAsync_ReturnsPriorityConflict_WhenPriorityAlreadyExists()
    {
        var repository = new FakeRepository();
        var existingId = Guid.NewGuid();
        repository.Rules[existingId] = new RouteRuleDetails(
            existingId,
            10,
            "{\"modality\":\"CT\"}",
            [Guid.NewGuid()],
            true);
        var service = new RouteRuleService(repository);

        var result = await service.CreateAsync(
            new RouteRuleRegistration { Priority = 10, Conditions = "{\"modality\":\"MR\"}", DestinationIds = [Guid.NewGuid()] },
            CancellationToken.None);

        Assert.Equal(RouteRuleOperationStatus.Conflict, result.Status);
        Assert.Equal("ROUTE_PRIORITY_CONFLICT", result.ErrorCode);
        Assert.Single(repository.Rules);
        Assert.Equal(existingId, repository.Rules.Keys.Single());
    }

    [Fact]
    public async Task UpdateAsync_KeepsOmittedFields_WhenPartialUpdate()
    {
        var id = Guid.NewGuid();
        var destination = Guid.NewGuid();
        var repository = new FakeRepository();
        repository.Rules[id] = new RouteRuleDetails(id, 7, "{\"modality\":\"CT\"}", [destination], true);
        var service = new RouteRuleService(repository);

        var result = await service.UpdateAsync(id, new RouteRuleUpdate { Enabled = false }, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(7, result.Rule!.Priority);
        Assert.Equal("{\"modality\":\"CT\"}", result.Rule.Conditions);
        Assert.Equal([destination], result.Rule.DestinationIds);
        Assert.False(result.Rule.Enabled);
        Assert.Same(result.Rule, repository.Rules[id]);
    }

    [Fact]
    public async Task UpdateAsync_ReturnsNotFound_WhenRuleMissing()
    {
        var service = new RouteRuleService(new FakeRepository());

        var result = await service.UpdateAsync(Guid.NewGuid(), new RouteRuleUpdate { Enabled = false }, CancellationToken.None);

        Assert.Equal(RouteRuleOperationStatus.NotFound, result.Status);
        Assert.Equal("ROUTE_NOT_FOUND", result.ErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_AllowsKeepingOwnPriority()
    {
        var id = Guid.NewGuid();
        var destination = Guid.NewGuid();
        var repository = new FakeRepository();
        repository.Rules[id] = new RouteRuleDetails(id, 3, "{\"modality\":\"CT\"}", [destination], true);
        var service = new RouteRuleService(repository);

        var result = await service.UpdateAsync(id, new RouteRuleUpdate { Priority = 3 }, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(3, result.Rule!.Priority);
    }

    [Fact]
    public async Task UpdateAsync_ReturnsPriorityConflict_WhenAnotherRuleUsesPriority()
    {
        var existingId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var destination = Guid.NewGuid();
        var repository = new FakeRepository();
        repository.Rules[existingId] = new RouteRuleDetails(existingId, 3, "{\"modality\":\"CT\"}", [destination], true);
        repository.Rules[otherId] = new RouteRuleDetails(otherId, 8, "{\"modality\":\"MR\"}", [destination], true);
        var service = new RouteRuleService(repository);

        var result = await service.UpdateAsync(existingId, new RouteRuleUpdate { Priority = 8 }, CancellationToken.None);

        Assert.Equal(RouteRuleOperationStatus.Conflict, result.Status);
        Assert.Equal("ROUTE_PRIORITY_CONFLICT", result.ErrorCode);
        Assert.Equal(3, repository.Rules[existingId].Priority);
    }

    [Fact]
    public async Task UpdateAsync_ReturnsValidationFailed_ForInvalidMergedState()
    {
        var id = Guid.NewGuid();
        var repository = new FakeRepository();
        repository.Rules[id] = new RouteRuleDetails(id, 3, "{\"modality\":\"CT\"}", [Guid.NewGuid()], true);
        var service = new RouteRuleService(repository);

        var result = await service.UpdateAsync(id, new RouteRuleUpdate { Conditions = "{}" }, CancellationToken.None);

        Assert.Equal(RouteRuleOperationStatus.ValidationFailed, result.Status);
        Assert.Equal("VALIDATION_FAILED", result.ErrorCode);
    }

    [Fact]
    public async Task ListGetAndDelete_DelegateToRepository()
    {
        var id = Guid.NewGuid();
        var repository = new FakeRepository();
        repository.Rules[id] = new RouteRuleDetails(id, 1, "{\"default\":true}", [Guid.NewGuid()], true);
        var service = new RouteRuleService(repository);

        var list = await service.ListAsync(CancellationToken.None);
        Assert.Equal([id], list.Select(rule => rule.Id));

        var fetched = await service.GetAsync(id, CancellationToken.None);
        Assert.Equal(id, fetched!.Id);

        Assert.True(await service.DeleteAsync(id, CancellationToken.None));
        Assert.False(await service.DeleteAsync(id, CancellationToken.None));
        Assert.Null(await service.GetAsync(id, CancellationToken.None));
    }

    [Fact]
    public async Task ListAndGet_NormalizeStoredConditionsToCanonicalJson()
    {
        var id = Guid.NewGuid();
        var repository = new FakeRepository();
        repository.Rules[id] = new RouteRuleDetails(id, 1, "{ \"default\" : true }", [Guid.NewGuid()], true);
        var service = new RouteRuleService(repository);

        var list = await service.ListAsync(CancellationToken.None);
        Assert.Equal("{\"default\":true}", Assert.Single(list).Conditions);

        var fetched = await service.GetAsync(id, CancellationToken.None);
        Assert.Equal("{\"default\":true}", fetched!.Conditions);
    }

    [Fact]
    public async Task CreateAsync_Throws_ForNullRegistration()
    {
        var service = new RouteRuleService(new FakeRepository());

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => service.CreateAsync(null!, CancellationToken.None));
    }

    [Fact]
    public async Task UpdateAsync_Throws_ForNullUpdate()
    {
        var service = new RouteRuleService(new FakeRepository());

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => service.UpdateAsync(Guid.NewGuid(), null!, CancellationToken.None));
    }

    private sealed class FakeRepository : IRouteRuleRepository
    {
        public Dictionary<Guid, RouteRuleDetails> Rules { get; set; } = [];

        public Task<IReadOnlyList<RouteRuleDetails>> ListAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<RouteRuleDetails>>(
                Rules.Values.OrderBy(rule => rule.Priority).ThenBy(rule => rule.Id).ToArray());

        public Task<RouteRuleDetails?> GetAsync(Guid id, CancellationToken cancellationToken)
            => Task.FromResult(Rules.GetValueOrDefault(id));

        public Task<RouteRuleDetails?> FindByPriorityAsync(int priority, CancellationToken cancellationToken)
            => Task.FromResult(Rules.Values
                .Where(rule => rule.Priority == priority)
                .OrderBy(rule => rule.Id)
                .FirstOrDefault());

        public Task<RouteRuleDetails> AddAsync(RouteRuleDetails rule, CancellationToken cancellationToken)
        {
            Rules[rule.Id] = rule;
            return Task.FromResult(rule);
        }

        public Task<RouteRuleDetails?> UpdateAsync(RouteRuleDetails rule, CancellationToken cancellationToken)
        {
            if (!Rules.ContainsKey(rule.Id))
            {
                return Task.FromResult<RouteRuleDetails?>(null);
            }

            Rules[rule.Id] = rule;
            return Task.FromResult<RouteRuleDetails?>(rule);
        }

        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
            => Task.FromResult(Rules.Remove(id));
    }
}
