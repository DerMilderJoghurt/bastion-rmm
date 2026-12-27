using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class MaintenancePlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_maintenance_windows_agents_agent_id",
                table: "maintenance_windows");

            migrationBuilder.DropForeignKey(
                name: "fk_maintenance_windows_network_devices_network_device_id",
                table: "maintenance_windows");

            migrationBuilder.DropIndex(
                name: "ix_maintenance_windows_agent_id",
                table: "maintenance_windows");

            migrationBuilder.DropIndex(
                name: "ix_maintenance_windows_network_device_id",
                table: "maintenance_windows");

            migrationBuilder.DropCheckConstraint(
                name: "ck_maintenance_windows_owner",
                table: "maintenance_windows");

            migrationBuilder.AddColumn<bool>(
                name: "maintenance_paused",
                table: "sites",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "maintenance_window_id",
                table: "sites",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "maintenance_paused",
                table: "network_devices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "maintenance_window_id",
                table: "network_devices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "updated_by",
                table: "maintenance_windows",
                type: "character varying(255)",
                maxLength: 255,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64);

            migrationBuilder.AddColumn<string>(
                name: "created_by",
                table: "maintenance_windows",
                type: "character varying(255)",
                maxLength: 255,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "created_utc",
                table: "maintenance_windows",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "maintenance_windows",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "end_utc",
                table: "maintenance_windows",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ended_utc",
                table: "maintenance_windows",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "maintenance_windows",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "month_day",
                table: "maintenance_windows",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "origin",
                table: "maintenance_windows",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "pause_checks",
                table: "maintenance_windows",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "skip_until_utc",
                table: "maintenance_windows",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "start_utc",
                table: "maintenance_windows",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "until_back",
                table: "maintenance_windows",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "maintenance_paused",
                table: "customers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "maintenance_window_id",
                table: "customers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "maintenance_paused",
                table: "agents",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "maintenance_window_id",
                table: "agents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "maintenance_window_devices",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    window_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    network_device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    left_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    left_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    skip_until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    away_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    back_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_maintenance_window_devices", x => x.id);
                    table.CheckConstraint("ck_maintenance_window_devices_owner", "num_nonnulls(agent_id, network_device_id) = 1");
                    table.ForeignKey(
                        name: "fk_maintenance_window_devices_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_maintenance_window_devices_maintenance_windows_window_id",
                        column: x => x.window_id,
                        principalTable: "maintenance_windows",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_maintenance_window_devices_network_devices_network_device_id",
                        column: x => x.network_device_id,
                        principalTable: "network_devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Bisher hatte jedes Fenster genau ein Ziel in eigenen Spalten, jetzt stehen Geräte in ihrer eigenen Tabelle.
            migrationBuilder.Sql("""
                INSERT INTO maintenance_window_devices (window_id, agent_id, network_device_id) SELECT id, agent_id, network_device_id FROM maintenance_windows WHERE num_nonnulls(agent_id, network_device_id) = 1;
                UPDATE maintenance_windows SET kind = CASE WHEN days = 127 THEN 'daily' ELSE 'weekly' END, days = CASE WHEN days = 127 THEN 0 ELSE days END, origin = 'manual', created_utc = updated_utc, created_by = updated_by;
                """);

            migrationBuilder.DropColumn(
                name: "agent_id",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "network_device_id",
                table: "maintenance_windows");

            migrationBuilder.AddColumn<Guid>(
                name: "rule_id",
                table: "maintenance_windows",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_windows_rule_id",
                table: "maintenance_windows",
                column: "rule_id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_maintenance_windows_owner",
                table: "maintenance_windows",
                sql: "num_nonnulls(site_id, customer_id, rule_id) <= 1");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_window_devices_agent_id",
                table: "maintenance_window_devices",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_window_devices_network_device_id",
                table: "maintenance_window_devices",
                column: "network_device_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_window_devices_window_id_agent_id",
                table: "maintenance_window_devices",
                columns: new[] { "window_id", "agent_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_window_devices_window_id_network_device_id",
                table: "maintenance_window_devices",
                columns: new[] { "window_id", "network_device_id" },
                unique: true);

            // Was gerade von Hand läuft, wird ein einmaliges Fenster. Ein laufendes regelmäßiges trägt Bastion beim Start selbst wieder ein.
            foreach (var (table, column) in new[] { ("customers", "customer_id"), ("sites", "site_id"), ("agents", "agent_id"), ("network_devices", "network_device_id") })
            {
                var direct = column is "customer_id" or "site_id";
                migrationBuilder.Sql($"""
                    UPDATE {table} SET maintenance_window_id = gen_random_uuid() WHERE maintenance_until_utc > now() AND coalesce(maintenance_note, '') NOT LIKE 'Wartungsfenster: %';
                    INSERT INTO maintenance_windows (id, {(direct ? column + ", " : "")}name, description, kind, origin, start_utc, end_utc, days, month_day, start_minute, minutes, pause_checks, until_back, enabled, created_utc, created_by, updated_utc, updated_by)
                    SELECT maintenance_window_id, {(direct ? "id, " : "")}CASE WHEN trim(coalesce(maintenance_note, '')) = '' THEN 'Wartungsmodus' WHEN length(trim(maintenance_note)) > 100 THEN left(trim(maintenance_note), 99) || '…' ELSE trim(maintenance_note) END,
                        CASE WHEN length(trim(coalesce(maintenance_note, ''))) > 100 THEN left(trim(maintenance_note), 1000) ELSE '' END, 'once', 'manual', coalesce(maintenance_set_utc, now()), CASE WHEN maintenance_until_utc >= '9000-01-01' THEN NULL ELSE maintenance_until_utc END,
                        0, 0, 0, 0, false, false, true, coalesce(maintenance_set_utc, now()), coalesce(maintenance_by, ''), coalesce(maintenance_set_utc, now()), coalesce(maintenance_by, '')
                    FROM {table} WHERE maintenance_window_id IS NOT NULL;
                    """);
                if (!direct) migrationBuilder.Sql($"INSERT INTO maintenance_window_devices (window_id, {column}) SELECT maintenance_window_id, id FROM {table} WHERE maintenance_window_id IS NOT NULL;");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Die ältere Fassung kennt nur tägliche und wöchentliche Fenster mit genau einem Ziel.
            migrationBuilder.Sql("""
                DELETE FROM maintenance_windows w WHERE kind NOT IN ('daily', 'weekly') OR rule_id IS NOT NULL OR (num_nonnulls(site_id, customer_id) = 0 AND (SELECT count(*) FROM maintenance_window_devices d WHERE d.window_id = w.id) <> 1);
                UPDATE maintenance_windows SET days = 127 WHERE kind = 'daily';
                """);

            migrationBuilder.DropIndex(
                name: "ix_maintenance_windows_rule_id",
                table: "maintenance_windows");

            migrationBuilder.DropCheckConstraint(
                name: "ck_maintenance_windows_owner",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "rule_id",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "maintenance_paused",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "maintenance_window_id",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "maintenance_paused",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "maintenance_window_id",
                table: "network_devices");

            migrationBuilder.DropColumn(
                name: "created_by",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "created_utc",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "description",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "end_utc",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "ended_utc",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "month_day",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "origin",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "pause_checks",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "skip_until_utc",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "start_utc",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "until_back",
                table: "maintenance_windows");

            migrationBuilder.DropColumn(
                name: "maintenance_paused",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "maintenance_window_id",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "maintenance_paused",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "maintenance_window_id",
                table: "agents");

            migrationBuilder.AlterColumn<string>(
                name: "updated_by",
                table: "maintenance_windows",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(255)",
                oldMaxLength: 255);

            migrationBuilder.AddColumn<Guid>(
                name: "agent_id",
                table: "maintenance_windows",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "network_device_id",
                table: "maintenance_windows",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("UPDATE maintenance_windows w SET agent_id = d.agent_id, network_device_id = d.network_device_id FROM maintenance_window_devices d WHERE d.window_id = w.id AND num_nonnulls(w.site_id, w.customer_id) = 0;");

            migrationBuilder.DropTable(
                name: "maintenance_window_devices");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_windows_agent_id",
                table: "maintenance_windows",
                column: "agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_windows_network_device_id",
                table: "maintenance_windows",
                column: "network_device_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_maintenance_windows_owner",
                table: "maintenance_windows",
                sql: "num_nonnulls(agent_id, network_device_id, site_id, customer_id) = 1");

            migrationBuilder.AddForeignKey(
                name: "fk_maintenance_windows_agents_agent_id",
                table: "maintenance_windows",
                column: "agent_id",
                principalTable: "agents",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_maintenance_windows_network_devices_network_device_id",
                table: "maintenance_windows",
                column: "network_device_id",
                principalTable: "network_devices",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
