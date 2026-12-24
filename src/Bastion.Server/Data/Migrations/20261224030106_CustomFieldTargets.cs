using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class CustomFieldTargets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "default_value",
                table: "custom_fields",
                type: "character varying(10000)",
                maxLength: 10000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000);

            migrationBuilder.AddColumn<bool>(
                name: "multiple",
                table: "custom_fields",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<List<string>>(
                name: "option_colors",
                table: "custom_fields",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AddColumn<int>(
                name: "position",
                table: "custom_fields",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "required",
                table: "custom_fields",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "script_unix",
                table: "custom_fields",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "script_windows",
                table: "custom_fields",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<List<string>>(
                name: "targets",
                table: "custom_fields",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AlterColumn<string>(
                name: "value",
                table: "custom_field_values",
                type: "character varying(10000)",
                maxLength: 10000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000);

            migrationBuilder.AddColumn<bool>(
                name: "scripted",
                table: "custom_field_values",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "updated_by",
                table: "custom_field_values",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "position",
                table: "custom_field_categories",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Ein Feld ließ sich bisher an seinem Ziel und an allen Ebenen darüber festlegen. Das bleibt so, kein Wert verschwindet.
            migrationBuilder.Sql("""
                UPDATE custom_fields SET targets = CASE
                    WHEN target = 'customer' THEN ARRAY['customer']
                    WHEN target = 'site' THEN ARRAY['site','customer']
                    ELSE CASE platform
                        WHEN 'windows' THEN ARRAY['server','client']
                        WHEN 'linux' THEN ARRAY['linux']
                        WHEN 'macos' THEN ARRAY['mac']
                        WHEN 'network' THEN ARRAY['network']
                        ELSE ARRAY['server','client','mac','linux','network'] END || ARRAY['site','customer'] END;
                UPDATE custom_fields f SET position = o.n FROM (SELECT id, row_number() OVER (ORDER BY lower(name)) - 1 AS n FROM custom_fields) o WHERE o.id = f.id;
                UPDATE custom_field_categories c SET position = o.n FROM (SELECT id, row_number() OVER (ORDER BY lower(name)) - 1 AS n FROM custom_field_categories) o WHERE o.id = c.id;
                """);

            migrationBuilder.DropColumn(
                name: "platform",
                table: "custom_fields");

            migrationBuilder.DropColumn(
                name: "target",
                table: "custom_fields");

            migrationBuilder.CreateTable(
                name: "custom_field_changes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    field_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    before = table.Column<string>(type: "text", nullable: true),
                    after = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_custom_field_changes", x => x.id);
                    table.ForeignKey(
                        name: "fk_custom_field_changes_custom_fields_field_id",
                        column: x => x.field_id,
                        principalTable: "custom_fields",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "custom_field_runs",
                columns: table => new
                {
                    field_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_custom_field_runs", x => new { x.field_id, x.agent_id });
                    table.ForeignKey(
                        name: "fk_custom_field_runs_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_custom_field_runs_custom_fields_field_id",
                        column: x => x.field_id,
                        principalTable: "custom_fields",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_custom_field_changes_field_id",
                table: "custom_field_changes",
                column: "field_id");

            migrationBuilder.CreateIndex(
                name: "ix_custom_field_changes_target_id_field_id_id",
                table: "custom_field_changes",
                columns: new[] { "target_id", "field_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_custom_field_runs_agent_id",
                table: "custom_field_runs",
                column: "agent_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "custom_field_changes");

            migrationBuilder.DropTable(
                name: "custom_field_runs");

            migrationBuilder.DropColumn(
                name: "multiple",
                table: "custom_fields");

            migrationBuilder.DropColumn(
                name: "option_colors",
                table: "custom_fields");

            migrationBuilder.DropColumn(
                name: "position",
                table: "custom_fields");

            migrationBuilder.DropColumn(
                name: "required",
                table: "custom_fields");

            migrationBuilder.DropColumn(
                name: "script_unix",
                table: "custom_fields");

            migrationBuilder.DropColumn(
                name: "script_windows",
                table: "custom_fields");

            migrationBuilder.DropColumn(
                name: "scripted",
                table: "custom_field_values");

            migrationBuilder.DropColumn(
                name: "updated_by",
                table: "custom_field_values");

            migrationBuilder.DropColumn(
                name: "position",
                table: "custom_field_categories");

            migrationBuilder.AlterColumn<string>(
                name: "default_value",
                table: "custom_fields",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(10000)",
                oldMaxLength: 10000);

            migrationBuilder.AddColumn<string>(
                name: "platform",
                table: "custom_fields",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "target",
                table: "custom_fields",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                UPDATE custom_fields SET
                    target = CASE WHEN targets && ARRAY['server','client','mac','linux','network'] THEN 'device' WHEN 'site' = ANY(targets) THEN 'site' ELSE 'customer' END,
                    platform = CASE WHEN targets && ARRAY['server','client'] AND NOT targets && ARRAY['mac','linux','network'] THEN 'windows'
                        WHEN 'linux' = ANY(targets) AND NOT targets && ARRAY['server','client','mac','network'] THEN 'linux'
                        WHEN 'mac' = ANY(targets) AND NOT targets && ARRAY['server','client','linux','network'] THEN 'macos' ELSE 'all' END;
                """);

            migrationBuilder.DropColumn(
                name: "targets",
                table: "custom_fields");

            migrationBuilder.AlterColumn<string>(
                name: "value",
                table: "custom_field_values",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(10000)",
                oldMaxLength: 10000);
        }
    }
}
