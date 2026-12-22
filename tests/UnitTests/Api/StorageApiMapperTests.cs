using ImagingFlow.Gateway.Api;
using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Core.Domain;

namespace ImagingFlow.Gateway.UnitTests.Api;

public sealed class StorageApiMapperTests
{
    [Fact]
    public void ToStatusResponse_MapsSnapshotAndThresholds()
    {
        var options = new StorageOptions
        {
            WarningFreePercent = 20,
            CriticalFreePercent = 10,
            MinimumFreeSpaceBytes = 123,
            EmergencyReserveBytes = 456,
            RecoveryHysteresisPercent = 5,
            RecoveryBufferBytes = 789,
        };
        var volumeId = Guid.NewGuid();
        var checkedAt = new DateTimeOffset(2026, 12, 22, 3, 0, 0, TimeSpan.Zero);
        var stateChangedAt = checkedAt.AddMinutes(-1);
        var snapshot = new StorageVolumeSnapshot(
            volumeId,
            "/data/spool",
            StorageVolumeStatus.Warning,
            1000,
            200,
            300,
            40,
            checkedAt,
            stateChangedAt);

        var response = StorageApiMapper.ToStatusResponse(snapshot, options);

        Assert.Equal(volumeId, response.VolumeId);
        Assert.Equal("/data/spool", response.Path);
        Assert.Equal("Warning", response.Status);
        Assert.True(response.ReceptionAllowed);
        Assert.Equal(1000, response.CapacityBytes);
        Assert.Equal(200, response.FreeBytes);
        Assert.Equal(20, response.FreePercent, 3);
        Assert.Equal(300, response.SpoolUsedBytes);
        Assert.Equal(40, response.ReservedBytes);
        Assert.Equal(checkedAt, response.LastCheckedAt);
        Assert.Equal(stateChangedAt, response.StateChangedAt);
        Assert.Equal(20, response.Thresholds.WarningFreePercent);
        Assert.Equal(10, response.Thresholds.CriticalFreePercent);
        Assert.Equal(123, response.Thresholds.MinimumFreeSpaceBytes);
        Assert.Equal(456, response.Thresholds.EmergencyReserveBytes);
        Assert.Equal(5, response.Thresholds.RecoveryHysteresisPercent);
        Assert.Equal(789, response.Thresholds.RecoveryBufferBytes);
        Assert.Equal(16_777_216, response.Thresholds.InitialReservationBytes);
        Assert.Equal(16_777_216, response.Thresholds.ReservationIncrementBytes);
        Assert.Equal(4_194_304, response.Thresholds.ReceiveGuardChunkBytes);
        Assert.Null(response.LastRejection);
    }

    [Fact]
    public void ToStatusResponse_IncludesLatestRejectionSummary()
    {
        var snapshot = new StorageVolumeSnapshot(
            Guid.NewGuid(),
            "/data/spool",
            StorageVolumeStatus.Critical,
            1000,
            50,
            0,
            0,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);
        var occurredAt = new DateTimeOffset(2026, 12, 22, 1, 2, 3, TimeSpan.Zero);
        var rejection = new StorageProtectionEventEntry(
            snapshot.VolumeId,
            StorageProtectionEventType.CapacityRejected,
            null,
            StorageVolumeStatus.Critical,
            "STORAGE_PROTECTION_CRITICAL",
            "critical",
            1000,
            50,
            0,
            10,
            100,
            "1.2.3",
            occurredAt);

        var response = StorageApiMapper.ToStatusResponse(snapshot, new StorageOptions(), rejection);

        var summary = Assert.IsType<StorageRejectionSummaryResponse>(response.LastRejection);
        Assert.Equal("CapacityRejected", summary.EventType);
        Assert.Equal("STORAGE_PROTECTION_CRITICAL", summary.ReasonCode);
        Assert.Equal("critical", summary.ReasonMessage);
        Assert.Equal(occurredAt, summary.OccurredAt);
        Assert.Equal("1.2.3", summary.SopInstanceUid);
    }

