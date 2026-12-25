using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class VulnEpss : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Bisher kam die Liste nur von der CISA.
            migrationBuilder.AddColumn<bool>(
                name: "cisa",
                table: "vuln_exploited",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "eu",
                table: "vuln_exploited",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "vuln_epss",
                columns: table => new
                {
                    cve = table.Column<long>(type: "bigint", nullable: false),
                    score = table.Column<float>(type: "real", nullable: false),
                    percentile = table.Column<float>(type: "real", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_epss", x => x.cve);
                });

            migrationBuilder.CreateTable(
                name: "vuln_euvd",
                columns: table => new
                {
                    cve = table.Column<long>(type: "bigint", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vuln_euvd", x => x.cve);
                });

            // Lücken, die bisher nur eine Distribution nennt: Hier darf die EUVD ergänzen. CVE.org und NVD nennen immer ein Datum.
            migrationBuilder.Sql("UPDATE vuln_cves SET rank = -1 WHERE rank = 0 AND published_utc IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "vuln_epss");

            migrationBuilder.DropTable(
                name: "vuln_euvd");

            migrationBuilder.DropColumn(
                name: "cisa",
                table: "vuln_exploited");

            migrationBuilder.DropColumn(
                name: "eu",
                table: "vuln_exploited");
        }
    }
}
