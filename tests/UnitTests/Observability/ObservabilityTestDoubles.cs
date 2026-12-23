using ImagingFlow.Gateway.Core.Contracts;

namespace UnitTests.Observability;

internal sealed class FixedTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public FixedTimeProvider(DateTimeOffset now)
    {
        _now = now;
    }

    public DateTimeOffset Now => _now;

    public void Advance(TimeSpan delta)
    {
        _now = _now.Add(delta);
    }

    public override DateTimeOffset GetUtcNow() => _now;
}

internal sealed class FakeSystemSettingStore : ISystemSettingStore
{
    private readonly Dictionary<string, (string Value, DateTimeOffset UpdatedAt)> _values = new(StringComparer.Ordinal);

    public List<(string Key, string Value, DateTimeOffset UpdatedAt)> Writes { get; } = [];

    public Func<string, string>? OnSet { get; set; }

    public Task<string?> GetAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_values.TryGetValue(key, out var entry) ? entry.Value : null);
    }

    public Task SetAsync(string key, string value, DateTimeOffset updatedAt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stored = OnSet?.Invoke(value) ?? value;
        _values[key] = (stored, updatedAt);
        Writes.Add((key, stored, updatedAt));
        return Task.CompletedTask;
    }

    public void Seed(string key, string value) => _values[key] = (value, DateTimeOffset.UnixEpoch);
}
