using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class Maintenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "maintenance_by",
                table: "sites",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "maintenance_note",
                table: "sites",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "maintenance_set_utc",
                table: "sites",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "maintenance_until_utc",
                table: "sites",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "maintenance_by",
                table: "customers",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "maintenance_note",
                table: "customers",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "maintenance_set_utc",
                table: "customers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "maintenance_until_utc",
                table: "customers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "maintenance_by",
                table: "agents",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "maintenance_set_utc",
                table: "agents",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "maintenance_by",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "maintenance_note",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "maintenance_set_utc",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "maintenance_until_utc",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "maintenance_by",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "maintenance_note",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "maintenance_set_utc",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "maintenance_until_utc",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "maintenance_by",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "maintenance_set_utc",
                table: "agents");
        }
    }
}
