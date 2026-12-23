using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ImagingFlow.Gateway.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAlertEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "alert_event",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    alert_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    dedup_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    severity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    message = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    triggered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_alert_event", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_alert_event_alert_type",
                table: "alert_event",
                column: "alert_type");

            migrationBuilder.CreateIndex(
                name: "IX_alert_event_dedup_key_triggered_at",
                table: "alert_event",
                columns: new[] { "dedup_key", "triggered_at" });

            migrationBuilder.CreateIndex(
                name: "IX_alert_event_triggered_at",
                table: "alert_event",
                column: "triggered_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "alert_event");
        }
    }
}
