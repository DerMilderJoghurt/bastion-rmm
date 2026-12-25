using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Checks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "alarm_prefs_json",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "alarm_views_json",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "package_views_json",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "quiet_runs",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AlterColumn<string>(
                name: "address",
                table: "sites",
                type: "character varying(800)",
                maxLength: 800,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500);

            migrationBuilder.AddColumn<string>(
                name: "address_extra",
                table: "sites",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "city",
                table: "sites",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "country",
                table: "sites",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "email",
                table: "sites",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "phone",
                table: "sites",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "street",
                table: "sites",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "zip",
                table: "sites",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "check_packages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    everywhere = table.Column<bool>(type: "boolean", nullable: false),
                    rules = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    branches_json = table.Column<string>(type: "jsonb", nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_packages", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_periods",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    site_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    start_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_maintenance_periods", x => x.id);
                    table.CheckConstraint("ck_maintenance_periods_owner", "num_nonnulls(agent_id, site_id, customer_id) = 1");
                    table.ForeignKey(
                        name: "fk_maintenance_periods_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_maintenance_periods_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_maintenance_periods_sites_site_id",
                        column: x => x.site_id,
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sensor_packages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sensor = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    version = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    data = table.Column<byte[]>(type: "bytea", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    added_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    added_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    test_devices = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    released_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    released_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sensor_packages", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "checks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sensor = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    network_device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    auto = table.Column<bool>(type: "boolean", nullable: false),
                    package_id = table.Column<Guid>(type: "uuid", nullable: true),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    position = table.Column<int>(type: "integer", nullable: false),
                    interval_seconds = table.Column<int>(type: "integer", nullable: false),
                    daily_at = table.Column<int[]>(type: "integer[]", nullable: true),
                    live = table.Column<bool>(type: "boolean", nullable: false),
                    catch_up = table.Column<bool>(type: "boolean", nullable: false),
                    settings_json = table.Column<string>(type: "jsonb", nullable: false),
                    limits_json = table.Column<string>(type: "jsonb", nullable: false),
                    confirm = table.Column<int>(type: "integer", nullable: false),
                    rollout = table.Column<bool>(type: "boolean", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    silent = table.Column<bool>(type: "boolean", nullable: false),
                    detached_from = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    detached_check_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    updated_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_checks", x => x.id);
                    table.CheckConstraint("ck_checks_owner", "num_nonnulls(agent_id, network_device_id, package_id) = 1");
                    table.ForeignKey(
                        name: "fk_checks_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_checks_check_packages_package_id",
                        column: x => x.package_id,
                        principalTable: "check_packages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_checks_network_devices_network_device_id",
                        column: x => x.network_device_id,
                        principalTable: "network_devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "check_alarms",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    check_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    unclear = table.Column<bool>(type: "boolean", nullable: false),
                    started_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    handled_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    handled_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    handled_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    snooze_until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_alarms", x => x.id);
                    table.ForeignKey(
                        name: "fk_check_alarms_checks_check_id",
                        column: x => x.check_id,
                        principalTable: "checks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "check_overrides",
                columns: table => new
                {
                    check_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    paused = table.Column<bool>(type: "boolean", nullable: false),
                    silent = table.Column<bool>(type: "boolean", nullable: false),
                    removed = table.Column<bool>(type: "boolean", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_overrides", x => new { x.check_id, x.agent_id });
                    table.ForeignKey(
                        name: "fk_check_overrides_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_check_overrides_checks_check_id",
                        column: x => x.check_id,
                        principalTable: "checks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "check_results",
                columns: table => new
                {
                    check_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    values_json = table.Column<string>(type: "jsonb", nullable: false),
                    duration_ms = table.Column<int>(type: "integer", nullable: false),
                    manual = table.Column<bool>(type: "boolean", nullable: false),
                    late = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_results", x => new { x.check_id, x.device_id, x.at_utc });
                    table.ForeignKey(
                        name: "fk_check_results_checks_check_id",
                        column: x => x.check_id,
                        principalTable: "checks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "check_states",
                columns: table => new
                {
                    check_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    measured = table.Column<short>(type: "smallint", nullable: false),
                    streak = table.Column<int>(type: "integer", nullable: false),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    values_json = table.Column<string>(type: "jsonb", nullable: false),
                    duration_ms = table.Column<int>(type: "integer", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    since_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_states", x => new { x.check_id, x.device_id });
                    table.ForeignKey(
                        name: "fk_check_states_checks_check_id",
                        column: x => x.check_id,
                        principalTable: "checks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_check_alarms_device_id_check_id",
                table: "check_alarms",
                columns: new[] { "device_id", "check_id" });

            migrationBuilder.CreateIndex(
                name: "ix_check_alarms_open",
                table: "check_alarms",
                columns: new[] { "check_id", "device_id" },
                unique: true,
                filter: "ended_utc IS NULL")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_check_alarms_started_utc",
                table: "check_alarms",
                column: "started_utc");

            migrationBuilder.CreateIndex(
                name: "ix_check_overrides_agent_id",
                table: "check_overrides",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_check_packages_name",
                table: "check_packages",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_check_results_at_utc",
                table: "check_results",
                column: "at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_check_results_device_id",
                table: "check_results",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "ix_check_states_device_id",
                table: "check_states",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "ix_checks_agent_id",
                table: "checks",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_checks_network_device_id",
                table: "checks",
                column: "network_device_id");

            migrationBuilder.CreateIndex(
                name: "ix_checks_network_device_id1",
                table: "checks",
                column: "network_device_id",
                unique: true,
                filter: "auto");

            migrationBuilder.CreateIndex(
                name: "ix_checks_package_id",
                table: "checks",
                column: "package_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_periods_agent_id",
                table: "maintenance_periods",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_periods_customer_id",
                table: "maintenance_periods",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_periods_end_utc",
                table: "maintenance_periods",
                column: "end_utc");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_periods_site_id",
                table: "maintenance_periods",
                column: "site_id");

            migrationBuilder.CreateIndex(
                name: "ix_sensor_packages_sensor_version",
                table: "sensor_packages",
                columns: new[] { "sensor", "version" },
                unique: true);

            // Adresse aus einer Zeile auf Straße, PLZ und Ort verteilen. Was nicht nach „Straße 1, 12345 Ort“ aussieht, steht ganz unter Straße.
            migrationBuilder.Sql("""
                UPDATE sites SET street = left(coalesce(substring(address FROM '^(.+?),\s*\d{4,5}\s+[^,]+$'), address), 500),
                    zip = coalesce(substring(address FROM '^.+?,\s*(\d{4,5})\s+[^,]+$'), ''), city = left(coalesce(substring(address FROM '^.+?,\s*\d{4,5}\s+([^,]+)$'), ''), 100)
                WHERE address <> '';
                """);

            // Laufende Wartungen in den Verlauf übernehmen, frühere sind nicht bekannt.
            migrationBuilder.Sql("""
                INSERT INTO maintenance_periods (agent_id, start_utc, end_utc) SELECT id, coalesce(maintenance_set_utc, now()), maintenance_until_utc FROM agents WHERE maintenance_until_utc > now();
                INSERT INTO maintenance_periods (site_id, start_utc, end_utc) SELECT id, coalesce(maintenance_set_utc, now()), maintenance_until_utc FROM sites WHERE maintenance_until_utc > now();
                INSERT INTO maintenance_periods (customer_id, start_utc, end_utc) SELECT id, coalesce(maintenance_set_utc, now()), maintenance_until_utc FROM customers WHERE maintenance_until_utc > now();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "check_alarms");

            migrationBuilder.DropTable(
                name: "check_overrides");

            migrationBuilder.DropTable(
                name: "check_results");

            migrationBuilder.DropTable(
                name: "check_states");

            migrationBuilder.DropTable(
                name: "maintenance_periods");

            migrationBuilder.DropTable(
                name: "sensor_packages");

            migrationBuilder.DropTable(
                name: "checks");

            migrationBuilder.DropTable(
                name: "check_packages");

            migrationBuilder.DropColumn(
                name: "alarm_prefs_json",
                table: "users");

            migrationBuilder.DropColumn(
                name: "alarm_views_json",
                table: "users");

            migrationBuilder.DropColumn(
                name: "package_views_json",
                table: "users");

            migrationBuilder.DropColumn(
                name: "quiet_runs",
                table: "users");

            migrationBuilder.DropColumn(
                name: "address_extra",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "city",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "country",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "email",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "phone",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "street",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "zip",
                table: "sites");

            migrationBuilder.AlterColumn<string>(
                name: "address",
                table: "sites",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(800)",
                oldMaxLength: 800);
        }
    }
}
