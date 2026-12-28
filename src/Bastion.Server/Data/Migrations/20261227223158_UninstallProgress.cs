using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class UninstallProgress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "uninstall_failed_utc",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "uninstall_failure_json",
                table: "agents",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "uninstall_started_utc",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "uninstall_ticket_hash",
                table: "agents",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "uninstall_tries",
                table: "agents",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "uninstall_failed_utc",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "uninstall_failure_json",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "uninstall_started_utc",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "uninstall_ticket_hash",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "uninstall_tries",
                table: "agents");
        }
    }
}
