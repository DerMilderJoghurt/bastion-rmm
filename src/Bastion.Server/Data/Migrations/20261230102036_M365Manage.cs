using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class M365Manage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "cloud",
                table: "workflow_runs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "granted",
                table: "m365_tenants",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "manage",
                table: "m365_tenants",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "summary_json",
                table: "m365_areas",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "m365_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    subject = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    steps_json = table.Column<string>(type: "jsonb", nullable: false),
                    state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    started_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_m365_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_m365_runs_m365_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "m365_tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "m365_templates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    data_json = table.Column<string>(type: "jsonb", nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_m365_templates", x => x.id);
                    table.ForeignKey(
                        name: "fk_m365_templates_m365_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "m365_tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_m365_runs_tenant_id_started_utc",
                table: "m365_runs",
                columns: new[] { "tenant_id", "started_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_m365_templates_tenant_id",
                table: "m365_templates",
                column: "tenant_id");

            // Störungen bei Microsoft sind kein Alarm mehr. Wer den Check will, legt ihn von Hand wieder an.
            migrationBuilder.Sql("DELETE FROM checks WHERE sensor = 'm365-health' AND m365_tenant_id IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "m365_runs");

            migrationBuilder.DropTable(
                name: "m365_templates");

            migrationBuilder.DropColumn(
                name: "cloud",
                table: "workflow_runs");

            migrationBuilder.DropColumn(
                name: "granted",
                table: "m365_tenants");

            migrationBuilder.DropColumn(
                name: "manage",
                table: "m365_tenants");

            migrationBuilder.DropColumn(
                name: "summary_json",
                table: "m365_areas");
        }
    }
}
