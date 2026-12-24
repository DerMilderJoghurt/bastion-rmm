using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class WorkTimes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "work_views_json",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "work_times",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    user_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    start_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    unknown = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_times", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_work_times_agent_id",
                table: "work_times",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_times_customer_id",
                table: "work_times",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_times_start_utc",
                table: "work_times",
                column: "start_utc");

            // Alte Einträge des Activity Feeds übernehmen: Das Ende steht dort samt Dauer („Dauer 1 h 5 min“, „Dauer 3 min 20 s“), der Start ergibt sich daraus.
            migrationBuilder.Sql("""
                INSERT INTO work_times (id, type, agent_id, device_name, customer_id, customer_name, user_id, user_name, start_utc, seen_utc, end_utc, unknown)
                SELECT gen_random_uuid(),
                    CASE a.action WHEN 'remote.end' THEN 'remote' WHEN 'background.end' THEN 'background' WHEN 'shell.end' THEN 'shell' WHEN 'files.end' THEN 'files' WHEN 'tunnel.close' THEN 'url' WHEN 'proxmox.console.end' THEN 'console'
                        ELSE COALESCE((SELECT CASE s.action WHEN 'connect.ssh' THEN 'ssh' WHEN 'connect.rdp' THEN 'rdp' ELSE 'vpn' END FROM audit_log s
                            WHERE s.agent_id = a.agent_id AND s.user_name = a.user_name AND s.action IN ('connect.ssh', 'connect.rdp', 'connect.device', 'connect.network') AND s.success
                                AND abs(extract(epoch FROM a.time_utc - d.length - s.time_utc)) < 75 ORDER BY abs(extract(epoch FROM a.time_utc - d.length - s.time_utc)) LIMIT 1), 'connect') END,
                    a.agent_id, a.target, a.customer_id, a.customer_name, a.user_id, a.user_name, a.time_utc - d.length, a.time_utc, a.time_utc, false
                FROM audit_log a CROSS JOIN LATERAL (SELECT make_interval(hours => COALESCE(substring(a.details FROM '(\d{1,6}) h')::int, 0), mins => COALESCE(substring(a.details FROM '(\d{1,4}) min')::int, 0), secs => COALESCE(substring(a.details FROM '(\d{1,4}) s$')::int, 0)) AS length) d
                WHERE a.action IN ('remote.end', 'background.end', 'shell.end', 'files.end', 'tunnel.close', 'proxmox.console.end', 'connect.end') AND a.success AND a.details ~ '^Dauer \d';
                INSERT INTO work_times (id, type, agent_id, device_name, customer_id, customer_name, user_id, user_name, start_utc, seen_utc, end_utc, unknown)
                SELECT gen_random_uuid(), CASE action WHEN 'rustdesk.connect' THEN 'rustdesk' WHEN 'registry.view' THEN 'registry' ELSE 'events' END, agent_id, target, customer_id, customer_name, user_id, user_name, time_utc, time_utc, NULL, true
                FROM audit_log WHERE action IN ('rustdesk.connect', 'registry.view', 'events.view') AND success;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "work_times");

            migrationBuilder.DropColumn(
                name: "work_views_json",
                table: "users");
        }
    }
}
