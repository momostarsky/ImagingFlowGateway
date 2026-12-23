using ImagingFlow.Gateway.Core.Configuration;
using ImagingFlow.Gateway.Core.Contracts;
using ImagingFlow.Gateway.Observability;
using Microsoft.Extensions.Logging.Abstractions;

namespace UnitTests.Observability;

public sealed class AlertEvaluatorTests
{
    private static readonly ObservabilityOptions Options = new()
    {
        AlertCooldownSeconds = 300,
        DeadLetterGrowthThreshold = 10,
        DeadLetterGrowthWindowMinutes = 15,
    };

    [Fact]
    public async Task Evaluate_DatabaseUnreachable_WritesCriticalAlertAndAudit()
    {
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var store = new FakeAlertStore();
        var audit = new FakeAuditWriter();
        var signals = new StubSignals(count: 99);
        var evaluator = Create(new StubProbe(false), signals, store, audit, now);

        await evaluator.EvaluateAsync(CancellationToken.None);

        var alert = Assert.Single(store.Stored);
        Assert.Equal(AlertTypes.DatabaseUnavailable, alert.AlertType);
        Assert.Equal(AlertDedupKeys.DatabaseUnavailable, alert.DedupKey);
        Assert.Equal(AlertSeverities.Critical, alert.Severity);
        Assert.Equal(AlertStatuses.Open, alert.Status);
        Assert.Equal(now, alert.TriggeredAt);
        Assert.Equal(0, signals.Calls);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(AlertAuditActions.Actor, entry.Actor);
        Assert.Equal(AlertAuditActions.Triggered, entry.Action);
        Assert.Equal("alert:database_unavailable", entry.Resource);
    }

