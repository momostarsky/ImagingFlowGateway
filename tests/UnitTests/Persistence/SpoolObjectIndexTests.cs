using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.UnitTests.Persistence;

public sealed class SpoolObjectIndexTests
{
    [Fact]
    public void Constructor_Throws_ForNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new SpoolObjectIndex(null!));
    }

    [Fact]
    public async Task GetKnownObjectPathsAsync_ReturnsNonDeletedPaths()
    {
        await using var database = new CStorePersistenceTests.InMemoryGatewayDatabase();
        await using (var context = await database.CreateDbContextAsync())
        {
            context.DicomObjects.AddRange(
                new DicomObject { Id = Guid.NewGuid(), SopInstanceUid = "1.2.3", SopClassUid = "1.2", StudyUid = "1", SeriesUid = "2", FilePath = "a", Checksum = "x" },
                new DicomObject { Id = Guid.NewGuid(), SopInstanceUid = "1.2.4", SopClassUid = "1.2", StudyUid = "1", SeriesUid = "2", FilePath = "b", Checksum = "x" });
            await context.SaveChangesAsync();
            var objects = await context.DicomObjects.OrderBy(item => item.SopInstanceUid).ToListAsync();
            context.StorageObjects.AddRange(
                new StorageObject { ObjectId = objects[0].Id, LocalPath = "spool/objects/aa/bb/one.dcm", LocalStorageStatus = LocalStorageStatus.Persisted },
                new StorageObject { ObjectId = objects[1].Id, LocalPath = "spool/objects/aa/bb/two.dcm", LocalStorageStatus = LocalStorageStatus.Deleted });
            await context.SaveChangesAsync();
        }

        var index = new SpoolObjectIndex(database);

        var paths = await index.GetKnownObjectPathsAsync(CancellationToken.None);

        Assert.Equal(["spool/objects/aa/bb/one.dcm"], paths);
    }
}
