using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class VulnFolders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "skipped",
                table: "vuln_scans",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ignored_by",
                table: "vuln_programs",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ignored_scope",
                table: "vuln_programs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "places",
                table: "vuln_programs",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "skipped",
                table: "vuln_scans");

            migrationBuilder.DropColumn(
                name: "ignored_by",
                table: "vuln_programs");

            migrationBuilder.DropColumn(
                name: "ignored_scope",
                table: "vuln_programs");

            migrationBuilder.DropColumn(
                name: "places",
                table: "vuln_programs");
        }
    }
}