    [Fact]
    public void ToEventResponse_MapsAllFields()
    {
        var id = Guid.NewGuid();
        var occurredAt = DateTimeOffset.UtcNow;
        var entry = new StorageProtectionEventEntry(
            Guid.NewGuid(),
            StorageProtectionEventType.StateChanged,
            StorageVolumeStatus.Warning,
            StorageVolumeStatus.Critical,
            "CAPACITY_THRESHOLD_TRANSITION",
            "transition",
            1000,
            80,
            10,
            10,
            100,
            null,
            occurredAt,
            id);

        var response = StorageApiMapper.ToEventResponse(entry);

        Assert.Equal(id, response.Id);
        Assert.Equal("StateChanged", response.EventType);
        Assert.Equal("Warning", response.FromStatus);
        Assert.Equal("Critical", response.ToStatus);
        Assert.Equal(80, response.FreeBytes);
        Assert.Equal(10, response.ThresholdPercent);
        Assert.Equal(100, response.ThresholdBytes);
        Assert.Equal(occurredAt, response.OccurredAt);
    }

    [Theory]
    [InlineData(null, null, null, null, null, 50)]
    [InlineData(null, null, null, "1", "10", 10)]
    [InlineData(null, null, "occurredAt:asc", "2", "25", 25)]
    public void TryParseEventQuery_AppliesDefaults(
        string? from,
        string? to,
        string? sort,
        string? page,
        string? pageSize,
        int expectedLimit)
    {
        var parsed = StorageApiMapper.TryParseEventQuery(
            from,
            to,
            null,
            page,
            pageSize,
            sort,
            out var query,
            out var errors);

        Assert.True(parsed);
        Assert.Empty(errors);
        Assert.Equal(expectedLimit, query!.Limit);
        Assert.Equal(((int.TryParse(page, out var p) ? p : 1) - 1) * expectedLimit, query.Offset);
    }

    [Fact]
    public void TryParseEventQuery_ParsesEventTypeCaseInsensitively()
    {
        var parsed = StorageApiMapper.TryParseEventQuery(
            null,
            null,
            "capacityrejected",
            null,
            null,
            null,
            out var query,
            out var errors);

        Assert.True(parsed);
        Assert.Empty(errors);
        Assert.Equal(StorageProtectionEventType.CapacityRejected, query!.EventType);
    }

    [Fact]
    public void TryParseEventQuery_RejectsInvalidParameters()
    {
        var from = DateTimeOffset.UtcNow;
        var parsed = StorageApiMapper.TryParseEventQuery(
            from.ToString("O"),
            from.AddMinutes(-1).ToString("O"),
            "NotAnEvent",
            "0",
            "201",
            "unknown",
            out var query,
            out var errors);

        Assert.False(parsed);
        Assert.Null(query);
        Assert.Equal(5, errors.Count);
    }

    [Theory]
    [InlineData("not-a-date", "from must be an ISO-8601 date-time.")]
    public void TryParseEventQuery_RejectsInvalidDate(string from, string expectedError)
    {
        var parsed = StorageApiMapper.TryParseEventQuery(
            from,
            null,
            null,
            null,
            null,
            null,
            out _,
            out var errors);

        Assert.False(parsed);
        Assert.Contains(expectedError, errors);
    }

    [Fact]
    public void TryParseEventQuery_ParsesSortDirection()
    {
        var parsed = StorageApiMapper.TryParseEventQuery(
            null,
            null,
            null,
            "2",
            "20",
            "eventType:asc",
            out var query,
            out var errors);

        Assert.True(parsed);
        Assert.Empty(errors);
        Assert.Equal(StorageProtectionEventSortField.EventType, query!.SortField);
        Assert.False(query.SortDescending);
        Assert.Equal(20, query.Offset);
    }