    [Fact]
    public async Task Evaluate_DatabaseUnreachableTwiceWithinCooldown_DeduplicatesByDedupKey()
    {
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var store = new FakeAlertStore();
        var clock = new FixedTimeProvider(now);
        var evaluator = Create(new StubProbe(false), new StubSignals(0), store, new FakeAuditWriter(), clock);

        await evaluator.EvaluateAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(60));
        await evaluator.EvaluateAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(300));
        await evaluator.EvaluateAsync(CancellationToken.None);

        Assert.Equal(2, store.Stored.Count);
        Assert.Equal(3, store.Attempts.Count);
    }

    [Fact]
    public async Task Evaluate_DeadLetterGrowthAboveThreshold_WritesWarningAlert()
    {
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var store = new FakeAlertStore();
        var audit = new FakeAuditWriter();
        var signals = new StubSignals(11);
        var evaluator = Create(new StubProbe(true), signals, store, audit, now);

        await evaluator.EvaluateAsync(CancellationToken.None);

        var alert = Assert.Single(store.Stored);
        Assert.Equal(AlertTypes.DeadLetterGrowth, alert.AlertType);
        Assert.Equal(AlertSeverities.Warning, alert.Severity);
        Assert.Contains("11 jobs", alert.Message, StringComparison.Ordinal);
        Assert.Equal(now.AddMinutes(-15), signals.LastSince);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal($"alert:{AlertTypes.DeadLetterGrowth}", entry.Resource);
    }

    [Fact]
    public async Task Evaluate_DeadLetterCountAtThreshold_DoesNotWriteAlert()
    {
        var store = new FakeAlertStore();
        var evaluator = Create(
            new StubProbe(true),
            new StubSignals(10),
            store,
            new FakeAuditWriter(),
            new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));

        await evaluator.EvaluateAsync(CancellationToken.None);

        Assert.Empty(store.Stored);
        Assert.Empty(store.Attempts);
    }

    [Fact]
    public async Task Evaluate_SignalSourceFailure_IsSwallowed()
    {
        var store = new FakeAlertStore();
        var signals = new StubSignals(0) { Throw = true };
        var evaluator = Create(
            new StubProbe(true),
            signals,
            store,
            new FakeAuditWriter(),
            new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));

        await evaluator.EvaluateAsync(CancellationToken.None);

        Assert.Empty(store.Stored);
    }

    [Fact]
    public async Task Evaluate_AuditFailure_DoesNotLoseWrittenAlert()
    {
        var store = new FakeAlertStore();
        var audit = new FakeAuditWriter { Throw = true };
        var evaluator = Create(
            new StubProbe(false),
            new StubSignals(0),
            store,
            audit,
            new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));

        await evaluator.EvaluateAsync(CancellationToken.None);

        Assert.Single(store.Stored);
    }

    [Theory]
    [InlineData(LicenseState.Missing, false, null)]
    [InlineData(LicenseState.Valid, false, null)]
    public async Task Evaluate_LicenseMissingOrValid_DoesNotWriteAlert(
        LicenseState state,
        bool inGracePeriod,
        string? reasonCode)
    {
        var store = new FakeAlertStore();
        var evaluator = CreateWithLicense(
            new StubLicenseService(CreateLicenseSnapshot(state, inGracePeriod, reasonCode)),
            store,
            new FakeAuditWriter());

        await evaluator.EvaluateAsync(CancellationToken.None);

        Assert.Empty(store.Stored);
        Assert.Empty(store.Attempts);
    }

    [Fact]
    public async Task Evaluate_LicenseInvalid_WritesCriticalAlertAndAudit()
    {
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var store = new FakeAlertStore();
        var audit = new FakeAuditWriter();
        var evaluator = CreateWithLicense(
            new StubLicenseService(CreateLicenseSnapshot(
                LicenseState.Invalid,
                false,
                LicenseFailureCodes.SignatureInvalid)),
            store,
            audit,
            now);

        await evaluator.EvaluateAsync(CancellationToken.None);

        var alert = Assert.Single(store.Stored);
        Assert.Equal(AlertTypes.LicenseInvalid, alert.AlertType);
        Assert.Equal(AlertDedupKeys.LicenseInvalid, alert.DedupKey);
        Assert.Equal(AlertSeverities.Critical, alert.Severity);
        Assert.Contains(LicenseFailureCodes.SignatureInvalid, alert.Message, StringComparison.Ordinal);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal("alert:license_invalid", entry.Resource);
    }

    [Fact]
    public async Task Evaluate_LicenseExpiredInGracePeriod_WritesWarningAlert()
    {
        var store = new FakeAlertStore();
        var evaluator = CreateWithLicense(
            new StubLicenseService(CreateLicenseSnapshot(
                LicenseState.Expired,
                true,
                LicenseReasonCodes.ExpiredGracePeriod)),
            store,
            new FakeAuditWriter());

        await evaluator.EvaluateAsync(CancellationToken.None);

        var alert = Assert.Single(store.Stored);
        Assert.Equal(AlertTypes.LicenseExpired, alert.AlertType);
        Assert.Equal(AlertDedupKeys.LicenseExpiredGracePeriod, alert.DedupKey);
        Assert.Equal(AlertSeverities.Warning, alert.Severity);
    }

    [Fact]
    public async Task Evaluate_LicenseExpiredBeyondGracePeriod_WritesCriticalAlert()
    {
        var store = new FakeAlertStore();
        var evaluator = CreateWithLicense(
            new StubLicenseService(CreateLicenseSnapshot(
                LicenseState.Expired,
                false,
                LicenseReasonCodes.Expired)),
            store,
            new FakeAuditWriter());

        await evaluator.EvaluateAsync(CancellationToken.None);

        var alert = Assert.Single(store.Stored);
        Assert.Equal(AlertTypes.LicenseExpired, alert.AlertType);
        Assert.Equal(AlertDedupKeys.LicenseExpiredDisabled, alert.DedupKey);
        Assert.Equal(AlertSeverities.Critical, alert.Severity);
    }

    [Fact]
    public async Task Evaluate_LicenseExpiredRepeatedWithinCooldown_KeepsSingleAlert()
    {
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));
        var store = new FakeAlertStore();
        var evaluator = CreateWithLicense(
            new StubLicenseService(CreateLicenseSnapshot(
                LicenseState.Expired,
                false,
                LicenseReasonCodes.Expired)),
            store,
            new FakeAuditWriter(),
            clock);

        await evaluator.EvaluateAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(60));
        await evaluator.EvaluateAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(300));
        await evaluator.EvaluateAsync(CancellationToken.None);

        Assert.Equal(2, store.Stored.Count);
        Assert.Equal(3, store.Attempts.Count);
    }

    [Fact]
    public async Task Evaluate_LicenseServiceFailure_IsSwallowed()
    {
        var store = new FakeAlertStore();
        var evaluator = CreateWithLicense(
            new ThrowingLicenseService(),
            store,
            new FakeAuditWriter());

        await evaluator.EvaluateAsync(CancellationToken.None);

        Assert.Empty(store.Stored);
    }

    [Fact]
    public async Task Evaluate_LicenseServiceCancelledDuringShutdown_Propagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var evaluator = CreateWithLicense(
            new ThrowingLicenseService(cts.Token),
            new FakeAlertStore(),
            new FakeAuditWriter());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => evaluator.EvaluateAsync(cts.Token));
    }

    private static LicenseSnapshot CreateLicenseSnapshot(
        LicenseState state,
        bool inGracePeriod,
        string? reasonCode)
        => new(
            state,
            inGracePeriod,
            null,
            null,
            null,
            [],
            reasonCode ?? LicenseReasonCodes.Valid);

    private static AlertEvaluator CreateWithLicense(
        ILicenseService licenseService,
        IAlertEventStore store,
        IAuditEventWriter audit,
        DateTimeOffset? now = null)
        => CreateWithLicense(
            licenseService,
            store,
            audit,
            new FixedTimeProvider(now ?? new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero)));

    private static AlertEvaluator CreateWithLicense(
        ILicenseService licenseService,
        IAlertEventStore store,
        IAuditEventWriter audit,
        TimeProvider timeProvider)
        => new(
            new StubProbe(true),
            new StubSignals(0),
            store,
            audit,
            Options,
            NullLogger<AlertEvaluator>.Instance,
            timeProvider,
            licenseService);

    private static AlertEvaluator Create(
        IDatabaseHealthProbe probe,
        ITransferJobAlertSignalSource signals,
        IAlertEventStore store,
        IAuditEventWriter audit,
        DateTimeOffset now)
        => Create(probe, signals, store, audit, new FixedTimeProvider(now));

    private static AlertEvaluator Create(
        IDatabaseHealthProbe probe,
        ITransferJobAlertSignalSource signals,
        IAlertEventStore store,
        IAuditEventWriter audit,
        TimeProvider timeProvider)
        => new(
            probe,
            signals,
            store,
            audit,
            Options,
            NullLogger<AlertEvaluator>.Instance,
            timeProvider);

    private sealed class StubLicenseService : ILicenseService
    {
        private readonly LicenseSnapshot _snapshot;

        public StubLicenseService(LicenseSnapshot snapshot)
        {
            _snapshot = snapshot;
        }

        public LicenseSnapshot GetSnapshot() => _snapshot;
    }

    private sealed class ThrowingLicenseService : ILicenseService
    {
        private readonly CancellationToken _cancellationToken;

        public ThrowingLicenseService(CancellationToken cancellationToken = default)
        {
            _cancellationToken = cancellationToken;
        }

        public LicenseSnapshot GetSnapshot()
        {
            _cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("license failure");
        }
    }

    private sealed class StubProbe : IDatabaseHealthProbe
    {
        private readonly bool _canConnect;

        public StubProbe(bool canConnect)
        {
            _canConnect = canConnect;
        }

        public Task<DatabaseHealthProbeResult> CheckAsync(CancellationToken cancellationToken)
            => Task.FromResult(_canConnect
                ? new DatabaseHealthProbeResult(true, true)
                : new DatabaseHealthProbeResult(false, false, "DATABASE_UNREACHABLE"));
    }

    private sealed class StubSignals : ITransferJobAlertSignalSource
    {
        private readonly int _count;

        public StubSignals(int count)
        {
            _count = count;
        }

        public int Calls { get; private set; }

        public DateTimeOffset? LastSince { get; private set; }

        public bool Throw { get; init; }

        public Task<int> CountDeadLettersSinceAsync(DateTimeOffset since, CancellationToken cancellationToken)
        {
            Calls++;
            LastSince = since;
            if (Throw)
            {
                throw new InvalidOperationException("signal failure");
            }

            return Task.FromResult(_count);
        }
    }

    private sealed class FakeAlertStore : IAlertEventStore
    {
        public List<AlertEventWriteRequest> Attempts { get; } = [];

        public List<AlertEventRecord> Stored { get; } = [];

        public Task<AlertEventRecord?> TryWriteAsync(
            AlertEventWriteRequest request,
            TimeSpan cooldown,
            CancellationToken cancellationToken)
        {
            Attempts.Add(request);
            var existing = Stored.LastOrDefault(item => string.Equals(item.DedupKey, request.DedupKey, StringComparison.Ordinal));
            if (existing is not null && request.TriggeredAt - existing.TriggeredAt < cooldown)
            {
                return Task.FromResult<AlertEventRecord?>(null);
            }

            var record = new AlertEventRecord(
                Guid.NewGuid(),
                request.AlertType,
                request.DedupKey,
                request.Severity,
                request.Message,
                AlertStatuses.Open,
                request.TriggeredAt);
            Stored.Add(record);
            return Task.FromResult<AlertEventRecord?>(record);
        }

        public Task<AlertEventQueryResult> QueryAsync(AlertEventQuery query, CancellationToken cancellationToken)
            => Task.FromResult(new AlertEventQueryResult([.. Stored], Stored.Count));
    }

    private sealed class FakeAuditWriter : IAuditEventWriter
    {
        public List<AuditEntry> Entries { get; } = [];

        public bool Throw { get; init; }

        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
        {
            if (Throw)
            {
                throw new InvalidOperationException("audit failure");
            }

            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
