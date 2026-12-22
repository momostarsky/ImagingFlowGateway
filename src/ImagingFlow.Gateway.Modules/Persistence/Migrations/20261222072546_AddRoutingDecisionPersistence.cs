using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ImagingFlow.Gateway.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRoutingDecisionPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "route_rule_id",
                table: "dicom_object",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "routing_status",
                table: "dicom_object",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Pending");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "route_rule_id",
                table: "dicom_object");

            migrationBuilder.DropColumn(
                name: "routing_status",
                table: "dicom_object");
        }
    }
}
