using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

public sealed class GatewayDbContext(DbContextOptions<GatewayDbContext> options) : DbContext(options)
{
    public DbSet<DicomNode> DicomNodes => Set<DicomNode>();

    public DbSet<RouteRule> RouteRules => Set<RouteRule>();

    public DbSet<DicomObject> DicomObjects => Set<DicomObject>();

    public DbSet<TransferJob> TransferJobs => Set<TransferJob>();

    public DbSet<TransferAttempt> TransferAttempts => Set<TransferAttempt>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<AppUser> AppUsers => Set<AppUser>();

    public DbSet<ApiToken> ApiTokens => Set<ApiToken>();

    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();

    public DbSet<StorageVolume> StorageVolumes => Set<StorageVolume>();

    public DbSet<StorageObject> StorageObjects => Set<StorageObject>();

    public DbSet<StorageProtectionEvent> StorageProtectionEvents => Set<StorageProtectionEvent>();

    public DbSet<ArchiveJob> ArchiveJobs => Set<ArchiveJob>();

    public DbSet<ArchiveAttempt> ArchiveAttempts => Set<ArchiveAttempt>();

    public DbSet<ArchiveCopy> ArchiveCopies => Set<ArchiveCopy>();

    public DbSet<CleanupJob> CleanupJobs => Set<CleanupJob>();

    public DbSet<CleanupRecord> CleanupRecords => Set<CleanupRecord>();

    public DbSet<StoragePolicy> StoragePolicies => Set<StoragePolicy>();

    public DbSet<DeidentificationProfile> DeidentificationProfiles => Set<DeidentificationProfile>();

    public DbSet<ResearchQuery> ResearchQueries => Set<ResearchQuery>();

    public DbSet<ExportJob> ExportJobs => Set<ExportJob>();

    public DbSet<ExportItem> ExportItems => Set<ExportItem>();

    public DbSet<DeidentMapping> DeidentMappings => Set<DeidentMapping>();

    public DbSet<ExportCleanupRecord> ExportCleanupRecords => Set<ExportCleanupRecord>();

    public DbSet<AlertEvent> AlertEvents => Set<AlertEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(GatewayDbContext).Assembly);
    }
}
