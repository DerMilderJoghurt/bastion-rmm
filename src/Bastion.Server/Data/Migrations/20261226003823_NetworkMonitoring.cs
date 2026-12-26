using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class NetworkMonitoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_check_overrides_agents_agent_id",
                table: "check_overrides");

            migrationBuilder.DropCheckConstraint(
                name: "ck_maintenance_periods_owner",
                table: "maintenance_periods");

            migrationBuilder.AddColumn<string>(
                name: "macs_json",
                table: "snmp_walks",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "depends_on_id",
                table: "network_devices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "maintenance_by",
                table: "network_devices",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "maintenance_note",
                table: "network_devices",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "maintenance_set_utc",
                table: "network_devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "maintenance_until_utc",
                table: "network_devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "rest",
                table: "network_devices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "rest_certificate",
                table: "network_devices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "rest_port",
                table: "network_devices",
                type: "integer",
                nullable: false,
                defaultValue: 443);

            migrationBuilder.AddColumn<bool>(
                name: "rest_tls",
                table: "network_devices",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "rest_user",
                table: "network_devices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "ssh",
                table: "network_devices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ssh_host_key",
                table: "network_devices",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ssh_old_methods",
                table: "network_devices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ssh_port",
                table: "network_devices",
                type: "integer",
                nullable: false,
                defaultValue: 22);

            migrationBuilder.AddColumn<string>(
                name: "ssh_system",
                table: "network_devices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ssh_user",
                table: "network_devices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "network_device_id",
                table: "maintenance_periods",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "detail",
                table: "check_results",
                type: "text",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "end_reason",
                table: "check_alarms",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32,
                oldNullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "depends_on_id",
                table: "agents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "agent_ports",
                columns: table => new
                {
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    data_json = table.Column<string>(type: "jsonb", nullable: false),
                    data_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agent_ports", x => x.agent_id);
                    table.ForeignKey(
                        name: "fk_agent_ports_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agent_traffic",
                columns: table => new
                {
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    rates_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agent_traffic", x => new { x.agent_id, x.at_utc });
                    table.ForeignKey(
                        name: "fk_agent_traffic_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "check_memories",
                columns: table => new
                {
                    check_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_memories", x => new { x.check_id, x.device_id });
                    table.ForeignKey(
                        name: "fk_check_memories_checks_check_id",
                        column: x => x.check_id,
                        principalTable: "checks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_windows",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    network_device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    site_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    days = table.Column<int>(type: "integer", nullable: false),
                    start_minute = table.Column<int>(type: "integer", nullable: false),
                    minutes = table.Column<int>(type: "integer", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    last_start_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_maintenance_windows", x => x.id);
                    table.CheckConstraint("ck_maintenance_windows_owner", "num_nonnulls(agent_id, network_device_id, site_id, customer_id) = 1");
                    table.ForeignKey(
                        name: "fk_maintenance_windows_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_maintenance_windows_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_maintenance_windows_network_devices_network_device_id",
                        column: x => x.network_device_id,
                        principalTable: "network_devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_maintenance_windows_sites_site_id",
                        column: x => x.site_id,
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mikrotik_backups",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    export = table.Column<byte[]>(type: "bytea", nullable: false),
                    binary = table.Column<byte[]>(type: "bytea", nullable: true),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    size = table.Column<long>(type: "bigint", nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mikrotik_backups", x => x.id);
                    table.ForeignKey(
                        name: "fk_mikrotik_backups_network_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "network_devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mikrotik_flows",
                columns: table => new
                {
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    data_json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mikrotik_flows", x => new { x.device_id, x.at_utc });
                    table.ForeignKey(
                        name: "fk_mikrotik_flows_network_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "network_devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mikrotik_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    start_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    plan_json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mikrotik_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "mikrotik_templates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    script = table.Column<string>(type: "text", nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mikrotik_templates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "mikrotiks",
                columns: table => new
                {
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    data_json = table.Column<string>(type: "text", nullable: true),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    via = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    latest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    channel = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    backup_off = table.Column<bool>(type: "boolean", nullable: false),
                    backup_checked_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    backup_problem = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    flow = table.Column<bool>(type: "boolean", nullable: false),
                    flow_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    flow_problem = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    pending_json = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mikrotiks", x => x.device_id);
                    table.ForeignKey(
                        name: "fk_mikrotiks_network_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "network_devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "templates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    built_in = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    hint = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    json = table.Column<string>(type: "jsonb", nullable: false),
                    gone = table.Column<bool>(type: "boolean", nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_templates", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_periods_network_device_id",
                table: "maintenance_periods",
                column: "network_device_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_maintenance_periods_owner",
                table: "maintenance_periods",
                sql: "num_nonnulls(agent_id, network_device_id, site_id, customer_id) = 1");

            migrationBuilder.CreateIndex(
                name: "ix_agent_traffic_at_utc",
                table: "agent_traffic",
                column: "at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_windows_agent_id",
                table: "maintenance_windows",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_windows_customer_id",
                table: "maintenance_windows",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_windows_network_device_id",
                table: "maintenance_windows",
                column: "network_device_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_windows_site_id",
                table: "maintenance_windows",
                column: "site_id");

            migrationBuilder.CreateIndex(
                name: "ix_mikrotik_backups_device_id_at_utc",
                table: "mikrotik_backups",
                columns: new[] { "device_id", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_mikrotik_runs_created_utc",
                table: "mikrotik_runs",
                column: "created_utc");

            migrationBuilder.CreateIndex(
                name: "ix_templates_kind_built_in",
                table: "templates",
                columns: new[] { "kind", "built_in" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_maintenance_periods_network_devices_network_device_id",
                table: "maintenance_periods",
                column: "network_device_id",
                principalTable: "network_devices",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            // Die Schwachstellen zu Firmware stehen in Daten, die Bastion bisher übersprungen hat. Darum einmal neu lesen.
            migrationBuilder.Sql("UPDATE vuln_feeds SET fetched_utc = NULL, state = NULL WHERE key LIKE 'nvd:%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_maintenance_periods_network_devices_network_device_id",
                table: "maintenance_periods");

            migrationBuilder.DropTable(
                name: "agent_ports");

            migrationBuilder.DropTable(
                name: "agent_traffic");

            migrationBuilder.DropTable(
                name: "check_memories");

            migrationBuilder.DropTable(
                name: "maintenance_windows");

            migrationBuilder.DropTable(
                name: "mikrotik_backups");

            migrationBuilder.DropTable(
                name: "mikrotik_flows");

            migrationBuilder.DropTable(
                name: "mikrotik_runs");

            migrationBuilder.DropTable(
                name: "mikrotik_templates");

            migrationBuilder.DropTable(
                name: "mikrotiks");

            migrationBuilder.DropTable(
                name: "templates");

            migrationBuilder.DropIndex(
                name: "ix_maintenance_periods_network_device_id",
                table: "maintenance_periods");

            migrationBuilder.DropCheckConstraint(
                name: "ck_maintenance_periods_owner",
                table: "maintenance_periods");

            migrationBuilder.DropColumn(
                name: "macs_json",
                table: "snmp_walks");

            migrationBuilder.DropColumn(
                name: "depends_on_id",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "maintenance_by",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "maintenance_note",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "maintenance_set_utc",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "maintenance_until_utc",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "rest",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "rest_certificate",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "rest_port",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "rest_tls",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "rest_user",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "ssh",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "ssh_host_key",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "ssh_old_methods",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "ssh_port",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "ssh_system",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "ssh_user",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "network_device_id",
                table: "maintenance_periods");

            migrationBuilder.DropColumn(
                name: "detail",
                table: "check_results");

            migrationBuilder.DropColumn(
                name: "depends_on_id",
                table: "agents");

            migrationBuilder.AlterColumn<string>(
                name: "end_reason",
                table: "check_alarms",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_maintenance_periods_owner",
                table: "maintenance_periods",
                sql: "num_nonnulls(agent_id, site_id, customer_id) = 1");

            migrationBuilder.AddForeignKey(
                name: "fk_check_overrides_agents_agent_id",
                table: "check_overrides",
                column: "agent_id",
                principalTable: "agents",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
