using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ImagingFlow.Gateway.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTransferJobStateMachine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "created_at",
                table: "transfer_job",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.AddColumn<string>(
                name: "last_error_code",
                table: "transfer_job",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_error_message",
                table: "transfer_job",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "lease_expires_at",
                table: "transfer_job",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "lease_owner",
                table: "transfer_job",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "route_rule_id",
                table: "transfer_job",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "route_snapshot_hash",
                table: "transfer_job",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "status_changed_at",
                table: "transfer_job",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.CreateIndex(
                name: "IX_transfer_job_lease_expires_at",
                table: "transfer_job",
                column: "lease_expires_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_transfer_job_lease_expires_at",
                table: "transfer_job");

            migrationBuilder.DropColumn(
                name: "created_at",
                table: "transfer_job");

            migrationBuilder.DropColumn(
                name: "last_error_code",
                table: "transfer_job");

            migrationBuilder.DropColumn(
                name: "last_error_message",
                table: "transfer_job");

            migrationBuilder.DropColumn(
                name: "lease_expires_at",
                table: "transfer_job");

            migrationBuilder.DropColumn(
                name: "lease_owner",
                table: "transfer_job");

            migrationBuilder.DropColumn(
                name: "route_rule_id",
                table: "transfer_job");

            migrationBuilder.DropColumn(
                name: "route_snapshot_hash",
                table: "transfer_job");

            migrationBuilder.DropColumn(
                name: "status_changed_at",
                table: "transfer_job");
        }
    }
}
