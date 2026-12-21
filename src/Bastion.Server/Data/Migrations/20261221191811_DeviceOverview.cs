using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class DeviceOverview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "boot_time_utc",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "device_type",
                table: "agents",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "domain",
                table: "agents",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "drives_json",
                table: "agents",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_user",
                table: "agents",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_user_seen_utc",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "manufacturer",
                table: "agents",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "model",
                table: "agents",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "notes",
                table: "agents",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "os_build",
                table: "agents",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "os_display_version",
                table: "agents",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "serial_number",
                table: "agents",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<List<string>>(
                name: "tags",
                table: "agents",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AddColumn<string>(
                name: "time_zone",
                table: "agents",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "agent_availability",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_agent_availability", x => x.id);
                    table.ForeignKey(
                        name: "fk_agent_availability_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_agents_tags",
                table: "agents",
                column: "tags")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "ix_agent_availability_agent_id_start_utc",
                table: "agent_availability",
                columns: new[] { "agent_id", "start_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "agent_availability");

            migrationBuilder.DropIndex(
                name: "ix_agents_tags",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "boot_time_utc",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "device_type",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "domain",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "drives_json",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "last_user",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "last_user_seen_utc",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "manufacturer",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "model",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "notes",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "os_build",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "os_display_version",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "serial_number",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "tags",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "time_zone",
                table: "agents");
        }
    }
}