    [Fact]
    public void ToPagedResponse_MapsItemsAndPaging()
    {
        var entry = new StorageProtectionEventEntry(
            Guid.NewGuid(),
            StorageProtectionEventType.CapacityRejected,
            null,
            StorageVolumeStatus.Critical,
            "CAPACITY",
            "critical",
            1000,
            50,
            0,
            10,
            100,
            "1.2.3",
            DateTimeOffset.UtcNow);
        var query = new StorageProtectionEventQuery(
            null,
            null,
            null,
            Limit: 50,
            Offset: 100,
            StorageProtectionEventSortField.OccurredAt,
            SortDescending: true);

        var response = StorageApiMapper.ToPagedResponse(
            new StorageProtectionEventQueryResult([entry], 3),
            query);

        Assert.Equal(3, response.Total);
        Assert.Equal(3, response.Page);
        Assert.Equal(50, response.PageSize);
        var item = Assert.Single(response.Items);
        Assert.Equal(entry.Id, item.Id);
        Assert.Throws<ArgumentNullException>(
            () => StorageApiMapper.ToPagedResponse(null!, query));
        Assert.Throws<ArgumentNullException>(
            () => StorageApiMapper.ToPagedResponse(
                new StorageProtectionEventQueryResult([], 0),
                null!));
    }

    [Fact]
    public void PolicyMapping_RoundTripsSnapshotAndRequest()
    {
        var request = new StoragePolicyWriteRequest(
            30,
            new TimeOnly(1, 30),
            new TimeOnly(4, 0),
            true,
            true,
            true);
        var snapshot = StorageApiMapper.ToPolicySnapshot(request);

        var response = StorageApiMapper.ToPolicyResponse(snapshot);

        Assert.Equal(30, response.RetentionDays);
        Assert.Equal(new TimeOnly(1, 30), response.SyncWindowStart);
        Assert.Equal(new TimeOnly(4, 0), response.SyncWindowEnd);
        Assert.True(response.CleanupEnabled);
        Assert.True(response.AllowCleanupWithoutArchive);
    }

    [Theory]
    [InlineData(StorageVolumeStatus.Normal, true)]
    [InlineData(StorageVolumeStatus.Warning, true)]
    [InlineData(StorageVolumeStatus.Critical, false)]
    [InlineData(StorageVolumeStatus.Recovery, false)]
    [InlineData(StorageVolumeStatus.Offline, false)]
    public void ToStatusResponse_ReceptionAllowed_OnlyForNormalAndWarning(
        StorageVolumeStatus status,
        bool expected)
    {
        var snapshot = new StorageVolumeSnapshot(
            Guid.NewGuid(),
            "/data/spool",
            status,
            1000,
            500,
            0,
            0,
            DateTimeOffset.UtcNow,
            null);

        var response = StorageApiMapper.ToStatusResponse(snapshot, new StorageOptions());

        Assert.Equal(expected, response.ReceptionAllowed);
    }

    [Fact]
    public void ToStatusResponse_ReceptionNotAllowed_WhenNeverChecked()
    {
        var snapshot = new StorageVolumeSnapshot(
            Guid.NewGuid(),
            "/data/spool",
            StorageVolumeStatus.Normal,
            1000,
            900,
            0,
            0,
            null,
            null);

        var response = StorageApiMapper.ToStatusResponse(snapshot, new StorageOptions());

        Assert.False(response.ReceptionAllowed);
        Assert.Equal(90, response.FreePercent, 3);
    }

    [Fact]
    public void ToStatusResponse_HandlesZeroCapacity()
    {
        var snapshot = new StorageVolumeSnapshot(
            Guid.NewGuid(),
            "/data/spool",
            StorageVolumeStatus.Offline,
            0,
            0,
            0,
            0,
            DateTimeOffset.UtcNow,
            null);

        var response = StorageApiMapper.ToStatusResponse(snapshot, new StorageOptions());

        Assert.Equal(0, response.FreePercent);
    }
}
