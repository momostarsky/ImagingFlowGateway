using ImagingFlow.Gateway.Auth;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Auth;

public sealed class AuditAuthWriterTests
{
    [Fact]
    public async Task WriteAsync_UsesTimeProviderAndNormalizesFields()
    {
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var sink = new RecordingAuditWriter();
        var writer = new AuditAuthWriter(sink, new MutableTimeProvider(now));

        await writer.WriteAsync("  admin\t", " auth.login\n", " user:admin ", AuditOutcome.Success);

        var entry = Assert.Single(sink.Entries);
        Assert.Equal("admin", entry.Actor);
        Assert.Equal("auth.login", entry.Action);
        Assert.Equal("user:admin", entry.Resource);
        Assert.Equal(now, entry.Timestamp);
        Assert.Equal(AuditOutcome.Success, entry.Outcome);
    }

    [Theory]
    [InlineData(null, null, null, "anonymous", "unknown", "unknown")]
    [InlineData("", " ", "\t\n", "anonymous", "unknown", "unknown")]
    public async Task WriteAsync_UsesFallbacksForBlankFields(
        string? actor,
        string? action,
        string? resource,
        string expectedActor,
        string expectedAction,
        string expectedResource)
    {
        var sink = new RecordingAuditWriter();
        var writer = new AuditAuthWriter(sink, new MutableTimeProvider(DateTimeOffset.UnixEpoch));

        await writer.WriteAsync(actor, action, resource, AuditOutcome.Failure);

        var entry = Assert.Single(sink.Entries);
        Assert.Equal(expectedActor, entry.Actor);
        Assert.Equal(expectedAction, entry.Action);
        Assert.Equal(expectedResource, entry.Resource);
        Assert.Equal(AuditOutcome.Failure, entry.Outcome);
    }

    [Fact]
    public async Task WriteAsync_TruncatesFieldsToColumnLimits()
    {
        var sink = new RecordingAuditWriter();
        var writer = new AuditAuthWriter(sink, new MutableTimeProvider(DateTimeOffset.UnixEpoch));

        await writer.WriteAsync(
            new string('a', 300),
            new string('b', 300),
            new string('c', 700),
            AuditOutcome.Denied);

        var entry = Assert.Single(sink.Entries);
        Assert.Equal(AuditAuthWriter.MaxActorLength, entry.Actor.Length);
        Assert.Equal(AuditAuthWriter.MaxActionLength, entry.Action.Length);
        Assert.Equal(AuditAuthWriter.MaxResourceLength, entry.Resource.Length);
    }

    [Fact]
    public async Task WriteAsync_ReplacesEmbeddedControlCharacters()
    {
        var sink = new RecordingAuditWriter();
        var writer = new AuditAuthWriter(sink, new MutableTimeProvider(DateTimeOffset.UnixEpoch));

        await writer.WriteAsync("ad\u0000min", "auth.login\u0007", "user:a\rb", AuditOutcome.Failure);

        var entry = Assert.Single(sink.Entries);
        Assert.Equal("ad min", entry.Actor);
        Assert.Equal("auth.login", entry.Action);
        Assert.Equal("user:a b", entry.Resource);
    }

    [Fact]
    public async Task WriteAsync_TrimsTrailingWhitespaceAfterTruncation()
    {
        var sink = new RecordingAuditWriter();
        var writer = new AuditAuthWriter(sink, new MutableTimeProvider(DateTimeOffset.UnixEpoch));

        await writer.WriteAsync(
            new string('a', 199) + " ",
            "auth.login",
            "user:admin",
            AuditOutcome.Success);

        var entry = Assert.Single(sink.Entries);
        Assert.Equal(199, entry.Actor.Length);
    }
}
