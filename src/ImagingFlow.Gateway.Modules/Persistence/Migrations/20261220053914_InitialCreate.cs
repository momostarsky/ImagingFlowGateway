using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ImagingFlow.Gateway.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "archive_job",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    window = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_archive_job", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "audit_event",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    action = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    resource = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_event", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cleanup_job",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deleted_count = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cleanup_job", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "deidentification_profile",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    profile_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    basic_profile = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    option_flags = table.Column<string>(type: "jsonb", nullable: false),
                    date_shift_days = table.Column<int>(type: "integer", nullable: true),
                    rule_table_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    rule_snapshot_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_deidentification_profile", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "dicom_node",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ae_title = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    host = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    port = table.Column<int>(type: "integer", nullable: false),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dicom_node", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "dicom_object",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sop_instance_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    sop_class_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    study_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    series_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    modality = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    file_path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    size = table.Column<long>(type: "bigint", nullable: false),
                    checksum = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    source_ae_title = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dicom_object", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "research_query",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    filter_expression = table.Column<string>(type: "jsonb", nullable: false),
                    matched_study_count = table.Column<int>(type: "integer", nullable: false),
                    matched_object_count = table.Column<int>(type: "integer", nullable: false),
                    estimated_bytes = table.Column<long>(type: "bigint", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_research_query", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "route_rule",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    conditions = table.Column<string>(type: "jsonb", nullable: false),
                    destination_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_route_rule", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "storage_policy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    retention_days = table.Column<int>(type: "integer", nullable: false),
                    sync_window_start = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    sync_window_end = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    cleanup_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    allow_cleanup_without_archive = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_storage_policy", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "storage_volume",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    protocol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    capacity = table.Column<long>(type: "bigint", nullable: false),
                    free_bytes = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    last_checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_storage_volume", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "system_setting",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    value = table.Column<string>(type: "text", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_system_setting", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "archive_attempt",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    archive_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    result = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    error_message = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_archive_attempt", x => x.id);
                    table.ForeignKey(
                        name: "FK_archive_attempt_archive_job_archive_job_id",
                        column: x => x.archive_job_id,
                        principalTable: "archive_job",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_archive_attempt_dicom_object_object_id",
                        column: x => x.object_id,
                        principalTable: "dicom_object",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "storage_object",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    local_path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    local_size = table.Column<long>(type: "bigint", nullable: false),
                    checksum_algorithm = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    checksum_value = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    local_storage_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    archive_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    local_created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    archive_verified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    local_deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_storage_object", x => x.id);
                    table.ForeignKey(
                        name: "FK_storage_object_dicom_object_object_id",
                        column: x => x.object_id,
                        principalTable: "dicom_object",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "transfer_job",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    destination_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_retry_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_transfer_job", x => x.id);
                    table.ForeignKey(
                        name: "FK_transfer_job_dicom_node_destination_id",
                        column: x => x.destination_id,
                        principalTable: "dicom_node",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_transfer_job_dicom_object_object_id",
                        column: x => x.object_id,
                        principalTable: "dicom_object",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "export_job",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    query_id = table.Column<Guid>(type: "uuid", nullable: false),
                    profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    profile_snapshot_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    destination_path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    total_objects = table.Column<int>(type: "integer", nullable: false),
                    exported_objects = table.Column<int>(type: "integer", nullable: false),
                    failed_objects = table.Column<int>(type: "integer", nullable: false),
                    reserved_bytes = table.Column<long>(type: "bigint", nullable: false),
                    manifest_sha256 = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    package_sha256 = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_export_job", x => x.id);
                    table.ForeignKey(
                        name: "FK_export_job_deidentification_profile_profile_id",
                        column: x => x.profile_id,
                        principalTable: "deidentification_profile",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_export_job_research_query_query_id",
                        column: x => x.query_id,
                        principalTable: "research_query",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "archive_copy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    volume_id = table.Column<Guid>(type: "uuid", nullable: false),
                    remote_path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    size = table.Column<long>(type: "bigint", nullable: false),
                    checksum = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    verified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_archive_copy", x => x.id);
                    table.ForeignKey(
                        name: "FK_archive_copy_dicom_object_object_id",
                        column: x => x.object_id,
                        principalTable: "dicom_object",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_archive_copy_storage_volume_volume_id",
                        column: x => x.volume_id,
                        principalTable: "storage_volume",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "transfer_attempt",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    result = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    error_message = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_transfer_attempt", x => x.id);
                    table.ForeignKey(
                        name: "FK_transfer_attempt_transfer_job_job_id",
                        column: x => x.job_id,
                        principalTable: "transfer_job",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "deident_mapping",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entity_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source_key = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    target_value = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_deident_mapping", x => x.id);
                    table.ForeignKey(
                        name: "FK_deident_mapping_export_job_export_job_id",
                        column: x => x.export_job_id,
                        principalTable: "export_job",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "export_item",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    output_path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    output_sop_instance_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    error_message = table.Column<string>(type: "text", nullable: true),
                    validation_result = table.Column<string>(type: "jsonb", nullable: true),
                    burned_in_risk = table.Column<bool>(type: "boolean", nullable: false),
                    checksum = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_export_item", x => x.id);
                    table.ForeignKey(
                        name: "FK_export_item_dicom_object_object_id",
                        column: x => x.object_id,
                        principalTable: "dicom_object",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_export_item_export_job_export_job_id",
                        column: x => x.export_job_id,
                        principalTable: "export_job",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_archive_attempt_archive_job_id",
                table: "archive_attempt",
                column: "archive_job_id");

            migrationBuilder.CreateIndex(
                name: "IX_archive_attempt_object_id",
                table: "archive_attempt",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "IX_archive_copy_object_id_volume_id",
                table: "archive_copy",
                columns: new[] { "object_id", "volume_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_archive_copy_volume_id",
                table: "archive_copy",
                column: "volume_id");

            migrationBuilder.CreateIndex(
                name: "IX_archive_job_status",
                table: "archive_job",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "IX_audit_event_timestamp",
                table: "audit_event",
                column: "timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_cleanup_job_status",
                table: "cleanup_job",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "IX_deident_mapping_export_job_id_entity_type_source_key",
                table: "deident_mapping",
                columns: new[] { "export_job_id", "entity_type", "source_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_deidentification_profile_name_version",
                table: "deidentification_profile",
                columns: new[] { "name", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_dicom_node_ae_title",
                table: "dicom_node",
                column: "ae_title");

            migrationBuilder.CreateIndex(
                name: "IX_dicom_object_series_uid",
                table: "dicom_object",
                column: "series_uid");

            migrationBuilder.CreateIndex(
                name: "IX_dicom_object_sop_instance_uid",
                table: "dicom_object",
                column: "sop_instance_uid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_dicom_object_study_uid",
                table: "dicom_object",
                column: "study_uid");

            migrationBuilder.CreateIndex(
                name: "IX_export_item_export_job_id_object_id",
                table: "export_item",
                columns: new[] { "export_job_id", "object_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_export_item_object_id",
                table: "export_item",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "IX_export_job_profile_id",
                table: "export_job",
                column: "profile_id");

            migrationBuilder.CreateIndex(
                name: "IX_export_job_query_id",
                table: "export_job",
                column: "query_id");

            migrationBuilder.CreateIndex(
                name: "IX_export_job_status",
                table: "export_job",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "IX_route_rule_priority",
                table: "route_rule",
                column: "priority");

            migrationBuilder.CreateIndex(
                name: "IX_storage_object_object_id",
                table: "storage_object",
                column: "object_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_storage_volume_path",
                table: "storage_volume",
                column: "path",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_transfer_attempt_job_id",
                table: "transfer_attempt",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "IX_transfer_job_destination_id",
                table: "transfer_job",
                column: "destination_id");

            migrationBuilder.CreateIndex(
                name: "IX_transfer_job_object_id",
                table: "transfer_job",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "IX_transfer_job_status_next_retry_at",
                table: "transfer_job",
                columns: new[] { "status", "next_retry_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "archive_attempt");

            migrationBuilder.DropTable(
                name: "archive_copy");

            migrationBuilder.DropTable(
                name: "audit_event");

            migrationBuilder.DropTable(
                name: "cleanup_job");

            migrationBuilder.DropTable(
                name: "deident_mapping");

            migrationBuilder.DropTable(
                name: "export_item");

            migrationBuilder.DropTable(
                name: "route_rule");

            migrationBuilder.DropTable(
                name: "storage_object");

            migrationBuilder.DropTable(
                name: "storage_policy");

            migrationBuilder.DropTable(
                name: "system_setting");

            migrationBuilder.DropTable(
                name: "transfer_attempt");

            migrationBuilder.DropTable(
                name: "archive_job");

            migrationBuilder.DropTable(
                name: "storage_volume");

            migrationBuilder.DropTable(
                name: "export_job");

            migrationBuilder.DropTable(
                name: "transfer_job");

            migrationBuilder.DropTable(
                name: "deidentification_profile");

            migrationBuilder.DropTable(
                name: "research_query");

            migrationBuilder.DropTable(
                name: "dicom_node");

            migrationBuilder.DropTable(
                name: "dicom_object");
        }
    }
}
