using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AssignmentBranches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "exceptions_json",
                table: "assignment_rules",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<List<Guid>>(
                name: "pilot_devices",
                table: "assignment_rules",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.AddColumn<string>(
                name: "pilot_json",
                table: "assignment_rules",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "pilot_of",
                table: "assignment_rules",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rules_json",
                table: "assignment_rules",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "skip_globals",
                table: "assignment_rules",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<List<string>>(
                name: "tags",
                table: "assignment_rules",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.CreateTable(
                name: "assignment_versions",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    assignment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    saved_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    saved_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assignment_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_assignment_versions_assignment_rules_assignment_id",
                        column: x => x.assignment_id,
                        principalTable: "assignment_rules",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_assignment_versions_assignment_id_saved_utc",
                table: "assignment_versions",
                columns: new[] { "assignment_id", "saved_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "assignment_versions");

            migrationBuilder.DropColumn(
                name: "exceptions_json",
                table: "assignment_rules");

            migrationBuilder.DropColumn(
                name: "pilot_devices",
                table: "assignment_rules");

            migrationBuilder.DropColumn(
                name: "pilot_json",
                table: "assignment_rules");

            migrationBuilder.DropColumn(
                name: "pilot_of",
                table: "assignment_rules");

            migrationBuilder.DropColumn(
                name: "rules_json",
                table: "assignment_rules");

            migrationBuilder.DropColumn(
                name: "skip_globals",
                table: "assignment_rules");

            migrationBuilder.DropColumn(
                name: "tags",
                table: "assignment_rules");
        }
    }
}
