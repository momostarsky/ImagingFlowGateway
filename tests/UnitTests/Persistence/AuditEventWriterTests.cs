using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class AuditEventWriterTests
{
    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new AuditEventWriter(null!));
    }

    [Fact]
    public async Task WriteAsync_Throws_ForNullEntry()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var writer = new AuditEventWriter(database);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => writer.WriteAsync(null!, CancellationToken.None));
    }

    [Fact]
    public async Task WriteAsync_PersistsAuditEvent()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        var writer = new AuditEventWriter(database);
        var timestamp = new DateTimeOffset(2026, 12, 20, 8, 30, 0, TimeSpan.Zero);
        var entry = new AuditEntry(
            "SCU:LEGACY_SCU",
            "PERMISSIVE_PARSING_USED",
            "dicom_object:1.2.840.10008.5.1.4.1.1.7",
            timestamp,
            AuditOutcome.Success);

        await writer.WriteAsync(entry, CancellationToken.None);

        await using var context = await database.CreateDbContextAsync();
        var persisted = await context.AuditEvents.SingleAsync();
        Assert.Equal(entry.Actor, persisted.Actor);
        Assert.Equal(entry.Action, persisted.Action);
        Assert.Equal(entry.Resource, persisted.Resource);
        Assert.Equal(entry.Timestamp, persisted.Timestamp);
        Assert.Equal(entry.Outcome, persisted.Outcome);
        Assert.NotEqual(Guid.Empty, persisted.Id);
    }
}
