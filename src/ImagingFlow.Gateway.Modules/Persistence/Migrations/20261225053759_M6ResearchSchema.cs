using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ImagingFlow.Gateway.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class M6ResearchSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "excluded_reasons",
                table: "research_query",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "filter_snapshot",
                table: "research_query",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "matched_object_ids",
                table: "research_query",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "burned_in_override",
                table: "export_job",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cleaned_at",
                table: "export_job",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "created_at",
                table: "export_job",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<string>(
                name: "error_code",
                table: "export_job",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "error_message",
                table: "export_job",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "paused_at",
                table: "export_job",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "body_part_examined",
                table: "dicom_object",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "series_date",
                table: "dicom_object",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "study_date",
                table: "dicom_object",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_key_hash",
                table: "deident_mapping",
                type: "character varying(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("UPDATE deident_mapping SET source_key_hash = md5(id::text) WHERE source_key_hash = '';");

            migrationBuilder.CreateTable(
                name: "export_cleanup_record",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    deleted_bytes = table.Column<long>(type: "bigint", nullable: false),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_export_cleanup_record", x => x.id);
                    table.ForeignKey(
                        name: "FK_export_cleanup_record_export_job_export_job_id",
                        column: x => x.export_job_id,
                        principalTable: "export_job",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_deident_mapping_export_job_id_entity_type_source_key_hash",
                table: "deident_mapping",
                columns: new[] { "export_job_id", "entity_type", "source_key_hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_export_cleanup_record_export_job_id",
                table: "export_cleanup_record",
                column: "export_job_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "export_cleanup_record");

            migrationBuilder.DropIndex(
                name: "IX_deident_mapping_export_job_id_entity_type_source_key_hash",
                table: "deident_mapping");

            migrationBuilder.DropColumn(
                name: "excluded_reasons",
                table: "research_query");

            migrationBuilder.DropColumn(
                name: "filter_snapshot",
                table: "research_query");

            migrationBuilder.DropColumn(
                name: "matched_object_ids",
                table: "research_query");

            migrationBuilder.DropColumn(
                name: "burned_in_override",
                table: "export_job");

            migrationBuilder.DropColumn(
                name: "cleaned_at",
                table: "export_job");

            migrationBuilder.DropColumn(
                name: "created_at",
                table: "export_job");

            migrationBuilder.DropColumn(
                name: "error_code",
                table: "export_job");

            migrationBuilder.DropColumn(
                name: "error_message",
                table: "export_job");

            migrationBuilder.DropColumn(
                name: "paused_at",
                table: "export_job");

            migrationBuilder.DropColumn(
                name: "body_part_examined",
                table: "dicom_object");

            migrationBuilder.DropColumn(
                name: "series_date",
                table: "dicom_object");

            migrationBuilder.DropColumn(
                name: "study_date",
                table: "dicom_object");

            migrationBuilder.DropColumn(
                name: "source_key_hash",
                table: "deident_mapping");
        }
    }
}
