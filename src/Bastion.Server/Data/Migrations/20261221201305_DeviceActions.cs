using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class DeviceActions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "device_type_override",
                table: "agents",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "maintenance_note",
                table: "agents",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "maintenance_until_utc",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "network_json",
                table: "agents",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "scheduled_restart_by",
                table: "agents",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "scheduled_restart_message",
                table: "agents",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "scheduled_restart_utc",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_agents_scheduled_restart_utc",
                table: "agents",
                column: "scheduled_restart_utc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_agents_scheduled_restart_utc",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "device_type_override",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "maintenance_note",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "maintenance_until_utc",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "network_json",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "scheduled_restart_by",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "scheduled_restart_message",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "scheduled_restart_utc",
                table: "agents");
        }
    }
}
