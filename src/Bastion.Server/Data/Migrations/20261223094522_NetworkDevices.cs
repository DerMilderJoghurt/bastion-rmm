using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class NetworkDevices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "network_devices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    host = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    monitor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    web_port = table.Column<int>(type: "integer", nullable: false),
                    web_scheme = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    ping = table.Column<bool>(type: "boolean", nullable: false),
                    snmp = table.Column<bool>(type: "boolean", nullable: false),
                    tr064 = table.Column<bool>(type: "boolean", nullable: false),
                    snmp_version = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    snmp_port = table.Column<int>(type: "integer", nullable: false),
                    snmp_user = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    snmp_level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    snmp_auth = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    snmp_privacy = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    tr064user = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    secrets = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    auto_refresh = table.Column<bool>(type: "boolean", nullable: false),
                    refresh_minutes = table.Column<int>(type: "integer", nullable: false),
                    online = table.Column<bool>(type: "boolean", nullable: true),
                    failures = table.Column<int>(type: "integer", nullable: false),
                    checked_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_seen_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ping_ms = table.Column<double>(type: "double precision", nullable: true),
                    problem = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                    mac = table.Column<string>(type: "character varying(17)", maxLength: 17, nullable: true),
                    data_json = table.Column<string>(type: "jsonb", nullable: true),
                    data_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    refreshed_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    notes = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    tags = table.Column<List<string>>(type: "text[]", nullable: false),
                    created_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_network_devices", x => x.id);
                    table.ForeignKey(
                        name: "fk_network_devices_agents_monitor_id",
                        column: x => x.monitor_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_network_devices_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_network_devices_sites_site_id",
                        column: x => x.site_id,
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "network_device_samples",
                columns: table => new
                {
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    rates_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_network_device_samples", x => new { x.device_id, x.at_utc });
                    table.ForeignKey(
                        name: "fk_network_device_samples_network_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "network_devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_network_device_samples_at_utc",
                table: "network_device_samples",
                column: "at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_network_devices_customer_id",
                table: "network_devices",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_network_devices_monitor_id",
                table: "network_devices",
                column: "monitor_id");

            migrationBuilder.CreateIndex(
                name: "ix_network_devices_name",
                table: "network_devices",
                column: "name");

            migrationBuilder.CreateIndex(
                name: "ix_network_devices_site_id",
                table: "network_devices",
                column: "site_id");

            migrationBuilder.CreateIndex(
                name: "ix_network_devices_tags",
                table: "network_devices",
                column: "tags")
                .Annotation("Npgsql:IndexMethod", "gin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "network_device_samples");

            migrationBuilder.DropTable(
                name: "network_devices");
        }
    }
}
