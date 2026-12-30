using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScriptBatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "batch_id",
                table: "script_runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "script_batches",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    script_id = table.Column<Guid>(type: "uuid", nullable: true),
                    number = table.Column<int>(type: "integer", nullable: false),
                    definition_json = table.Column<string>(type: "text", nullable: true),
                    actor = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_script_batches", x => x.id);
                    table.ForeignKey(
                        name: "fk_script_batches_scripts_script_id",
                        column: x => x.script_id,
                        principalTable: "scripts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "script_batch_devices",
                columns: table => new
                {
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    problem = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_script_batch_devices", x => new { x.batch_id, x.agent_id });
                    table.ForeignKey(
                        name: "fk_script_batch_devices_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_script_batch_devices_script_batches_batch_id",
                        column: x => x.batch_id,
                        principalTable: "script_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_script_runs_batch_id",
                table: "script_runs",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_script_batch_devices_agent_id",
                table: "script_batch_devices",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_script_batches_created_utc",
                table: "script_batches",
                column: "created_utc");

            migrationBuilder.CreateIndex(
                name: "ix_script_batches_script_id",
                table: "script_batches",
                column: "script_id");

            migrationBuilder.AddForeignKey(
                name: "fk_script_runs_script_batches_batch_id",
                table: "script_runs",
                column: "batch_id",
                principalTable: "script_batches",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_script_runs_script_batches_batch_id",
                table: "script_runs");

            migrationBuilder.DropTable(
                name: "script_batch_devices");

            migrationBuilder.DropTable(
                name: "script_batches");

            migrationBuilder.DropIndex(
                name: "ix_script_runs_batch_id",
                table: "script_runs");

            migrationBuilder.DropColumn(
                name: "batch_id",
                table: "script_runs");
        }
    }
}
