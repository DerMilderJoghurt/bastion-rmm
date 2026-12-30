using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class JobExitCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "for_workflows",
                table: "scripts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "warn_alarm",
                table: "jobs",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "warn");

            // Workflows nahmen bisher Skripte mit Einsatz „Job“. Wer bei einem Fehler keinen Alarm wollte, bekam auch bei einer Warnung keinen.
            migrationBuilder.Sql("UPDATE scripts SET for_workflows = for_jobs");
            migrationBuilder.Sql("UPDATE jobs SET warn_alarm = 'none' WHERE alarm = 'none'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "for_workflows",
                table: "scripts");

            migrationBuilder.DropColumn(
                name: "warn_alarm",
                table: "jobs");
        }
    }
}
