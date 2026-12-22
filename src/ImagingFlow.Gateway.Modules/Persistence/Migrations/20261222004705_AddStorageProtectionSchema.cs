using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ImagingFlow.Gateway.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStorageProtectionSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "reserved_bytes",
                table: "storage_volume",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "spool_used_bytes",
                table: "storage_volume",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "state_changed_at",
                table: "storage_volume",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "candidate_bytes",
                table: "cleanup_job",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "candidate_count",
                table: "cleanup_job",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "mode",
                table: "cleanup_job",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "DryRun");

            migrationBuilder.CreateTable(
                name: "storage_protection_event",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    volume_id = table.Column<Guid>(type: "uuid", nullable: true),
                    event_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    from_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    to_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    reason_message = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    capacity_bytes = table.Column<long>(type: "bigint", nullable: false),
                    free_bytes = table.Column<long>(type: "bigint", nullable: false),
                    reserved_bytes = table.Column<long>(type: "bigint", nullable: false),
                    threshold_percent = table.Column<double>(type: "double precision", nullable: true),
                    threshold_bytes = table.Column<long>(type: "bigint", nullable: true),
                    sop_instance_uid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_storage_protection_event", x => x.id);
                    table.ForeignKey(
                        name: "FK_storage_protection_event_storage_volume_volume_id",
                        column: x => x.volume_id,
                        principalTable: "storage_volume",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_storage_protection_event_event_type",
                table: "storage_protection_event",
                column: "event_type");

            migrationBuilder.CreateIndex(
                name: "IX_storage_protection_event_occurred_at",
                table: "storage_protection_event",
                column: "occurred_at");

            migrationBuilder.CreateIndex(
                name: "IX_storage_protection_event_volume_id",
                table: "storage_protection_event",
                column: "volume_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "storage_protection_event");

            migrationBuilder.DropColumn(
                name: "reserved_bytes",
                table: "storage_volume");

            migrationBuilder.DropColumn(
                name: "spool_used_bytes",
                table: "storage_volume");

            migrationBuilder.DropColumn(
                name: "state_changed_at",
                table: "storage_volume");

            migrationBuilder.DropColumn(
                name: "candidate_bytes",
                table: "cleanup_job");

            migrationBuilder.DropColumn(
                name: "candidate_count",
                table: "cleanup_job");

            migrationBuilder.DropColumn(
                name: "mode",
                table: "cleanup_job");
        }
    }
}
