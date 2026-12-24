using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AdminAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "access",
                table: "admin_accounts",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "access_problem",
                table: "admin_accounts",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "active",
                table: "admin_accounts",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "closing",
                table: "admin_accounts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "held_until_utc",
                table: "admin_accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "hidden",
                table: "admin_accounts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "identity",
                table: "admin_accounts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kept_for",
                table: "admin_accounts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "note",
                table: "admin_accounts",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "open_until_utc",
                table: "admin_accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "admin_password_views",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    password_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    copied = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_password_views", x => x.id);
                    table.ForeignKey(
                        name: "fk_admin_password_views_admin_passwords_password_id",
                        column: x => x.password_id,
                        principalTable: "admin_passwords",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_admin_password_views_password_id",
                table: "admin_password_views",
                column: "password_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "admin_password_views");

            migrationBuilder.DropColumn(
                name: "access",
                table: "admin_accounts");

            migrationBuilder.DropColumn(
                name: "access_problem",
                table: "admin_accounts");

            migrationBuilder.DropColumn(
                name: "active",
                table: "admin_accounts");

            migrationBuilder.DropColumn(
                name: "closing",
                table: "admin_accounts");

            migrationBuilder.DropColumn(
                name: "held_until_utc",
                table: "admin_accounts");

            migrationBuilder.DropColumn(
                name: "hidden",
                table: "admin_accounts");

            migrationBuilder.DropColumn(
                name: "identity",
                table: "admin_accounts");

            migrationBuilder.DropColumn(
                name: "kept_for",
                table: "admin_accounts");

            migrationBuilder.DropColumn(
                name: "note",
                table: "admin_accounts");

            migrationBuilder.DropColumn(
                name: "open_until_utc",
                table: "admin_accounts");
        }
    }
}
