using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class VulnNeeds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "needs",
                table: "vuln_ranges",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "condition",
                table: "vuln_findings",
                type: "text",
                nullable: true);

            // Voraussetzungen stehen erst in neu gelesenen Daten. NVD und Microsoft lädt Bastion deshalb einmal ganz neu, bis dahin gelten die alten Einträge.
            migrationBuilder.Sql("update vuln_feeds set fetched_utc = null, state = null where key like 'nvd:%' or key like 'msrc:%'; update vuln_feeds set state = null where key = 'nvd'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "needs",
                table: "vuln_ranges");

            migrationBuilder.DropColumn(
                name: "condition",
                table: "vuln_findings");
        }
    }
}
