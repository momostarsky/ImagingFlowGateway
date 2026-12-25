using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ImagingFlow.Gateway.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStorageLifecycleSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "failed_count",
                table: "cleanup_job",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "total_bytes",
                table: "cleanup_job",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancelled_at",
                table: "archive_job",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "completed_objects",
                table: "archive_job",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "failed_objects",
                table: "archive_job",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "total_objects",
                table: "archive_job",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "window_end",
                table: "archive_job",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "window_start",
                table: "archive_job",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "attempt_count",
                table: "archive_copy",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "verified_size",
                table: "archive_copy",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "bytes_transferred",
                table: "archive_attempt",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "checksum_remote",
                table: "archive_attempt",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "error_code",
                table: "archive_attempt",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "resume_offset",
                table: "archive_attempt",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "cleanup_record",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    cleanup_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    object_id = table.Column<Guid>(type: "uuid", nullable: false),
                    local_path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    verified_copy_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    error_message = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cleanup_record", x => x.id);
                    table.ForeignKey(
                        name: "FK_cleanup_record_cleanup_job_cleanup_job_id",
                        column: x => x.cleanup_job_id,
                        principalTable: "cleanup_job",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_cleanup_record_dicom_object_object_id",
                        column: x => x.object_id,
                        principalTable: "dicom_object",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_archive_attempt_object_id_started_at",
                table: "archive_attempt",
                columns: new[] { "object_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "IX_cleanup_record_cleanup_job_id",
                table: "cleanup_record",
                column: "cleanup_job_id");

            migrationBuilder.CreateIndex(
                name: "IX_cleanup_record_object_id",
                table: "cleanup_record",
                column: "object_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cleanup_record");

            migrationBuilder.DropIndex(
                name: "IX_archive_attempt_object_id_started_at",
                table: "archive_attempt");

            migrationBuilder.DropColumn(
                name: "failed_count",
                table: "cleanup_job");

            migrationBuilder.DropColumn(
                name: "total_bytes",
                table: "cleanup_job");

            migrationBuilder.DropColumn(
                name: "cancelled_at",
                table: "archive_job");

            migrationBuilder.DropColumn(
                name: "completed_objects",
                table: "archive_job");

            migrationBuilder.DropColumn(
                name: "failed_objects",
                table: "archive_job");

            migrationBuilder.DropColumn(
                name: "total_objects",
                table: "archive_job");

            migrationBuilder.DropColumn(
                name: "window_end",
                table: "archive_job");

            migrationBuilder.DropColumn(
                name: "window_start",
                table: "archive_job");

            migrationBuilder.DropColumn(
                name: "attempt_count",
                table: "archive_copy");

            migrationBuilder.DropColumn(
                name: "verified_size",
                table: "archive_copy");

            migrationBuilder.DropColumn(
                name: "bytes_transferred",
                table: "archive_attempt");

            migrationBuilder.DropColumn(
                name: "checksum_remote",
                table: "archive_attempt");

            migrationBuilder.DropColumn(
                name: "error_code",
                table: "archive_attempt");

            migrationBuilder.DropColumn(
                name: "resume_offset",
                table: "archive_attempt");

            migrationBuilder.CreateIndex(
                name: "IX_archive_attempt_object_id",
                table: "archive_attempt",
                column: "object_id");
        }
    }
}
