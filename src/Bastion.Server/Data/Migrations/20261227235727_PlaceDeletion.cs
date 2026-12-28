using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class PlaceDeletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "deletion_by",
                table: "sites",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deletion_requested_utc",
                table: "sites",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "deletion_by",
                table: "customers",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deletion_requested_utc",
                table: "customers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "removed_agents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    secret_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    hostname = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    place = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    removed_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    removed_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    uninstall_started_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    uninstall_ticket_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                    uninstall_tries = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_removed_agents", x => x.id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "removed_agents");

            migrationBuilder.DropColumn(
                name: "deletion_by",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "deletion_requested_utc",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "deletion_by",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "deletion_requested_utc",
                table: "customers");
        }
    }
}
