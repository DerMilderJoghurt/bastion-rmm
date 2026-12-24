using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AgentLogsAndShutdowns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "log_position",
                table: "agents",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "end_kind",
                table: "agent_availability",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "agent_logs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    lines = table.Column<int>(type: "integer", nullable: false),
                    size = table.Column<int>(type: "integer", nullable: false),
                    bytes = table.Column<int>(type: "integer", nullable: false),
                    data = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agent_logs", x => x.id);
                    table.ForeignKey(
                        name: "fk_agent_logs_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_agent_logs_agent_id_id",
                table: "agent_logs",
                columns: new[] { "agent_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_agent_logs_at_utc",
                table: "agent_logs",
                column: "at_utc");

            // Wie frühere Zeiträume endeten, steht im Activity Feed, soweit es ihn noch gibt.
            migrationBuilder.Sql("""
                UPDATE agent_availability v SET end_kind = k.kind
                  FROM (SELECT DISTINCT ON (a.id) a.id, CASE l.action WHEN 'agent.restarting' THEN 'restart' WHEN 'agent.uninstalled' THEN 'removed' ELSE 'shutdown' END AS kind
                          FROM agent_availability a
                          JOIN audit_log l ON l.agent_id = a.agent_id AND l.action IN ('agent.shutdown', 'agent.restarting', 'agent.uninstalled')
                               AND l.time_utc BETWEEN greatest(a.start_utc, a.end_utc - interval '5 minutes') AND a.end_utc + interval '1 minute'
                         WHERE a.end_utc IS NOT NULL
                           AND NOT EXISTS (SELECT 1 FROM agent_availability n WHERE n.agent_id = a.agent_id AND n.start_utc > a.start_utc AND n.start_utc <= l.time_utc)
                         ORDER BY a.id, l.time_utc DESC) k
                 WHERE v.id = k.id;
                UPDATE agent_availability v SET end_kind = g.shutdown_kind
                  FROM agents g
                 WHERE g.id = v.agent_id AND g.shutdown_kind IS NOT NULL AND v.end_kind IS NULL AND v.end_utc IS NOT NULL
                   AND v.end_utc BETWEEN g.shutdown_utc - interval '1 minute' AND g.shutdown_utc + interval '5 minutes'
                   AND NOT EXISTS (SELECT 1 FROM agent_availability n WHERE n.agent_id = v.agent_id AND n.id > v.id);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "agent_logs");

            migrationBuilder.DropColumn(
                name: "log_position",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "end_kind",
                table: "agent_availability");
        }
    }
}
