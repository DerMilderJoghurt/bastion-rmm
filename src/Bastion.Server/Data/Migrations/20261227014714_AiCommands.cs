using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AiCommands : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_commands",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    windows_shell = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    windows_script = table.Column<string>(type: "text", nullable: false),
                    linux_script = table.Column<string>(type: "text", nullable: false),
                    mac_script = table.Column<string>(type: "text", nullable: false),
                    ai_allowed = table.Column<bool>(type: "boolean", nullable: false),
                    changes = table.Column<bool>(type: "boolean", nullable: false),
                    seconds = table.Column<int>(type: "integer", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_commands", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "ai_command_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    command_id = table.Column<Guid>(type: "uuid", nullable: true),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    shell = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    script = table.Column<string>(type: "text", nullable: false),
                    changes = table.Column<bool>(type: "boolean", nullable: false),
                    by_key = table.Column<bool>(type: "boolean", nullable: false),
                    actor = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    seconds = table.Column<int>(type: "integer", nullable: false),
                    started_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    exit_code = table.Column<int>(type: "integer", nullable: true),
                    output = table.Column<string>(type: "text", nullable: false),
                    errors = table.Column<string>(type: "text", nullable: false),
                    problem = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    milliseconds = table.Column<long>(type: "bigint", nullable: false),
                    timed_out = table.Column<bool>(type: "boolean", nullable: false),
                    truncated = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_command_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_ai_command_runs_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_ai_command_runs_ai_commands_command_id",
                        column: x => x.command_id,
                        principalTable: "ai_commands",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_command_runs_agent_id_started_utc",
                table: "ai_command_runs",
                columns: new[] { "agent_id", "started_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_command_runs_command_id",
                table: "ai_command_runs",
                column: "command_id");

            migrationBuilder.CreateIndex(
                name: "ix_ai_command_runs_started_utc",
                table: "ai_command_runs",
                column: "started_utc");

            migrationBuilder.CreateIndex(
                name: "ix_ai_commands_name",
                table: "ai_commands",
                column: "name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_command_runs");

            migrationBuilder.DropTable(
                name: "ai_commands");
        }
    }
}
