using ImagingFlow.Gateway.Core.Domain;
using ImagingFlow.Gateway.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ImagingFlow.Gateway.Persistence.Configurations;

internal sealed class DicomNodeConfiguration : IEntityTypeConfiguration<DicomNode>
{
    public void Configure(EntityTypeBuilder<DicomNode> builder)
    {
        builder.ToTable("dicom_node");
        builder.HasKey(node => node.Id);
        builder.Property(node => node.Id).HasColumnName("id");
        builder.Property(node => node.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        builder.Property(node => node.AeTitle).HasColumnName("ae_title").HasMaxLength(16).IsRequired();
        builder.Property(node => node.Host).HasColumnName("host").HasMaxLength(255);
        builder.Property(node => node.Port).HasColumnName("port");
        builder.Property(node => node.Role).HasColumnName("role").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(node => node.Enabled).HasColumnName("enabled");
        builder.Property(node => node.UseTls).HasColumnName("use_tls");
        builder.HasIndex(node => node.AeTitle);
    }
}

internal sealed class RouteRuleConfiguration : IEntityTypeConfiguration<RouteRule>
{
    public void Configure(EntityTypeBuilder<RouteRule> builder)
    {
        builder.ToTable("route_rule");
        builder.HasKey(rule => rule.Id);
        builder.Property(rule => rule.Id).HasColumnName("id");
        builder.Property(rule => rule.Priority).HasColumnName("priority");
        builder.Property(rule => rule.Conditions).HasColumnName("conditions").HasColumnType("jsonb").IsRequired();
        builder.Property(rule => rule.DestinationIds).HasColumnName("destination_ids").HasColumnType("uuid[]").IsRequired();
        builder.Property(rule => rule.Enabled).HasColumnName("enabled");
        builder.HasIndex(rule => rule.Priority);
    }
}

internal sealed class DicomObjectConfiguration : IEntityTypeConfiguration<DicomObject>
{
    public void Configure(EntityTypeBuilder<DicomObject> builder)
    {
        builder.ToTable("dicom_object");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("id");
        builder.Property(item => item.SopInstanceUid).HasColumnName("sop_instance_uid").HasMaxLength(64).IsRequired();
        builder.Property(item => item.SopClassUid).HasColumnName("sop_class_uid").HasMaxLength(64).IsRequired();
        builder.Property(item => item.StudyUid).HasColumnName("study_uid").HasMaxLength(64).IsRequired();
        builder.Property(item => item.SeriesUid).HasColumnName("series_uid").HasMaxLength(64).IsRequired();
        builder.Property(item => item.Modality).HasColumnName("modality").HasMaxLength(16);
        builder.Property(item => item.StudyDate).HasColumnName("study_date");
        builder.Property(item => item.SeriesDate).HasColumnName("series_date");
        builder.Property(item => item.BodyPartExamined).HasColumnName("body_part_examined").HasMaxLength(64);
        builder.Property(item => item.FilePath).HasColumnName("file_path").HasMaxLength(1024).IsRequired();
        builder.Property(item => item.Size).HasColumnName("size");
        builder.Property(item => item.Checksum).HasColumnName("checksum").HasMaxLength(128).IsRequired();
        builder.Property(item => item.SourceAeTitle).HasColumnName("source_ae_title").HasMaxLength(16);
        builder.Property(item => item.ReceivedAt).HasColumnName("received_at");
        builder.Property(item => item.RoutingStatus).HasColumnName("routing_status").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(item => item.RouteRuleId).HasColumnName("route_rule_id");
        builder.HasIndex(item => item.SopInstanceUid).IsUnique();
        builder.HasIndex(item => item.StudyUid);
        builder.HasIndex(item => item.SeriesUid);
    }
}

internal sealed class TransferJobConfiguration : IEntityTypeConfiguration<TransferJob>
{
    public void Configure(EntityTypeBuilder<TransferJob> builder)
    {
        builder.ToTable("transfer_job");
        builder.HasKey(job => job.Id);
        builder.Property(job => job.Id).HasColumnName("id");
        builder.Property(job => job.ObjectId).HasColumnName("object_id");
        builder.Property(job => job.DestinationId).HasColumnName("destination_id");
        builder.Property(job => job.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(job => job.Attempts).HasColumnName("attempts");
        builder.Property(job => job.NextRetryAt).HasColumnName("next_retry_at");
        builder.Property(job => job.LeaseOwner).HasColumnName("lease_owner").HasMaxLength(200);
        builder.Property(job => job.LeaseExpiresAt).HasColumnName("lease_expires_at");
        builder.Property(job => job.LastErrorCode).HasColumnName("last_error_code").HasMaxLength(64);
        builder.Property(job => job.LastErrorMessage).HasColumnName("last_error_message");
        builder.Property(job => job.StatusChangedAt).HasColumnName("status_changed_at").HasDefaultValueSql("now()");
        builder.Property(job => job.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");
        builder.Property(job => job.RouteRuleId).HasColumnName("route_rule_id");
        builder.Property(job => job.RouteSnapshotHash).HasColumnName("route_snapshot_hash").HasMaxLength(128);
        builder.HasIndex(job => new { job.Status, job.NextRetryAt });
        builder.HasIndex(job => job.ObjectId);
        builder.HasIndex(job => job.DestinationId);
        builder.HasIndex(job => job.LeaseExpiresAt);
        builder.HasOne<DicomObject>().WithMany().HasForeignKey(job => job.ObjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<DicomNode>().WithMany().HasForeignKey(job => job.DestinationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TransferAttemptConfiguration : IEntityTypeConfiguration<TransferAttempt>
{
    public void Configure(EntityTypeBuilder<TransferAttempt> builder)
    {
        builder.ToTable("transfer_attempt");
        builder.HasKey(attempt => attempt.Id);
        builder.Property(attempt => attempt.Id).HasColumnName("id");
        builder.Property(attempt => attempt.JobId).HasColumnName("job_id");
        builder.Property(attempt => attempt.StartedAt).HasColumnName("started_at");
        builder.Property(attempt => attempt.EndedAt).HasColumnName("ended_at");
        builder.Property(attempt => attempt.Result).HasColumnName("result").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(attempt => attempt.ErrorCode).HasColumnName("error_code").HasMaxLength(64);
        builder.Property(attempt => attempt.ErrorMessage).HasColumnName("error_message");
        builder.HasIndex(attempt => attempt.JobId);
        builder.HasOne<TransferJob>().WithMany().HasForeignKey(attempt => attempt.JobId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AuditEventConfiguration : IEntityTypeConfiguration<AuditEvent>
{
    public void Configure(EntityTypeBuilder<AuditEvent> builder)
    {
        builder.ToTable("audit_event");
        builder.HasKey(audit => audit.Id);
        builder.Property(audit => audit.Id).HasColumnName("id");
        builder.Property(audit => audit.Actor).HasColumnName("actor").HasMaxLength(200).IsRequired();
        builder.Property(audit => audit.Action).HasColumnName("action").HasMaxLength(200).IsRequired();
        builder.Property(audit => audit.Resource).HasColumnName("resource").HasMaxLength(500).IsRequired();
        builder.Property(audit => audit.Timestamp).HasColumnName("timestamp");
        builder.Property(audit => audit.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.HasIndex(audit => audit.Timestamp);
    }
}

internal sealed class SystemSettingConfiguration : IEntityTypeConfiguration<SystemSetting>
{
    public void Configure(EntityTypeBuilder<SystemSetting> builder)
    {
        builder.ToTable("system_setting");
        builder.HasKey(setting => setting.Key);
        builder.Property(setting => setting.Key).HasColumnName("key").HasMaxLength(200);
        builder.Property(setting => setting.Value).HasColumnName("value").IsRequired();
        builder.Property(setting => setting.UpdatedAt).HasColumnName("updated_at");
    }
}

internal sealed class StorageVolumeConfiguration : IEntityTypeConfiguration<StorageVolume>
{
    public void Configure(EntityTypeBuilder<StorageVolume> builder)
    {
        builder.ToTable("storage_volume");
        builder.HasKey(volume => volume.Id);
        builder.Property(volume => volume.Id).HasColumnName("id");
        builder.Property(volume => volume.Path).HasColumnName("path").HasMaxLength(1024).IsRequired();
        builder.Property(volume => volume.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(volume => volume.Protocol).HasColumnName("protocol").HasMaxLength(32);
        builder.Property(volume => volume.Capacity).HasColumnName("capacity");
        builder.Property(volume => volume.FreeBytes).HasColumnName("free_bytes");
        builder.Property(volume => volume.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(volume => volume.LastCheckedAt).HasColumnName("last_checked_at");
        builder.Property(volume => volume.SpoolUsedBytes).HasColumnName("spool_used_bytes");
        builder.Property(volume => volume.ReservedBytes).HasColumnName("reserved_bytes");
        builder.Property(volume => volume.StateChangedAt).HasColumnName("state_changed_at");
        builder.HasIndex(volume => volume.Path).IsUnique();
    }
}

internal sealed class StorageProtectionEventConfiguration : IEntityTypeConfiguration<StorageProtectionEvent>
{
    public const int MaxReasonCodeLength = 64;
    public const int MaxReasonMessageLength = 1024;

    public void Configure(EntityTypeBuilder<StorageProtectionEvent> builder)
    {
        builder.ToTable("storage_protection_event");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("id");
        builder.Property(item => item.VolumeId).HasColumnName("volume_id");
        builder.Property(item => item.EventType).HasColumnName("event_type").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(item => item.FromStatus).HasColumnName("from_status").HasConversion<string>().HasMaxLength(16);
        builder.Property(item => item.ToStatus).HasColumnName("to_status").HasConversion<string>().HasMaxLength(16);
        builder.Property(item => item.ReasonCode).HasColumnName("reason_code").HasMaxLength(MaxReasonCodeLength);
        builder.Property(item => item.ReasonMessage).HasColumnName("reason_message").HasMaxLength(MaxReasonMessageLength);
        builder.Property(item => item.CapacityBytes).HasColumnName("capacity_bytes");
        builder.Property(item => item.FreeBytes).HasColumnName("free_bytes");
        builder.Property(item => item.ReservedBytes).HasColumnName("reserved_bytes");
        builder.Property(item => item.ThresholdPercent).HasColumnName("threshold_percent");
        builder.Property(item => item.ThresholdBytes).HasColumnName("threshold_bytes");
        builder.Property(item => item.SopInstanceUid).HasColumnName("sop_instance_uid").HasMaxLength(64);
        builder.Property(item => item.OccurredAt).HasColumnName("occurred_at");
        builder.HasIndex(item => item.EventType);
        builder.HasIndex(item => item.OccurredAt);
        builder.HasIndex(item => item.VolumeId);
        builder.HasOne<StorageVolume>().WithMany().HasForeignKey(item => item.VolumeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class StorageObjectConfiguration : IEntityTypeConfiguration<StorageObject>
{
    public void Configure(EntityTypeBuilder<StorageObject> builder)
    {
        builder.ToTable("storage_object");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("id");
        builder.Property(item => item.ObjectId).HasColumnName("object_id");
        builder.Property(item => item.LocalPath).HasColumnName("local_path").HasMaxLength(1024).IsRequired();
        builder.Property(item => item.LocalSize).HasColumnName("local_size");
        builder.Property(item => item.ChecksumAlgorithm).HasColumnName("checksum_algorithm").HasMaxLength(32).IsRequired();
        builder.Property(item => item.ChecksumValue).HasColumnName("checksum_value").HasMaxLength(128).IsRequired();
        builder.Property(item => item.LocalStorageStatus).HasColumnName("local_storage_status").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(item => item.ArchiveStatus).HasColumnName("archive_status").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(item => item.LocalCreatedAt).HasColumnName("local_created_at");
        builder.Property(item => item.ArchiveVerifiedAt).HasColumnName("archive_verified_at");
        builder.Property(item => item.LocalDeletedAt).HasColumnName("local_deleted_at");
        builder.HasIndex(item => item.ObjectId).IsUnique();
        builder.HasOne<DicomObject>().WithMany().HasForeignKey(item => item.ObjectId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ArchiveJobConfiguration : IEntityTypeConfiguration<ArchiveJob>
{
    public void Configure(EntityTypeBuilder<ArchiveJob> builder)
    {
        builder.ToTable("archive_job");
        builder.HasKey(job => job.Id);
        builder.Property(job => job.Id).HasColumnName("id");
        builder.Property(job => job.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(job => job.Window).HasColumnName("window").HasMaxLength(64);
        builder.Property(job => job.WindowStart).HasColumnName("window_start");
        builder.Property(job => job.WindowEnd).HasColumnName("window_end");
        builder.Property(job => job.TotalObjects).HasColumnName("total_objects");
        builder.Property(job => job.CompletedObjects).HasColumnName("completed_objects");
        builder.Property(job => job.FailedObjects).HasColumnName("failed_objects");
        builder.Property(job => job.StartedAt).HasColumnName("started_at");
        builder.Property(job => job.FinishedAt).HasColumnName("finished_at");
        builder.Property(job => job.CancelledAt).HasColumnName("cancelled_at");
        builder.HasIndex(job => job.Status);
    }
}

internal sealed class ArchiveAttemptConfiguration : IEntityTypeConfiguration<ArchiveAttempt>
{
    public void Configure(EntityTypeBuilder<ArchiveAttempt> builder)
    {
        builder.ToTable("archive_attempt");
        builder.HasKey(attempt => attempt.Id);
        builder.Property(attempt => attempt.Id).HasColumnName("id");
        builder.Property(attempt => attempt.ArchiveJobId).HasColumnName("archive_job_id");
        builder.Property(attempt => attempt.ObjectId).HasColumnName("object_id");
        builder.Property(attempt => attempt.StartedAt).HasColumnName("started_at");
        builder.Property(attempt => attempt.EndedAt).HasColumnName("ended_at");
        builder.Property(attempt => attempt.Result).HasColumnName("result").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(attempt => attempt.ErrorCode).HasColumnName("error_code").HasMaxLength(64);
        builder.Property(attempt => attempt.ErrorMessage).HasColumnName("error_message");
        builder.Property(attempt => attempt.BytesTransferred).HasColumnName("bytes_transferred");
        builder.Property(attempt => attempt.ResumeOffset).HasColumnName("resume_offset");
        builder.Property(attempt => attempt.ChecksumRemote).HasColumnName("checksum_remote").HasMaxLength(128);
        builder.HasIndex(attempt => attempt.ArchiveJobId);
        builder.HasIndex(attempt => new { attempt.ObjectId, attempt.StartedAt });
        builder.HasOne<ArchiveJob>().WithMany().HasForeignKey(attempt => attempt.ArchiveJobId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<DicomObject>().WithMany().HasForeignKey(attempt => attempt.ObjectId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ArchiveCopyConfiguration : IEntityTypeConfiguration<ArchiveCopy>
{
    public void Configure(EntityTypeBuilder<ArchiveCopy> builder)
    {
        builder.ToTable("archive_copy");
        builder.HasKey(copy => copy.Id);
        builder.Property(copy => copy.Id).HasColumnName("id");
        builder.Property(copy => copy.ObjectId).HasColumnName("object_id");
        builder.Property(copy => copy.VolumeId).HasColumnName("volume_id");
        builder.Property(copy => copy.RemotePath).HasColumnName("remote_path").HasMaxLength(1024).IsRequired();
        builder.Property(copy => copy.Size).HasColumnName("size");
        builder.Property(copy => copy.Checksum).HasColumnName("checksum").HasMaxLength(128).IsRequired();
        builder.Property(copy => copy.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(copy => copy.VerifiedAt).HasColumnName("verified_at");
        builder.Property(copy => copy.VerifiedSize).HasColumnName("verified_size");
        builder.Property(copy => copy.AttemptCount).HasColumnName("attempt_count");
        builder.HasIndex(copy => new { copy.ObjectId, copy.VolumeId }).IsUnique();
        builder.HasOne<DicomObject>().WithMany().HasForeignKey(copy => copy.ObjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StorageVolume>().WithMany().HasForeignKey(copy => copy.VolumeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CleanupJobConfiguration : IEntityTypeConfiguration<CleanupJob>
{
    public void Configure(EntityTypeBuilder<CleanupJob> builder)
    {
        builder.ToTable("cleanup_job");
        builder.HasKey(job => job.Id);
        builder.Property(job => job.Id).HasColumnName("id");
        builder.Property(job => job.StartedAt).HasColumnName("started_at");
        builder.Property(job => job.FinishedAt).HasColumnName("finished_at");
        builder.Property(job => job.DeletedCount).HasColumnName("deleted_count");
        builder.Property(job => job.FailedCount).HasColumnName("failed_count");
        builder.Property(job => job.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(job => job.Mode).HasColumnName("mode").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(job => job.CandidateCount).HasColumnName("candidate_count");
        builder.Property(job => job.CandidateBytes).HasColumnName("candidate_bytes");
        builder.Property(job => job.TotalBytes).HasColumnName("total_bytes");
        builder.HasIndex(job => job.Status);
    }
}

internal sealed class CleanupRecordConfiguration : IEntityTypeConfiguration<CleanupRecord>
{
    public void Configure(EntityTypeBuilder<CleanupRecord> builder)
    {
        builder.ToTable("cleanup_record");
        builder.HasKey(record => record.Id);
        builder.Property(record => record.Id).HasColumnName("id");
        builder.Property(record => record.CleanupJobId).HasColumnName("cleanup_job_id");
        builder.Property(record => record.ObjectId).HasColumnName("object_id");
        builder.Property(record => record.LocalPath).HasColumnName("local_path").HasMaxLength(1024).IsRequired();
        builder.Property(record => record.SizeBytes).HasColumnName("size_bytes");
        builder.Property(record => record.VerifiedCopyId).HasColumnName("verified_copy_id");
        builder.Property(record => record.Reason).HasColumnName("reason").HasMaxLength(128).IsRequired();
        builder.Property(record => record.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(record => record.DeletedAt).HasColumnName("deleted_at");
        builder.Property(record => record.ErrorCode).HasColumnName("error_code").HasMaxLength(64);
        builder.Property(record => record.ErrorMessage).HasColumnName("error_message");
        builder.HasIndex(record => record.CleanupJobId);
        builder.HasIndex(record => record.ObjectId);
        builder.HasOne<CleanupJob>().WithMany().HasForeignKey(record => record.CleanupJobId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<DicomObject>().WithMany().HasForeignKey(record => record.ObjectId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class StoragePolicyConfiguration : IEntityTypeConfiguration<StoragePolicy>
{
    public void Configure(EntityTypeBuilder<StoragePolicy> builder)
    {
        builder.ToTable("storage_policy");
        builder.HasKey(policy => policy.Id);
        builder.Property(policy => policy.Id).HasColumnName("id");
        builder.Property(policy => policy.RetentionDays).HasColumnName("retention_days");
        builder.Property(policy => policy.SyncWindowStart).HasColumnName("sync_window_start");
        builder.Property(policy => policy.SyncWindowEnd).HasColumnName("sync_window_end");
        builder.Property(policy => policy.CleanupEnabled).HasColumnName("cleanup_enabled");
        builder.Property(policy => policy.AllowCleanupWithoutArchive).HasColumnName("allow_cleanup_without_archive");
    }
}

internal sealed class DeidentificationProfileConfiguration : IEntityTypeConfiguration<DeidentificationProfile>
{
    public void Configure(EntityTypeBuilder<DeidentificationProfile> builder)
    {
        builder.ToTable("deidentification_profile");
        builder.HasKey(profile => profile.Id);
        builder.Property(profile => profile.Id).HasColumnName("id");
        builder.Property(profile => profile.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        builder.Property(profile => profile.ProfileType).HasColumnName("profile_type").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(profile => profile.BasicProfile).HasColumnName("basic_profile").HasMaxLength(200).IsRequired();
        builder.Property(profile => profile.OptionFlags).HasColumnName("option_flags").HasColumnType("jsonb").IsRequired();
        builder.Property(profile => profile.DateShiftDays).HasColumnName("date_shift_days");
        builder.Property(profile => profile.RuleTableVersion).HasColumnName("rule_table_version").HasMaxLength(64).IsRequired();
        builder.Property(profile => profile.RuleSnapshotHash).HasColumnName("rule_snapshot_hash").HasMaxLength(128).IsRequired();
        builder.Property(profile => profile.Version).HasColumnName("version");
        builder.Property(profile => profile.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(profile => new { profile.Name, profile.Version }).IsUnique();
    }
}

internal sealed class ResearchQueryConfiguration : IEntityTypeConfiguration<ResearchQuery>
{
    public void Configure(EntityTypeBuilder<ResearchQuery> builder)
    {
        builder.ToTable("research_query");
        builder.HasKey(query => query.Id);
        builder.Property(query => query.Id).HasColumnName("id");
        builder.Property(query => query.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        builder.Property(query => query.FilterExpression).HasColumnName("filter_expression").HasColumnType("jsonb").IsRequired();
        builder.Property(query => query.FilterSnapshot).HasColumnName("filter_snapshot").HasColumnType("jsonb").IsRequired();
        builder.Property(query => query.MatchedObjectIds).HasColumnName("matched_object_ids").HasColumnType("jsonb").IsRequired();
        builder.Property(query => query.ExcludedReasons).HasColumnName("excluded_reasons").HasColumnType("jsonb").IsRequired();
        builder.Property(query => query.MatchedStudyCount).HasColumnName("matched_study_count");
        builder.Property(query => query.MatchedObjectCount).HasColumnName("matched_object_count");
        builder.Property(query => query.EstimatedBytes).HasColumnName("estimated_bytes");
        builder.Property(query => query.CreatedBy).HasColumnName("created_by").HasMaxLength(200).IsRequired();
        builder.Property(query => query.CreatedAt).HasColumnName("created_at");
    }
}

internal sealed class ExportJobConfiguration : IEntityTypeConfiguration<ExportJob>
{
    public void Configure(EntityTypeBuilder<ExportJob> builder)
    {
        builder.ToTable("export_job");
        builder.HasKey(job => job.Id);
        builder.Property(job => job.Id).HasColumnName("id");
        builder.Property(job => job.QueryId).HasColumnName("query_id");
        builder.Property(job => job.ProfileId).HasColumnName("profile_id");
        builder.Property(job => job.ProfileSnapshotHash).HasColumnName("profile_snapshot_hash").HasMaxLength(128).IsRequired();
        builder.Property(job => job.Status).HasColumnName("status").HasMaxLength(16)
            .HasConversion(
                status => status == ExportJobStatus.PausedByStorageProtection ? "PausedStorage" : status.ToString(),
                value => value == "PausedStorage" ? ExportJobStatus.PausedByStorageProtection : Enum.Parse<ExportJobStatus>(value))
            .IsRequired();
        builder.Property(job => job.DestinationPath).HasColumnName("destination_path").HasMaxLength(1024).IsRequired();
        builder.Property(job => job.TotalObjects).HasColumnName("total_objects");
        builder.Property(job => job.ExportedObjects).HasColumnName("exported_objects");
        builder.Property(job => job.FailedObjects).HasColumnName("failed_objects");
        builder.Property(job => job.ReservedBytes).HasColumnName("reserved_bytes");
        builder.Property(job => job.ManifestSha256).HasColumnName("manifest_sha256").HasMaxLength(128);
        builder.Property(job => job.PackageSha256).HasColumnName("package_sha256").HasMaxLength(128);
        builder.Property(job => job.StartedAt).HasColumnName("started_at");
        builder.Property(job => job.FinishedAt).HasColumnName("finished_at");
        builder.Property(job => job.PausedAt).HasColumnName("paused_at");
        builder.Property(job => job.CleanedAt).HasColumnName("cleaned_at");
        builder.Property(job => job.CreatedBy).HasColumnName("created_by").HasMaxLength(200).IsRequired();
        builder.Property(job => job.CreatedAt).HasColumnName("created_at");
        builder.Property(job => job.ErrorCode).HasColumnName("error_code").HasMaxLength(64);
        builder.Property(job => job.ErrorMessage).HasColumnName("error_message");
        builder.Property(job => job.BurnedInOverrideJson).HasColumnName("burned_in_override").HasColumnType("jsonb");
        builder.HasIndex(job => job.Status);
        builder.HasOne<ResearchQuery>().WithMany().HasForeignKey(job => job.QueryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<DeidentificationProfile>().WithMany().HasForeignKey(job => job.ProfileId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ExportItemConfiguration : IEntityTypeConfiguration<ExportItem>
{
    public void Configure(EntityTypeBuilder<ExportItem> builder)
    {
        builder.ToTable("export_item");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("id");
        builder.Property(item => item.ExportJobId).HasColumnName("export_job_id");
        builder.Property(item => item.ObjectId).HasColumnName("object_id");
        builder.Property(item => item.OutputPath).HasColumnName("output_path").HasMaxLength(1024).IsRequired();
        builder.Property(item => item.OutputSopInstanceUid).HasColumnName("output_sop_instance_uid").HasMaxLength(64).IsRequired();
        builder.Property(item => item.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(item => item.ErrorCode).HasColumnName("error_code").HasMaxLength(64);
        builder.Property(item => item.ErrorMessage).HasColumnName("error_message");
        builder.Property(item => item.ValidationResult).HasColumnName("validation_result").HasColumnType("jsonb");
        builder.Property(item => item.BurnedInRisk).HasColumnName("burned_in_risk");
        builder.Property(item => item.Checksum).HasColumnName("checksum").HasMaxLength(128);
        builder.HasIndex(item => new { item.ExportJobId, item.ObjectId }).IsUnique();
        builder.HasOne<ExportJob>().WithMany().HasForeignKey(item => item.ExportJobId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<DicomObject>().WithMany().HasForeignKey(item => item.ObjectId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DeidentMappingConfiguration : IEntityTypeConfiguration<DeidentMapping>
{
    public void Configure(EntityTypeBuilder<DeidentMapping> builder)
    {
        builder.ToTable("deident_mapping");
        builder.HasKey(mapping => mapping.Id);
        builder.Property(mapping => mapping.Id).HasColumnName("id");
        builder.Property(mapping => mapping.ExportJobId).HasColumnName("export_job_id");
        builder.Property(mapping => mapping.EntityType).HasColumnName("entity_type").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(mapping => mapping.SourceKey).HasColumnName("source_key").HasMaxLength(256).IsRequired();
        builder.Property(mapping => mapping.SourceKeyHash).HasColumnName("source_key_hash").HasMaxLength(128).IsRequired();
        builder.Property(mapping => mapping.TargetValue).HasColumnName("target_value").HasMaxLength(256).IsRequired();
        builder.Property(mapping => mapping.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(mapping => new { mapping.ExportJobId, mapping.EntityType, mapping.SourceKey }).IsUnique();
        builder.HasIndex(mapping => new { mapping.ExportJobId, mapping.EntityType, mapping.SourceKeyHash }).IsUnique();
        builder.HasOne<ExportJob>().WithMany().HasForeignKey(mapping => mapping.ExportJobId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ExportCleanupRecordConfiguration : IEntityTypeConfiguration<ExportCleanupRecord>
{
    public void Configure(EntityTypeBuilder<ExportCleanupRecord> builder)
    {
        builder.ToTable("export_cleanup_record");
        builder.HasKey(record => record.Id);
        builder.Property(record => record.Id).HasColumnName("id");
        builder.Property(record => record.ExportJobId).HasColumnName("export_job_id");
        builder.Property(record => record.Path).HasColumnName("path").HasMaxLength(1024).IsRequired();
        builder.Property(record => record.DeletedBytes).HasColumnName("deleted_bytes");
        builder.Property(record => record.Reason).HasColumnName("reason").HasMaxLength(200).IsRequired();
        builder.Property(record => record.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(record => record.CreatedAt).HasColumnName("created_at");
        builder.Property(record => record.DeletedAt).HasColumnName("deleted_at");
        builder.HasIndex(record => record.ExportJobId);
        builder.HasOne<ExportJob>().WithMany().HasForeignKey(record => record.ExportJobId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AlertEventConfiguration : IEntityTypeConfiguration<AlertEvent>
{
    public void Configure(EntityTypeBuilder<AlertEvent> builder)
    {
        builder.ToTable("alert_event");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("id");
        builder.Property(item => item.AlertType).HasColumnName("alert_type").HasMaxLength(64).IsRequired();
        builder.Property(item => item.DedupKey).HasColumnName("dedup_key").HasMaxLength(200).IsRequired();
        builder.Property(item => item.Severity).HasColumnName("severity").HasMaxLength(16).IsRequired();
        builder.Property(item => item.Message).HasColumnName("message").IsRequired();
        builder.Property(item => item.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        builder.Property(item => item.TriggeredAt).HasColumnName("triggered_at");
        builder.HasIndex(item => new { item.DedupKey, item.TriggeredAt });
        builder.HasIndex(item => item.TriggeredAt);
        builder.HasIndex(item => item.AlertType);
    }
}
